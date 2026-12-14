using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Monitoring;

public sealed class MetricStats
{
    public double Min { get; init; }
    public double Max { get; init; }
    public double Avg { get; init; }
    public double Current { get; init; }
}

/// <summary>
/// Amostragem periódica de métricas reais (PDH, GlobalMemoryStatusEx, estatísticas de rede, nvidia-smi quando presente).
/// Mantém um histórico circular em memória e reduz a frequência quando a janela está minimizada.
/// </summary>
public sealed class MetricsSampler : IDisposable
{
    private readonly ILogService _log;
    private readonly PdhQuery _pdh = new();
    private readonly LinkedList<MetricsSample> _history = new();
    private readonly object _lock = new();
    private System.Threading.Timer? _timer;
    private long _lastNetRx, _lastNetTx;
    private DateTime _lastNetTime;
    private int? _baseMhz;
    private DateTime _lastNvidia = DateTime.MinValue;
    private List<TemperatureReading> _nvidiaCache = new();
    private bool _nvidiaAvailable = true;
    private int _busy;

    public const int MaxHistory = 3600;
    public int IntervalMs { get; private set; } = 1000;
    public bool Paused { get; private set; }
    public bool LowPower { get; private set; }
    public MetricsSample? Latest { get; private set; }
    public event Action<MetricsSample>? SampleReady;
    public bool GpuCountersAvailable => _pdh.Has("gpu");
    public bool ThermalCountersAvailable => _pdh.Has("thermal");
    public NvidiaInfo? Nvidia { get; private set; }

    public MetricsSampler(ILogService log)
    {
        _log = log;
        _pdh.Add("cpu", @"\Processor Information(_Total)\% Processor Utility");
        if (!_pdh.Has("cpu")) _pdh.Add("cpu", @"\Processor(_Total)\% Processor Time");
        _pdh.Add("cores", @"\Processor(*)\% Processor Time");
        _pdh.Add("perf", @"\Processor Information(_Total)\% Processor Performance");
        _pdh.Add("diskRead", @"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _pdh.Add("diskWrite", @"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _pdh.Add("diskIdle", @"\PhysicalDisk(_Total)\% Idle Time");
        _pdh.Add("procs", @"\System\Processes");
        _pdh.Add("gpu", @"\GPU Engine(*engtype_3D)\Utilization Percentage");
        _pdh.Add("vram", @"\GPU Adapter Memory(*)\Dedicated Usage");
        _pdh.Add("thermal", @"\Thermal Zone Information(*)\Temperature");
        _pdh.Collect();
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (k?.GetValue("~MHz") is int mhz) _baseMhz = mhz;
        }
        catch { }
        (_lastNetRx, _lastNetTx) = NetTotals();
        _lastNetTime = DateTime.UtcNow;
    }

    public void Start(int intervalMs)
    {
        IntervalMs = Math.Clamp(intervalMs, 250, 10000);
        _timer ??= new System.Threading.Timer(_ => Tick(), null, 0, EffectiveInterval);
        _timer.Change(0, EffectiveInterval);
    }

    private int EffectiveInterval => LowPower ? Math.Max(IntervalMs * 4, 4000) : IntervalMs;

    public void SetInterval(int ms) { IntervalMs = Math.Clamp(ms, 250, 10000); _timer?.Change(EffectiveInterval, EffectiveInterval); }
    public void SetLowPower(bool low) { LowPower = low; _timer?.Change(EffectiveInterval, EffectiveInterval); }
    public void Pause() { Paused = true; }
    public void Resume() { Paused = false; }

