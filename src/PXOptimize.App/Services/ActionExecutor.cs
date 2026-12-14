using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Diagnostics;
using PXOptimize.Domain;
using PXOptimize.Network;
using PXOptimize.Optimization;
using PXOptimize.Security;

namespace PXOptimize.App.Services;

/// <summary>
/// Executa ações do catálogo autorizado (usadas pela análise, pela otimização e pelo PX AI).
/// Toda ação que altera o sistema passa por confirmação com o nível de risco correspondente.
/// </summary>
public sealed class ActionExecutor
{
    private readonly AppServices _s;
    public ActionExecutor(AppServices s) => _s = s;

    private static readonly Dictionary<string, string> PageFor = new()
    {
        ["clean.open"] = "cleanup", ["startup.open"] = "startup", ["storage.open"] = "storage", ["drivers.open"] = "drivers",
        ["processes.open"] = "processes", ["network.open"] = "network",
    };

    public async Task<string> ExecuteAsync(string actionId, bool askConfirmation = true, CancellationToken ct = default)
    {
        var a = ActionCatalog.Find(actionId);
        if (a == null) return "Ação desconhecida: não está no catálogo autorizado.";
        if (PageFor.TryGetValue(a.Id, out var page)) { _s.Navigate?.Invoke(page); return $"Página aberta: {a.Name}."; }
        if (a.Id is "defender.open" or "update.open")
        {
            ProcessRunner.OpenShell(a.Id == "defender.open" ? "windowsdefender:" : "ms-settings:windowsupdate");
            return $"{a.Name}: aberto.";
        }
        if (askConfirmation && a.Risk >= RiskLevel.Reversivel &&
            !Dialogs.Confirm(a.Name, a.Description, a.Risk, a.Reversible, $"Benefício esperado: {a.Benefit}\nRiscos: {a.Risks}{(a.RequiresAdmin ? "\n\nRequer permissão de administrador (o Windows pedirá confirmação)." : "")}"))
            return "Ação cancelada pelo usuário.";

        string result;
        switch (a.Id)
        {
            case "clean.temp":
            {
                var cats = CleanupEngine.Categories().Where(c => c.Id is "user-temp" or "wer" or "shader").ToList();
                var scans = await _s.Cleaner.ScanAsync(cats, ct);
                var rep = await _s.Cleaner.DeleteAsync(scans, null, ct);
                _s.Db.AddHistory(new HistoryEntry { Category = "Limpeza", Action = "Limpeza rápida", Details = $"{rep.FilesDeleted} arquivos, {Fmt.Bytes(rep.FreedBytes)} liberados; {rep.FilesSkipped} em uso/protegidos mantidos", Result = "Concluída", Risk = RiskLevel.Reversivel });
                _s.Db.Record(new RecoveryRecord { ActionId = "clean.temp", Target = "Arquivos temporários", NewValue = Fmt.Bytes(rep.FreedBytes), Reversible = false, Notes = $"{rep.FilesDeleted} arquivos temporários excluídos permanentemente." });
                result = $"{Fmt.Bytes(rep.FreedBytes)} liberados ({rep.FilesDeleted} arquivos). {rep.FilesSkipped} arquivos em uso ou protegidos foram mantidos.";
                break;
            }
            case "power.balanced": result = (await _s.Power.SetActiveAsync(PowerPlanManager.Balanced, "ação do catálogo")).message; break;
            case "power.high": result = (await _s.Power.SetActiveAsync(PowerPlanManager.HighPerformance, "ação do catálogo")).message; break;
            case "dns.flush":
            {
                var (ok, output) = await NetworkDiagnostics.FlushDnsAsync();
                _s.Db.AddHistory(new HistoryEntry { Category = "Rede", Action = "Cache DNS limpo", Details = output, Result = ok ? "Sucesso" : "Falhou", Risk = RiskLevel.Reversivel });
                result = ok ? "Cache DNS limpo." : "Falha ao limpar o cache DNS: " + output;
                break;
            }
            case "defender.quickscan":
            {
                _s.Toast?.Invoke("Verificação rápida do Microsoft Defender em andamento…");
                var (ok, output) = await SecurityCenter.DefenderQuickScanAsync(null, ct);
                _s.Db.AddHistory(new HistoryEntry { Category = "Segurança", Action = "Verificação rápida do Defender", Details = output, Result = ok ? "Concluída" : "Falhou", Risk = RiskLevel.Leitura });
                result = ok ? "Verificação rápida concluída. " + output : "Não foi possível concluir: " + output;
                break;
            }
            case "repair.sfc": result = Describe(await _s.Repair.RunAsync(RepairCenter.Tools.First(t => t.Id == "sfc"), ct)); break;
            case "repair.dism": result = Describe(await _s.Repair.RunAsync(RepairCenter.Tools.First(t => t.Id == "dism-restore"), ct)); break;
            case "restorepoint.create":
            {
                var r = await _s.Recovery.CreateRestorePointAsync("Ponto manual", ct);
                result = r.Success ? "Ponto de restauração criado." : "Não foi possível criar: " + r.Error;
                break;
            }
            case "recyclebin.empty":
            {
                var (size, count) = RecycleBin.Query();
                var ok = RecycleBin.Empty();
                _s.Db.AddHistory(new HistoryEntry { Category = "Limpeza", Action = "Lixeira esvaziada", Details = $"{count} itens, {Fmt.Bytes(size)}", Result = ok ? "Concluída" : "Falhou", Risk = RiskLevel.Critica });
                _s.Db.Record(new RecoveryRecord { ActionId = "recyclebin.empty", Target = "Lixeira", NewValue = Fmt.Bytes(size), Reversible = false, Notes = $"{count} itens excluídos permanentemente." });
                result = ok ? $"Lixeira esvaziada: {Fmt.Bytes(size)} liberados." : "Não foi possível esvaziar a Lixeira.";
                break;
            }
            default: result = "Esta ação não tem execução direta nesta versão."; break;
        }
        _s.Settings.LastOptimization = DateTime.Now.ToString("o");
        return result;
    }

    public static string Describe(PrivilegedResult r)
    {
        if (!r.Success) return "Falhou: " + (string.IsNullOrWhiteSpace(r.Error) ? $"código {r.ExitCode}" : r.Error);
        var lines = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return "Concluído. " + string.Join(" ", lines.TakeLast(3));
    }
}
