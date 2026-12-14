using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Gaming;
using PXOptimize.Hardware;
using PXOptimize.Monitoring;
using PXOptimize.Optimization;
using PXOptimize.Security;

namespace PXOptimize.App.ViewModels;

// ============================== 5. Otimização ==============================
public sealed partial class OptAction : ObservableObject
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Before { get; init; } = "";
    public string After { get; init; } = "";
    public string Benefit { get; init; } = "";
    public string Risk { get; init; } = "";
    public RiskLevel Level { get; init; }
    public bool Reversible { get; init; }
    public object? Tag { get; init; }
    public string LevelText => Level.Text();
    [ObservableProperty] private bool _selected;
}

public sealed record OptProfile(string Name, string Description, string? PowerPlan, bool CleanTemp, bool ReviewStartup);

public sealed partial class OptimizationViewModel : PageViewModel
{
    public OptimizationViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { _profile = Profiles[0]; }
    public override string Key => "optimization";
    public override string Title => "Otimização";
    public override string Subtitle => "Otimização Inteligente: prévia, autorização, registro e verificação dos resultados";

    public OptProfile[] Profiles { get; } =
    {
        new("Equilibrado", "Equilíbrio entre desempenho, consumo e estabilidade. Plano Equilibrado + limpeza de temporários + revisão da inicialização.", PowerPlanManager.Balanced, true, true),
        new("Desempenho", "Prioriza desempenho sem tocar em segurança: plano Alto desempenho (se existir) + limpeza + inicialização enxuta.", PowerPlanManager.HighPerformance, true, true),
        new("Economia", "Reduz consumo: plano Economia de energia. Ideal para notebooks na bateria.", PowerPlanManager.PowerSaver, false, true),
        new("PC fraco", "Para hardware limitado: plano Equilibrado, limpeza e redução máxima de programas de inicialização opcionais.", PowerPlanManager.Balanced, true, true),
        new("Produtividade", "Mantém programas de trabalho; plano Equilibrado e limpeza de temporários.", PowerPlanManager.Balanced, true, false),
        new("Personalizado", "Você escolhe individualmente cada ação da lista.", null, false, false),
    };

    [ObservableProperty] private OptProfile _profile;
    [ObservableProperty] private ObservableCollection<OptAction> _opportunities = new();
    [ObservableProperty] private bool _createRestorePoint = true;
    [ObservableProperty] private string _report = "";
    [ObservableProperty] private bool _analyzed;

    [RelayCommand]
    private async Task Analyze()
    {
        var ct = NewToken();
        await Guard(async () =>
        {
            var list = new List<OptAction>();
            var p = Profile;
            var scans = await S.Cleaner.ScanAsync(CleanupEngine.Categories().Where(c => c.Id is "user-temp" or "wer" or "shader"), ct);
            var temp = scans.Sum(x => x.TotalBytes);
            if (temp > 0)
                list.Add(new OptAction { Id = "clean.temp", Name = "Limpar arquivos temporários e caches", Before = $"{Fmt.Bytes(temp)} em {scans.Sum(x => x.Items.Count)} arquivos", After = "Arquivos removidos (os em uso são mantidos)",
                    Benefit = "Libera espaço em disco. Não altera desempenho diretamente.", Risk = "Exclusão permanente de temporários; caches de shader são recriados.", Level = RiskLevel.Reversivel, Reversible = false, Selected = p.CleanTemp });

            var plans = await PowerPlanManager.ListAsync();
            var active = plans.FirstOrDefault(x => x.Active);
            if (p.PowerPlan != null)
            {
                var target = plans.FirstOrDefault(x => x.Guid == p.PowerPlan);
                if (target == null && p.PowerPlan == PowerPlanManager.HighPerformance) target = plans.FirstOrDefault(x => x.Guid == PowerPlanManager.Balanced);
                if (target != null && target.Guid != active?.Guid)
                    list.Add(new OptAction { Id = "power", Name = $"Plano de energia: {target.Name}", Before = active?.Name ?? NA.Text, After = target.Name, Tag = target.Guid,
                        Benefit = p.Name == "Economia" ? "Menor consumo e temperatura." : "Clocks mais altos sob demanda.", Risk = p.Name == "Desempenho" ? "Maior consumo e temperatura." : "Nenhum relevante.", Level = RiskLevel.Reversivel, Reversible = true, Selected = true });
            }

            var startup = await S.Startup.ListAsync(false, ct);
            foreach (var e in startup.Where(e => e.Enabled && e.CanToggle && (e.Recommendation.StartsWith("Opcional") || e.Recommendation.StartsWith("O arquivo não existe"))))
                list.Add(new OptAction { Id = "startup", Name = $"Desativar na inicialização: {e.Name}", Before = "Inicia com o Windows", After = "Não inicia automaticamente (pode ser aberto manualmente)", Tag = e,
                    Benefit = "Inicialização mais rápida e menos processos em segundo plano (impacto individual não medido).", Risk = e.Recommendation + (e.RequiresAdmin ? " Requer administrador." : ""),
                    Level = RiskLevel.Reversivel, Reversible = true, Selected = p.ReviewStartup && (p.Name == "PC fraco" || e.Recommendation.StartsWith("O arquivo não existe") || e.Name.Contains("update", StringComparison.OrdinalIgnoreCase)) });

            var (rbSize, rbCount) = RecycleBin.Query();
            if (rbCount > 0)
                list.Add(new OptAction { Id = "recycle", Name = "Esvaziar Lixeira", Before = $"{rbCount} itens, {Fmt.Bytes(rbSize)}", After = "Lixeira vazia", Benefit = "Libera espaço.", Risk = "IRREVERSÍVEL: os itens não poderão ser recuperados.", Level = RiskLevel.Critica, Reversible = false, Selected = false });

            Opportunities = Obs(list);
            Analyzed = true;
            Status = list.Count == 0 ? "Nenhuma oportunidade real encontrada para este perfil." : $"{list.Count} oportunidade(s) encontradas. Revise, marque e clique em Aplicar.";
        }, "Analisando oportunidades…");
    }

