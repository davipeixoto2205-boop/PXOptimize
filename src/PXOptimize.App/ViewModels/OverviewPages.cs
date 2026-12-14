using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Diagnostics;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Monitoring;

namespace PXOptimize.App.ViewModels;

// ============================== 1. Visão geral ==============================
public sealed partial class DashboardViewModel : PageViewModel
{
    public DashboardViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        s.ScanCompleted += _ => System.Windows.Application.Current.Dispatcher.BeginInvoke(UpdateScanInfo);
    }
    public override string Key => "dashboard";
    public override string Title => "Visão geral";
    public override string Subtitle => "Resumo do computador, saúde e atalhos";

    [ObservableProperty] private string _computerName = "—";
    [ObservableProperty] private string _osText = "—";
    [ObservableProperty] private string _uptime = "—";
    [ObservableProperty] private string _cpuName = "—";
    [ObservableProperty] private string _gpuName = "—";
    [ObservableProperty] private string _ramInstalled = "—";
    [ObservableProperty] private string _storageText = "—";
    [ObservableProperty] private string _batteryText = NA.Text;
    [ObservableProperty] private string _startupCount = "—";
    [ObservableProperty] private string _lastScanText = "Nenhuma análise realizada";
    [ObservableProperty] private string _lastOptimizationText = "Nenhuma otimização realizada";
    [ObservableProperty] private string _recoverableText = "Calculando…";
    [ObservableProperty] private string _speedText = "Teste de velocidade não executado (página Internet e rede)";
    [ObservableProperty] private int _score;
    [ObservableProperty] private string _scoreText = "—";
    [ObservableProperty] private string _scoreClass = "Faça uma análise para calcular";
    [ObservableProperty] private bool _hasScore;
    [ObservableProperty] private ObservableCollection<HealthFactor> _factors = new();
    [ObservableProperty] private ObservableCollection<string> _alerts = new();

    protected override async Task LoadAsync()
    {
        var snap = await S.Hardware.GetSnapshotAsync();
        ComputerName = snap.Os.ComputerName;
        OsText = $"{snap.Os.Caption} {snap.Os.DisplayVersion} · build {snap.Os.Build}";
        CpuName = snap.Cpu.Name;
        GpuName = string.Join(" + ", snap.Gpus.Select(g => g.Name));
        RamInstalled = $"{Fmt.Bytes(snap.Memory.TotalBytes)} {snap.Memory.Type}";
        StorageText = string.Join("  ·  ", snap.Volumes.Where(v => v.DriveType == "Local").Select(v => $"{v.Letter} {Fmt.Bytes(v.FreeBytes)} livres de {Fmt.Bytes(v.TotalBytes)}"));
        RefreshDynamic(snap);
        UpdateScanInfo();
        var startup = await S.Startup.ListAsync(false);
        StartupCount = $"{startup.Count(e => e.Enabled && e.CanToggle)} ativados de {startup.Count}";
        var scans = await S.Cleaner.ScanAsync(CleanupEngine.Categories().Where(c => c.Id is "user-temp" or "wer" or "shader" or "thumbs" or "recycle"));
        var total = scans.Sum(x => x.TotalBytes + x.RecycleBinBytes);
        RecoverableText = $"{Fmt.Bytes(total)} em temporários, caches e Lixeira";
    }

    protected override async Task OnReturnAsync()
    {
        RefreshDynamic(await S.Hardware.GetSnapshotAsync());
        UpdateScanInfo();
    }

    private void RefreshDynamic(SystemSnapshot snap)
    {
        Uptime = Fmt.Span(snap.Os.Uptime);
        BatteryText = snap.Battery.Present ? $"{snap.Battery.ChargePercent}% · {snap.Battery.Status}" + (snap.Battery.WearPercent is double w ? $" · desgaste {w:0}%" : "") : "Sem bateria (desktop)";
        LastOptimizationText = DateTime.TryParse(S.Settings.LastOptimization, null, DateTimeStyles.RoundtripKind, out var o) ? o.ToString("dd/MM/yyyy HH:mm") : "Nenhuma otimização realizada";
        var speed = S.Db.Get("lastSpeed");
        if (!string.IsNullOrEmpty(speed)) SpeedText = speed;
    }

    private void UpdateScanInfo()
    {
        var scan = S.LastScan;
        Alerts = Obs(S.Db.GetAlerts(5).Select(a => $"{a.Timestamp:dd/MM HH:mm} — {a.Message}"));
        if (scan == null) return;
        HasScore = true;
        Score = scan.Health.Score;
        ScoreText = scan.Health.Score.ToString();
        ScoreClass = scan.Health.ClassText;
        Factors = Obs(scan.Health.Factors);
        LastScanText = $"{scan.Mode.Text()} em {scan.FinishedAt:dd/MM/yyyy HH:mm} · {scan.Issues.Count} item(ns)";
        foreach (var i in scan.Issues.Where(i => i.Severity >= Severity.Alta).Take(5)) Alerts.Insert(0, $"[{i.SeverityText}] {i.Title}");
    }

    [RelayCommand] private void AnalyzeNow() { S.Navigate?.Invoke("analysis"); AnalysisViewModel.Instance?.StartQuick(); }
    [RelayCommand] private void OptimizeNow() => S.Navigate?.Invoke("optimization");
    [RelayCommand] private Task QuickClean() => RunAction("clean.temp");
    [RelayCommand] private void GamerMode() => S.Navigate?.Invoke("gaming");
    [RelayCommand] private void Report() => S.Navigate?.Invoke("reports");
    [RelayCommand] private void Assistant() => S.Navigate?.Invoke("assistant");
}