    private void Tick()
    {
        if (Paused) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var s = Sample();
            lock (_lock)
            {
                _history.AddLast(s);
                while (_history.Count > MaxHistory) _history.RemoveFirst();
            }
            Latest = s;
            SampleReady?.Invoke(s);
        }
        catch (Exception ex) { _log.Error("Monitoring", "Falha na amostragem", ex); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// <summary>Coleta uma amostra imediatamente (usado também pela análise).</summary>
    public MetricsSample Sample()
    {
        _pdh.Collect();
        var s = new MetricsSample { Timestamp = DateTime.Now };
        s.CpuPercent = Math.Clamp(_pdh.Value("cpu", noCap: true) ?? 0, 0, 100);
        s.PerCorePercent = _pdh.Array("cores").Where(x => x.Instance != "_Total")
            .OrderBy(x => int.TryParse(x.Instance, out var n) ? n : int.MaxValue)
            .Select(x => Math.Clamp(x.Value, 0, 100)).ToArray();
        if (_baseMhz is int b && _pdh.Value("perf", noCap: true) is double perf && perf > 0) s.CpuFrequencyMhz = b * perf / 100.0;

        var mem = MemNative.Status();
        s.RamTotalBytes = (long)mem.ullTotalPhys;
        s.RamUsedBytes = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
        s.RamPercent = mem.ullTotalPhys > 0 ? s.RamUsedBytes * 100.0 / s.RamTotalBytes : 0;
        var perfInfo = MemNative.Perf();
        var page = (long)perfInfo.PageSize;
        s.CommitUsedBytes = (long)perfInfo.CommitTotal * page;
        s.CommitLimitBytes = (long)perfInfo.CommitLimit * page;
        s.CachedBytes = (long)perfInfo.SystemCache * page;

        s.DiskReadBps = _pdh.Value("diskRead") ?? 0;
        s.DiskWriteBps = _pdh.Value("diskWrite") ?? 0;
        s.DiskActivePercent = _pdh.Value("diskIdle") is double idle ? Math.Clamp(100 - idle, 0, 100) : 0;
        s.ProcessCount = (int)(_pdh.Value("procs") ?? perfInfo.ProcessCount);

        if (_pdh.Has("gpu"))
        {
            // Soma por adaptador (luid) dos motores 3D; usa o adaptador mais ocupado.
            var engines = _pdh.Array("gpu");
            var byAdapter = engines.GroupBy(x => AdapterKey(x.Instance)).Select(g => g.Sum(v => v.Value)).ToList();
            GpuByPid = engines.Select(x => (pid: PidOf(x.Instance), x.Value)).Where(x => x.pid > 0).GroupBy(x => x.pid).ToDictionary(g => g.Key, g => Math.Clamp(g.Sum(v => v.Value), 0, 100));
            s.GpuPercent = byAdapter.Count > 0 ? Math.Clamp(byAdapter.Max(), 0, 100) : 0;
        }
        if (_pdh.Has("vram"))
        {
            var v = _pdh.Array("vram");
            if (v.Count > 0) s.VramUsedBytes = (long)v.Max(x => x.Value);
        }

        var (rx, tx) = NetTotals();
        var now = DateTime.UtcNow;
        var dt = (now - _lastNetTime).TotalSeconds;
        if (dt > 0)
        {
            s.NetRxBps = Math.Max(0, (rx - _lastNetRx) / dt);
            s.NetTxBps = Math.Max(0, (tx - _lastNetTx) / dt);
        }
        _lastNetRx = rx; _lastNetTx = tx; _lastNetTime = now;

        foreach (var (inst, kelvin) in _pdh.Array("thermal"))
        {
            var c = kelvin - 273.15;
            if (c is > 0 and < 150) s.Temperatures.Add(new TemperatureReading { Sensor = $"Zona térmica ACPI ({inst})", Celsius = Math.Round(c, 1), Source = "ACPI" });
        }
        s.Temperatures.AddRange(ReadNvidia());
        return s;
    }

    /// <summary>Uso de GPU (motores 3D) por PID, a partir das instâncias "pid_N_luid_..._engtype_3D".</summary>
    public IReadOnlyDictionary<int, double> GpuByPid { get; private set; } = new Dictionary<int, double>();

    private static int PidOf(string instance)
    {
        var m = System.Text.RegularExpressions.Regex.Match(instance, @"pid_(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var p) ? p : 0;
    }

    private static string AdapterKey(string instance)
    {
        var i = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return instance;
        var j = instance.IndexOf("_phys", i, StringComparison.OrdinalIgnoreCase);
        return j > i ? instance[i..j] : instance[i..];
    }

    private static NetworkInterface[] _nics = Array.Empty<NetworkInterface>();
    private static DateTime _nicsAt = DateTime.MinValue;

    /// <summary>Soma de bytes das interfaces ativas. A lista de interfaces (cara de obter) é reaproveitada por 30 s.</summary>
    private static (long rx, long tx) NetTotals()
    {
        long rx = 0, tx = 0;
        try
        {
            if ((DateTime.UtcNow - _nicsAt).TotalSeconds > 30)
            {
                _nics = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToArray();
                _nicsAt = DateTime.UtcNow;
            }
            foreach (var n in _nics)
            {
                var st = n.GetIPStatistics();
                rx += st.BytesReceived; tx += st.BytesSent;
            }
        }
        catch { }
        return (rx, tx);
    }

    /// <summary>Lê sensores de GPUs NVIDIA pela ferramenta oficial nvidia-smi (se instalada), no máximo a cada 5 s.</summary>
    private List<TemperatureReading> ReadNvidia()
    {
        if (!_nvidiaAvailable) return new();
        if ((DateTime.Now - _lastNvidia).TotalSeconds < 10) return _nvidiaCache;
        _lastNvidia = DateTime.Now;
        var exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe))
        {
            var alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
            if (File.Exists(alt)) exe = alt; else { _nvidiaAvailable = false; return new(); }
        }
        try
        {
            var r = ProcessRunner.RunAsync(exe, new[] { "--query-gpu=name,temperature.gpu,clocks.gr,clocks.mem,power.draw,fan.speed,utilization.gpu,memory.used,memory.total", "--format=csv,noheader,nounits" },
                TimeSpan.FromSeconds(4), encoding: Encoding.UTF8).GetAwaiter().GetResult();
            if (r.ExitCode != 0) { _nvidiaAvailable = false; return new(); }
            var list = new List<TemperatureReading>();
            foreach (var line in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var p = line.Split(',').Select(x => x.Trim()).ToArray();
                if (p.Length < 9) continue;
                double? D(string v) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
                Nvidia = new NvidiaInfo(p[0], D(p[1]), D(p[2]), D(p[3]), D(p[4]), D(p[5]), D(p[6]), D(p[7]), D(p[8]));
                if (D(p[1]) is double t) list.Add(new TemperatureReading { Sensor = $"GPU {p[0]}", Celsius = t, Source = "nvidia-smi" });
            }
            _nvidiaCache = list;
            return list;
        }
        catch { _nvidiaAvailable = false; return new(); }
    }