    [RelayCommand]
    private async Task Apply()
    {
        var sel = Opportunities.Where(o => o.Selected).ToList();
        if (sel.Count == 0) { Status = "Nenhuma ação selecionada."; return; }
        var maxRisk = sel.Max(o => o.Level);
        var details = string.Join("\n", sel.Select(o => $"• {o.Name}\n   Antes: {o.Before}\n   Depois: {o.After}\n   Risco: {o.Risk}"));
        if (!Dialogs.Confirm("Aplicar otimizações", $"{sel.Count} ação(ões) serão executadas na ordem abaixo. Os valores originais ficam registrados na Central de recuperação.", maxRisk, sel.All(o => o.Reversible), details, "Aplicar"))
            return;
        var ct = NewToken();
        await Guard(async () =>
        {
            var sb = new StringBuilder();
            var sys = HardwareCollector.CollectVolumes().FirstOrDefault(v => v.IsSystem);
            var freeBefore = sys?.FreeBytes ?? 0;
            var startupBefore = (await S.Startup.ListAsync(false, ct)).Count(e => e.Enabled && e.CanToggle);
            var planBefore = (await PowerPlanManager.ActiveAsync())?.Name ?? NA.Text;
            var ramBefore = S.Sampler.Stats(x => x.RamPercent, TimeSpan.FromSeconds(30))?.Avg;

            if (CreateRestorePoint && sel.Any(o => o.Reversible))
            {
                Status = "Criando ponto de restauração…";
                var rp = await S.Recovery.CreateRestorePointAsync("Otimização Inteligente", ct);
                sb.AppendLine(rp.Success ? "✔ Ponto de restauração criado." : $"⚠ Ponto de restauração não criado: {rp.Error} (as alterações continuam registradas na Central de recuperação).");
            }
            foreach (var o in sel)
            {
                ct.ThrowIfCancellationRequested();
                Status = "Executando: " + o.Name;
                (bool ok, string msg) r = o.Id switch
                {
                    "clean.temp" => (true, await Actions.ExecuteAsync("clean.temp", askConfirmation: false, ct)),
                    "power" => await S.Power.SetActiveAsync((string)o.Tag!, $"Otimização Inteligente ({Profile.Name})"),
                    "startup" => await S.Startup.SetEnabledAsync((StartupEntry)o.Tag!, false, ct),
                    "recycle" => (true, await Actions.ExecuteAsync("recyclebin.empty", askConfirmation: false, ct)),
                    _ => (false, "Ação desconhecida."),
                };
                sb.AppendLine((r.ok ? "✔ " : "✖ ") + o.Name + " — " + r.msg);
                if (!r.ok && o.Id == "power") { sb.AppendLine("Ações dependentes interrompidas por falha."); break; }
            }
            await Task.Delay(3000, ct);
            var sysAfter = HardwareCollector.CollectVolumes().FirstOrDefault(v => v.IsSystem);
            var startupAfter = (await S.Startup.ListAsync(false, ct)).Count(e => e.Enabled && e.CanToggle);
            var planAfter = (await PowerPlanManager.ActiveAsync())?.Name ?? NA.Text;
            sb.AppendLine();
            sb.AppendLine("ANTES → DEPOIS (medido)");
            sb.AppendLine($"Espaço livre em {sys?.Letter}: {Fmt.Bytes(freeBefore)} → {Fmt.Bytes(sysAfter?.FreeBytes ?? 0)} (diferença {Fmt.Bytes(Math.Max(0, (sysAfter?.FreeBytes ?? 0) - freeBefore))})");
            sb.AppendLine($"Programas de inicialização ativados: {startupBefore} → {startupAfter}");
            sb.AppendLine($"Plano de energia: {planBefore} → {planAfter}");
            sb.AppendLine($"Uso médio de RAM (30 s): {(ramBefore.HasValue ? $"{ramBefore:0}%" : NA.Text)} → {(S.Sampler.Stats(x => x.RamPercent, TimeSpan.FromSeconds(3))?.Avg is double ra ? $"{ra:0}%" : NA.Text)} (comparação aproximada; depende do uso no momento)");
            sb.AppendLine("Tempo de inicialização: será mensurável somente após o próximo boot (página Benchmarks).");
            sb.AppendLine("Ganhos de desempenho em jogos ou aplicativos não são estimados sem medição.");
            Report = sb.ToString();
            S.Db.AddHistory(new HistoryEntry { Category = "Otimização", Action = $"Otimização Inteligente ({Profile.Name})", Details = Report, Result = "Concluída", Risk = maxRisk });
            S.Settings.LastOptimization = DateTime.Now.ToString("o");
            Status = "Otimização concluída. Veja o relatório comparativo.";
            Analyzed = false;
        }, "Aplicando…");
    }
}

// ============================== 6. Limpeza ==============================
public sealed partial class CleanCategoryVm : ObservableObject
{
    public CleanupCategory Category { get; init; } = new();
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private string _sizeText = "Não verificado";
    public CategoryScan? Scan { get; set; }
}

public sealed partial class CleanupViewModel : PageViewModel
{
    public CleanupViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        Categories = Obs(CleanupEngine.Categories().Select(c => new CleanCategoryVm { Category = c, Selected = c.DefaultSelected }));
        _folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
    public override string Key => "cleanup";
    public override string Title => "Limpeza";
    public override string Subtitle => "Pré-visualização, seleção individual e proteção de arquivos pessoais";

    public ObservableCollection<CleanCategoryVm> Categories { get; }
    [ObservableProperty] private string _totalText = "";
    [ObservableProperty] private ObservableCollection<CleanupItem> _preview = new();
    [ObservableProperty] private string _folder;
    [ObservableProperty] private string _minSizeMb = "100";
    [ObservableProperty] private string _olderThanDays = "180";
    [ObservableProperty] private int _finderMode;
    [ObservableProperty] private ObservableCollection<FoundFile> _found = new();
    [ObservableProperty] private string _foundInfo = "";
    [ObservableProperty] private string _exclusions = "";

    public string[] FinderModes { get; } = { "Arquivos grandes", "Arquivos duplicados (conteúdo idêntico)", "Arquivos antigos", "Downloads não utilizados", "Pastas vazias" };

    protected override Task LoadAsync() { Exclusions = S.Settings.CleanupExclusions; return Scan(); }

    [RelayCommand]
    private Task Scan() => Guard(async () =>
    {
        var ct = NewToken();
        var scans = await S.Cleaner.ScanAsync(Categories.Select(c => c.Category), ct);
        foreach (var vm in Categories)
        {
            var sc = scans.First(x => x.Category.Id == vm.Category.Id);
            vm.Scan = sc;
            vm.SizeText = sc.Category.IsRecycleBin ? $"{Fmt.Bytes(sc.RecycleBinBytes)} ({sc.RecycleBinCount} itens)" : sc.Note ?? $"{Fmt.Bytes(sc.TotalBytes)} ({sc.Items.Count} arquivos)";
        }
        UpdateTotal();
        Preview = Obs(Categories.Where(c => c.Selected && c.Scan != null).SelectMany(c => c.Scan!.Items).OrderByDescending(i => i.Size).Take(2000));
    }, "Verificando categorias…");

    private void UpdateTotal()
    {
        var sel = Categories.Where(c => c.Selected && c.Scan != null).ToList();
        TotalText = $"Estimativa recuperável nas categorias selecionadas: {Fmt.Bytes(sel.Sum(c => c.Scan!.TotalBytes + c.Scan!.RecycleBinBytes))}";
    }

