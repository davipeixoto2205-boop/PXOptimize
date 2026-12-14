using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Monitoring;

/// <summary>
/// Alertas baseados em evidências: exige condição sustentada (não um pico isolado) e respeita intervalo mínimo
/// entre alertas do mesmo tipo para evitar notificações repetitivas. Também grava o histórico de sensores.
/// </summary>
public sealed class AlertService
{
    private readonly AppSettings _settings;
    private readonly IHistoryStore _history;
    private readonly MetricsSampler _sampler;
    private readonly Dictionary<string, DateTime> _lastAlert = new();
    private readonly Dictionary<string, DateTime> _conditionSince = new();
    private DateTime _lastDiskCheck = DateTime.MinValue;
    private DateTime _lastPersist = DateTime.MinValue;
    private readonly List<MetricsSample> _minuteBuffer = new();

    public event Action<AlertRecord>? AlertRaised;
    /// <summary>Quando true (ex.: jogo ou benchmark em execução), alertas não intrusivos são suprimidos.</summary>
    public bool Quiet { get; set; }
    public AlertService(AppSettings settings, IHistoryStore history, MetricsSampler sampler)
    {
        _settings = settings; _history = history; _sampler = sampler;
        _sampler.SampleReady += OnSample;
    }

    private void OnSample(MetricsSample s)
    {
        PersistHistory(s);
        if (!_settings.AlertsEnabled) return;
        Sustained("cpu", s.CpuPercent >= _settings.AlertCpuPercent, TimeSpan.FromSeconds(60), s,
            () => $"Uso de CPU acima de {_settings.AlertCpuPercent}% há mais de 1 minuto (atual: {s.CpuPercent:0}%).", Severity.Media);
        Sustained("ram", s.RamPercent >= _settings.AlertRamPercent, TimeSpan.FromSeconds(60), s,
            () => $"Memória RAM acima de {_settings.AlertRamPercent}% há mais de 1 minuto (atual: {s.RamPercent:0}%).", Severity.Media);
        foreach (var t in s.Temperatures)
        {
            var limit = t.Source == "nvidia-smi" ? Math.Min(_settings.AlertTempC, 87) : _settings.AlertTempC;
            Sustained("temp:" + t.Sensor, t.Celsius >= limit, TimeSpan.FromSeconds(30), s,
                () => $"{t.Sensor}: {t.Celsius:0} °C por mais de 30 segundos (limite configurado: {limit} °C).", Severity.Alta);
        }
        if ((DateTime.Now - _lastDiskCheck).TotalMinutes >= 10)
        {
            _lastDiskCheck = DateTime.Now;
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                try
                {
                    var free = d.AvailableFreeSpace * 100.0 / d.TotalSize;
                    if (free < _settings.AlertDiskFreePercent)
                        Raise("disk:" + d.Name, $"Pouco espaço na unidade {d.Name.TrimEnd('\\')}: {free:0.#}% livre ({Fmt.Bytes(d.AvailableFreeSpace)}).", Severity.Alta);
                }
                catch { }
            }
        }
    }

    private void Sustained(string key, bool condition, TimeSpan duration, MetricsSample s, Func<string> message, Severity sev)
    {
        if (!condition) { _conditionSince.Remove(key); return; }
        if (!_conditionSince.TryGetValue(key, out var since)) { _conditionSince[key] = s.Timestamp; return; }
        if (s.Timestamp - since >= duration) Raise(key, message(), sev);
    }

    public void Raise(string key, string message, Severity sev)
    {
        if (Quiet && sev < Severity.Alta) return;
        if (_lastAlert.TryGetValue(key, out var last) && (DateTime.Now - last).TotalMinutes < _settings.AlertCooldownMinutes) return;
        _lastAlert[key] = DateTime.Now;
        var a = new AlertRecord { Timestamp = DateTime.Now, Kind = key.Split(':')[0], Severity = sev, Message = message };
        try { _history.AddAlert(a); } catch { }
        AlertRaised?.Invoke(a);
    }

    /// <summary>Agrega amostras e grava médias por minuto no SQLite (tabela SensorReadings).</summary>
    private void PersistHistory(MetricsSample s)
    {
        if (!_settings.StoreSensorHistory) return;
        _minuteBuffer.Add(s);
        if ((DateTime.Now - _lastPersist).TotalSeconds < 60) return;
        _lastPersist = DateTime.Now;
        var buf = _minuteBuffer.ToList();
        _minuteBuffer.Clear();
        if (buf.Count == 0) return;
        var readings = new List<(string, double)>
        {
            ("cpu", buf.Average(x => x.CpuPercent)),
            ("ram", buf.Average(x => x.RamPercent)),
            ("disk", buf.Average(x => x.DiskActivePercent)),
            ("netrx", buf.Average(x => x.NetRxBps)),
            ("nettx", buf.Average(x => x.NetTxBps)),
        };
        var gpu = buf.Where(x => x.GpuPercent.HasValue).Select(x => x.GpuPercent!.Value).ToList();
        if (gpu.Count > 0) readings.Add(("gpu", gpu.Average()));
        var temps = buf.Where(x => x.Temperatures.Count > 0).Select(x => x.Temperatures.Max(t => t.Celsius)).ToList();
        if (temps.Count > 0) readings.Add(("temp_max", temps.Max()));
        try { _history.AddSensorReadings(DateTime.Now, readings); } catch { }
    }
}
