using System.Collections.ObjectModel;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Benchmarks;
using PXOptimize.Core;
using PXOptimize.Diagnostics;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Network;
using PXOptimize.Optimization;
using PXOptimize.Security;

namespace PXOptimize.App.ViewModels;

// ============================== 13. Drivers ==============================
public sealed partial class DriversViewModel : PageViewModel
{
    private List<DriverInfo> _all = new();
    public DriversViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "drivers";
    public override string Title => "Drivers";
    public override string Subtitle => "Dispositivos, drivers, erros e backup — fontes oficiais apenas";

    [ObservableProperty] private ObservableCollection<DriverInfo> _items = new();
    [ObservableProperty] private DriverInfo? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _onlyProblems;
    [ObservableProperty] private string _summary = "";

    protected override Task LoadAsync() => Refresh();
    [RelayCommand] private Task Refresh() => Guard(async () => { _all = await Task.Run(DeviceCollector.Drivers); Apply(); }, "Lendo drivers (pode levar alguns segundos)…");
    partial void OnSearchChanged(string value) => Apply();
    partial void OnOnlyProblemsChanged(bool value) => Apply();

    private void Apply()
    {
        Items = Obs(_all.Where(d => (!OnlyProblems || d.ErrorCode != 0 || d.IsSigned == false) &&
            (string.IsNullOrWhiteSpace(Search) || d.DeviceName.Contains(Search, StringComparison.OrdinalIgnoreCase) || d.Manufacturer.Contains(Search, StringComparison.OrdinalIgnoreCase))));
        Summary = $"{_all.Count} drivers · {_all.Count(d => d.ErrorCode != 0)} com erro · {_all.Count(d => d.ErrorCode == 28)} sem driver instalado · {_all.Count(d => d.IsSigned == false)} sem assinatura";
    }

    [RelayCommand]
    private async Task ExportCsv()
    {
        var path = Dialogs.SaveFile("Exportar lista de drivers", $"drivers-{DateTime.Now:yyyyMMdd}.csv", "CSV|*.csv");
        if (path == null) return;
        var sb = new StringBuilder("Dispositivo;Classe;Fabricante;Versão;Data;Assinatura;Assinante;INF;ID de hardware;Estado\r\n");
        foreach (var d in _all) sb.Append(string.Join(";", new[] { d.DeviceName, d.DeviceClass, d.Manufacturer, d.Version, d.Date, d.SignedText, d.Signer, d.InfName, d.HardwareId, d.Status }.Select(x => "\"" + x.Replace("\"", "\"\"") + "\""))).Append("\r\n");
        await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
        Status = "Lista exportada: " + path;
    }

    [RelayCommand]
    private async Task Backup()
    {
        var folder = Dialogs.PickFolder("Pasta de destino do backup de drivers");
        if (folder == null) return;
        var dest = Path.Combine(folder, $"PXOptimize-drivers-{DateTime.Now:yyyyMMdd-HHmm}");
        if (!Dialogs.Confirm("Backup de drivers", $"Exportar os drivers de terceiros instalados para:\n{dest}", RiskLevel.Leitura, true, "Ferramenta oficial: pnputil /export-driver *\nPara restaurar: Gerenciador de Dispositivos > Atualizar driver > Procurar no computador > selecionar esta pasta.")) return;
        await Guard(async () =>
        {
            var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("driver-export", ("destination", dest)));
            S.Db.AddHistory(new HistoryEntry { Category = "Drivers", Action = "Backup de drivers", Details = dest, Result = r.Success ? "Concluído" : r.Error, Risk = RiskLevel.Leitura });
            Status = r.Success ? $"Backup concluído em {dest}." : "Falhou: " + r.Error;
            if (r.Success) SystemIntegration.OpenFolder(dest);
        }, "Exportando drivers…");
    }

    [RelayCommand] private void WindowsUpdate() => ProcessRunner.OpenShell("ms-settings:windowsupdate-optionalupdates");
    [RelayCommand] private void DeviceManager() => ProcessRunner.OpenShell("devmgmt.msc");

    /// <summary>Somente páginas oficiais de suporte dos fabricantes (endereços fixos).</summary>
    [RelayCommand]
    private void ManufacturerSite()
    {
        var m = (Selected?.Manufacturer ?? "").ToLowerInvariant();
        var url = m switch
        {
            _ when m.Contains("nvidia") => "https://www.nvidia.com/pt-br/drivers/",
            _ when m.Contains("amd") || m.Contains("advanced micro") => "https://www.amd.com/pt/support/download/drivers.html",
            _ when m.Contains("intel") => "https://www.intel.com.br/content/www/br/pt/support/detect.html",
            _ when m.Contains("realtek") => "https://www.realtek.com/Download/Index",
            _ when m.Contains("microsoft") => "https://support.microsoft.com/windows",
            _ => null
        };
        if (url == null) { Status = "Fabricante sem página oficial cadastrada. Prefira o Windows Update ou o site do fabricante do seu computador/placa-mãe."; return; }
        ProcessRunner.OpenShell(url);
    }
}

// ============================== 14. Internet e rede ==============================
public sealed partial class NetworkViewModel : PageViewModel
{
    public NetworkViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "network";
    public override string Title => "Internet e rede";
    public override string Subtitle => "Latência, perda de pacotes, DNS, velocidade e reparos";

    [ObservableProperty] private ObservableCollection<NetAdapterInfo> _adapters = new();
    [ObservableProperty] private string _wifi = "";
    [ObservableProperty] private ObservableCollection<string> _results = new();
    [ObservableProperty] private ObservableCollection<ConnectionEntry> _connections = new();
    [ObservableProperty] private string _publicTarget = "1.1.1.1";
    [ObservableProperty] private double[] _historyRx = Array.Empty<double>();
    [ObservableProperty] private string _historyInfo = "";