    [RelayCommand] private void RefreshPreview() { UpdateTotal(); Preview = Obs(Categories.Where(c => c.Selected && c.Scan != null).SelectMany(c => c.Scan!.Items).OrderByDescending(i => i.Size).Take(2000)); }

    [RelayCommand]
    private async Task Clean()
    {
        var sel = Categories.Where(c => c.Selected && c.Scan != null && !c.Category.IsRecycleBin && !c.Category.RequiresAdmin).ToList();
        var admin = Categories.Where(c => c.Selected && c.Category.RequiresAdmin).ToList();
        var recycle = Categories.FirstOrDefault(c => c.Selected && c.Category.IsRecycleBin);
        var bytes = sel.Sum(c => c.Scan!.Items.Where(i => i.Selected).Sum(i => i.Size));
        var detail = string.Join("\n", sel.Select(c => $"• {c.Category.Name}: {Fmt.Bytes(c.Scan!.Items.Where(i => i.Selected).Sum(i => i.Size))}")) +
                     (admin.Count > 0 ? "\n• Temporários do Windows (via processo de administrador)" : "") + (recycle != null ? "\n• Lixeira (confirmação separada)" : "");
        if (sel.Count + admin.Count > 0 && !Dialogs.Confirm("Limpar arquivos", $"Serão removidos cerca de {Fmt.Bytes(bytes)}. Arquivos em uso, pessoais, protegidos ou na lista de exclusões são mantidos.", RiskLevel.Reversivel, false, detail, "Limpar"))
            return;
        await Guard(async () =>
        {
            var ct = NewToken();
            var sb = new StringBuilder();
            if (sel.Count > 0)
            {
                var rep = await S.Cleaner.DeleteAsync(sel.Select(c => c.Scan!), new Progress<string>(m => Status = m), ct);
                sb.Append($"{Fmt.Bytes(rep.FreedBytes)} liberados ({rep.FilesDeleted} arquivos). {rep.FilesSkipped} mantidos por estarem em uso ou protegidos. ");
                S.Db.AddHistory(new HistoryEntry { Category = "Limpeza", Action = "Limpeza de arquivos", Details = string.Join(", ", sel.Select(c => c.Category.Name)) + $": {rep.FilesDeleted} arquivos, {Fmt.Bytes(rep.FreedBytes)}", Result = "Concluída", Risk = RiskLevel.Reversivel });
                S.Db.Record(new RecoveryRecord { ActionId = "clean.files", Target = string.Join(", ", sel.Select(c => c.Category.Name)), NewValue = Fmt.Bytes(rep.FreedBytes), Reversible = false, Notes = $"{rep.FilesDeleted} arquivos temporários excluídos permanentemente." });
            }
            if (admin.Count > 0)
            {
                var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("clean-system-temp"), ct);
                sb.Append(r.Success ? "Temp do Windows: " + r.Output.Split('|')[0] + " " : "Temp do Windows: " + r.Error + " ");
            }
            if (recycle != null) sb.Append(await Actions.ExecuteAsync("recyclebin.empty", true, ct));
            Status = sb.ToString();
            S.Settings.LastOptimization = DateTime.Now.ToString("o");
            await Scan();
            Status = sb.ToString();
        }, "Limpando…");
    }

    [RelayCommand] private void PickFolder() { var f = Dialogs.PickFolder("Escolha a pasta a analisar"); if (f != null) Folder = f; }
    [RelayCommand] private void SaveExclusions() { S.Settings.CleanupExclusions = Exclusions; Status = "Lista de exclusões salva."; }

    [RelayCommand]
    private Task Find() => Guard(async () =>
    {
        if (!Directory.Exists(Folder)) { Status = "Pasta inválida."; return; }
        var ct = NewToken();
        long.TryParse(MinSizeMb, out var mb);
        int.TryParse(OlderThanDays, out var days);
        var min = Math.Max(0, mb) * 1024 * 1024;
        List<FoundFile> files;
        switch (FinderMode)
        {
            case 0: files = await FileFinders.LargeFilesAsync(Folder, min, 500, ct); break;
            case 1: files = await FileFinders.DuplicatesAsync(Folder, Math.Max(1024, min), new Progress<string>(m => Status = m), ct); break;
            case 2: files = await FileFinders.OldFilesAsync(Folder, TimeSpan.FromDays(Math.Max(1, days)), min, ct); break;
            case 3:
                var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                files = Directory.Exists(downloads) ? await FileFinders.OldFilesAsync(downloads, TimeSpan.FromDays(Math.Max(1, days)), 0, ct) : new(); break;
            default:
                var dirs = await FileFinders.EmptyFoldersAsync(Folder, ct);
                files = dirs.Select(d => new FoundFile { Path = d, LastWrite = Directory.GetLastWriteTime(d) }).ToList(); break;
        }
        Found = Obs(files);
        FoundInfo = FinderMode == 1
            ? $"{files.Select(f => f.Group).Distinct().Count()} grupos de duplicados ({files.Count} arquivos). Comparação por tamanho + SHA-256 do conteúdo. A cópia mais antiga de cada grupo fica desmarcada."
            : $"{files.Count} item(ns), {Fmt.Bytes(files.Sum(f => f.Size))}. Nada é selecionado automaticamente.";
    }, "Procurando…");

    [RelayCommand]
    private async Task RecycleSelected()
    {
        var sel = Found.Where(f => f.Selected).ToList();
        if (sel.Count == 0) { Status = "Marque os itens que deseja remover."; return; }
        if (!Dialogs.Confirm("Enviar para a Lixeira", $"{sel.Count} item(ns), {Fmt.Bytes(sel.Sum(f => f.Size))}, serão enviados para a Lixeira (podem ser restaurados por ela).", RiskLevel.Reversivel, true,
                string.Join("\n", sel.Take(40).Select(f => f.Path)) + (sel.Count > 40 ? $"\n… e mais {sel.Count - 40}" : ""), "Enviar para a Lixeira")) return;
        await Guard(async () =>
        {
            var ok = 0; var blocked = 0;
            await Task.Run(() => { foreach (var f in sel) { if (RecycleBin.SendToRecycleBin(f.Path)) ok++; else blocked++; } });
            S.Db.AddHistory(new HistoryEntry { Category = "Limpeza", Action = "Arquivos enviados para a Lixeira", Details = $"{ok} itens ({Fmt.Bytes(sel.Sum(f => f.Size))}) de {Folder}", Result = blocked > 0 ? $"{blocked} bloqueados pela proteção" : "Concluído", Risk = RiskLevel.Reversivel });
            S.Db.Record(new RecoveryRecord { ActionId = "file.recycle", Target = Folder, NewValue = $"{ok} itens", Reversible = false, Notes = "Itens enviados à Lixeira do Windows: restaure-os pela própria Lixeira." });
            Found = Obs(Found.Where(f => !sel.Contains(f) || File.Exists(f.Path) || Directory.Exists(f.Path)));
            Status = $"{ok} item(ns) enviados para a Lixeira." + (blocked > 0 ? $" {blocked} bloqueados (pastas do sistema ou sensíveis)." : "");
        }, "Enviando para a Lixeira…");
    }

    [RelayCommand] private void OpenLocation(FoundFile? f) { if (f != null) SystemIntegration.SelectInExplorer(f.Path); }
    [RelayCommand] private void Schedule() => S.Navigate?.Invoke("settings");
    [RelayCommand] private Task WindowsCleanup() => RunAction("repair.dism");
}