// ============================== 2. Análise inteligente ==============================
public sealed partial class AnalysisViewModel : PageViewModel
{
    public static AnalysisViewModel? Instance { get; private set; }
    public AnalysisViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        Instance = this;
        Modules = Obs(s.Analysis.Modules.Select(m => new Choice { Id = m.Id, Name = m.Name, Selected = true, Description = m.InQuickScan ? "Incluído na análise rápida" : "Somente na análise completa" }));
        Activities = UpgradeAdvisor.Activities;
        _activity = Activities[0];
    }
    public override string Key => "analysis";
    public override string Title => "Análise inteligente";
    public override string Subtitle => "Diagnóstico com evidências, gravidade e solução recomendada";

    public ObservableCollection<Choice> Modules { get; }
    public string[] Activities { get; }
    [ObservableProperty] private int _modeIndex;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private ObservableCollection<DetectedIssue> _issues = new();
    [ObservableProperty] private DetectedIssue? _selectedIssue;
    [ObservableProperty] private string _scoreText = "—";
    [ObservableProperty] private int _score;
    [ObservableProperty] private string _scoreClass = "";
    [ObservableProperty] private ObservableCollection<HealthFactor> _factors = new();
    [ObservableProperty] private string _summary = "Escolha o tipo de análise e clique em Analisar.";
    [ObservableProperty] private string _activity;
    [ObservableProperty] private string _budget = "";
    [ObservableProperty] private ObservableCollection<UpgradeAdvice> _advice = new();

    protected override Task LoadAsync()
    {
        if (S.LastScan != null) Show(S.LastScan);
        return Task.CompletedTask;
    }

    private void Show(ScanResult r)
    {
        Issues = Obs(r.Issues);
        Score = r.Health.Score;
        ScoreText = r.Health.Score.ToString();
        ScoreClass = r.Health.ClassText;
        Factors = Obs(r.Health.Factors);
        Summary = r.Issues.Count == 0
            ? $"{r.Mode.Text()} concluída em {r.FinishedAt:dd/MM HH:mm}: nenhum problema encontrado nos {r.ModulesRun.Count} módulos verificados."
            : $"{r.Mode.Text()} concluída em {r.FinishedAt:dd/MM HH:mm}: {r.Issues.Count} item(ns) — {r.Issues.Count(i => i.Severity >= Severity.Alta)} de gravidade alta ou crítica, {r.Issues.Count(i => !i.IsConfirmed)} suspeita(s)."
              + (r.ModuleErrors.Count > 0 ? $" {r.ModuleErrors.Count} módulo(s) não puderam ser executados." : "");
        SelectedIssue = Issues.FirstOrDefault();
    }

    public void StartQuick() { ModeIndex = 0; _ = Run(); }

    [RelayCommand]
    private async Task Run()
    {
        if (IsBusy) return;
        var mode = (ScanMode)ModeIndex;
        
        var ct = NewToken();
        await Guard(async () =>
        {
            var progress = new Progress<(int percent, string text)>(p => { Progress = p.percent; Status = p.text; });
            var r = await S.Analysis.RunAsync(mode, Modules.Where(m => m.Selected).Select(m => m.Id).ToList(), progress, ct);
            S.LastScan = r;
            Show(r);
            Status = "Análise concluída.";
        }, "Iniciando análise…");
    }

    [RelayCommand]
    private async Task Fix(DetectedIssue? issue)
    {
        issue ??= SelectedIssue;
        if (issue?.FixActionId == null) { Status = "Este item não tem correção automática; siga a recomendação."; return; }
        await RunAction(issue.FixActionId);
    }

    [RelayCommand]
    private async Task AnalyzeUpgrades()
    {
        await Guard(async () =>
        {
            var snap = await S.Hardware.GetSnapshotAsync();
            decimal? budget = decimal.TryParse(Budget.Replace("R$", "").Trim(), NumberStyles.Number, Fmt.PtBr, out var b) ? b : null;
            Advice = Obs(UpgradeAdvisor.Analyze(snap, S.Sampler.History(TimeSpan.FromHours(1)), Activity, budget));
        }, "Analisando gargalos…");
    }
}

