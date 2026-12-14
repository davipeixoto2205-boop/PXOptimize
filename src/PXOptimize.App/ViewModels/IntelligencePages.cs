using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Recovery;
using PXOptimize.Reporting;

namespace PXOptimize.App.ViewModels;

// ============================== 21. Assistente IA ==============================
public sealed class ChatItem
{
    public AiMessage Message { get; init; } = new();
    public bool IsUser => Message.Role == "user";
    public string Header => IsUser ? "Você" : $"PX AI · {Message.Provider}";
    public IReadOnlyList<CatalogAction> Actions => Message.SuggestedActions.Select(ActionCatalog.Find).Where(a => a != null).Select(a => a!).ToList();
}

public sealed partial class AssistantViewModel : PageViewModel
{
    public AssistantViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "assistant";
    public override string Title => "Assistente IA";
    public override string Subtitle => "PX AI interpreta os dados do seu PC. Nunca executa comandos sem sua confirmação.";

    public ObservableCollection<ChatItem> Messages { get; } = new();
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _providerInfo = "";
    public string[] Suggestions { get; } =
    {
        "Por que meu computador está lento?", "Meu processador está esquentando muito?", "Qual programa está consumindo minha memória?", "Meu SSD está com problemas?",
        "Por que meu Windows demora para iniciar?", "Como resolver uma tela azul?", "Por que minha internet está instável?", "Qual componente devo melhorar primeiro?",
    };

    protected override Task LoadAsync()
    {
        foreach (var m in S.Db.GetAiMessages(40)) Messages.Add(new ChatItem { Message = m });
        UpdateProvider();
        return Task.CompletedTask;
    }
    protected override Task OnReturnAsync() { UpdateProvider(); return Task.CompletedTask; }

    private void UpdateProvider()
    {
        var p = S.Assistant.CreateProvider();
        ProviderInfo = p == null
            ? "Motor local ativo (sem IA externa): respostas baseadas em regras e nos dados medidos. Configure OpenAI, Gemini ou Ollama em Configurações para conversas livres."
            : $"Provedor: {p.Name}. {(S.Settings.AiShareHardwareContext ? "Um resumo técnico anonimizado do PC é enviado como contexto." : "Dados do PC NÃO são enviados (opção desativada em Configurações).")} Arquivos pessoais, senhas e chaves nunca são enviados.";
    }

    [RelayCommand]
    private async Task Send(string? text)
    {
        var q = (text ?? Input).Trim();
        if (q.Length == 0 || IsBusy) return;
        Input = "";
        Messages.Add(new ChatItem { Message = new AiMessage { Role = "user", Content = q } });
        await Guard(async () =>
        {
            var history = Messages.Select(m => m.Message).ToList();
            var answer = await S.Assistant.AskAsync(q, history, S.LastScan, NewToken());
            Messages.Add(new ChatItem { Message = answer });
        }, "PX AI está analisando…");
    }

    [RelayCommand]
    private async Task Execute(CatalogAction? a)
    {
        if (a == null) return;
        await Guard(async () => { Status = await Actions.ExecuteAsync(a.Id); Messages.Add(new ChatItem { Message = new AiMessage { Role = "assistant", Provider = "Sistema", Content = $"Ação «{a.Name}»: {Status}" } }); }, "Executando ação…");
    }

    [RelayCommand] private void Clear() => Messages.Clear();
    [RelayCommand] private void Configure() => S.Navigate?.Invoke("settings");
}

// ============================== 22. Histórico ==============================
public sealed partial class HistoryViewModel : PageViewModel
{
    public HistoryViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "history";
    public override string Title => "Histórico";
    public override string Subtitle => "Análises, alterações, alertas e sensores registrados localmente";

    public string[] Categories { get; } = { "Todas", "Análise", "Otimização", "Limpeza", "Inicialização", "Serviços", "Energia", "Rede", "Reparo", "Segurança", "Programas", "Recuperação", "Drivers", "Armazenamento", "Processos", "Ferramentas" };
    public string[] Ranges { get; } = { "Últimas 24 horas", "Últimos 7 dias", "Últimos 30 dias" };
    [ObservableProperty] private int _categoryIndex;
    [ObservableProperty] private int _rangeIndex;
    [ObservableProperty] private ObservableCollection<HistoryEntry> _entries = new();
    [ObservableProperty] private ObservableCollection<AlertRecord> _alerts = new();
    [ObservableProperty] private ObservableCollection<ScanResult> _scans = new();
    [ObservableProperty] private double[] _cpu = Array.Empty<double>();
    [ObservableProperty] private double[] _ram = Array.Empty<double>();
    [ObservableProperty] private double[] _temp = Array.Empty<double>();
    [ObservableProperty] private double[] _gpu = Array.Empty<double>();
    [ObservableProperty] private string _sensorInfo = "";
    [ObservableProperty] private string _scoreTrend = "";