// ============================== 7. Modo Gamer ==============================
public sealed partial class GamingViewModel : PageViewModel
{
    public GamingViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        s.Booster.StatusChanged += st => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => BoosterStatus = st);
        l.Updated += m => { if (s.Booster.Active) GameStats = $"CPU {m.CpuPercent:0}% · GPU {(m.GpuPercent.HasValue ? $"{m.GpuPercent:0}%" : NA.Text)} · RAM {m.RamPercent:0}% · VRAM {(m.VramUsedBytes.HasValue ? Fmt.Bytes(m.VramUsedBytes.Value) : NA.Text)} · {(m.Temperatures.Count > 0 ? $"{m.Temperatures.Max(t => t.Celsius):0} °C" : "temperatura indisponível")}{_ping}"; };
    }
    public override string Key => "gaming";
    public override string Title => "Modo Gamer";
    public override string Subtitle => "Biblioteca de jogos, Game Booster com restauração automática e requisitos";

    [ObservableProperty] private ObservableCollection<GameEntry> _games = new();
    [ObservableProperty] private GameEntry? _selected;
    [ObservableProperty] private ObservableCollection<PowerPlan> _plans = new();
    [ObservableProperty] private PowerPlan? _selectedPlan;
    [ObservableProperty] private string _boosterStatus = "Inativo";
    [ObservableProperty] private string _gameStats = "Inicie um jogo pelo Booster para acompanhar o desempenho.";
    [ObservableProperty] private string _reqMinCores = "";
    [ObservableProperty] private string _reqMinRam = "";
    [ObservableProperty] private string _reqMinVram = "";
    [ObservableProperty] private string _reqStorage = "";
    [ObservableProperty] private string _reqRecCores = "";
    [ObservableProperty] private string _reqRecRam = "";
    [ObservableProperty] private string _reqRecVram = "";
    [ObservableProperty] private string _reqVerdict = "";
    [ObservableProperty] private ObservableCollection<RequirementCheck> _reqRows = new();
    private string _ping = "";
    public string FpsNote => "FPS, 1% Low e frametime: não disponíveis nesta versão. Exigem captura de apresentação via ETW (PresentMon), planejada sem injeção de código para manter compatibilidade com anticheat.";

    protected override async Task LoadAsync() { Plans = Obs(await PowerPlanManager.ListAsync()); await Detect(); }

    [RelayCommand]
    private Task Detect() => Guard(async () =>
    {
        var detected = await GameLibrary.DetectAsync();
        var saved = S.Db.GetGames();
        var merged = detected.Select(d => saved.FirstOrDefault(s => s.Name == d.Name && s.Platform == d.Platform) is { } s ? Merge(s, d) : d).ToList();
        merged.AddRange(saved.Where(s => s.IsManual));
        Games = Obs(merged.OrderBy(g => g.Name));
        Status = $"{Games.Count} jogo(s) encontrados em: {string.Join(", ", Games.Select(g => g.Platform).Distinct())}.";
    }, "Detectando jogos…");

    private static GameEntry Merge(GameEntry saved, GameEntry d) { saved.InstallPath = d.InstallPath; saved.LaunchUri = d.LaunchUri; saved.SizeBytes = d.SizeBytes; if (string.IsNullOrEmpty(saved.Executable)) saved.Executable = d.Executable; return saved; }

    partial void OnSelectedChanged(GameEntry? value) => SelectedPlan = Plans.FirstOrDefault(p => p.Guid == value?.PowerPlanGuid) ?? Plans.FirstOrDefault(p => p.Guid == PowerPlanManager.HighPerformance) ?? Plans.FirstOrDefault(p => p.Active);

    [RelayCommand]
    private void AddManual()
    {
        var exe = Dialogs.PickFile("Escolha o executável do jogo", "Executáveis|*.exe");
        if (exe == null) return;
        var g = new GameEntry { Name = Path.GetFileNameWithoutExtension(exe), Platform = "Manual", Executable = exe, InstallPath = Path.GetDirectoryName(exe)!, IsManual = true };
        g.Id = S.Db.SaveGame(g);
        Games.Add(g);
        Selected = g;
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (Selected == null) return;
        Selected.PowerPlanGuid = SelectedPlan?.Guid ?? "";
        Selected.Id = S.Db.SaveGame(Selected);
        Status = $"Perfil de '{Selected.Name}' salvo.";
    }

    [RelayCommand]
    private void RemoveManual()
    {
        if (Selected is not { IsManual: true } g) { Status = "Somente jogos adicionados manualmente podem ser removidos da lista."; return; }
        S.Db.DeleteGame(g.Id); Games.Remove(g); Status = "Jogo removido da lista (nenhum arquivo foi apagado).";
    }

    [RelayCommand]
    private async Task Launch()
    {
        if (Selected == null) return;
        var g = Selected;
        var detail = $"Plano de energia durante o jogo: {SelectedPlan?.Name ?? "não alterar"}\nPrioridade do jogo acima do normal: {(g.RaisePriority ? "sim" : "não")}\nAlertas não críticos do PX Optimize: pausados\nTudo é restaurado automaticamente quando o jogo é fechado.";
        if (!Dialogs.Confirm("Iniciar com Game Booster", $"Iniciar '{g.Name}' com o Booster?", RiskLevel.Reversivel, true, detail, "Iniciar")) return;
        var (ok, msg) = await S.Booster.LaunchAsync(g, SelectedPlan?.Guid);
        Status = msg;
        if (ok) _ = PingLoop();
    }

    private async Task PingLoop()
    {
        var target = Network.NetworkDiagnostics.DefaultGateway() ?? "1.1.1.1";
        while (S.Booster.Active)
        {
            var p = await Network.NetworkDiagnostics.PingAsync(target, 1, 1000);
            _ping = p.Avg.HasValue ? $" · latência até o roteador {p.Avg:0} ms" : " · sem resposta de ping";
            await Task.Delay(5000);
        }
    }

    [RelayCommand] private Task StopBooster() => S.Booster.StopAsync("Finalizado manualmente.");
    [RelayCommand] private void FocusAssist() => ProcessRunner.OpenShell("ms-settings:quiethours");
    [RelayCommand] private void GameMode() => ProcessRunner.OpenShell("ms-settings:gaming-gamemode");

    [RelayCommand]
    private async Task CheckRequirements()
    {
        var s = await S.Hardware.GetSnapshotAsync();
        int? I(string v) => int.TryParse(v, out var x) ? x : null;
        double? D(string v) => double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : null;
        var r = new GameRequirements { MinCores = I(ReqMinCores), MinRamGb = D(ReqMinRam), MinVramGb = D(ReqMinVram), MinStorageGb = D(ReqStorage), RecCores = I(ReqRecCores), RecRamGb = D(ReqRecRam), RecVramGb = D(ReqRecVram) };
        var root = Selected?.InstallPath is { Length: > 2 } ip ? Path.GetPathRoot(ip) : Path.GetPathRoot(Environment.SystemDirectory);
        var free = s.Volumes.FirstOrDefault(v => root != null && root.StartsWith(v.Letter, StringComparison.OrdinalIgnoreCase))?.FreeBytes ?? 0;
        var (verdict, rows) = RequirementsChecker.Check(s, r, free);
        ReqVerdict = verdict;
        ReqRows = Obs(rows);
    }
}