// ============================== 3. Hardware ==============================
public sealed partial class HardwareViewModel : PageViewModel
{
    public HardwareViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { l.Updated += OnLive; }
    public override string Key => "hardware";
    public override string Title => "Hardware";
    public override string Subtitle => "Informações detalhadas coletadas do sistema (sem valores estimados)";

    [ObservableProperty] private ObservableCollection<InfoRow> _cpu = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _gpu = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _ram = new();
    [ObservableProperty] private ObservableCollection<MemoryModule> _modules = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _board = new();
    [ObservableProperty] private ObservableCollection<PhysicalDiskInfo> _disks = new();
    [ObservableProperty] private ObservableCollection<VolumeInfo> _volumes = new();
    [ObservableProperty] private ObservableCollection<MonitorInfo> _monitors = new();
    [ObservableProperty] private ObservableCollection<NetAdapterInfo> _adapters = new();
    [ObservableProperty] private ObservableCollection<DeviceInfo> _devices = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _cores = new();
    [ObservableProperty] private string _cpuLive = "—";
    [ObservableProperty] private string _gpuLive = "—";
    [ObservableProperty] private string _errors = "";
    private SystemSnapshot? _snap;

    protected override Task LoadAsync() => Fill(false);

    [RelayCommand] private Task Refresh() => Guard(() => Fill(true), "Coletando informações de hardware…");