    protected override async Task LoadAsync()
    {
        Adapters = Obs(HardwareCollector.CollectAdapters());
        var (ssid, signal, _) = await NetworkDiagnostics.WifiAsync();
        Wifi = signal.HasValue ? $"Wi-Fi '{ssid}': sinal {signal}%" + (signal < 50 ? " (fraco — pode causar instabilidade)" : "") : "Sem conexão Wi-Fi ativa (ou adaptador cabeado).";
        RefreshConnections();
        var hist = S.Db.GetSensorHistory("netrx", DateTime.Now.AddHours(-24));
        HistoryRx = hist.Select(h => h.Value).ToArray();
        HistoryInfo = hist.Count == 0 ? "Sem histórico de utilização ainda." : $"Download médio por minuto (24 h). Pico: {Fmt.Bits(hist.Max(h => h.Value))}.";
    }

    private void Add(string s) => Results.Insert(0, $"{DateTime.Now:HH:mm:ss}  {s}");

    [RelayCommand]
    private Task Latency() => Guard(async () =>
    {
        var ct = NewToken();
        var gw = NetworkDiagnostics.DefaultGateway();
        if (gw != null) Add("Roteador — " + (await NetworkDiagnostics.PingAsync(gw, 10, 1500, null, ct)).Summary);
        else Add("Sem gateway padrão: verifique a conexão.");
        if (System.Net.IPAddress.TryParse(PublicTarget, out _) || Uri.CheckHostName(PublicTarget) == UriHostNameType.Dns)
            Add("Internet — " + (await NetworkDiagnostics.PingAsync(PublicTarget, 10, 2000, null, ct)).Summary);
    }, "Medindo latência…");

    [RelayCommand]
    private Task Stability() => Guard(async () =>
    {
        var ct = NewToken();
        var gw = NetworkDiagnostics.DefaultGateway() ?? PublicTarget;
        var r = await NetworkDiagnostics.PingAsync(gw, 60, 1500, new Progress<string>(p => Status = "Teste de estabilidade: " + p), ct);
        Add($"Estabilidade (60 pings, ~1 min) — {r.Summary}" + (r.LossPercent > 2 || r.Jitter > 15 ? " → conexão instável" : " → estável"));
    }, "Teste de estabilidade…");

    [RelayCommand]
    private Task Dns() => Guard(async () =>
    {
        foreach (var host in new[] { "www.microsoft.com", "www.google.com", "www.gov.br" })
        {
            var (ok, ms, detail) = await NetworkDiagnostics.DnsTestAsync(host);
            Add($"DNS {host}: {(ok ? $"OK em {ms:0} ms" : "FALHOU")} — {detail}");
        }
    }, "Testando DNS…");

    [RelayCommand]
    private Task SpeedTest() => Guard(async () =>
    {
        if (!Dialogs.Confirm("Teste de velocidade", "O teste baixa ~25 MB e envia ~10 MB para o serviço público speed.cloudflare.com (terceiro). Nenhum dado pessoal é enviado, mas o servidor recebe seu endereço IP, como em qualquer acesso.", RiskLevel.Leitura, true, null, "Autorizar e testar")) return;
        var (down, up, detail) = await NetworkDiagnostics.SpeedTestAsync(new Progress<string>(p => Status = p), NewToken());
        var text = $"Download {down:0.0} Mbps · Upload {up:0.0} Mbps ({DateTime.Now:dd/MM HH:mm})";
        Add("Velocidade — " + text + ". " + detail);
        S.Db.Set("lastSpeed", text);
        S.Db.AddHistory(new HistoryEntry { Category = "Rede", Action = "Teste de velocidade", Details = text, Result = "Concluído", Risk = RiskLevel.Leitura });
    }, "Testando velocidade…");

    [RelayCommand] private void RefreshConnections() => Connections = Obs(NetworkDiagnostics.Connections().Where(c => c.State != "Escutando").OrderBy(c => c.ProcessName));
    [RelayCommand] private Task FlushDns() => RunAction("dns.flush");

    [RelayCommand]
    private async Task RenewIp()
    {
        if (!Dialogs.Confirm("Renovar endereço IP", "A conexão será interrompida por alguns segundos.", RiskLevel.Avancada, true)) return;
        await Guard(async () => { var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("network-renew-ip")); Add("Renovar IP: " + (r.Success ? "concluído" : r.Error)); }, "Renovando IP…");
    }

    [RelayCommand]
    private async Task ResetNetwork()
    {
        if (!Dialogs.Confirm("Restaurar configurações de rede", "Executa 'netsh winsock reset' e 'netsh int ip reset'. A conexão será interrompida, configurações de IP manuais podem ser perdidas e será preciso reiniciar o computador.", RiskLevel.Critica, false)) return;
        await Guard(async () =>
        {
            var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("network-winsock-reset"));
            S.Db.AddHistory(new HistoryEntry { Category = "Rede", Action = "Restauração de rede (Winsock/TCP-IP)", Details = r.Output, Result = r.Success ? "Concluída — reinicialização necessária" : r.Error, Risk = RiskLevel.Critica });
            S.Db.Record(new RecoveryRecord { ActionId = "network.reset", Target = "Winsock e TCP/IP", Reversible = false, Notes = "Restauração para padrões do Windows; não é possível desfazer automaticamente." });
            Add("Restauração de rede: " + (r.Success ? "concluída. Reinicie o computador." : r.Error));
        }, "Restaurando rede…");
    }

    [RelayCommand] private void Troubleshooter() => ProcessRunner.OpenShell("ms-settings:network-status");
}