// ============================== 8. Processos ==============================
public sealed partial class ProcessesViewModel : PageViewModel
{
    private readonly ProcessMonitor _mon = new();
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, string> _sigCache = new(StringComparer.OrdinalIgnoreCase);
    public ProcessesViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l)
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshCore();
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = FilterItem;
    }
    public override string Key => "processes";
    public override string Title => "Processos";
    public override string Subtitle => "Gerenciador avançado com proteção de processos críticos";

    public ObservableCollection<ProcessEntry> Items { get; } = new();
    public ICollectionView View { get; }
    public string[] Filters { get; } = { "Todos", "Aplicativos (sessão do usuário)", "Sem fabricante identificado", "Processos críticos do Windows" };
    public string[] Priorities { get; } = { "Ociosa", "Abaixo do normal", "Normal", "Acima do normal", "Alta" };
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private int _filterIndex;
    [ObservableProperty] private bool _treeView;
    [ObservableProperty] private ProcessEntry? _selected;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private int _priorityIndex = 2;

    protected override async Task LoadAsync() { _mon.Snapshot(false); await Task.Delay(700); await RefreshCore(); _timer.Start(); }
    protected override Task OnReturnAsync() { _timer.Start(); return RefreshCore(); }
    public override void OnNavigatedFrom() => _timer.Stop();

    partial void OnSearchChanged(string value) => View.Refresh();
    partial void OnFilterIndexChanged(int value) => View.Refresh();
    partial void OnTreeViewChanged(bool value) => _ = RefreshCore();

    private bool FilterItem(object o)
    {
        var p = (ProcessEntry)o;
        if (!string.IsNullOrWhiteSpace(Search) && !(p.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || p.Pid.ToString() == Search || p.Company.Contains(Search, StringComparison.OrdinalIgnoreCase) || p.Path.Contains(Search, StringComparison.OrdinalIgnoreCase))) return false;
        return FilterIndex switch
        {
            1 => p.SessionId > 0 && !p.IsCritical,
            2 => p.Pid > 4 && string.IsNullOrWhiteSpace(p.Company),
            3 => p.IsCritical,
            _ => true
        };
    }

    private bool _refreshing;
    private async Task RefreshCore()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var list = await Task.Run(() => _mon.Snapshot(true));
            var gpu = S.Sampler.GpuByPid;
            foreach (var p in list) { if (gpu.TryGetValue(p.Pid, out var g)) p.GpuPercent = g; if (_sigCache.TryGetValue(p.Path, out var sig)) p.SignatureStatus = sig; }
            if (TreeView) list = OrderAsTree(list);
            var selPid = Selected?.Pid;
            Items.Clear();
            foreach (var p in list) Items.Add(p);
            if (selPid != null) Selected = Items.FirstOrDefault(i => i.Pid == selPid);
            Summary = $"{list.Count} processos · CPU {list.Sum(p => p.CpuPercent):0}% · memória privada total {Fmt.Bytes(list.Sum(p => p.PrivateBytes))}";
        }
        finally { _refreshing = false; }
    }

    private static List<ProcessEntry> OrderAsTree(List<ProcessEntry> list)
    {
        var byPid = list.ToDictionary(p => p.Pid);
        var children = list.GroupBy(p => byPid.ContainsKey(p.ParentPid) && p.ParentPid != p.Pid ? p.ParentPid : -1).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Name).ToList());
        var result = new List<ProcessEntry>();
        var visited = new HashSet<int>();
        void Walk(int parent, int depth)
        {
            if (!children.TryGetValue(parent, out var kids)) return;
            foreach (var k in kids)
            {
                if (!visited.Add(k.Pid)) continue;
                k.Name = new string(' ', depth * 3) + (depth > 0 ? "└ " : "") + k.Name;
                result.Add(k);
                Walk(k.Pid, depth + 1);
            }
        }
        Walk(-1, 0);
        result.AddRange(list.Where(p => !visited.Contains(p.Pid)));
        return result;
    }

    partial void OnSelectedChanged(ProcessEntry? value)
    {
        if (value == null) { Details = ""; return; }
        Details = $"Nome: {value.Name.Trim(' ', '└')}\nPID: {value.Pid} · Processo pai: {value.ParentPid}\nCaminho: {NA.Or(value.Path)}\nFabricante: {NA.Or(value.Company)}\nDescrição: {NA.Or(value.Description)}\n" +
                  $"Prioridade base: {value.PriorityText} · Threads: {value.Threads} · Handles: {value.Handles}\nIniciado: {Fmt.Date(value.StartTime)} ({value.RunningTime})\n" +
                  $"Memória: conjunto de trabalho {Fmt.Bytes(value.WorkingSetBytes)}, privada {Fmt.Bytes(value.PrivateBytes)}\nAssinatura digital: {(string.IsNullOrEmpty(value.SignatureStatus) ? "não verificada (use Verificar assinatura)" : value.SignatureStatus)}" +
                  (value.IsCritical ? $"\n\n⚠ {ProcessGuard.Reason(value.Name.Trim(' ', '└'))}" : "") +
                  (string.IsNullOrWhiteSpace(value.Company) && value.Pid > 4 ? "\n\nFabricante não identificado. Isso NÃO significa que o processo é malicioso; verifique a assinatura e o caminho." : "");
    }

    [RelayCommand]
    private async Task Kill()
    {
        if (Selected is not { } p) return;
        var name = p.Name.Trim(' ', '└');
        if (ProcessGuard.IsCritical(name, p.Pid)) { Status = ProcessGuard.Reason(name); return; }
        if (!Dialogs.Confirm("Encerrar processo", $"Encerrar '{name}' (PID {p.Pid})? Dados não salvos nesse programa serão perdidos.", RiskLevel.Avancada, false)) return;
        var (ok, msg) = ProcessMonitor.Kill(new ProcessEntry { Pid = p.Pid, Name = name, StartTime = p.StartTime });
        Status = msg;
        S.Db.AddHistory(new HistoryEntry { Category = "Processos", Action = "Processo encerrado", Details = $"{name} (PID {p.Pid})", Result = ok ? "Sucesso" : msg, Risk = RiskLevel.Avancada });
        await RefreshCore();
    }

    [RelayCommand]
    private void SetPriority()
    {
        if (Selected is not { } p) return;
        var pr = PriorityIndex switch { 0 => ProcessPriorityClass.Idle, 1 => ProcessPriorityClass.BelowNormal, 3 => ProcessPriorityClass.AboveNormal, 4 => ProcessPriorityClass.High, _ => ProcessPriorityClass.Normal };
        if (!Dialogs.Confirm("Alterar prioridade", $"Definir a prioridade de '{p.Name.Trim(' ', '└')}' como {Priorities[PriorityIndex]}? Vale até o processo ser fechado.", RiskLevel.Reversivel, true)) return;
        var (ok, msg) = ProcessMonitor.SetPriority(new ProcessEntry { Pid = p.Pid, Name = p.Name.Trim(' ', '└') }, pr);
        Status = msg;
    }

    [RelayCommand] private void OpenLocation() { if (Selected != null) SystemIntegration.SelectInExplorer(Selected.Path); }

    [RelayCommand]
    private async Task CheckSignature()
    {
        if (Selected is not { Path.Length: > 0 } p) { Status = "Caminho do executável indisponível para este processo."; return; }
        await Guard(async () =>
        {
            var r = (await SecurityCenter.VerifySignaturesAsync(new[] { p.Path })).FirstOrDefault();
            var text = r == null ? "Não foi possível verificar" : $"{r.StatusText}{(string.IsNullOrEmpty(r.Signer) ? "" : " — " + r.Signer)}";
            _sigCache[p.Path] = text;
            p.SignatureStatus = text;
            OnSelectedChanged(p);
        }, "Verificando assinatura…");
    }

    [RelayCommand]
    private void ShowCommandLine()
    {
        if (Selected is not { } p) return;
        if (!Dialogs.Confirm("Mostrar linha de comando", "A linha de comando pode conter informações sensíveis (caminhos, parâmetros, tokens). Exibir somente nesta tela?", RiskLevel.Leitura, true)) return;
        var cmd = Wmi.First($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {p.Pid}")?.Str("CommandLine");
        Dialogs.Info("Linha de comando", $"{p.Name.Trim(' ', '└')} (PID {p.Pid})", cmd ?? "Não disponível (acesso negado ou processo protegido).");
    }

    [RelayCommand] private Task RefreshNow() => RefreshCore();
}

