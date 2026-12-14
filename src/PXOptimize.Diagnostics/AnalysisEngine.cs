using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Monitoring;
using PXOptimize.Network;
using PXOptimize.Optimization;
using PXOptimize.Security;

namespace PXOptimize.Diagnostics;

/// <summary>Contexto compartilhado entre os módulos durante uma análise (coletado uma vez).</summary>
public sealed class AnalysisContext
{
    public SystemSnapshot Snapshot { get; set; } = new();
    public List<MetricsSample> Samples { get; } = new();
    public SecurityStatus? Security { get; set; }
    public List<ProcessEntry> Processes { get; set; } = new();
    public HealthInputs Health { get; } = new();
}

public interface IAnalysisModule
{
    string Id { get; }
    string Name { get; }
    bool InQuickScan { get; }
    Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct);
}

/// <summary>
/// Motor de análise. Cada módulo roda isoladamente; a falha de um módulo é registrada e não interrompe os demais.
/// Achados indiretos são marcados como suspeita (IsConfirmed = false).
/// </summary>
public sealed class AnalysisEngine
{
    private readonly HardwareCollector _hw;
    private readonly MetricsSampler _sampler;
    private readonly IHistoryStore _history;
    private readonly AppSettings _settings;
    private readonly ILogService _log;
    public IReadOnlyList<IAnalysisModule> Modules { get; }

    public AnalysisEngine(HardwareCollector hw, MetricsSampler sampler, IHistoryStore history, AppSettings settings, ILogService log, StartupManager startup)
    {
        _hw = hw; _sampler = sampler; _history = history; _settings = settings; _log = log;
        Modules = new List<IAnalysisModule>
        {
            new ResourceUsageModule(), new ProcessModule(), new DiskSpaceModule(), new TempFilesModule(settings), new DiskHealthModule(),
            new SecurityModule(), new StartupModule(startup), new DevicesModule(), new StabilityModule(), new PowerModule(),
            new PendingRebootModule(), new ThermalModule(), new NetworkModule(), new AppCrashModule(), new UpdatesModule(), new DriverAgeModule(),
        };
    }

    public async Task<ScanResult> RunAsync(ScanMode mode, IEnumerable<string>? selected, IProgress<(int percent, string text)>? progress, CancellationToken ct)
    {
        var result = new ScanResult { Mode = mode, StartedAt = DateTime.Now };
        var ctx = new AnalysisContext();
        progress?.Report((2, "Coletando informações do sistema…"));
        ctx.Snapshot = await _hw.GetSnapshotAsync(refresh: mode != ScanMode.Rapida, ct);
        progress?.Report((8, "Amostrando uso de recursos (5 segundos)…"));
        var procMon = new ProcessMonitor();
        procMon.Snapshot(false);
        for (var i = 0; i < 5; i++) { ct.ThrowIfCancellationRequested(); await Task.Delay(1000, ct); ctx.Samples.Add(await Task.Run(_sampler.Sample, ct)); }
        ctx.Processes = await Task.Run(() => procMon.Snapshot(true), ct);

        var modules = mode switch
        {
            ScanMode.Rapida => Modules.Where(m => m.InQuickScan).ToList(),
            ScanMode.Personalizada => Modules.Where(m => selected?.Contains(m.Id) == true).ToList(),
            _ => Modules.ToList(),
        };
        var n = 0;
        foreach (var m in modules)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((15 + 80 * n++ / Math.Max(1, modules.Count), $"Verificando: {m.Name}…"));
            try
            {
                var issues = await m.RunAsync(ctx, ct);
                result.Issues.AddRange(issues);
                result.ModulesRun.Add(m.Name);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.ModuleErrors.Add($"{m.Name}: {ex.Message}");
                _log.Error("Analysis", $"Módulo {m.Id} falhou", ex);
            }
        }
        result.Health = HealthScoreCalculator.Calculate(ctx.Health);
        result.FinishedAt = DateTime.Now;
        result.Issues = result.Issues.OrderByDescending(i => i.Severity).ThenBy(i => i.Category).ToList();
        try
        {
            result.Id = _history.SaveScan(result);
            _history.SaveSnapshot(ctx.Snapshot);
            _history.AddHistory(new HistoryEntry { Category = "Análise", Action = mode.Text(), Details = $"{result.Issues.Count} item(ns), pontuação {result.Health.Score}", Result = "Concluída", Risk = RiskLevel.Leitura });
            _settings.LastScan = DateTime.Now.ToString("o");
        }
        catch (Exception ex) { _log.Error("Analysis", "Falha ao salvar análise", ex); }
        progress?.Report((100, "Análise concluída."));
        return result;
    }
}