    protected override Task LoadAsync() => Refresh();
    protected override Task OnReturnAsync() => Refresh();
    partial void OnCategoryIndexChanged(int value) => _ = Refresh();
    partial void OnRangeIndexChanged(int value) => _ = Refresh();

    [RelayCommand]
    private Task Refresh()
    {
        Entries = Obs(S.Db.GetHistory(1000, CategoryIndex == 0 ? null : Categories[CategoryIndex]));
        Alerts = Obs(S.Db.GetAlerts(300));
        Scans = Obs(S.Db.GetScans(50));
        ScoreTrend = Scans.Count < 2 ? "" : "Evolução da pontuação: " + string.Join(" → ", Scans.Take(10).Reverse().Select(s => s.Health.Score));
        var since = DateTime.Now - (RangeIndex switch { 0 => TimeSpan.FromHours(24), 1 => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(30) });
        double[] Series(string k) { var v = S.Db.GetSensorHistory(k, since).Select(x => x.Value).ToArray(); return Downsample(v, 300); }
        Cpu = Series("cpu"); Ram = Series("ram"); Temp = Series("temp_max"); Gpu = Series("gpu");
        SensorInfo = Cpu.Length == 0 ? "Sem leituras armazenadas neste período." : $"Médias por minuto (reduzidas para exibição). CPU máx {Cpu.Max():0}%, RAM máx {Ram.DefaultIfEmpty().Max():0}%{(Temp.Length > 0 ? $", temperatura máx {Temp.Max():0} °C" : "")}.";
        return Task.CompletedTask;
    }

    private static double[] Downsample(double[] v, int max)
    {
        if (v.Length <= max) return v;
        var step = (double)v.Length / max;
        return Enumerable.Range(0, max).Select(i => v.Skip((int)(i * step)).Take(Math.Max(1, (int)step)).Max()).ToArray();
    }

    [ObservableProperty] private HistoryEntry? _selectedEntry;
    [ObservableProperty] private ScanResult? _selectedScan;

    [RelayCommand]
    private void ShowScan(ScanResult? s)
    {
        s ??= SelectedScan;
        if (s == null) return;
        var sb = new StringBuilder();
        foreach (var f in s.Health.Factors) sb.AppendLine($"{f.Name}: {f.PointsText} — {f.Explanation}");
        sb.AppendLine();
        foreach (var i in s.Issues) sb.AppendLine($"[{i.SeverityText}] {i.Title}\n   {string.Join(" | ", i.Evidence)}");
        Dialogs.Info($"Análise de {s.FinishedAt:dd/MM/yyyy HH:mm}", $"{s.Mode.Text()} — pontuação {s.Health.Score} ({s.Health.ClassText})", sb.ToString());
    }

    [RelayCommand]
    private void ShowEntry(HistoryEntry? e)
    {
        e ??= SelectedEntry;
        if (e != null) Dialogs.Info($"{e.Category}: {e.Action}", $"{e.Timestamp:dd/MM/yyyy HH:mm} · {e.Risk.Text()} · {e.Result}", e.Details);
    }
}

// ============================== 23. Relatórios ==============================
public sealed partial class ReportsViewModel : PageViewModel
{
    public ReportsViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { _anonymize = s.Settings.AnonymizeReports; }
    public override string Key => "reports";
    public override string Title => "Relatórios";
    public override string Subtitle => "PDF, HTML, CSV, JSON e TXT — com opção de anonimização";

    public string[] Formats { get; } = { "PDF", "HTML", "TXT", "CSV", "JSON" };
    [ObservableProperty] private int _formatIndex = 1;
    [ObservableProperty] private bool _anonymize;
    [ObservableProperty] private string _reportTitle = "Relatório de diagnóstico do computador";
    [ObservableProperty] private string _client = "";
    [ObservableProperty] private string _technician = "";
    [ObservableProperty] private ObservableCollection<FileInfo> _files = new();