// ============================== 15. Segurança ==============================
public sealed partial class SecurityViewModel : PageViewModel
{
    public SecurityViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "security";
    public override string Title => "Segurança";
    public override string Subtitle => "Avaliação com fontes oficiais. O PX Optimize não substitui um antivírus.";

    [ObservableProperty] private ObservableCollection<SecurityCheck> _checks = new();
    [ObservableProperty] private ObservableCollection<SignatureInfo> _unsigned = new();
    [ObservableProperty] private ObservableCollection<EventEntry> _newServices = new();
    [ObservableProperty] private string _scanOutput = "";

    protected override Task LoadAsync() => Refresh();

    [RelayCommand]
    private Task Refresh() => Guard(async () =>
    {
        var s = await SecurityCenter.EvaluateAsync();
        Checks = Obs(s.Checks);
        NewServices = Obs(await Task.Run(() => SecurityCenter.RecentServiceInstalls(14)));
    }, "Avaliando segurança…");

    [RelayCommand]
    private Task CheckStartupSignatures() => Guard(async () =>
    {
        var items = await S.Startup.ListAsync(true);
        var sigs = await SecurityCenter.VerifySignaturesAsync(items.Select(i => i.Path));
        Unsigned = Obs(sigs.Where(x => !x.IsValid));
        Status = Unsigned.Count == 0 ? "Todos os executáveis de inicialização verificados têm assinatura válida." : $"{Unsigned.Count} executável(is) sem assinatura válida. Isso não indica malware por si só; confirme se você reconhece cada programa.";
    }, "Verificando assinaturas de inicialização…");

    [RelayCommand]
    private Task QuickScan() => Guard(async () => { ScanOutput = await Actions.ExecuteAsync("defender.quickscan"); }, "Verificação rápida do Microsoft Defender…");

    [RelayCommand] private void Open(string? uri) => ProcessRunner.OpenShell(string.IsNullOrWhiteSpace(uri) ? "windowsdefender:" : uri);
}

// ============================== 16. Reparo do Windows ==============================
public sealed partial class RepairViewModel : PageViewModel
{
    public RepairViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "repair";
    public override string Title => "Reparo do Windows";
    public override string Subtitle => "SFC, DISM, chkdsk, diagnósticos guiados e eventos explicados";

    public IReadOnlyList<RepairTool> Tools => RepairCenter.Tools;
    public AreaItem[] Areas { get; } = { new("audio", "Áudio"), new("printer", "Impressoras"), new("bluetooth", "Bluetooth"), new("usb", "Dispositivos USB"), new("network", "Rede"), new("apps", "Aplicativos que não abrem"), new("associations", "Associações de arquivos"), new("crash", "Travamentos e telas azuis"), new("boot", "Falhas de inicialização") };
    public string[] EventFilters { get; } = { "Críticos e erros do sistema", "Estabilidade (BSOD, WHEA, desligamentos, disco)", "Falhas de aplicativos", "Falhas do Windows Update" };
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private ObservableCollection<string> _findings = new();
    [ObservableProperty] private string? _troubleshootUri;
    [ObservableProperty] private int _eventFilter;
    [ObservableProperty] private int _eventDays = 7;
    [ObservableProperty] private ObservableCollection<EventEntry> _events = new();

    protected override Task LoadAsync() => LoadEvents();

    [RelayCommand]
    private async Task RunTool(RepairTool? tool)
    {
        if (tool == null) return;
        if (!Dialogs.Confirm(tool.Name, tool.Description + $"\n\nDuração estimada: {tool.Duration}.", tool.Risk, tool.Risk <= RiskLevel.Leitura, "Requer permissão de administrador. Não desligue o computador durante a execução.", "Executar")) return;
        await Guard(async () =>
        {
            var r = await S.Repair.RunAsync(tool, NewToken());
            Output = $"[{tool.Name}] {(r.Success ? "Concluído" : "Terminou com erro/código " + r.ExitCode)}\n\n{r.Output}\n{r.Error}".Trim();
            Status = r.Success ? "Concluído. Se arquivos foram reparados, reinicie o computador." : ActionExecutor.Describe(r);
        }, $"Executando {tool.Name}… (pode levar vários minutos)");
    }

    [RelayCommand]
    private Task Troubleshoot(string area) => Guard(async () =>
    {
        var r = await Troubleshooters.RunAsync(area);
        Findings = Obs(r.Findings.Select(f => "• " + f).Concat(r.Suggestions.Select(s => "→ " + s)));
        TroubleshootUri = r.SettingsUri;
    }, "Diagnosticando…");

    [RelayCommand] private void OpenTroubleshootSettings() => ProcessRunner.OpenShell(TroubleshootUri ?? "ms-settings:troubleshoot");

    [RelayCommand]
    private Task LoadEvents() => Guard(async () =>
    {
        var days = Math.Clamp(EventDays, 1, 90);
        Events = Obs(await Task.Run(() => EventFilter switch
        {
            1 => EventReader.CriticalStability(days),
            2 => EventReader.AppCrashes(days),
            3 => EventReader.UpdateFailures(days),
            _ => EventReader.SystemProblems(days),
        }));
        Status = $"{Events.Count} evento(s).";
    }, "Lendo eventos…");

    partial void OnEventFilterChanged(int value) => _ = LoadEvents();
    [RelayCommand] private void EventViewer() => ProcessRunner.OpenShell("eventvwr.msc");
    [RelayCommand] private void Reliability() => ProcessRunner.OpenShell(ProcessRunner.SystemExe("perfmon.exe"), "/rel");
}