// ============================== 9. Inicialização ==============================
public sealed partial class StartupViewModel : PageViewModel
{
    public StartupViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "startup";
    public override string Title => "Inicialização";
    public override string Subtitle => "Programas e tarefas que iniciam com o Windows — alterações reversíveis";

    [ObservableProperty] private ObservableCollection<StartupEntry> _items = new();
    [ObservableProperty] private StartupEntry? _selected;
    [ObservableProperty] private bool _includeTasks = true;
    [ObservableProperty] private string _summary = "";

    protected override Task LoadAsync() => Refresh();

    [RelayCommand]
    private Task Refresh() => Guard(async () =>
    {
        var list = await S.Startup.ListAsync(IncludeTasks);
        Items = Obs(list);
        Summary = $"{list.Count(e => e.Enabled)} ativados de {list.Count}. O impacto de cada item no tempo de inicialização não é medido individualmente nesta versão.";
    }, "Lendo itens de inicialização…");

    [RelayCommand]
    private async Task Toggle()
    {
        if (Selected is not { } e) return;
        var enable = !e.Enabled;
        if (!Dialogs.Confirm(enable ? "Reativar item" : "Desativar item", $"{(enable ? "Reativar" : "Desativar")} '{e.Name}' na inicialização?\n\nRecomendação: {e.Recommendation}", RiskLevel.Reversivel, true,
                $"Comando: {e.Command}\nOrigem: {e.Source}\nFabricante: {e.Publisher}{(e.RequiresAdmin ? "\n\nItem de todos os usuários: o Windows pedirá permissão de administrador." : "")}")) return;
        await Guard(async () => { var (ok, msg) = await S.Startup.SetEnabledAsync(e, enable); Status = msg; if (ok) await Refresh(); Status = msg; }, "Aplicando…");
    }

    [RelayCommand] private void OpenLocation() { if (Selected != null) SystemIntegration.SelectInExplorer(Selected.Path); }
    [RelayCommand] private void OpenTaskScheduler() => ProcessRunner.OpenShell("taskschd.msc");

    [RelayCommand]
    private Task CheckSignatures() => Guard(async () =>
    {
        var sigs = await SecurityCenter.VerifySignaturesAsync(Items.Select(i => i.Path));
        foreach (var i in Items)
        {
            var s = sigs.FirstOrDefault(x => x.Path.Equals(i.Path, StringComparison.OrdinalIgnoreCase));
            if (s != null) i.Impact = s.StatusText;
        }
        Items = Obs(Items.ToList());
        Status = $"{sigs.Count(s => !s.IsValid)} executável(is) sem assinatura válida (coluna Assinatura). Sem assinatura não significa malicioso.";
    }, "Verificando assinaturas…");
}

// ============================== 10. Serviços ==============================
public sealed partial class ServicesViewModel : PageViewModel
{
    private List<ServiceEntry> _all = new();
    public ServicesViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "services";
    public override string Title => "Serviços do Windows";
    public override string Subtitle => "Alterações somente após análise de dependências e confirmação";

    public string[] Categories { get; } = { "Todos", "Essencial", "Opcional", "Terceiros", "Hardware", "Segurança" };
    public string[] Modes { get; } = { "Automatic", "AutomaticDelayed", "Manual", "Disabled" };
    public string[] ModeNames { get; } = { "Automático", "Automático (atraso)", "Manual", "Desativado" };
    [ObservableProperty] private ObservableCollection<ServiceEntry> _items = new();
    [ObservableProperty] private ServiceEntry? _selected;
    [ObservableProperty] private int _categoryIndex;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private int _modeIndex = 2;
    [ObservableProperty] private string _depsText = "";