    protected override Task LoadAsync() { ListFiles(); return Task.CompletedTask; }
    private void ListFiles() => Files = Obs(new DirectoryInfo(AppPaths.Reports).GetFiles().OrderByDescending(f => f.LastWriteTime).Take(100));

    [RelayCommand]
    private Task Generate() => Guard(async () =>
    {
        if (S.LastScan == null && !Dialogs.Confirm("Sem análise", "Nenhuma análise foi feita ainda. Gerar o relatório apenas com o hardware e o histórico?", RiskLevel.Leitura, true)) return;
        var scans = S.Db.GetScans(2);
        var data = new ReportData
        {
            Snapshot = await S.Hardware.GetSnapshotAsync(), Scan = scans.FirstOrDefault(), PreviousScan = scans.Skip(1).FirstOrDefault(),
            Changes = S.Db.GetHistory(100).Where(h => h.Risk > RiskLevel.Leitura).ToList(), Benchmarks = S.Db.GetBenchmarks(null, 20),
            Title = ReportTitle, ClientName = Client, TechnicianName = Technician, Anonymize = Anonymize,
            MachineId = MachineIdentity.Id(),
            LogoPath = S.Settings.ReportLogoPath,
        };
        var fmt = Formats[FormatIndex];
        var path = await Task.Run(() => ReportGenerator.Generate(data, fmt, AppPaths.Reports));
        S.Db.AddReport(fmt, path, Anonymize);
        S.Db.AddHistory(new HistoryEntry { Category = "Relatórios", Action = $"Relatório {fmt} gerado", Details = path, Result = Anonymize ? "Anonimizado" : "Completo", Risk = RiskLevel.Leitura });
        ListFiles();
        ProcessRunner.OpenShell(path);
        Status = "Relatório gerado: " + path;
    }, "Gerando relatório…");

    [ObservableProperty] private FileInfo? _selectedFile;
    [RelayCommand] private void Open(FileInfo? f) { f ??= SelectedFile; if (f != null) ProcessRunner.OpenShell(f.FullName); }
    [RelayCommand] private void OpenFolder() => SystemIntegration.OpenFolder(AppPaths.Reports);
}

// ============================== 24. Central de recuperação ==============================
public sealed partial class RecoveryViewModel : PageViewModel
{
    public RecoveryViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "recovery";
    public override string Title => "Central de recuperação";
    public override string Subtitle => "Valores originais registrados, restauração individual ou em lote";

    [ObservableProperty] private ObservableCollection<RecoveryRecord> _records = new();
    [ObservableProperty] private RecoveryRecord? _selected;
    [ObservableProperty] private string _log = "";

    protected override Task LoadAsync() { Refresh(); return Task.CompletedTask; }
    protected override Task OnReturnAsync() { Refresh(); return Task.CompletedTask; }
    [RelayCommand] private void Refresh() => Records = Obs(S.Recovery.Records());

    [RelayCommand]
    private async Task Restore()
    {
        if (Selected is not { } r) return;
        if (!RecoveryService.CanRestore(r)) { Status = r.Reversible ? "Este registro já foi restaurado ou não possui restauração automática." : "Operação irreversível: não pode ser desfeita automaticamente. " + r.Notes; return; }
        if (!Dialogs.Confirm("Restaurar alteração", $"Voltar '{r.Target}' para o valor original '{r.OriginalValue}'?", RiskLevel.Reversivel, true, r.Notes)) return;
        await Guard(async () => { var (ok, msg) = await S.Recovery.RestoreAsync(r); Status = msg; Refresh(); }, "Restaurando…");
    }

    [RelayCommand]
    private async Task RestoreAll()
    {
        var list = Records.Where(RecoveryService.CanRestore).ToList();
        if (list.Count == 0) { Status = "Nenhuma alteração reversível pendente."; return; }
        if (!Dialogs.Confirm("Restauração em lote", $"Restaurar {list.Count} alteração(ões), da mais recente para a mais antiga? O processo para no primeiro erro.", RiskLevel.Reversivel, true,
                string.Join("\n", list.Select(r => $"• {r.ActionId}: {r.Target} → {r.OriginalValue}")))) return;
        await Guard(async () => { Log = string.Join("\n", await S.Recovery.RestoreManyAsync(list)); Refresh(); }, "Restaurando em lote…");
    }