    private async Task Fill(bool refresh)
    {
        var s = _snap = await S.Hardware.GetSnapshotAsync(refresh);
        string Mhz(int? v) => v.HasValue ? $"{v} MHz" : NA.Text;
        Cpu = Obs(new[]
        {
            new InfoRow("Fabricante", s.Cpu.Manufacturer), new InfoRow("Modelo", s.Cpu.Name), new InfoRow("Arquitetura", s.Cpu.Architecture),
            new InfoRow("Núcleos / threads", $"{s.Cpu.Cores?.ToString() ?? NA.Text} / {s.Cpu.Threads?.ToString() ?? NA.Text}"),
            new InfoRow("Frequência base (informada pelo firmware)", Mhz(s.Cpu.BaseClockMhz)), new InfoRow("Frequência máxima (WMI)", Mhz(s.Cpu.MaxClockMhz)),
            new InfoRow("Cache L2 / L3", $"{(s.Cpu.L2CacheKb is > 0 ? Fmt.Bytes(s.Cpu.L2CacheKb.Value * 1024L) : NA.Text)} / {(s.Cpu.L3CacheKb is > 0 ? Fmt.Bytes(s.Cpu.L3CacheKb.Value * 1024L) : NA.Text)}"),
            new InfoRow("Soquete", s.Cpu.Socket), new InfoRow("Virtualização", s.Cpu.Virtualization),
            new InfoRow("Instruções suportadas", s.Cpu.InstructionSets.Count > 0 ? string.Join(", ", s.Cpu.InstructionSets) : NA.Text),
            new InfoRow("Consumo energético", NA.Text + " (requer sensor de fabricante)"),
        });
        var g = new List<InfoRow>();
        foreach (var x in s.Gpus)
        {
            g.Add(new InfoRow("Modelo", x.Name)); g.Add(new InfoRow("Fabricante", x.Manufacturer)); g.Add(new InfoRow("Tipo", x.Kind));
            g.Add(new InfoRow("VRAM", x.VramBytes.HasValue ? Fmt.Bytes(x.VramBytes.Value) : NA.Text)); g.Add(new InfoRow("Driver", $"{x.DriverVersion} ({x.DriverDate})"));
            g.Add(new InfoRow("Modo de vídeo atual", x.CurrentMode)); g.Add(new InfoRow("DirectX suportado", NA.Text + " — use Ferramentas > Relatório DxDiag"));
        }
        Gpu = Obs(g);
        Ram = Obs(new[]
        {
            new InfoRow("Capacidade total", Fmt.Bytes(s.Memory.TotalBytes)), new InfoRow("Tipo", s.Memory.Type),
            new InfoRow("Frequência configurada", s.Memory.ConfiguredSpeed.HasValue ? $"{s.Memory.ConfiguredSpeed} MT/s" : NA.Text),
            new InfoRow("Módulos / slots", $"{s.Memory.SlotsUsed} usados de {s.Memory.SlotsTotal?.ToString() ?? NA.Text}"),
            new InfoRow("Slots livres", s.Memory.SlotsTotal.HasValue ? Math.Max(0, s.Memory.SlotsTotal.Value - s.Memory.SlotsUsed).ToString() : NA.Text),
            new InfoRow("Latências (CL) e canais", NA.Text + " (exige leitura direta do SPD)"),
        });
        Modules = Obs(s.Memory.Modules);
        Board = Obs(new[]
        {
            new InfoRow("Fabricante", s.Board.Manufacturer), new InfoRow("Modelo", s.Board.Product), new InfoRow("Chipset", s.Board.Chipset),
            new InfoRow("BIOS", $"{s.Board.BiosVendor} {s.Board.BiosVersion}"), new InfoRow("Data da BIOS", s.Board.BiosDate),
            new InfoRow("Modo de firmware", s.Board.FirmwareType), new InfoRow("Secure Boot", s.Board.SecureBoot), new InfoRow("TPM", s.Board.Tpm),
            new InfoRow("Computador", $"{s.Os.Manufacturer} {s.Os.Model}"),
        });
        Disks = Obs(s.Disks); Volumes = Obs(s.Volumes); Monitors = Obs(s.Monitors); Adapters = Obs(s.Adapters);
        Devices = Obs(await Task.Run(() => DeviceCollector.ByClass("AudioEndpoint", "MEDIA", "Bluetooth", "Mouse", "Keyboard", "Camera", "Image", "Printer", "USB").Where(d => !d.Name.StartsWith("Generic", StringComparison.OrdinalIgnoreCase)).ToList()));
        Errors = s.CollectionErrors.Count > 0 ? "Itens não coletados: " + string.Join("; ", s.CollectionErrors) : "";
    }