// ======================== Módulos ========================

internal sealed class ResourceUsageModule : IAnalysisModule
{
    public string Id => "resources"; public string Name => "Uso de CPU e memória"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var cpu = ctx.Samples.Average(s => s.CpuPercent);
        var ram = ctx.Samples.Average(s => s.RamPercent);
        ctx.Health.CpuPercent = cpu; ctx.Health.RamPercent = ram;
        var last = ctx.Samples[^1];
        if (cpu >= 85)
            list.Add(new DetectedIssue
            {
                Key = "cpu.high", Category = "Desempenho", Title = "Uso elevado de processador", Severity = cpu >= 95 ? Severity.Alta : Severity.Media,
                Description = "O processador permaneceu muito ocupado durante a amostragem.",
                Evidence = { $"Média de {cpu:0}% em 5 amostras", "Maiores consumidores: " + string.Join(", ", ctx.Processes.OrderByDescending(p => p.CpuPercent).Take(3).Select(p => $"{p.Name} ({p.CpuPercent:0}%)")) },
                PossibleCause = "Programas em execução intensa, atualizações em segundo plano, indexação ou verificação antivírus.",
                Impact = "Lentidão geral e travamentos em jogos e aplicativos.", Recommendation = "Revise os processos com maior consumo e feche os que não estiver usando.",
                FixActionId = "processes.open",
            });
        if (ram >= 85)
            list.Add(new DetectedIssue
            {
                Key = "ram.high", Category = "Desempenho", Title = "Memória RAM quase esgotada", Severity = ram >= 93 ? Severity.Alta : Severity.Media,
                Description = "Pouca memória livre força o Windows a usar o arquivo de paginação no disco.",
                Evidence = { $"Média de {ram:0}% em uso ({Fmt.Bytes(last.RamUsedBytes)} de {Fmt.Bytes(last.RamTotalBytes)})", $"Memória comprometida: {Fmt.Bytes(last.CommitUsedBytes)} de {Fmt.Bytes(last.CommitLimitBytes)}",
                    "Maiores consumidores: " + string.Join(", ", ctx.Processes.OrderByDescending(p => p.PrivateBytes).Take(3).Select(p => $"{p.Name} ({Fmt.Bytes(p.PrivateBytes)})")) },
                PossibleCause = "Muitos programas ou abas do navegador abertos, ou quantidade de RAM insuficiente para o uso.",
                Impact = "Lentidão, travamentos e maior uso de disco.", Recommendation = "Feche programas não utilizados. Se ocorrer com frequência no seu uso normal, considere ampliar a RAM.",
                FixActionId = "processes.open",
            });
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class ProcessModule : IAnalysisModule
{
    public string Id => "processes"; public string Name => "Processos com comportamento anormal"; public bool InQuickScan => false;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var total = ctx.Snapshot.Memory.TotalBytes;
        foreach (var p in ctx.Processes.Where(p => p.Pid > 4 && !p.IsCritical))
        {
            if (p.CpuPercent >= 40)
                list.Add(new DetectedIssue
                {
                    Key = "proc.cpu." + p.Name, Category = "Processos", Title = $"{p.Name} com alto uso de CPU", Severity = Severity.Baixa, IsConfirmed = false,
                    Description = "Processo usando uma fração grande do processador no momento da análise. Isso pode ser normal (ex.: jogo, compilação, renderização).",
                    Evidence = { $"{p.CpuPercent:0}% de CPU", $"Caminho: {Txt.NA(p.Path)}", $"Fabricante: {Txt.NA(p.Company)}" },
                    PossibleCause = "Tarefa intensa legítima ou programa travado em laço.", Impact = "Pode deixar outros programas lentos.",
                    Recommendation = "Se não reconhece a atividade, verifique o processo na página Processos. Consumo alto sozinho não indica programa malicioso.",
                    FixActionId = "processes.open",
                });
            if (total > 0 && p.PrivateBytes > total * 0.30)
                list.Add(new DetectedIssue
                {
                    Key = "proc.ram." + p.Name, Category = "Processos", Title = $"{p.Name} usando muita memória", Severity = Severity.Baixa, IsConfirmed = false,
                    Description = "Processo com uso de memória privada acima de 30% da RAM instalada.",
                    Evidence = { $"{Fmt.Bytes(p.PrivateBytes)} de memória privada", $"Em execução há {p.RunningTime}" },
                    PossibleCause = "Uso legítimo intenso ou possível vazamento de memória (se o consumo cresce continuamente).",
                    Impact = "Reduz a memória disponível para outros programas.", Recommendation = "Acompanhe na página Memória RAM se o consumo cresce sem parar; reiniciar o programa libera a memória.",
                    FixActionId = "processes.open",
                });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class DiskSpaceModule : IAnalysisModule
{
    public string Id => "diskspace"; public string Name => "Espaço em disco"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var vols = HardwareCollector.CollectVolumes();
        var sys = vols.FirstOrDefault(v => v.IsSystem);
        if (sys != null) ctx.Health.SystemDriveFreePercent = sys.FreePercent;
        foreach (var v in vols.Where(v => v.DriveType == "Local"))
        {
            if (v.FreePercent >= 10 && v.FreeBytes >= 15L * 1024 * 1024 * 1024) continue;
            list.Add(new DetectedIssue
            {
                Key = "disk.space." + v.Letter, Category = "Armazenamento", Title = $"Pouco espaço livre em {v.Letter}",
                Severity = v.IsSystem ? (v.FreePercent < 5 ? Severity.Alta : Severity.Media) : Severity.Baixa,
                Description = v.IsSystem ? "A unidade do sistema precisa de espaço livre para atualizações, paginação e arquivos temporários." : "Unidade de dados com pouco espaço.",
                Evidence = { $"{Fmt.Bytes(v.FreeBytes)} livres de {Fmt.Bytes(v.TotalBytes)} ({v.FreePercent:0.#}%)" },
                PossibleCause = "Arquivos grandes, downloads, caches ou programas acumulados.", Impact = "Atualizações podem falhar e o sistema pode ficar lento.",
                Recommendation = "Use a Limpeza inteligente e o localizador de arquivos grandes.", FixActionId = "clean.open",
            });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class TempFilesModule : IAnalysisModule
{
    private readonly AppSettings _s;
    public TempFilesModule(AppSettings s) => _s = s;
    public string Id => "temp"; public string Name => "Arquivos temporários"; public bool InQuickScan => true;
    public async Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var cats = CleanupEngine.Categories().Where(c => c.Id is "user-temp" or "wer" or "shader" or "thumbs").ToList();
        var scans = await new CleanupEngine(_s).ScanAsync(cats, ct);
        var total = scans.Sum(s => s.TotalBytes);
        if (total < 500L * 1024 * 1024) return Array.Empty<DetectedIssue>();
        return new[]
        {
            new DetectedIssue
            {
                Key = "temp.files", Category = "Limpeza", Title = "Arquivos temporários acumulados", Severity = total > 5L * 1024 * 1024 * 1024 ? Severity.Media : Severity.Baixa,
                Description = "Arquivos temporários e caches que podem ser removidos com segurança.",
                Evidence = scans.Where(s => s.TotalBytes > 0).Select(s => $"{s.Category.Name}: {Fmt.Bytes(s.TotalBytes)} ({s.Items.Count} arquivos)").ToList(),
                PossibleCause = "Acúmulo normal ao longo do uso.", Impact = "Ocupa espaço em disco; não afeta diretamente o desempenho.",
                Recommendation = "Revise e limpe na página Limpeza.", Risks = "Arquivos temporários excluídos não vão para a Lixeira. Arquivos em uso são preservados.", Reversible = false,
                FixActionId = "clean.temp",
            }
        };
    }
}

internal sealed class DiskHealthModule : IAnalysisModule
{
    public string Id => "diskhealth"; public string Name => "Saúde dos discos"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var disks = ctx.Snapshot.Disks;
        var known = disks.Where(d => d.HealthStatus != NA.Text).ToList();
        if (known.Count > 0)
            ctx.Health.WorstDiskHealth = known.Any(d => d.HealthStatus == "Não íntegro") ? "Unhealthy" : known.Any(d => d.HealthStatus == "Aviso") ? "Warning" : "Healthy";
        foreach (var d in disks)
        {
            if (d.HealthStatus is "Aviso" or "Não íntegro" || d.OperationalStatus is "Falha prevista" or "Degradado" or "Erro")
                list.Add(new DetectedIssue
                {
                    Key = "disk.health." + d.DeviceId, Category = "Armazenamento", Title = $"Disco com sinais de falha: {d.Model}", Severity = d.HealthStatus == "Não íntegro" ? Severity.Critica : Severity.Alta,
                    Description = "O próprio Windows (Storage Management) classificou o disco com problema de saúde.",
                    Evidence = { $"Estado de saúde: {d.HealthStatus}", $"Estado operacional: {d.OperationalStatus}", d.WearPercent.HasValue ? $"Desgaste: {d.WearPercent}%" : "Desgaste: não disponível" },
                    PossibleCause = "Setores defeituosos, desgaste de células (SSD) ou falha iminente.", Impact = "Risco de perda de dados.",
                    Recommendation = "FAÇA BACKUP IMEDIATAMENTE dos seus arquivos importantes e planeje a substituição do disco.", FixActionId = "storage.open",
                });
            if (d.WearPercent is >= 80)
                list.Add(new DetectedIssue
                {
                    Key = "disk.wear." + d.DeviceId, Category = "Armazenamento", Title = $"SSD com desgaste elevado: {d.Model}", Severity = Severity.Media,
                    Description = "O indicador de desgaste do SSD está alto.", Evidence = { $"Desgaste informado: {d.WearPercent}%" },
                    PossibleCause = "Grande volume de dados gravados ao longo da vida útil.", Impact = "Vida útil restante reduzida.",
                    Recommendation = "Mantenha backups em dia e planeje a substituição.", FixActionId = "storage.open",
                });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class SecurityModule : IAnalysisModule
{
    public string Id => "security"; public string Name => "Recursos de segurança"; public bool InQuickScan => true;
    public async Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var s = await SecurityCenter.EvaluateAsync();
        ctx.Security = s;
        ctx.Health.DefenderRealtime = s.DefenderRealtime; ctx.Health.ThirdPartyAvActive = s.ThirdPartyAv;
        ctx.Health.FirewallAllOn = s.FirewallAllOn; ctx.Health.UacEnabled = s.Uac;
        var list = new List<DetectedIssue>();
        if (s.DefenderRealtime == false && s.ThirdPartyAv != true)
            list.Add(new DetectedIssue { Key = "sec.av", Category = "Segurança", Title = "Proteção antivírus em tempo real desativada", Severity = Severity.Alta,
                Description = "Nenhum antivírus com proteção em tempo real ativa foi identificado.", Evidence = { "Microsoft Defender: proteção em tempo real desativada", "Nenhum antivírus de terceiros ativo registrado na Central de Segurança" },
                PossibleCause = "Proteção desativada manualmente ou por outro programa.", Impact = "O computador fica exposto a ameaças.", Recommendation = "Reative a proteção em Segurança do Windows.", FixActionId = "defender.open" });
        if (s.FirewallAllOn == false)
            list.Add(new DetectedIssue { Key = "sec.fw", Category = "Segurança", Title = "Firewall desativado em algum perfil", Severity = Severity.Alta,
                Description = "O Firewall do Windows está desligado em ao menos um perfil de rede.", Evidence = { s.Checks.FirstOrDefault(c => c.Name.StartsWith("Firewall"))?.Detail ?? "" },
                PossibleCause = "Desativado manualmente ou por outro programa.", Impact = "Maior exposição a ataques pela rede.", Recommendation = "Reative o firewall em Segurança do Windows > Firewall e proteção de rede.", FixActionId = "defender.open" });
        if (s.Uac == false)
            list.Add(new DetectedIssue { Key = "sec.uac", Category = "Segurança", Title = "Controle de Conta de Usuário desativado", Severity = Severity.Media,
                Description = "Programas podem obter privilégios administrativos sem confirmação.", Evidence = { "EnableLUA = 0" },
                PossibleCause = "Configuração alterada manualmente.", Impact = "Facilita alterações não autorizadas.", Recommendation = "Reative o UAC em Painel de Controle > Contas de Usuário > Alterar configurações de Controle de Conta de Usuário." });
        foreach (var c in s.Checks.Where(c => c.Name == "Definições de vírus" && c.Ok == false))
            list.Add(new DetectedIssue { Key = "sec.sig", Category = "Segurança", Title = "Definições de antivírus desatualizadas", Severity = Severity.Media, Description = c.Detail, Evidence = { c.Detail },
                PossibleCause = "Atualizações automáticas falhando ou computador sem internet.", Impact = "Novas ameaças podem não ser detectadas.", Recommendation = "Atualize pelo Windows Update ou Segurança do Windows.", FixActionId = "update.open" });
        return list;
    }
}

internal sealed class StartupModule : IAnalysisModule
{
    private readonly StartupManager _m;
    public StartupModule(StartupManager m) => _m = m;
    public string Id => "startup"; public string Name => "Programas de inicialização"; public bool InQuickScan => true;
    public async Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var items = await _m.ListAsync(false, ct);
        var enabled = items.Where(i => i.Enabled && i.CanToggle).ToList();
        var orphans = enabled.Where(i => i.Publisher == "Arquivo não encontrado").ToList();
        var optional = enabled.Where(i => i.Recommendation.StartsWith("Opcional")).ToList();
        var list = new List<DetectedIssue>();
        if (enabled.Count >= 8 || optional.Count >= 4)
            list.Add(new DetectedIssue
            {
                Key = "startup.many", Category = "Inicialização", Title = "Muitos programas iniciando com o Windows", Severity = enabled.Count >= 15 ? Severity.Media : Severity.Baixa,
                Description = "Cada programa de inicialização consome tempo de boot e recursos em segundo plano.",
                Evidence = { $"{enabled.Count} itens ativados", optional.Count > 0 ? "Opcionais: " + string.Join(", ", optional.Take(8).Select(o => o.Name)) : "Nenhum item claramente opcional" },
                PossibleCause = "Programas que se adicionam à inicialização na instalação.", Impact = "Inicialização mais lenta e menos memória livre. O impacto real de cada item não foi medido.",
                Recommendation = "Desative na página Inicialização apenas o que não precisa ao ligar o PC.", FixActionId = "startup.open",
            });
        if (orphans.Count > 0)
            list.Add(new DetectedIssue { Key = "startup.orphan", Category = "Inicialização", Title = "Itens de inicialização apontando para arquivos inexistentes", Severity = Severity.Baixa,
                Description = "Entradas que sobraram de programas removidos.", Evidence = orphans.Select(o => $"{o.Name}: {o.Path}").ToList(),
                PossibleCause = "Desinstalação incompleta.", Impact = "Mínimo; apenas uma entrada inútil.", Recommendation = "Desative essas entradas na página Inicialização.", FixActionId = "startup.open" });
        return list;
    }
}

internal sealed class DevicesModule : IAnalysisModule
{
    public string Id => "devices"; public string Name => "Dispositivos e drivers com erro"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var errs = DeviceCollector.DevicesWithErrors();
        ctx.Health.DevicesWithErrors = errs.Count;
        return Task.FromResult<IEnumerable<DetectedIssue>>(errs.Select(d => new DetectedIssue
        {
            Key = "device." + d.DeviceId, Category = "Drivers", Title = $"Dispositivo com problema: {d.Name}", Severity = d.ErrorCode == 28 ? Severity.Media : Severity.Media,
            Description = d.ErrorText, Evidence = { $"Classe: {d.Class}", $"Código do Gerenciador de Dispositivos: {d.ErrorCode}", $"ID: {d.DeviceId}" },
            PossibleCause = d.ErrorCode == 28 ? "Driver não instalado." : "Driver corrompido, incompatível ou dispositivo com defeito.",
            Impact = "O dispositivo pode não funcionar.", Recommendation = "Verifique o Windows Update (atualizações opcionais de drivers) ou o site oficial do fabricante.", FixActionId = "drivers.open",
        }).ToList());
    }
}

internal sealed class StabilityModule : IAnalysisModule
{
    public string Id => "stability"; public string Name => "Falhas registradas pelo Windows"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var ev = EventReader.CriticalStability(7);
        ctx.Health.CriticalEventsLast7Days = ev.Count;
        var list = new List<DetectedIssue>();
        foreach (var g in ev.GroupBy(e => (e.Source, e.EventId)))
        {
            var e = g.First();
            var bsod = e.Source.Contains("BugCheck");
            var whea = e.Source.Contains("WHEA");
            var power = e.EventId is 41 or 6008;
            list.Add(new DetectedIssue
            {
                Key = $"event.{e.Source}.{e.EventId}", Category = "Estabilidade",
                Title = bsod ? "Telas azuis (BSOD) registradas" : whea ? "Erros de hardware (WHEA) registrados" : power ? "Desligamentos inesperados" : "Erros de disco registrados",
                Severity = bsod || (whea && e.EventId != 19) ? Severity.Alta : power ? Severity.Media : Severity.Alta,
                Description = e.Explanation,
                Evidence = g.Take(5).Select(x => $"{x.Time:dd/MM HH:mm} — {x.Source} (ID {x.EventId})").Prepend($"{g.Count()} ocorrência(s) nos últimos 7 dias").ToList(),
                PossibleCause = bsod ? "Drivers, memória RAM ou superaquecimento." : whea ? "Instabilidade de hardware, overclock ou temperatura." : power ? "Queda de energia, travamento ou fonte." : "Disco, cabo ou controlador.",
                Impact = "Instabilidade e risco de perda de trabalho não salvo.", IsConfirmed = true,
                Recommendation = "Veja detalhes na Central de reparo > Visualizador de eventos. Verifique temperaturas e drivers.", FixActionId = bsod || power ? null : "storage.open",
            });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class PowerModule : IAnalysisModule
{
    public string Id => "power"; public string Name => "Configurações de energia"; public bool InQuickScan => false;
    public async Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var active = await PowerPlanManager.ActiveAsync();
        if (active == null) return Array.Empty<DetectedIssue>();
        var isDesktop = ctx.Snapshot.Os.IsLaptop == false && !ctx.Snapshot.Battery.Present;
        if (active.Guid == PowerPlanManager.PowerSaver && isDesktop)
            return new[] { new DetectedIssue { Key = "power.saver", Category = "Energia", Title = "Computador de mesa no plano Economia de energia", Severity = Severity.Baixa,
                Description = "O plano de economia reduz a frequência do processador e pode diminuir o desempenho.", Evidence = { $"Plano ativo: {active.Name}", "Sem bateria detectada" },
                PossibleCause = "Plano alterado manualmente ou por outro programa.", Impact = "Desempenho menor em tarefas pesadas.", Recommendation = "Use o plano Equilibrado (recomendado pela Microsoft para a maioria dos casos).",
                Risks = "Consumo de energia um pouco maior.", FixActionId = "power.balanced" } };
        return Array.Empty<DetectedIssue>();
    }
}

internal sealed class PendingRebootModule : IAnalysisModule
{
    public string Id => "reboot"; public string Name => "Reinicialização pendente"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        if (RegistryUtil.PendingReboot(out var reasons))
            list.Add(new DetectedIssue { Key = "reboot.pending", Category = "Atualizações", Title = "Reinicialização pendente", Severity = Severity.Baixa,
                Description = "O Windows aguarda reinicialização para concluir alterações.", Evidence = reasons, PossibleCause = "Atualizações ou instalações recentes.",
                Impact = "Atualizações não concluídas; novas instalações podem falhar.", Recommendation = "Salve seu trabalho e reinicie o computador quando possível." });
        var up = ctx.Snapshot.Os.Uptime;
        if (up is { TotalDays: > 14 })
            list.Add(new DetectedIssue { Key = "uptime.long", Category = "Manutenção", Title = "Computador ligado há muitos dias sem reiniciar", Severity = Severity.Informativo,
                Description = "Reiniciar periodicamente aplica atualizações e libera recursos.", Evidence = { $"Tempo de atividade: {Fmt.Span(up)}" },
                PossibleCause = "Uso de suspensão/hibernação ou Inicialização Rápida no lugar de reinício.", Impact = "Pequeno.", Recommendation = "Reinicie (não apenas desligue) ocasionalmente." });
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class ThermalModule : IAnalysisModule
{
    public string Id => "thermal"; public string Name => "Temperaturas"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var temps = ctx.Samples.SelectMany(s => s.Temperatures).ToList();
        var list = new List<DetectedIssue>();
        if (temps.Count == 0) return Task.FromResult<IEnumerable<DetectedIssue>>(list);
        ctx.Health.MaxTemperatureC = temps.Max(t => t.Celsius);
        foreach (var g in temps.GroupBy(t => t.Sensor))
        {
            var max = g.Max(t => t.Celsius);
            var limit = g.First().Source == "nvidia-smi" ? 85 : 90;
            if (max < limit) continue;
            var freq = ctx.Samples.Where(s => s.CpuFrequencyMhz.HasValue).Select(s => s.CpuFrequencyMhz!.Value).DefaultIfEmpty().Average();
            list.Add(new DetectedIssue
            {
                Key = "temp." + g.Key, Category = "Temperatura", Title = $"Temperatura elevada: {g.Key}", Severity = max >= limit + 8 ? Severity.Alta : Severity.Media,
                Description = "Temperatura acima do recomendado para operação contínua.", IsConfirmed = g.First().Source == "nvidia-smi",
                Evidence = { $"Máxima lida: {max:0} °C (fonte: {g.First().Source})", freq > 0 ? $"Frequência efetiva média da CPU: {freq:0} MHz" : "Frequência efetiva não disponível",
                    g.First().Source == "ACPI" ? "Zonas ACPI nem sempre representam o núcleo da CPU; trate como indício." : "" },
                PossibleCause = "Poeira, pasta térmica ressecada, ventilação obstruída ou carga elevada.",
                Impact = "Possível redução automática de frequência (thermal throttling) e instabilidade.", Recommendation = "Limpe as entradas de ar, verifique as ventoinhas e evite superfícies macias para notebooks.",
            });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class NetworkModule : IAnalysisModule
{
    public string Id => "network"; public string Name => "Conectividade"; public bool InQuickScan => false;
    public async Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var gw = NetworkDiagnostics.DefaultGateway();
        if (gw == null)
        {
            list.Add(new DetectedIssue { Key = "net.nogw", Category = "Rede", Title = "Sem gateway padrão (sem conexão de rede)", Severity = Severity.Media, Description = "Nenhum adaptador conectado com rota padrão.",
                Evidence = { "Nenhum gateway IPv4 encontrado" }, PossibleCause = "Cabo desconectado, Wi-Fi desligado ou falha no roteador.", Impact = "Sem acesso à internet.", Recommendation = "Verifique a conexão na página Internet e rede.", FixActionId = "network.open" });
            return list;
        }
        var ping = await NetworkDiagnostics.PingAsync(gw, 10, 1000, null, ct);
        if (ping.LossPercent >= 10 || ping.Avg >= 20)
            list.Add(new DetectedIssue { Key = "net.gw", Category = "Rede", Title = "Conexão instável com o roteador", Severity = Severity.Media, Description = "Perda de pacotes ou latência alta já na rede local.",
                Evidence = { ping.Summary }, PossibleCause = "Sinal Wi-Fi fraco, interferência ou roteador sobrecarregado.", Impact = "Quedas e lag em jogos e chamadas.",
                Recommendation = "Aproxime-se do roteador, use cabo ou a banda de 5 GHz.", FixActionId = "network.open" });
        var dns = await NetworkDiagnostics.DnsTestAsync("www.microsoft.com", ct);
        if (!dns.ok)
            list.Add(new DetectedIssue { Key = "net.dns", Category = "Rede", Title = "Falha na resolução de nomes (DNS)", Severity = Severity.Media, Description = "O computador não conseguiu resolver um endereço conhecido.",
                Evidence = { dns.detail }, PossibleCause = "Servidor DNS indisponível ou cache corrompido.", Impact = "Sites não abrem mesmo com conexão ativa.", Recommendation = "Limpe o cache DNS e teste novamente.", FixActionId = "dns.flush" });
        return list;
    }
}

internal sealed class AppCrashModule : IAnalysisModule
{
    public string Id => "appcrash"; public string Name => "Instabilidade de aplicativos"; public bool InQuickScan => false;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var crashes = EventReader.AppCrashes(7);
        var list = new List<DetectedIssue>();
        foreach (var g in crashes.GroupBy(c => AppName(c.Message)).Where(g => g.Count() >= 3 && g.Key.Length > 0))
            list.Add(new DetectedIssue { Key = "crash." + g.Key, Category = "Aplicativos", Title = $"{g.Key} travou {g.Count()} vezes em 7 dias", Severity = Severity.Baixa,
                Description = "Falhas recorrentes do mesmo aplicativo.", Evidence = g.Take(3).Select(c => $"{c.Time:dd/MM HH:mm} — {c.Source} (ID {c.EventId})").ToList(),
                PossibleCause = "Versão com defeito, complemento incompatível ou arquivos corrompidos.", Impact = "Perda de trabalho e instabilidade no aplicativo.",
                Recommendation = "Atualize ou reinstale o aplicativo. Verifique se há atualizações em Programas instalados." });
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }

    private static string AppName(string msg)
    {
        var m = System.Text.RegularExpressions.Regex.Match(msg, @"([\w\-. ]+\.exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}

internal sealed class UpdatesModule : IAnalysisModule
{
    public string Id => "updates"; public string Name => "Atualizações do Windows"; public bool InQuickScan => true;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        var last = RegistryUtil.LastHotfixDate();
        if (last.HasValue && (DateTime.Now - last.Value).TotalDays > 45)
            list.Add(new DetectedIssue { Key = "updates.old", Category = "Atualizações", Title = "Atualizações do Windows atrasadas", Severity = Severity.Media,
                Description = "A atualização mais recente instalada é antiga.", Evidence = { $"Última atualização: {last:dd/MM/yyyy}" },
                PossibleCause = "Windows Update pausado ou com erros.", Impact = "Correções de segurança e estabilidade ausentes.", Recommendation = "Abra o Windows Update e instale as atualizações pendentes.", FixActionId = "update.open" });
        // 0x80073D02 = aplicativo da Store estava aberto durante a atualização (o Windows tenta de novo depois): não é falha do sistema.
        var fails = EventReader.UpdateFailures(30).Where(f => !f.Message.Contains("0x80073D02", StringComparison.OrdinalIgnoreCase)).ToList();
        if (fails.Count > 0)
            list.Add(new DetectedIssue { Key = "updates.fail", Category = "Atualizações", Title = "Falhas na instalação de atualizações", Severity = Severity.Media,
                Description = "O Windows Update registrou erros de instalação.", Evidence = fails.Take(4).Select(f => $"{f.Time:dd/MM} — {f.Message}").ToList(),
                PossibleCause = "Repositório de componentes corrompido, pouco espaço ou conflito.", Impact = "Atualizações não aplicadas.", Recommendation = "Execute DISM e SFC na Central de reparo e tente novamente.", FixActionId = "repair.dism" });
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal sealed class DriverAgeModule : IAnalysisModule
{
    public string Id => "gpudriver"; public string Name => "Driver de vídeo"; public bool InQuickScan => false;
    public Task<IEnumerable<DetectedIssue>> RunAsync(AnalysisContext ctx, CancellationToken ct)
    {
        var list = new List<DetectedIssue>();
        foreach (var g in ctx.Snapshot.Gpus)
        {
            if (g.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                list.Add(new DetectedIssue { Key = "gpu.basic", Category = "Drivers", Title = "Placa de vídeo sem driver do fabricante", Severity = Severity.Alta,
                    Description = "O Windows está usando o adaptador de vídeo genérico.", Evidence = { g.Name }, PossibleCause = "Driver não instalado ou falhou.",
                    Impact = "Desempenho gráfico muito baixo e resolução limitada.", Recommendation = "Instale o driver pelo Windows Update ou pelo site oficial do fabricante da GPU.", FixActionId = "drivers.open" });
            else if (DateTime.TryParseExact(g.DriverDate, "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out var d) && (DateTime.Now - d).TotalDays > 540)
                list.Add(new DetectedIssue { Key = "gpu.old." + g.Name, Category = "Drivers", Title = $"Driver de vídeo antigo: {g.Name}", Severity = Severity.Baixa, IsConfirmed = false,
                    Description = "O driver da placa de vídeo tem mais de 18 meses. Pode existir versão mais nova com correções.", Evidence = { $"Versão {g.DriverVersion}, de {g.DriverDate}" },
                    PossibleCause = "Driver não atualizado.", Impact = "Possíveis problemas de compatibilidade com jogos recentes.", Recommendation = "Verifique atualizações no site oficial do fabricante.", FixActionId = "drivers.open" });
        }
        return Task.FromResult<IEnumerable<DetectedIssue>>(list);
    }
}

internal static class Txt
{
    public static string NA(string s) => string.IsNullOrWhiteSpace(s) ? PXOptimize.Domain.NA.Text : s;
}
