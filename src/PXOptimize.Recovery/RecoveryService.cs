using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Optimization;

namespace PXOptimize.Recovery;

/// <summary>
/// Central de recuperação: restaura alterações registradas com seus valores originais.
/// Operações irreversíveis ficam registradas, mas nunca são apresentadas como restauráveis.
/// </summary>
public sealed class RecoveryService
{
    private readonly IRecoveryStore _store;
    private readonly IHistoryStore _history;
    private readonly StartupManager _startup;
    private readonly ServiceManager _services;
    private readonly PowerPlanManager _power;
    private readonly IElevationService _elevation;

    public RecoveryService(IRecoveryStore store, IHistoryStore history, StartupManager startup, ServiceManager services, PowerPlanManager power, IElevationService elevation)
    {
        _store = store; _history = history; _startup = startup; _services = services; _power = power; _elevation = elevation;
    }

    public IReadOnlyList<RecoveryRecord> Records(int limit = 500) => _store.GetRecords(limit);

    public static bool CanRestore(RecoveryRecord r) => r.Reversible && r.RestoredAt == null && r.ActionId is "startup.toggle" or "service.startmode" or "power.plan" or "env.user";

    public async Task<(bool ok, string message)> RestoreAsync(RecoveryRecord r, CancellationToken ct = default)
    {
        if (!r.Reversible) return (false, "Esta operação foi registrada como irreversível e não pode ser desfeita automaticamente.");
        if (r.RestoredAt != null) return (false, "Este registro já foi restaurado.");
        (bool ok, string message) res = r.ActionId switch
        {
            "startup.toggle" => await _startup.RestoreAsync(r, ct),
            "service.startmode" => await _services.RestoreAsync(r, ct),
            "power.plan" => await _power.SetActiveAsync(r.OriginalValue, "restauração"),
            "env.user" => RestoreEnv(r),
            _ => (false, "Tipo de alteração sem restauração automática. Consulte as observações do registro."),
        };
        if (res.ok)
        {
            _store.MarkRestored(r.Id, "Restaurado pela Central de recuperação.");
            _history.AddHistory(new HistoryEntry { Category = "Recuperação", Action = "Alteração restaurada", Details = $"{r.ActionId}: {r.Target} → {r.OriginalValue}", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        }
        return res;
    }

    /// <summary>Restauração em lote, na ordem inversa da aplicação. Para no primeiro erro para não deixar estados inconsistentes.</summary>
    public async Task<List<string>> RestoreManyAsync(IEnumerable<RecoveryRecord> records, CancellationToken ct = default)
    {
        var log = new List<string>();
        foreach (var r in records.Where(CanRestore).OrderByDescending(r => r.Id))
        {
            var (ok, msg) = await RestoreAsync(r, ct);
            log.Add((ok ? "✔ " : "✖ ") + msg);
            if (!ok) { log.Add("Restauração em lote interrompida para evitar estado inconsistente."); break; }
        }
        return log;
    }

    private static (bool, string) RestoreEnv(RecoveryRecord r)
    {
        try
        {
            Environment.SetEnvironmentVariable(r.Target, string.IsNullOrEmpty(r.OriginalValue) ? null : r.OriginalValue, EnvironmentVariableTarget.User);
            return (true, $"Variável de usuário '{r.Target}' restaurada.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public Task<PrivilegedResult> CreateRestorePointAsync(string description, CancellationToken ct = default) =>
        _elevation.RunAsync(PrivilegedCommand.Create("create-restore-point", ("description", description)), ct);
}
