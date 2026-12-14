using PXOptimize.Domain;

namespace PXOptimize.Core;

public interface ILogService
{
    void Info(string source, string message);
    void Warn(string source, string message);
    void Error(string source, string message, Exception? ex = null);
}

public interface ISettingsStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
    IReadOnlyDictionary<string, string> All();
}

public interface ISecretStore
{
    void SetSecret(string name, string? value);
    string? GetSecret(string name);
    bool HasSecret(string name);
}

public interface IHistoryStore
{
    void AddHistory(HistoryEntry entry);
    IReadOnlyList<HistoryEntry> GetHistory(int limit = 500, string? category = null);
    long SaveScan(ScanResult result);
    IReadOnlyList<ScanResult> GetScans(int limit = 20);
    void AddAlert(AlertRecord alert);
    IReadOnlyList<AlertRecord> GetAlerts(int limit = 200);
    void AddBenchmark(BenchmarkResult result);
    IReadOnlyList<BenchmarkResult> GetBenchmarks(string? test = null, int limit = 200);
    void AddSensorReadings(DateTime timestamp, IEnumerable<(string Sensor, double Value)> readings);
    IReadOnlyList<(DateTime Time, double Value)> GetSensorHistory(string sensor, DateTime since);
    void AddAiMessage(AiMessage message);
    IReadOnlyList<AiMessage> GetAiMessages(int limit = 100);
    void AddReport(string format, string path, bool anonymized);
    void SaveSnapshot(SystemSnapshot snapshot);
    void SaveInstalledApps(IEnumerable<InstalledApp> apps);
    IReadOnlyList<GameEntry> GetGames();
    long SaveGame(GameEntry game);
    void DeleteGame(long id);
    void ApplyRetention(int days);
    string ExportAllAsJson();
    void DeleteAllData();
}

public interface IRecoveryStore
{
    long Record(RecoveryRecord record);
    IReadOnlyList<RecoveryRecord> GetRecords(int limit = 500);
    void MarkRestored(long id, string notes);
}

/// <summary>Proteção de dados pessoais em repouso (implementada com DPAPI no escopo do usuário).</summary>
public interface IDataProtector
{
    string Protect(string plain);
    string? Unprotect(string protectedText);
}

public interface IClientStore
{
    long SaveClient(ClientRecord client);
    IReadOnlyList<ClientRecord> GetClients();
    void DeleteClient(long id);
    long AddVisit(ServiceVisit visit);
    IReadOnlyList<ServiceVisit> GetVisits(long? clientId = null);
}

/// <summary>Execução de operações privilegiadas por meio do PXOptimize.PrivilegedWorker (elevação somente quando necessária).</summary>
public interface IElevationService
{
    bool IsElevated { get; }
    Task<PrivilegedResult> RunAsync(PrivilegedCommand command, CancellationToken ct = default);
}

public sealed record PrivilegedResult(bool Success, int ExitCode, string Output, string Error)
{
    public static PrivilegedResult Fail(string error) => new(false, -1, "", error);
}