    public IReadOnlyList<MetricsSample> History(TimeSpan? window = null)
    {
        lock (_lock)
        {
            if (window == null) return _history.ToList();
            var cut = DateTime.Now - window.Value;
            return _history.Where(s => s.Timestamp >= cut).ToList();
        }
    }

    public MetricStats? Stats(Func<MetricsSample, double?> selector, TimeSpan? window = null)
    {
        var values = History(window).Select(selector).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (values.Count == 0) return null;
        return new MetricStats { Min = values.Min(), Max = values.Max(), Avg = values.Average(), Current = values[^1] };
    }

    public void ClearHistory() { lock (_lock) _history.Clear(); }

    public string ExportCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestamp;cpu_pct;cpu_mhz;ram_pct;ram_used_bytes;gpu_pct;vram_used_bytes;disk_read_bps;disk_write_bps;disk_active_pct;net_rx_bps;net_tx_bps;processes;max_temp_c");
        foreach (var s in History())
        {
            var inv = CultureInfo.InvariantCulture;
            sb.AppendLine(string.Join(";", s.Timestamp.ToString("o", inv), s.CpuPercent.ToString("0.##", inv), s.CpuFrequencyMhz?.ToString("0", inv) ?? "",
                s.RamPercent.ToString("0.##", inv), s.RamUsedBytes.ToString(inv), s.GpuPercent?.ToString("0.##", inv) ?? "", s.VramUsedBytes?.ToString(inv) ?? "",
                s.DiskReadBps.ToString("0", inv), s.DiskWriteBps.ToString("0", inv), s.DiskActivePercent.ToString("0.##", inv),
                s.NetRxBps.ToString("0", inv), s.NetTxBps.ToString("0", inv), s.ProcessCount.ToString(inv),
                s.Temperatures.Count > 0 ? s.Temperatures.Max(t => t.Celsius).ToString("0.#", inv) : ""));
        }
        return sb.ToString();
    }

    public string ExportJson() => JsonSerializer.Serialize(History(), new JsonSerializerOptions { WriteIndented = true });

    public void Dispose()
    {
        _timer?.Dispose();
        _pdh.Dispose();
    }
}

public sealed record NvidiaInfo(string Name, double? TemperatureC, double? CoreClockMhz, double? MemoryClockMhz, double? PowerW, double? FanPercent, double? UtilizationPercent, double? MemoryUsedMb, double? MemoryTotalMb);