    [RelayCommand] private Task CreatePoint() => RunAction("restorepoint.create");
    [RelayCommand] private void SystemRestore() => ProcessRunner.OpenShell(ProcessRunner.SystemExe("rstrui.exe"));
    [RelayCommand] private void OpenRecycleBin() => ProcessRunner.OpenShell("shell:RecycleBinFolder");
}

// ============================== 25. Configurações ==============================
public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { Load(); }
    public override string Key => "settings";
    public override string Title => "Configurações";
    public override string Subtitle => "Aparência, monitoramento, alertas, IA, privacidade e manutenção agendada";

    public string[] Themes { get; } = { "Escuro", "Claro" };
    public string[] Modes { get; } = { "Iniciante", "Especialista" };
    public string[] Providers { get; } = { "Local", "OpenAI", "Gemini", "Ollama", "Compatível" };
    public string[] Frequencies { get; } = { "Diariamente", "Semanalmente", "Mensalmente" };
    public string[] Languages { get; } = { "Português (Brasil)" };

    [ObservableProperty] private int _themeIndex;
    [ObservableProperty] private int _modeIndex;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _backgroundMonitoring;
    [ObservableProperty] private bool _storeSensorHistory;
    [ObservableProperty] private string _retentionDays = "";
    [ObservableProperty] private bool _alertsEnabled;
    [ObservableProperty] private string _alertCpu = "";
    [ObservableProperty] private string _alertRam = "";
    [ObservableProperty] private string _alertTemp = "";
    [ObservableProperty] private string _alertDisk = "";
    [ObservableProperty] private string _alertCooldown = "";
    [ObservableProperty] private bool _anonymizeReports;
    [ObservableProperty] private int _providerIndex;
    [ObservableProperty] private string _aiModel = "";
    [ObservableProperty] private string _aiEndpoint = "";
    [ObservableProperty] private string _aiKey = "";
    [ObservableProperty] private bool _aiShareContext;
    [ObservableProperty] private string _keyStatus = "";
    [ObservableProperty] private string _exclusions = "";
    [ObservableProperty] private string _cleanCategories = "";
    [ObservableProperty] private int _frequencyIndex = 1;
    [ObservableProperty] private string _taskTime = "10:00";
    [ObservableProperty] private ObservableCollection<string> _tasksState = new();
    [ObservableProperty] private string _dataInfo = "";
    [ObservableProperty] private string _updateUrl = "";
    [ObservableProperty] private string _updateInfo = "";
    [ObservableProperty] private string _technicianName = "";
    [ObservableProperty] private string _logoPath = "";
    private UpdateManifest? _pendingUpdate;
    public string MachineId => MachineIdentity.Id();

    [RelayCommand] private void CopyMachineId() { System.Windows.Clipboard.SetText(MachineId); Status = "Identificador do computador copiado."; }

    [RelayCommand]
    private void PickLogo()
    {
        var f = Dialogs.PickFile("Logotipo para relatórios (PNG ou JPG até 1 MB)", "Imagens|*.png;*.jpg;*.jpeg");
        if (f == null) return;
        if (new FileInfo(f).Length > 1024 * 1024) { Status = "O logotipo deve ter no máximo 1 MB."; return; }
        LogoPath = f;
    }

    [RelayCommand]
    private Task CheckUpdates() => Guard(async () =>
    {
        S.Settings.UpdateManifestUrl = UpdateUrl.Trim();
        var (m, msg) = await S.Updates.CheckAsync(UpdateUrl.Trim(), NewToken());
        _pendingUpdate = m;
        UpdateInfo = msg + (m != null && !string.IsNullOrWhiteSpace(m.Notes) ? $"\nNovidades: {m.Notes}" : "");
    }, "Verificando atualizações…");

    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (_pendingUpdate is not { } m) { Status = "Verifique as atualizações primeiro."; return; }
        if (!Dialogs.Confirm("Instalar atualização", $"Baixar e instalar a versão {m.Version}? O arquivo é conferido pela assinatura do emissor e pelo SHA-256 antes de executar.", RiskLevel.Avancada, true, m.Url, "Baixar e instalar")) return;
        await Guard(async () =>
        {
            var (path, msg) = await S.Updates.DownloadAsync(m, new Progress<string>(p => Status = p), NewToken());
            UpdateInfo = msg;
            if (path == null) return;
            S.Db.AddHistory(new HistoryEntry { Category = "Atualizações", Action = $"Atualização {m.Version} baixada", Details = path, Result = "Instalador iniciado", Risk = RiskLevel.Avancada });
            ProcessRunner.OpenShell(path);
            ((App)System.Windows.Application.Current).ExitApp();
        }, "Baixando atualização…");
    }

    private void Load()
    {
        var st = S.Settings;
        ThemeIndex = (int)st.Theme; ModeIndex = (int)st.Mode; StartWithWindows = SystemIntegration.IsStartWithWindows(); MinimizeToTray = st.MinimizeToTray;
        BackgroundMonitoring = st.BackgroundMonitoring; StoreSensorHistory = st.StoreSensorHistory; RetentionDays = st.RetentionDays.ToString();
        AlertsEnabled = st.AlertsEnabled; AlertCpu = st.AlertCpuPercent.ToString(); AlertRam = st.AlertRamPercent.ToString(); AlertTemp = st.AlertTempC.ToString();
        AlertDisk = st.AlertDiskFreePercent.ToString(); AlertCooldown = st.AlertCooldownMinutes.ToString(); AnonymizeReports = st.AnonymizeReports;
        ProviderIndex = Math.Max(0, Array.IndexOf(Providers, st.AiProvider)); AiModel = st.AiModel; AiEndpoint = st.AiEndpoint; AiShareContext = st.AiShareHardwareContext;
        Exclusions = st.CleanupExclusions; CleanCategories = st.ScheduledCleanCategories;
        UpdateUrl = st.UpdateManifestUrl; TechnicianName = st.TechnicianName; LogoPath = st.ReportLogoPath;
        UpdateKeyStatus();
    }

    protected override async Task LoadAsync() { Load(); await RefreshTasks(); DataInfo = $"Banco de dados: {AppPaths.DatabaseFile} ({(File.Exists(AppPaths.DatabaseFile) ? Fmt.Bytes(new FileInfo(AppPaths.DatabaseFile).Length) : "—")}). Esquema v{S.Db.SchemaVersion}."; }

    private string SecretName => Providers[ProviderIndex] switch { "OpenAI" => "openai", "Gemini" => "gemini", "Compatível" => "compatible", _ => "" };
    partial void OnProviderIndexChanged(int value) => UpdateKeyStatus();
    private void UpdateKeyStatus() => KeyStatus = SecretName == "" ? (Providers[ProviderIndex] == "Ollama" ? "Ollama roda localmente: não precisa de chave." : "Motor local: nenhum dado sai do computador.")
        : S.Secrets.HasSecret(SecretName) ? "Chave armazenada com segurança (DPAPI). Digite uma nova para substituir." : "Nenhuma chave armazenada.";

    [RelayCommand]
    private void Save()
    {
        var st = S.Settings;
        int I(string v, int def, int min, int max) => int.TryParse(v, out var x) ? Math.Clamp(x, min, max) : def;
        if ((AppTheme)ThemeIndex != st.Theme) { st.Theme = (AppTheme)ThemeIndex; App.ApplyTheme(st.Theme); }
        if ((UserMode)ModeIndex != st.Mode) st.Mode = (UserMode)ModeIndex;
        if (StartWithWindows != SystemIntegration.IsStartWithWindows())
        {
            SystemIntegration.SetStartWithWindows(StartWithWindows);
            S.Db.AddHistory(new HistoryEntry { Category = "Configurações", Action = StartWithWindows ? "Iniciar com o Windows ativado" : "Iniciar com o Windows desativado", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        }
        st.StartWithWindows = StartWithWindows; st.MinimizeToTray = MinimizeToTray; st.BackgroundMonitoring = BackgroundMonitoring; st.StoreSensorHistory = StoreSensorHistory;
        st.RetentionDays = I(RetentionDays, 30, 1, 3650); st.AlertsEnabled = AlertsEnabled;
        st.AlertCpuPercent = I(AlertCpu, 95, 50, 100); st.AlertRamPercent = I(AlertRam, 92, 50, 100); st.AlertTempC = I(AlertTemp, 90, 50, 110);
        st.AlertDiskFreePercent = I(AlertDisk, 8, 1, 50); st.AlertCooldownMinutes = I(AlertCooldown, 30, 5, 1440);
        st.TechnicianName = TechnicianName.Trim();
        st.ReportLogoPath = LogoPath;
        if (UpdateUrl.Length > 0 && !UpdateUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { Status = "A URL de atualização deve usar HTTPS."; return; }
        st.UpdateManifestUrl = UpdateUrl.Trim();
        st.AnonymizeReports = AnonymizeReports; st.AiProvider = Providers[ProviderIndex]; st.AiModel = AiModel.Trim(); st.AiShareHardwareContext = AiShareContext;
        if (Providers[ProviderIndex] == "Compatível" && AiEndpoint.Length > 0 && !AiEndpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { Status = "O endpoint compatível deve usar HTTPS."; return; }
        st.AiEndpoint = AiEndpoint.Trim();
        if (!string.IsNullOrEmpty(AiKey) && SecretName != "") { S.Secrets.SetSecret(SecretName, AiKey.Trim()); AiKey = ""; }
        st.CleanupExclusions = Exclusions; st.ScheduledCleanCategories = CleanCategories;
        UpdateKeyStatus();
        Status = "Configurações salvas.";
    }

    [RelayCommand] private void RemoveKey() { if (SecretName != "") { S.Secrets.SetSecret(SecretName, null); UpdateKeyStatus(); Status = "Chave removida."; } }

    [RelayCommand]
    private void ResetDefaults()
    {
        if (!Dialogs.Confirm("Restaurar padrões", "Todas as configurações voltam aos valores padrão. Histórico, relatórios e chaves de API são mantidos.", RiskLevel.Reversivel, true)) return;
        S.Settings.ResetDefaults();
        Load();
        App.ApplyTheme(S.Settings.Theme);
        Status = "Configurações padrão restauradas.";
    }

    private async Task RefreshTasks()
    {
        var list = new List<string>();
        foreach (var t in SystemIntegration.MaintenanceTasks) list.Add($"{(await SystemIntegration.TaskExistsAsync(t) ? "● Agendada" : "○ Não agendada")} — {t.Description}");
        TasksState = Obs(list);
    }

    [RelayCommand]
    private async Task CreateTask(string index)
    {
        var t = SystemIntegration.MaintenanceTasks[int.Parse(index)];
        if (!Dialogs.Confirm("Agendar manutenção", $"{t.Description}\nFrequência: {Frequencies[FrequencyIndex]} às {TaskTime}.\n\nA tarefa não roda durante jogos/tela cheia nem com o notebook na bateria abaixo de 40%.", RiskLevel.Reversivel, true)) return;
        var (ok, msg) = await SystemIntegration.CreateTaskAsync(t, Frequencies[FrequencyIndex], TaskTime);
        Status = msg;
        if (ok) S.Db.AddHistory(new HistoryEntry { Category = "Configurações", Action = "Manutenção agendada", Details = $"{t.Name}: {Frequencies[FrequencyIndex]} {TaskTime}", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        await RefreshTasks();
    }

    [RelayCommand]
    private async Task DeleteTask(string index)
    {
        var (ok, msg) = await SystemIntegration.DeleteTaskAsync(SystemIntegration.MaintenanceTasks[int.Parse(index)]);
        Status = msg;
        await RefreshTasks();
    }

    [RelayCommand]
    private async Task ExportData()
    {
        var path = Dialogs.SaveFile("Exportar meus dados", $"pxoptimize-dados-{DateTime.Now:yyyyMMdd}.json", "JSON|*.json");
        if (path == null) return;
        await File.WriteAllTextAsync(path, S.Db.ExportAllAsJson(), Encoding.UTF8);
        Status = "Dados exportados: " + path;
    }

    [RelayCommand]
    private void DeleteData()
    {
        if (!Dialogs.Confirm("Excluir todos os dados", "Apaga histórico, análises, alertas, benchmarks, conversas, registros de recuperação e configurações armazenados pelo PX Optimize. As alterações já feitas no sistema NÃO são desfeitas.", RiskLevel.Critica, false)) return;
        S.Db.DeleteAllData();
        S.LastScan = null;
        Load();
        Status = "Todos os dados locais foram excluídos.";
    }

    [RelayCommand] private void OpenLogs() => SystemIntegration.OpenFolder(AppPaths.Logs);
    [RelayCommand] private void OpenDataFolder() => SystemIntegration.OpenFolder(AppPaths.Root);
}