public sealed record AreaItem(string Id, string Name);

// ============================== 17. Bateria e energia ==============================
public sealed partial class BatteryViewModel : PageViewModel
{
    public BatteryViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "battery";
    public override string Title => "Bateria e energia";
    public override string Subtitle => "Saúde da bateria, planos de energia e consumo";

    [ObservableProperty] private bool _hasBattery;
    [ObservableProperty] private ObservableCollection<InfoRow> _info = new();
    [ObservableProperty] private double _charge;
    [ObservableProperty] private double _health;
    [ObservableProperty] private ObservableCollection<PowerPlan> _plans = new();
    [ObservableProperty] private PowerPlan? _selectedPlan;
    [ObservableProperty] private ObservableCollection<string> _recommendations = new();
    [ObservableProperty] private ObservableCollection<ProcessEntry> _topCpu = new();

    protected override Task LoadAsync() => Refresh();

    [RelayCommand]
    private Task Refresh() => Guard(async () =>
    {
        var b = await Task.Run(BatteryCollector.Collect);
        HasBattery = b.Present;
        Charge = b.ChargePercent ?? 0;
        Health = b.WearPercent.HasValue ? 100 - b.WearPercent.Value : 0;
        string Mwh(long? v) => v.HasValue ? $"{v:N0} mWh" : NA.Text;
        Info = Obs(new[]
        {
            new InfoRow("Bateria", b.Name), new InfoRow("Carga atual", b.ChargePercent.HasValue ? $"{b.ChargePercent}%" : NA.Text), new InfoRow("Estado", b.Status),
            new InfoRow("Capacidade original (projeto)", Mwh(b.DesignCapacityMwh)), new InfoRow("Capacidade atual (carga completa)", Mwh(b.FullChargeCapacityMwh)),
            new InfoRow("Desgaste", b.WearPercent.HasValue ? $"{b.WearPercent:0.#}%" : NA.Text), new InfoRow("Ciclos", b.CycleCount?.ToString() ?? NA.Text),
            new InfoRow("Autonomia estimada pelo Windows", b.EstimatedRuntimeMin.HasValue ? $"{b.EstimatedRuntimeMin / 60}h {b.EstimatedRuntimeMin % 60}min" : NA.Text),
            new InfoRow("Consumo (descarga)", b.DischargeRateMw.HasValue ? $"{b.DischargeRateMw / 1000.0:0.0} W" : NA.Text),
            new InfoRow("Taxa de carga", b.ChargeRateMw.HasValue ? $"{b.ChargeRateMw / 1000.0:0.0} W" : NA.Text),
        });
        Plans = Obs(await PowerPlanManager.ListAsync());
        SelectedPlan = Plans.FirstOrDefault(p => p.Active);
        var rec = new List<string>();
        if (b.WearPercent >= 40) rec.Add($"Desgaste de {b.WearPercent:0}%: a autonomia está bem reduzida. Considere a substituição da bateria por peça original do fabricante.");
        else if (b.WearPercent >= 20) rec.Add($"Desgaste de {b.WearPercent:0}%: normal após uso prolongado. Evite manter o notebook em locais quentes.");
        if (b.Present) rec.Add("Use o plano Equilibrado e o modo 'Economia de energia' do Windows quando estiver na bateria.");
        rec.Add("Limites de carregamento (ex.: parar em 80%) só devem ser configurados pelo software oficial do fabricante do notebook — o PX Optimize não altera esse limite.");
        Recommendations = Obs(rec);
        var mon = new Monitoring.ProcessMonitor();
        mon.Snapshot(false); await Task.Delay(1000);
        TopCpu = Obs(mon.Snapshot(true).Where(p => p.Pid > 4).OrderByDescending(p => p.CpuPercent).Take(8));
    }, "Lendo bateria…");

    [RelayCommand]
    private async Task ActivatePlan()
    {
        if (SelectedPlan == null) return;
        var (ok, msg) = await S.Power.SetActiveAsync(SelectedPlan.Guid, "página Bateria e energia");
        Status = msg;
        if (ok) await Refresh();
    }

    [RelayCommand]
    private Task Report() => Guard(async () =>
    {
        var path = Path.Combine(AppPaths.Reports, $"bateria-{DateTime.Now:yyyyMMdd-HHmm}.html");
        var r = await PowerPlanManager.BatteryReportAsync(path);
        if (r == null) { Status = "O Windows não gerou o relatório de bateria (sem bateria ou recurso indisponível)."; return; }
        ProcessRunner.OpenShell(r);
        Status = "Relatório de bateria gerado: " + r;
    }, "Gerando relatório de bateria…");

    [RelayCommand] private void BatterySaver() => ProcessRunner.OpenShell("ms-settings:batterysaver");
    [RelayCommand] private void PowerOptions() => ProcessRunner.OpenShell("powercfg.cpl");
}