    private void OnLive(MetricsSample m)
    {
        if (_snap == null) return;
        CpuLive = $"Uso {m.CpuPercent:0}%" + (m.CpuFrequencyMhz is double f ? $" · frequência efetiva {f:0} MHz" : "") + (m.Temperatures.Any(t => t.Source == "ACPI") ? $" · zonas térmicas ACPI (podem não ser o núcleo da CPU): {string.Join(", ", m.Temperatures.Where(t => t.Source == "ACPI").Select(t => $"{t.Celsius:0} °C"))}" : " · temperatura da CPU não disponível sem sensor do fabricante");
        var nv = S.Sampler.Nvidia;
        GpuLive = (m.GpuPercent is double gp ? $"Uso {gp:0}%" : "Uso não disponível") + (m.VramUsedBytes is long v ? $" · VRAM em uso {Fmt.Bytes(v)}" : "")
                  + (nv != null ? $" · {nv.TemperatureC:0} °C · núcleo {nv.CoreClockMhz:0} MHz · memória {nv.MemoryClockMhz:0} MHz · {nv.PowerW:0} W · ventoinha {(nv.FanPercent.HasValue ? $"{nv.FanPercent:0}%" : NA.Text)}" : "");
        if (m.PerCorePercent.Length > 0 && Cores.Count != m.PerCorePercent.Length)
            Cores = Obs(m.PerCorePercent.Select((v, i) => new InfoRow($"Thread {i}", $"{v:0}%")));
        else for (var i = 0; i < m.PerCorePercent.Length; i++) Cores[i] = new InfoRow($"Thread {i}", $"{m.PerCorePercent[i]:0}%");
    }

    [RelayCommand]
    private async Task Export()
    {
        if (_snap == null) return;
        var path = Dialogs.SaveFile("Exportar informações de hardware", $"hardware-{DateTime.Now:yyyyMMdd}.json", "JSON|*.json");
        if (path == null) return;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(_snap, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Status = "Exportado para " + path;
    }
}

// ============================== 4. Monitoramento ==============================
public sealed partial class MonitoringViewModel : PageViewModel
{
    public MonitoringViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        l.Updated += _ => { if (_visible) UpdateStats(); };
        _intervalIndex = Array.IndexOf(IntervalValues, s.Settings.RefreshIntervalMs) is var i and >= 0 ? i : 2;
    }
    public override string Key => "monitoring";
    public override string Title => "Monitoramento";
    public override string Subtitle => "Gráficos em tempo real com mínimo, máximo e média";

    public static readonly int[] IntervalValues = { 250, 500, 1000, 2000, 5000 };
    public string[] Intervals { get; } = { "250 ms", "500 ms", "1 segundo", "2 segundos", "5 segundos" };
    public string[] Windows { get; } = { "Último minuto", "Últimos 5 minutos", "Última hora" };
    [ObservableProperty] private int _intervalIndex;
    [ObservableProperty] private int _windowIndex = 1;
    [ObservableProperty] private bool _paused;
    [ObservableProperty] private string _cpuStats = "";
    [ObservableProperty] private string _ramStats = "";
    [ObservableProperty] private string _gpuStats = "";
    [ObservableProperty] private string _diskStats = "";
    [ObservableProperty] private string _netStats = "";
    [ObservableProperty] private string _tempStats = "";
    [ObservableProperty] private string _sensorsInfo = "";
    [ObservableProperty] private double[] _historyCpu = Array.Empty<double>();
    [ObservableProperty] private double[] _historyRam = Array.Empty<double>();
    [ObservableProperty] private double[] _historyTemp = Array.Empty<double>();
    [ObservableProperty] private string _historyInfo = "";
    private bool _visible;

    protected override Task LoadAsync()
    {
        _visible = true;
        SensorsInfo = (S.Sampler.GpuCountersAvailable ? "Uso de GPU: contadores do Windows (GPU Engine). " : "Uso de GPU: contadores indisponíveis neste sistema. ")
                      + (S.Sampler.ThermalCountersAvailable ? "Temperatura: zonas térmicas ACPI (nem sempre equivalem ao núcleo da CPU). " : "Temperatura: o firmware não expõe zonas térmicas ACPI. ")
                      + (S.Sampler.Nvidia != null ? "GPU NVIDIA: nvidia-smi (oficial). " : "")
                      + "Ventoinhas e consumo elétrico exigem sensores de fabricante e não são lidos nesta versão.";
        LoadHistory();
        return Task.CompletedTask;
    }
    protected override Task OnReturnAsync() { _visible = true; LoadHistory(); return Task.CompletedTask; }
    public override void OnNavigatedFrom() => _visible = false;