    protected override Task LoadAsync() => Refresh();
    [RelayCommand] private Task Refresh() => Guard(async () => { _all = await S.Services.ListAsync(); Apply(); }, "Lendo serviços…");
    partial void OnCategoryIndexChanged(int value) => Apply();
    partial void OnSearchChanged(string value) => Apply();

    private void Apply() => Items = Obs(_all.Where(s => (CategoryIndex == 0 || s.Category == Categories[CategoryIndex]) &&
        (string.IsNullOrWhiteSpace(Search) || s.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(Search, StringComparison.OrdinalIgnoreCase))));

    partial void OnSelectedChanged(ServiceEntry? value)
    {
        if (value == null) { DepsText = ""; return; }
        ServiceManager.LoadDependencies(value);
        DepsText = $"{value.DisplayName} ({value.Name})\n{value.Description}\n\nCategoria: {value.Category} — {value.Importance}\nConta: {value.Account}\nExecutável: {value.PathName}\nFabricante: {NA.Or(value.Company)}\n\nDepende de: {value.DependsOnText}\nServiços que dependem deste: {value.DependentsText}" +
                   (value.IsProtected ? "\n\n🔒 Serviço protegido: não pode ser desativado ou parado pelo PX Optimize." : "");
        ModeIndex = value.StartMode switch { "Auto" => value.DelayedAutoStart ? 1 : 0, "Manual" => 2, "Disabled" => 3, _ => 2 };
    }

    [RelayCommand]
    private async Task ApplyMode()
    {
        if (Selected is not { } s) return;
        var mode = Modes[ModeIndex];
        if (mode == "Disabled" && s.IsProtected) { Status = "Serviço protegido: o PX Optimize não desativa serviços essenciais, de segurança, de atualização ou de recuperação."; return; }
        var warn = s.Dependents.Count > 0 && mode == "Disabled" ? $"\n\nATENÇÃO: {s.Dependents.Count} serviço(s) dependem deste e podem deixar de funcionar: {s.DependentsText}" : "";
        if (!Dialogs.Confirm("Alterar tipo de inicialização", $"Alterar '{s.DisplayName}' para {ModeNames[ModeIndex]}?{warn}", RiskLevel.Avancada, true, DepsText)) return;
        await Guard(async () => { var (ok, msg) = await S.Services.SetStartModeAsync(s, mode); Status = msg; if (ok) { await Refresh(); Status = msg; } }, "Aplicando (o Windows pedirá permissão)…");
    }

    [RelayCommand]
    private async Task StartStop(string action)
    {
        if (Selected is not { } s) return;
        var start = action == "start";
        if (!start && s.IsProtected) { Status = "Serviço protegido."; return; }
        if (!Dialogs.Confirm(start ? "Iniciar serviço" : "Parar serviço", $"{(start ? "Iniciar" : "Parar")} '{s.DisplayName}'?", RiskLevel.Avancada, true, DepsText)) return;
        await Guard(async () => { var (ok, msg) = await S.Services.StartStopAsync(s, start); Status = msg; if (ok) { await Refresh(); Status = msg; } }, "Aplicando…");
    }

    [RelayCommand] private void OpenServicesMsc() => ProcessRunner.OpenShell("services.msc");
}

// ============================== 11. Memória RAM ==============================
public sealed partial class MemoryViewModel : PageViewModel
{
    private readonly ProcessMonitor _mon = new();
    private readonly Dictionary<(int, DateTime?), (long first, DateTime t)> _baseline = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    public MemoryViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { _timer.Tick += async (_, _) => await Refresh(); }
    public override string Key => "memory";
    public override string Title => "Memória RAM";
    public override string Subtitle => "Consumo, memória comprometida, paginação e possíveis vazamentos";

    [ObservableProperty] private ObservableCollection<InfoRow> _stats = new();
    [ObservableProperty] private ObservableCollection<ProcessEntry> _top = new();
    [ObservableProperty] private ObservableCollection<string> _recommendations = new();
    [ObservableProperty] private ObservableCollection<MemoryModule> _modules = new();
    [ObservableProperty] private double _usedPercent;
    [ObservableProperty] private double _commitPercent;

    protected override async Task LoadAsync() { Modules = Obs((await S.Hardware.GetSnapshotAsync()).Memory.Modules); await Refresh(); _timer.Start(); }
    protected override Task OnReturnAsync() { _timer.Start(); return Refresh(); }
    public override void OnNavigatedFrom() => _timer.Stop();

    [RelayCommand]
    private async Task Refresh()
    {
        var m = S.Sampler.Latest ?? S.Sampler.Sample();
        var pf = await Task.Run(PageFileCollector.Collect);
        var auto = PageFileCollector.AutomaticManaged();
        UsedPercent = m.RamPercent;
        CommitPercent = m.CommitLimitBytes > 0 ? m.CommitUsedBytes * 100.0 / m.CommitLimitBytes : 0;
        Stats = Obs(new[]
        {
            new InfoRow("Total instalado", Fmt.Bytes(m.RamTotalBytes)), new InfoRow("Em uso", $"{Fmt.Bytes(m.RamUsedBytes)} ({m.RamPercent:0}%)"),
            new InfoRow("Disponível", Fmt.Bytes(m.RamTotalBytes - m.RamUsedBytes)), new InfoRow("Cache do sistema", Fmt.Bytes(m.CachedBytes) + " (é liberado automaticamente quando necessário)"),
            new InfoRow("Comprometida", $"{Fmt.Bytes(m.CommitUsedBytes)} de {Fmt.Bytes(m.CommitLimitBytes)} ({CommitPercent:0}%)"),
            new InfoRow("Arquivo de paginação", pf.Count == 0 ? "Nenhum" : string.Join("; ", pf.Select(p => $"{p.Name}: {p.AllocatedMb} MB alocados, uso {p.CurrentUsageMb} MB (pico {p.PeakUsageMb} MB)"))),
            new InfoRow("Gerenciado pelo Windows", auto switch { true => "Sim (recomendado)", false => "Não (tamanho manual)", _ => NA.Text }),
        });
        var procs = await Task.Run(() => _mon.Snapshot(true));
        var now = DateTime.Now;
        foreach (var p in procs)
        {
            var key = (p.Pid, p.StartTime);
            if (!_baseline.TryGetValue(key, out var b)) _baseline[key] = (p.PrivateBytes, now);
            else p.GrowthBytes = p.PrivateBytes - b.first;
        }
        Top = Obs(procs.Where(p => p.Pid > 4).OrderByDescending(p => p.PrivateBytes).Take(25));
        var rec = new List<string>();
        if (m.RamPercent >= 85) rec.Add($"Uso de RAM alto ({m.RamPercent:0}%). Feche os programas que mais consomem (lista ao lado) se não estiver usando.");
        if (CommitPercent >= 85) rec.Add("Memória comprometida perto do limite: mantenha o arquivo de paginação gerenciado automaticamente pelo Windows para evitar erros de 'memória insuficiente'.");
        if (auto == false) rec.Add("O arquivo de paginação está com tamanho manual. Para a maioria dos usuários, 'Gerenciar automaticamente' é a opção mais segura (Configurações avançadas do sistema > Desempenho > Avançado).");
        var totalGb = m.RamTotalBytes / 1073741824.0;
        if (totalGb < 8) rec.Add($"Apenas {totalGb:0.#} GB instalados: para o Windows 10/11 atual, 8 GB é o mínimo confortável e 16 GB é recomendado para jogos e multitarefa.");
        foreach (var leak in Top.Where(p => p.GrowthBytes > 500L * 1024 * 1024))
            rec.Add($"Possível vazamento (suspeita): {leak.Name} cresceu {Fmt.Bytes(leak.GrowthBytes!.Value)} desde que esta página foi aberta. Confirme observando por mais tempo; reiniciar o programa libera a memória.");
        if (rec.Count == 0) rec.Add("Uso de memória dentro do normal. Não é necessário 'limpar a RAM': o Windows usa memória livre como cache e a libera sozinho.");
        Recommendations = Obs(rec);
    }