// ============================== 18. Benchmarks ==============================
public sealed partial class BenchmarksViewModel : PageViewModel
{
    public BenchmarksViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        Tests = Obs(BenchmarkRunner.Tests.Select(t => new Choice { Id = t.Key, Name = t.Value, Selected = t.Key is "cpu-single" or "cpu-multi" or "ram-bandwidth" }));
        _diskFolder = Path.GetTempPath();
    }
    public override string Key => "benchmarks";
    public override string Title => "Benchmarks";
    public override string Subtitle => "Metodologia PX-v1 em unidades reais; comparação apenas entre resultados compatíveis";

    public ObservableCollection<Choice> Tests { get; }
    [ObservableProperty] private string _duration = "10";
    [ObservableProperty] private string _thermalLimit = "95";
    [ObservableProperty] private string _diskFolder;
    [ObservableProperty] private ObservableCollection<BenchmarkResult> _results = new();
    [ObservableProperty] private ObservableCollection<string> _comparison = new();
    [ObservableProperty] private string _bootTime = "";

    protected override Task LoadAsync() { LoadResults(); BootTime = BenchmarkRunner.LastBootDuration(); return Task.CompletedTask; }

    private void LoadResults()
    {
        var all = S.Db.GetBenchmarks(null, 500);
        Results = Obs(all);
        var cmp = new List<string>();
        foreach (var g in all.GroupBy(r => (r.Test, r.Methodology)))
        {
            var list = g.OrderByDescending(r => r.Timestamp).ToList();
            var name = BenchmarkRunner.Tests.TryGetValue(g.Key.Test, out var n) ? n : g.Key.Test;
            if (list.Count < 2) { cmp.Add($"{name}: {list[0].Value:0.##} {list[0].Unit} (sem resultado anterior para comparar)"); continue; }
            var lowerIsBetter = list[0].Unit.StartsWith("ns");
            var delta = (list[0].Value - list[1].Value) / list[1].Value * 100;
            var better = lowerIsBetter ? delta < 0 : delta > 0;
            cmp.Add($"{name}: {list[1].Value:0.##} → {list[0].Value:0.##} {list[0].Unit} ({delta:+0.#;-0.#}% — {(Math.Abs(delta) < 3 ? "variação dentro da margem normal" : better ? "melhor" : "pior")})");
        }
        Comparison = Obs(cmp);
    }

    [RelayCommand] private void PickFolder() { var f = Dialogs.PickFolder("Pasta para o teste de disco (na unidade a testar)"); if (f != null) DiskFolder = f; }

    [RelayCommand]
    private async Task Run()
    {
        var sel = Tests.Where(t => t.Selected).ToList();
        if (sel.Count == 0) { Status = "Selecione ao menos um teste."; return; }
        int.TryParse(Duration, out var dur);
        double? limit = double.TryParse(ThermalLimit, out var tl) ? tl : null;
        if (!Dialogs.Confirm("Executar benchmarks", $"{sel.Count} teste(s) com carga intensa de processador/memória/disco. O computador pode ficar lento e esquentar durante os testes. Você pode cancelar a qualquer momento.", RiskLevel.Reversivel, true,
                $"Duração por teste: {Math.Clamp(dur, 3, 120)} s\nLimite térmico: {(limit.HasValue ? $"{limit} °C (interrompe se um sensor atingir)" : "desativado")}\nTestes de disco gravam um arquivo temporário em: {DiskFolder}", "Iniciar")) return;
        var ct = NewToken();
        S.Alerts.Quiet = true;
        try
        {
            await Guard(async () =>
            {
                foreach (var t in sel)
                {
                    Status = $"Executando: {t.Name}…";
                    var r = await S.Benchmarks.RunAsync(t.Id, new BenchmarkOptions { DurationSeconds = Math.Clamp(dur, 3, 120), ThermalLimitC = limit, DiskTestFolder = DiskFolder }, new Progress<string>(p => Status = p), ct);
                    t.Detail = $"{r.Value:0.##} {r.Unit}";
                }
                LoadResults();
                Status = "Benchmarks concluídos.";
            }, "Preparando…");
        }
        finally { S.Alerts.Quiet = false; }
    }

    [RelayCommand]
    private async Task Export()
    {
        var path = Dialogs.SaveFile("Exportar resultados", $"benchmarks-{DateTime.Now:yyyyMMdd}.csv", "CSV|*.csv");
        if (path == null) return;
        var sb = new StringBuilder("Data;Teste;Metodologia;Valor;Unidade;Detalhes\r\n");
        foreach (var r in S.Db.GetBenchmarks(null, 100000)) sb.Append($"{r.Timestamp:yyyy-MM-dd HH:mm};{r.Test};{r.Methodology};{r.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)};{r.Unit};\"{r.Details}\"\r\n");
        await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
        Status = "Exportado: " + path;
    }
}

// ============================== 19. Programas instalados ==============================
public sealed partial class AppItem : ObservableObject
{
    public InstalledApp App { get; init; } = new();
    [ObservableProperty] private bool _selected;
}

public sealed partial class ProgramsViewModel : PageViewModel
{
    private List<AppItem> _all = new();
    public ProgramsViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "programs";
    public override string Title => "Programas instalados";
    public override string Subtitle => "Desinstalação pelos desinstaladores oficiais e atualizações via Winget";

    [ObservableProperty] private ObservableCollection<AppItem> _items = new();
    [ObservableProperty] private AppItem? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _wingetOutput = "";
    [ObservableProperty] private string _wingetId = "";

    protected override Task LoadAsync() => Refresh();

    [RelayCommand]
    private Task Refresh() => Guard(async () =>
    {
        var apps = await S.Programs.ListAsync();
        _all = apps.Select(a => new AppItem { App = a }).ToList();
        Apply();
        try { S.Db.SaveInstalledApps(apps); } catch { }
    }, "Lendo programas instalados…");

    partial void OnSearchChanged(string value) => Apply();
    private void Apply()
    {
        Items = Obs(_all.Where(a => string.IsNullOrWhiteSpace(Search) || a.App.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || a.App.Publisher.Contains(Search, StringComparison.OrdinalIgnoreCase)));
        Summary = $"{_all.Count} programas · {Fmt.Bytes(_all.Sum(a => a.App.SizeBytes ?? 0))} informados pelos instaladores";
    }