    private TimeSpan Window => WindowIndex switch { 0 => TimeSpan.FromMinutes(1), 1 => TimeSpan.FromMinutes(5), _ => TimeSpan.FromHours(1) };

    private void UpdateStats()
    {
        string F(MetricStats? s, Func<double, string> f) => s == null ? NA.Text : $"mín {f(s.Min)} · méd {f(s.Avg)} · máx {f(s.Max)}";
        var w = Window;
        CpuStats = F(S.Sampler.Stats(x => x.CpuPercent, w), v => $"{v:0}%");
        RamStats = F(S.Sampler.Stats(x => x.RamPercent, w), v => $"{v:0}%");
        GpuStats = F(S.Sampler.Stats(x => x.GpuPercent, w), v => $"{v:0}%");
        DiskStats = F(S.Sampler.Stats(x => x.DiskActivePercent, w), v => $"{v:0}%");
        NetStats = F(S.Sampler.Stats(x => x.NetRxBps, w), v => Fmt.Bits(v)) + " (download)";
        TempStats = F(S.Sampler.Stats(x => x.Temperatures.Count > 0 ? x.Temperatures.Max(t => t.Celsius) : null, w), v => $"{v:0} °C");
    }

    partial void OnWindowIndexChanged(int value) => UpdateStats();
    partial void OnIntervalIndexChanged(int value)
    {
        var ms = IntervalValues[Math.Clamp(value, 0, IntervalValues.Length - 1)];
        S.Settings.RefreshIntervalMs = ms;
        S.Sampler.SetInterval(ms);
    }

    private void LoadHistory()
    {
        var since = DateTime.Now.AddHours(-24);
        HistoryCpu = S.Db.GetSensorHistory("cpu", since).Select(x => x.Value).ToArray();
        HistoryRam = S.Db.GetSensorHistory("ram", since).Select(x => x.Value).ToArray();
        HistoryTemp = S.Db.GetSensorHistory("temp_max", since).Select(x => x.Value).ToArray();
        HistoryInfo = HistoryCpu.Length == 0 ? "Sem histórico ainda: as médias por minuto são gravadas enquanto o PX Optimize está aberto (ative em Configurações)." : $"{HistoryCpu.Length} médias por minuto nas últimas 24 h.";
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (S.Sampler.Paused) { S.Sampler.Resume(); Paused = false; Status = "Monitoramento retomado."; }
        else { S.Sampler.Pause(); Paused = true; Status = "Monitoramento pausado."; }
    }

    [RelayCommand]
    private async Task ExportCsv()
    {
        var path = Dialogs.SaveFile("Exportar monitoramento", $"monitoramento-{DateTime.Now:yyyyMMdd-HHmm}.csv", "CSV|*.csv");
        if (path == null) return;
        await File.WriteAllTextAsync(path, S.Sampler.ExportCsv(), Encoding.UTF8);
        Status = "Exportado: " + path;
    }

    [RelayCommand]
    private async Task ExportJson()
    {
        var path = Dialogs.SaveFile("Exportar monitoramento", $"monitoramento-{DateTime.Now:yyyyMMdd-HHmm}.json", "JSON|*.json");
        if (path == null) return;
        await File.WriteAllTextAsync(path, S.Sampler.ExportJson(), Encoding.UTF8);
        Status = "Exportado: " + path;
    }

    [RelayCommand] private void ClearHistory() { S.Sampler.ClearHistory(); Status = "Histórico em memória limpo."; }
    [RelayCommand] private void Compact() => App.ShowCompactWindow();
    [RelayCommand] private void AlertSettings() => S.Navigate?.Invoke("settings");
}