    [RelayCommand] private void OpenVirtualMemory() => ProcessRunner.OpenShell(ProcessRunner.SystemExe("SystemPropertiesPerformance.exe"));
    [RelayCommand] private void MemoryDiagnostic() { if (Dialogs.Confirm("Diagnóstico de Memória do Windows", "A ferramenta oficial pedirá para reiniciar o computador e testará a RAM antes do Windows carregar.", RiskLevel.Reversivel, true)) ProcessRunner.OpenShell(ProcessRunner.SystemExe("mdsched.exe")); }
}

// ============================== 12. Armazenamento ==============================
public sealed partial class StorageViewModel : PageViewModel
{
    public StorageViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "storage";
    public override string Title => "Armazenamento";
    public override string Subtitle => "Saúde (SMART), partições, TRIM e mapa de ocupação";

    [ObservableProperty] private ObservableCollection<PhysicalDiskInfo> _disks = new();
    [ObservableProperty] private ObservableCollection<VolumeInfo> _volumes = new();
    [ObservableProperty] private VolumeInfo? _selectedVolume;
    [ObservableProperty] private string _trim = "—";
    [ObservableProperty] private string _healthAlert = "";
    [ObservableProperty] private string _folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    [ObservableProperty] private ObservableCollection<FolderUsage> _folders = new();
    [ObservableProperty] private ObservableCollection<ExtensionUsage> _extensions = new();
    [ObservableProperty] private string _analysisInfo = "";
    [ObservableProperty] private string _smartNote = "Temperatura, desgaste e horas de uso normalmente exigem administrador. Clique em 'Ler dados SMART'.";

    protected override Task LoadAsync() => Refresh();

    [RelayCommand]
    private Task Refresh() => Guard(async () =>
    {
        var snap = await S.Hardware.GetSnapshotAsync(true);
        Disks = Obs(snap.Disks); Volumes = Obs(snap.Volumes);
        SelectedVolume = Volumes.FirstOrDefault(v => v.IsSystem);
        Trim = await StorageCollector.TrimStatusAsync();
        var bad = snap.Disks.Where(d => d.HealthStatus is "Aviso" or "Não íntegro").ToList();
        HealthAlert = bad.Count > 0 ? $"⚠ FAÇA BACKUP: {string.Join(", ", bad.Select(d => $"{d.Model} ({d.HealthStatus})"))} apresenta sinais de falha segundo o Windows." : "";
    }, "Lendo discos…");

    [RelayCommand]
    private Task ReadSmart() => Guard(async () =>
    {
        var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("storage-reliability"));
        if (!r.Success) { Status = r.Error; return; }
        var rel = System.Text.Json.JsonSerializer.Deserialize<List<StorageCollector.Reliability>>(r.Output) ?? new();
        var list = Disks.ToList();
        StorageCollector.ApplyReliability(list, rel);
        Disks = Obs(list);
        SmartNote = rel.Count == 0 ? "O controlador dos discos não expôs contadores de confiabilidade." : "Contadores de confiabilidade lidos (valores ausentes = não informados pelo disco).";
    }, "Lendo dados SMART…");

    [RelayCommand]
    private async Task Optimize()
    {
        if (SelectedVolume is not { } v) return;
        var disk = Disks.FirstOrDefault();
        var text = "O Windows decide a operação adequada: em SSD envia TRIM (retrim); em HDD faz desfragmentação. O PX Optimize nunca força desfragmentação tradicional em SSD.";
        if (!Dialogs.Confirm($"Otimizar unidade {v.Letter}", text, RiskLevel.Reversivel, true, "Ferramenta oficial: defrag.exe /O (Otimizar Unidades)")) return;
        await Guard(async () =>
        {
            var r = await S.Elevation.RunAsync(PrivilegedCommand.Create("defrag-optimize", ("drive", v.Letter)));
            S.Db.AddHistory(new HistoryEntry { Category = "Armazenamento", Action = $"Otimizar unidade {v.Letter}", Details = r.Output.Length > 2000 ? r.Output[^2000..] : r.Output, Result = r.Success ? "Concluída" : r.Error, Risk = RiskLevel.Reversivel });
            Status = ActionExecutor.Describe(r);
        }, "Otimizando unidade (pode demorar)…");
    }

    [RelayCommand] private void PickFolder() { var f = Dialogs.PickFolder("Pasta a analisar"); if (f != null) Folder = f; }

    [RelayCommand]
    private Task AnalyzeFolder() => Guard(async () =>
    {
        var (folders, exts, total) = await FileFinders.AnalyzeAsync(Folder, NewToken());
        Folders = Obs(folders.Take(40)); Extensions = Obs(exts);
        AnalysisInfo = $"{Fmt.Bytes(total)} em {Folder}. Pastas inacessíveis são ignoradas.";
    }, "Analisando ocupação…");

    [RelayCommand] private void OpenFolder(FolderUsage? f) { if (f != null && Directory.Exists(f.Path)) SystemIntegration.OpenFolder(f.Path); }
    [RelayCommand] private void OpenDiskManagement() => ProcessRunner.OpenShell("diskmgmt.msc");
    [RelayCommand] private void SpeedTest() => S.Navigate?.Invoke("benchmarks");
}