    [RelayCommand]
    private async Task Uninstall()
    {
        var targets = _all.Where(a => a.Selected).Select(a => a.App).ToList();
        if (targets.Count == 0 && Selected != null) targets.Add(Selected.App);
        if (targets.Count == 0) { Status = "Selecione um programa (ou marque vários para desinstalação em lote)."; return; }
        if (!Dialogs.Confirm("Desinstalar", $"Abrir o desinstalador oficial de {targets.Count} programa(s), um de cada vez?", RiskLevel.Critica, false,
                string.Join("\n", targets.Select(t => $"• {t.Name} {t.Version} ({t.Publisher})")), "Desinstalar")) return;
        await Guard(async () =>
        {
            var log = new List<string>();
            foreach (var t in targets)
            {
                Status = $"Desinstalando {t.Name}… (siga as instruções do desinstalador)";
                var (ok, msg) = await S.Programs.UninstallAsync(t, NewToken());
                log.Add((ok ? "✔ " : "✖ ") + msg);
                var residue = ProgramsManager.FindResidue(t);
                if (ok && residue != null && Dialogs.Confirm("Resíduos encontrados", $"A pasta de instalação de '{t.Name}' ainda existe:\n{residue}\n\nEnviar para a Lixeira? (recuperável pela Lixeira)", RiskLevel.Reversivel, true))
                    log.Add(Cleaner.RecycleBin.SendToRecycleBin(residue) ? $"  Resíduo enviado para a Lixeira: {residue}" : $"  Não foi possível remover: {residue}");
            }
            await Refresh();
            Status = string.Join("  ", log);
        }, "Desinstalando…");
    }

    [RelayCommand]
    private async Task ExportCsv()
    {
        var path = Dialogs.SaveFile("Exportar programas", $"programas-{DateTime.Now:yyyyMMdd}.csv", "CSV|*.csv");
        if (path == null) return;
        var sb = new StringBuilder("Nome;Versão;Fabricante;Tamanho;Instalado em;Local;Tipo;Escopo\r\n");
        foreach (var a in _all.Select(x => x.App))
            sb.Append(string.Join(";", new[] { a.Name, a.Version, a.Publisher, a.SizeBytes.HasValue ? Fmt.Bytes(a.SizeBytes.Value) : "", a.InstallDate?.ToString("dd/MM/yyyy") ?? "", a.InstallLocation, a.Kind, a.Scope }.Select(x => "\"" + x.Replace("\"", "\"\"") + "\""))).Append("\r\n");
        await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
        Status = "Exportado: " + path;
    }

    [RelayCommand] private Task CheckUpdates() => Guard(async () => { WingetOutput = await ProgramsManager.WingetUpgradeListAsync(NewToken()); }, "Consultando atualizações pelo Winget…");

    [RelayCommand]
    private void Upgrade()
    {
        if (string.IsNullOrWhiteSpace(WingetId)) { Status = "Informe o ID do pacote (coluna 'ID' da lista do Winget)."; return; }
        if (!Dialogs.Confirm("Atualizar pelo Winget", $"Abrir o Winget para atualizar '{WingetId}'? O Winget pode exibir termos do repositório para você aceitar na própria janela.", RiskLevel.Avancada, false)) return;
        Status = ProgramsManager.WingetUpgrade(WingetId.Trim()).message;
    }

    [RelayCommand] private void OpenLocation() { if (Selected?.App.InstallLocation is { Length: > 0 } p && Directory.Exists(p)) SystemIntegration.OpenFolder(p); else Status = "Local de instalação não informado pelo instalador."; }
    [RelayCommand] private void StoreApps() => ProcessRunner.OpenShell("ms-settings:appsfeatures");
}

// ============================== 20. Ferramentas avançadas ==============================
public sealed record ToolItem(string Category, string Name, string Description, string Level, string Id);

public sealed partial class ToolsViewModel : PageViewModel
{
    public ToolsViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "tools";
    public override string Title => "Ferramentas avançadas";
    public override string Subtitle => "Caixa de ferramentas organizada por categoria e nível de experiência";

    public ToolItem[] ToolList { get; } =
    {
        new("Sistema", "Informações do sistema", "msinfo32 — resumo completo do hardware e software.", "Iniciante", "msinfo32"),
        new("Sistema", "Gerar relatório DxDiag", "Relatório do DirectX (versão suportada, GPU, áudio) salvo em arquivo.", "Iniciante", "dxdiag"),
        new("Sistema", "Visualizador de eventos", "Ferramenta completa do Windows.", "Especialista", "eventvwr"),
        new("Sistema", "Monitor de confiabilidade", "Histórico de falhas e instalações.", "Iniciante", "reliability"),
        new("Sistema", "Agendador de tarefas", "Gerenciar tarefas agendadas.", "Especialista", "taskschd"),
        new("Sistema", "Gerenciador de dispositivos", "Drivers e dispositivos.", "Especialista", "devmgmt"),
        new("Sistema", "Monitor de recursos", "Uso detalhado de CPU, disco e rede por processo.", "Especialista", "resmon"),
        new("Recuperação", "Restauração do sistema", "Voltar a um ponto de restauração (rstrui).", "Iniciante", "rstrui"),
        new("Recuperação", "Proteção do sistema", "Configurar pontos de restauração por unidade.", "Especialista", "sysprotect"),
        new("Recuperação", "Criar ponto de restauração", "Cria um ponto agora (requer administrador).", "Iniciante", "restorepoint"),
        new("Hardware", "Diagnóstico de memória", "Testa a RAM na próxima reinicialização (mdsched).", "Iniciante", "mdsched"),
        new("Hardware", "Teste de teclado e mouse", "Mostra teclas e cliques detectados.", "Iniciante", "inputtest"),
        new("Hardware", "Teste de monitor", "Cores sólidas em tela cheia para identificar pixels mortos.", "Iniciante", "monitortest"),
        new("Hardware", "Teste de áudio (esquerdo/direito)", "Toca um tom em cada canal.", "Iniciante", "audiotest"),
        new("Hardware", "Teste de microfone", "Abre as configurações de som do Windows, que exibem o nível de entrada do microfone.", "Iniciante", "mictest"),
        new("Rede", "Conexões e portas locais", "Veja a aba 'Sistema' abaixo.", "Especialista", "ports"),
        new("Privacidade", "Gerenciador de área de transferência", "NÃO IMPLEMENTADO nesta versão: planejado com armazenamento opcional e cifrado. Use o histórico nativo (Win+V).", "Iniciante", "clipboard"),
    };

    [ObservableProperty] private string _hashFile = "";
    [ObservableProperty] private string _hashResult = "";
    [ObservableProperty] private string _compareA = "";
    [ObservableProperty] private string _compareB = "";
    [ObservableProperty] private string _compareResult = "";
    [ObservableProperty] private string _permFile = "";
    [ObservableProperty] private ObservableCollection<InfoRow> _permissions = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _envUser = new();
    [ObservableProperty] private ObservableCollection<InfoRow> _envMachine = new();
    [ObservableProperty] private string _envName = "";
    [ObservableProperty] private string _envValue = "";
    [ObservableProperty] private ObservableCollection<ConnectionEntry> _ports = new();
    [ObservableProperty] private ObservableCollection<DeviceInfo> _usb = new();

    protected override Task LoadAsync() { LoadEnv(); Ports = Obs(NetworkDiagnostics.Connections().Where(c => c.State == "Escutando").OrderBy(c => c.LocalPort)); return Task.Run(() => { var u = DeviceCollector.UsbDevices(); System.Windows.Application.Current.Dispatcher.Invoke(() => Usb = Obs(u)); }); }

    private void LoadEnv()
    {
        EnvUser = Obs(Environment.GetEnvironmentVariables(EnvironmentVariableTarget.User).Cast<System.Collections.DictionaryEntry>().Select(e => new InfoRow((string)e.Key, (string?)e.Value ?? "")).OrderBy(e => e.Name));
        EnvMachine = Obs(Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Machine).Cast<System.Collections.DictionaryEntry>().Select(e => new InfoRow((string)e.Key, (string?)e.Value ?? "")).OrderBy(e => e.Name));
    }

    [RelayCommand]
    private async Task Launch(ToolItem? t)
    {
        if (t == null) return;
        switch (t.Id)
        {
            case "msinfo32": ProcessRunner.OpenShell(ProcessRunner.SystemExe("msinfo32.exe")); break;
            case "eventvwr": ProcessRunner.OpenShell("eventvwr.msc"); break;
            case "reliability": ProcessRunner.OpenShell(ProcessRunner.SystemExe("perfmon.exe"), "/rel"); break;
            case "taskschd": ProcessRunner.OpenShell("taskschd.msc"); break;
            case "devmgmt": ProcessRunner.OpenShell("devmgmt.msc"); break;
            case "resmon": ProcessRunner.OpenShell(ProcessRunner.SystemExe("resmon.exe")); break;
            case "rstrui": ProcessRunner.OpenShell(ProcessRunner.SystemExe("rstrui.exe")); break;
            case "sysprotect": ProcessRunner.OpenShell(ProcessRunner.SystemExe("SystemPropertiesProtection.exe")); break;
            case "restorepoint": await RunAction("restorepoint.create"); break;
            case "mdsched": if (Dialogs.Confirm("Diagnóstico de memória", "A ferramenta oficial pedirá para reiniciar agora ou na próxima vez.", RiskLevel.Reversivel, true)) ProcessRunner.OpenShell(ProcessRunner.SystemExe("mdsched.exe")); break;
            case "inputtest": new Views.InputTestWindow().Show(); break;
            case "monitortest": new Views.MonitorTestWindow().Show(); break;
            case "audiotest": await Guard(() => Task.Run(AudioTest.PlayLeftRight), "Tocando: canal esquerdo, depois direito…"); break;
            case "mictest": ProcessRunner.OpenShell("ms-settings:sound"); break;
            case "dxdiag":
                await Guard(async () =>
                {
                    var path = Path.Combine(AppPaths.Reports, $"dxdiag-{DateTime.Now:yyyyMMdd-HHmm}.txt");
                    await ProcessRunner.RunAsync(ProcessRunner.SystemExe("dxdiag.exe"), new[] { "/t", path }, TimeSpan.FromMinutes(2));
                    for (var i = 0; i < 30 && !File.Exists(path); i++) await Task.Delay(1000);
                    if (File.Exists(path)) { ProcessRunner.OpenShell(path); Status = "Relatório DxDiag: " + path; } else Status = "O DxDiag não gerou o relatório.";
                }, "Gerando relatório DxDiag…");
                break;
            case "ports": Status = "As portas locais estão na aba 'Sistema' desta página."; break;
            case "clipboard": Status = "Gerenciador de área de transferência não implementado nesta versão (planejado). Use Win+V para o histórico nativo do Windows."; break;
        }
    }

    [RelayCommand] private void PickHash() { var f = Dialogs.PickFile("Arquivo para calcular hash"); if (f != null) HashFile = f; }

    [RelayCommand]
    private Task ComputeHash() => Guard(async () =>
    {
        if (!File.Exists(HashFile)) { Status = "Arquivo inválido."; return; }
        HashResult = await Task.Run(() =>
        {
            using var fs = File.OpenRead(HashFile);
            var sha256 = Convert.ToHexString(SHA256.HashData(fs)); fs.Position = 0;
            var sha1 = Convert.ToHexString(SHA1.HashData(fs)); fs.Position = 0;
            var md5 = Convert.ToHexString(MD5.HashData(fs));
            return $"SHA-256: {sha256}\nSHA-1:   {sha1}\nMD5:     {md5}\nTamanho: {Fmt.Bytes(fs.Length)}";
        });
    }, "Calculando…");

    [RelayCommand] private void PickA() { var f = Dialogs.PickFile("Primeiro arquivo"); if (f != null) CompareA = f; }
    [RelayCommand] private void PickB() { var f = Dialogs.PickFile("Segundo arquivo"); if (f != null) CompareB = f; }

    [RelayCommand]
    private Task Compare() => Guard(async () =>
    {
        if (!File.Exists(CompareA) || !File.Exists(CompareB)) { Status = "Escolha dois arquivos."; return; }
        var (a, b) = await Task.Run(() => (Cleaner.FileFinders.HashFile(CompareA, null), Cleaner.FileFinders.HashFile(CompareB, null)));
        CompareResult = a != null && a == b ? "✔ Conteúdo idêntico (SHA-256 igual)." : $"✖ Arquivos diferentes.\nA: {a}\nB: {b}";
    }, "Comparando…");

    [RelayCommand]
    private Task Signature() => Guard(async () =>
    {
        var f = Dialogs.PickFile("Arquivo para verificar a assinatura digital", "Executáveis e bibliotecas|*.exe;*.dll;*.sys;*.msi|Todos|*.*");
        if (f == null) return;
        var r = (await SecurityCenter.VerifySignaturesAsync(new[] { f })).FirstOrDefault();
        Dialogs.Info("Assinatura digital", f, r == null ? "Não foi possível verificar." : $"{r.StatusText}\nAssinante: {NA.Or(r.Signer)}");
    }, "Verificando…");

    [RelayCommand] private void PickPerm() { var f = Dialogs.PickFile("Arquivo para ver permissões"); if (f != null) { PermFile = f; ShowPermissions(); } }
    [RelayCommand] private void PickPermFolder() { var f = Dialogs.PickFolder("Pasta para ver permissões"); if (f != null) { PermFile = f; ShowPermissions(); } }

    private void ShowPermissions()
    {
        try
        {
            FileSystemSecurity sec = Directory.Exists(PermFile) ? new DirectoryInfo(PermFile).GetAccessControl() : new FileInfo(PermFile).GetAccessControl();
            var rules = sec.GetAccessRules(true, true, typeof(System.Security.Principal.NTAccount)).Cast<FileSystemAccessRule>();
            Permissions = Obs(rules.Select(r => new InfoRow(r.IdentityReference.Value, $"{(r.AccessControlType == AccessControlType.Allow ? "Permitir" : "Negar")}: {r.FileSystemRights}{(r.IsInherited ? " (herdada)" : "")}")));
            Status = "Proprietário: " + sec.GetOwner(typeof(System.Security.Principal.NTAccount));
        }
        catch (Exception ex) { Status = "Não foi possível ler as permissões: " + ex.Message; }
    }

    [RelayCommand]
    private void SetEnv()
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(EnvName, @"^[A-Za-z_][A-Za-z0-9_()]{0,100}$")) { Status = "Nome de variável inválido."; return; }
        var old = Environment.GetEnvironmentVariable(EnvName, EnvironmentVariableTarget.User);
        if (!Dialogs.Confirm("Variável de ambiente do usuário", $"Definir {EnvName} = {EnvValue}\nValor atual: {old ?? "(não existe)"}", RiskLevel.Reversivel, true)) return;
        Environment.SetEnvironmentVariable(EnvName, string.IsNullOrEmpty(EnvValue) ? null : EnvValue, EnvironmentVariableTarget.User);
        S.Db.Record(new RecoveryRecord { ActionId = "env.user", Target = EnvName, OriginalValue = old ?? "", NewValue = EnvValue, Reversible = true, Notes = "Variável de ambiente do usuário" });
        S.Db.AddHistory(new HistoryEntry { Category = "Ferramentas", Action = "Variável de ambiente alterada", Details = $"{EnvName}: '{old}' → '{EnvValue}'", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        LoadEnv();
        Status = "Variável atualizada (vale para programas abertos a partir de agora).";
    }

    [RelayCommand] private void RefreshPorts() => Ports = Obs(NetworkDiagnostics.Connections().Where(c => c.State == "Escutando").OrderBy(c => c.LocalPort));
}

/// <summary>Gera tons em memória (WAV estéreo) para testar os canais esquerdo e direito.</summary>
public static class AudioTest
{
    public static void PlayLeftRight()
    {
        foreach (var left in new[] { true, false })
        {
            using var ms = new MemoryStream(Tone(left));
            using var player = new System.Media.SoundPlayer(ms);
            player.PlaySync();
        }
    }

    private static byte[] Tone(bool left)
    {
        const int rate = 44100; const double seconds = 1.0; const double freq = 440;
        var samples = (int)(rate * seconds);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + samples * 4); w.Write("WAVEfmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8.ToArray()); w.Write(samples * 4);
        for (var i = 0; i < samples; i++)
        {
            var env = Math.Min(1, Math.Min(i, samples - i) / 2000.0);
            var v = (short)(Math.Sin(2 * Math.PI * freq * i / rate) * 9000 * env);
            w.Write(left ? v : (short)0); w.Write(left ? (short)0 : v);
        }
        return ms.ToArray();
    }
}
