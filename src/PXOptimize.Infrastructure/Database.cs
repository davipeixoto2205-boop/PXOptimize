using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Infrastructure;

/// <summary>Banco SQLite local com migrações versionadas. Implementa configurações, histórico e recuperação.</summary>
public sealed class PxDatabase : ISettingsStore, IHistoryStore, IRecoveryStore, IClientStore, IDisposable
{
    private readonly string _cs;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Migrações em ordem. Nunca altere uma migração publicada: adicione uma nova.</summary>
    public static readonly string[] Migrations =
    {
        // 1 — esquema inicial
        """
        CREATE TABLE SystemSnapshots (Id INTEGER PRIMARY KEY AUTOINCREMENT, CreatedAt TEXT NOT NULL, Json TEXT NOT NULL);
        CREATE TABLE HardwareComponents (Id INTEGER PRIMARY KEY AUTOINCREMENT, SnapshotId INTEGER NOT NULL, Kind TEXT NOT NULL, Name TEXT NOT NULL, Details TEXT);
        CREATE TABLE SensorReadings (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Sensor TEXT NOT NULL, Value REAL NOT NULL);
        CREATE INDEX IX_SensorReadings ON SensorReadings(Sensor, Timestamp);
        CREATE TABLE ScanResults (Id INTEGER PRIMARY KEY AUTOINCREMENT, StartedAt TEXT NOT NULL, FinishedAt TEXT NOT NULL, Mode TEXT NOT NULL, HealthScore INTEGER NOT NULL, IssueCount INTEGER NOT NULL, Json TEXT NOT NULL);
        CREATE TABLE DetectedIssues (Id INTEGER PRIMARY KEY AUTOINCREMENT, ScanId INTEGER NOT NULL, IssueKey TEXT NOT NULL, Title TEXT NOT NULL, Severity TEXT NOT NULL, Category TEXT NOT NULL, Json TEXT NOT NULL);
        CREATE TABLE OptimizationActions (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, RiskLevel INTEGER NOT NULL, Reversible INTEGER NOT NULL, Description TEXT);
        CREATE TABLE OptimizationHistory (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Category TEXT NOT NULL, Action TEXT NOT NULL, Details TEXT, Result TEXT, RiskLevel INTEGER NOT NULL);
        CREATE INDEX IX_History ON OptimizationHistory(Timestamp);
        CREATE TABLE RecoveryRecords (Id INTEGER PRIMARY KEY AUTOINCREMENT, CreatedAt TEXT NOT NULL, ActionId TEXT NOT NULL, Target TEXT NOT NULL, OriginalValue TEXT, NewValue TEXT, Reversible INTEGER NOT NULL, RestoredAt TEXT, Notes TEXT);
        CREATE TABLE InstalledApplications (Id INTEGER PRIMARY KEY AUTOINCREMENT, CapturedAt TEXT NOT NULL, Name TEXT NOT NULL, Version TEXT, Publisher TEXT, SizeBytes INTEGER);
        CREATE TABLE GameProfiles (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Platform TEXT, InstallPath TEXT, Executable TEXT, LaunchUri TEXT, PowerPlanGuid TEXT, RaisePriority INTEGER NOT NULL DEFAULT 0, IsManual INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE BenchmarkResults (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Test TEXT NOT NULL, Methodology TEXT NOT NULL, Value REAL NOT NULL, Unit TEXT NOT NULL, Details TEXT);
        CREATE TABLE Alerts (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Kind TEXT NOT NULL, Severity TEXT NOT NULL, Message TEXT NOT NULL);
        CREATE TABLE ScheduledTasks (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Kind TEXT NOT NULL, Frequency TEXT NOT NULL, Time TEXT NOT NULL, Enabled INTEGER NOT NULL);
        CREATE TABLE UserSettings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
        CREATE TABLE AIConversations (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Role TEXT NOT NULL, Content TEXT NOT NULL, Provider TEXT);
        CREATE TABLE GeneratedReports (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL, Format TEXT NOT NULL, Path TEXT NOT NULL, Anonymized INTEGER NOT NULL);
        """,
        // 2 — edição Technician: clientes (dados pessoais cifrados) e atendimentos
        """
        CREATE TABLE Clients (Id INTEGER PRIMARY KEY AUTOINCREMENT, CreatedAt TEXT NOT NULL, NameEnc TEXT NOT NULL, ContactEnc TEXT, NotesEnc TEXT);
        CREATE TABLE ServiceVisits (Id INTEGER PRIMARY KEY AUTOINCREMENT, ClientId INTEGER NOT NULL REFERENCES Clients(Id) ON DELETE CASCADE, Timestamp TEXT NOT NULL,
            MachineName TEXT, MachineId TEXT, Summary TEXT, ScoreBefore INTEGER, ScoreAfter INTEGER, ReportPath TEXT);
        CREATE INDEX IX_ServiceVisits_Client ON ServiceVisits(ClientId);
        """,
    };

    private readonly IDataProtector? _protector;

    public PxDatabase(string? file = null, IDataProtector? protector = null)
    {
        _protector = protector;
        var path = file ?? AppPaths.DatabaseFile;
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Shared }.ToString();
        Migrate();
        SeedCatalog();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var pragma = c.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return c;
    }

    public int SchemaVersion
    {
        get
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(Version),0) FROM SchemaVersion";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    private void Migrate()
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "CREATE TABLE IF NOT EXISTS SchemaVersion (Version INTEGER NOT NULL, AppliedAt TEXT NOT NULL)");
            using var get = c.CreateCommand();
            get.CommandText = "SELECT COALESCE(MAX(Version),0) FROM SchemaVersion";
            var current = Convert.ToInt32(get.ExecuteScalar(), CultureInfo.InvariantCulture);
            for (var v = current; v < Migrations.Length; v++)
            {
                using var tx = c.BeginTransaction();
                using (var cmd = c.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = Migrations[v]; cmd.ExecuteNonQuery(); }
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO SchemaVersion (Version, AppliedAt) VALUES ($v, $t)";
                    cmd.Parameters.AddWithValue("$v", v + 1);
                    cmd.Parameters.AddWithValue("$t", Now());
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }
    }

    private void SeedCatalog()
    {
        using var c = Open();
        foreach (var a in ActionCatalog.All)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO OptimizationActions (Id, Name, RiskLevel, Reversible, Description) VALUES ($i,$n,$r,$v,$d)";
            cmd.Parameters.AddWithValue("$i", a.Id);
            cmd.Parameters.AddWithValue("$n", a.Name);
            cmd.Parameters.AddWithValue("$r", (int)a.Risk);
            cmd.Parameters.AddWithValue("$v", a.Reversible ? 1 : 0);
            cmd.Parameters.AddWithValue("$d", a.Description);
            cmd.ExecuteNonQuery();
        }
    }

    private static string Now() => DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
    private static string Iso(DateTime d) => d.ToString("o", CultureInfo.InvariantCulture);
    private static DateTime ParseDate(object o) => DateTime.Parse((string)o, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] p)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private long Insert(string sql, params (string, object?)[] p)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql + "; SELECT last_insert_rowid();";
            foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    // ---------- ISettingsStore ----------
    public string? Get(string key) => Query("SELECT Value FROM UserSettings WHERE Key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();
    public void Set(string key, string value) { lock (_lock) { using var c = Open(); Exec(c, "INSERT OR REPLACE INTO UserSettings (Key, Value) VALUES ($k,$v)", ("$k", key), ("$v", value)); } }
    public void Remove(string key) { lock (_lock) { using var c = Open(); Exec(c, "DELETE FROM UserSettings WHERE Key=$k", ("$k", key)); } }
    public IReadOnlyDictionary<string, string> All() => Query("SELECT Key, Value FROM UserSettings", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);

    // ---------- IHistoryStore ----------
    public void AddHistory(HistoryEntry e) => Insert("INSERT INTO OptimizationHistory (Timestamp, Category, Action, Details, Result, RiskLevel) VALUES ($t,$c,$a,$d,$r,$l)",
        ("$t", Iso(e.Timestamp == default ? DateTime.Now : e.Timestamp)), ("$c", e.Category), ("$a", e.Action), ("$d", e.Details), ("$r", e.Result), ("$l", (int)e.Risk));

    public IReadOnlyList<HistoryEntry> GetHistory(int limit = 500, string? category = null) =>
        Query("SELECT Id, Timestamp, Category, Action, Details, Result, RiskLevel FROM OptimizationHistory WHERE ($c IS NULL OR Category=$c) ORDER BY Id DESC LIMIT $l",
            r => new HistoryEntry { Id = r.GetInt64(0), Timestamp = ParseDate(r.GetString(1)), Category = r.GetString(2), Action = r.GetString(3), Details = r.IsDBNull(4) ? "" : r.GetString(4), Result = r.IsDBNull(5) ? "" : r.GetString(5), Risk = (RiskLevel)r.GetInt32(6) },
            ("$c", category), ("$l", limit));

    public long SaveScan(ScanResult s)
    {
        var id = Insert("INSERT INTO ScanResults (StartedAt, FinishedAt, Mode, HealthScore, IssueCount, Json) VALUES ($s,$f,$m,$h,$n,$j)",
            ("$s", Iso(s.StartedAt)), ("$f", Iso(s.FinishedAt)), ("$m", s.Mode.ToString()), ("$h", s.Health.Score), ("$n", s.Issues.Count), ("$j", JsonSerializer.Serialize(s, Json)));
        foreach (var i in s.Issues)
            Insert("INSERT INTO DetectedIssues (ScanId, IssueKey, Title, Severity, Category, Json) VALUES ($s,$k,$t,$v,$c,$j)",
                ("$s", id), ("$k", i.Key), ("$t", i.Title), ("$v", i.Severity.ToString()), ("$c", i.Category), ("$j", JsonSerializer.Serialize(i, Json)));
        return id;
    }

    public IReadOnlyList<ScanResult> GetScans(int limit = 20) =>
        Query("SELECT Id, Json FROM ScanResults ORDER BY Id DESC LIMIT $l", r =>
        {
            var s = JsonSerializer.Deserialize<ScanResult>(r.GetString(1)) ?? new ScanResult();
            s.Id = r.GetInt64(0);
            return s;
        }, ("$l", limit));

    public void AddAlert(AlertRecord a) => Insert("INSERT INTO Alerts (Timestamp, Kind, Severity, Message) VALUES ($t,$k,$s,$m)",
        ("$t", Iso(a.Timestamp)), ("$k", a.Kind), ("$s", a.Severity.ToString()), ("$m", a.Message));

    public IReadOnlyList<AlertRecord> GetAlerts(int limit = 200) =>
        Query("SELECT Id, Timestamp, Kind, Severity, Message FROM Alerts ORDER BY Id DESC LIMIT $l",
            r => new AlertRecord { Id = r.GetInt64(0), Timestamp = ParseDate(r.GetString(1)), Kind = r.GetString(2), Severity = Enum.TryParse<Severity>(r.GetString(3), out var s) ? s : Severity.Informativo, Message = r.GetString(4) }, ("$l", limit));

    public void AddBenchmark(BenchmarkResult b) => Insert("INSERT INTO BenchmarkResults (Timestamp, Test, Methodology, Value, Unit, Details) VALUES ($t,$n,$m,$v,$u,$d)",
        ("$t", Iso(b.Timestamp)), ("$n", b.Test), ("$m", b.Methodology), ("$v", b.Value), ("$u", b.Unit), ("$d", b.Details));

    public IReadOnlyList<BenchmarkResult> GetBenchmarks(string? test = null, int limit = 200) =>
        Query("SELECT Id, Timestamp, Test, Methodology, Value, Unit, Details FROM BenchmarkResults WHERE ($n IS NULL OR Test=$n) ORDER BY Id DESC LIMIT $l",
            r => new BenchmarkResult { Id = r.GetInt64(0), Timestamp = ParseDate(r.GetString(1)), Test = r.GetString(2), Methodology = r.GetString(3), Value = r.GetDouble(4), Unit = r.GetString(5), Details = r.IsDBNull(6) ? "" : r.GetString(6) },
            ("$n", test), ("$l", limit));

    public void AddSensorReadings(DateTime ts, IEnumerable<(string Sensor, double Value)> readings)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            foreach (var (s, v) in readings)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO SensorReadings (Timestamp, Sensor, Value) VALUES ($t,$s,$v)";
                cmd.Parameters.AddWithValue("$t", Iso(ts));
                cmd.Parameters.AddWithValue("$s", s);
                cmd.Parameters.AddWithValue("$v", v);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public IReadOnlyList<(DateTime Time, double Value)> GetSensorHistory(string sensor, DateTime since) =>
        Query("SELECT Timestamp, Value FROM SensorReadings WHERE Sensor=$s AND Timestamp >= $t ORDER BY Timestamp",
            r => (ParseDate(r.GetString(0)), r.GetDouble(1)), ("$s", sensor), ("$t", Iso(since)));

    public void AddAiMessage(AiMessage m) => Insert("INSERT INTO AIConversations (Timestamp, Role, Content, Provider) VALUES ($t,$r,$c,$p)",
        ("$t", Iso(m.Timestamp)), ("$r", m.Role), ("$c", m.Content), ("$p", m.Provider));

    public IReadOnlyList<AiMessage> GetAiMessages(int limit = 100) =>
        Query("SELECT Timestamp, Role, Content, Provider FROM (SELECT * FROM AIConversations ORDER BY Id DESC LIMIT $l) ORDER BY Id",
            r => new AiMessage { Timestamp = ParseDate(r.GetString(0)), Role = r.GetString(1), Content = r.GetString(2), Provider = r.IsDBNull(3) ? "" : r.GetString(3) }, ("$l", limit));

    public void AddReport(string format, string path, bool anonymized) =>
        Insert("INSERT INTO GeneratedReports (Timestamp, Format, Path, Anonymized) VALUES ($t,$f,$p,$a)", ("$t", Now()), ("$f", format), ("$p", path), ("$a", anonymized ? 1 : 0));

    public void SaveSnapshot(SystemSnapshot s)
    {
        var id = Insert("INSERT INTO SystemSnapshots (CreatedAt, Json) VALUES ($t,$j)", ("$t", Iso(s.CollectedAt)), ("$j", JsonSerializer.Serialize(s, Json)));
        void Comp(string kind, string name, string details) => Insert("INSERT INTO HardwareComponents (SnapshotId, Kind, Name, Details) VALUES ($s,$k,$n,$d)", ("$s", id), ("$k", kind), ("$n", name), ("$d", details));
        Comp("CPU", s.Cpu.Name, $"{s.Cpu.Cores} núcleos / {s.Cpu.Threads} threads");
        foreach (var g in s.Gpus) Comp("GPU", g.Name, g.DriverVersion);
        Comp("RAM", Fmt.Bytes(s.Memory.TotalBytes), s.Memory.Type);
        Comp("Placa-mãe", s.Board.Product, s.Board.Manufacturer);
        foreach (var d in s.Disks) Comp("Disco", d.Model, $"{d.KindText} {Fmt.Bytes(d.SizeBytes)}");
    }

    public void SaveInstalledApps(IEnumerable<InstalledApp> apps)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var now = Now();
            foreach (var a in apps)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO InstalledApplications (CapturedAt, Name, Version, Publisher, SizeBytes) VALUES ($t,$n,$v,$p,$s)";
                cmd.Parameters.AddWithValue("$t", now);
                cmd.Parameters.AddWithValue("$n", a.Name);
                cmd.Parameters.AddWithValue("$v", a.Version);
                cmd.Parameters.AddWithValue("$p", a.Publisher);
                cmd.Parameters.AddWithValue("$s", (object?)a.SizeBytes ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public IReadOnlyList<GameEntry> GetGames() =>
        Query("SELECT Id, Name, Platform, InstallPath, Executable, LaunchUri, PowerPlanGuid, RaisePriority, IsManual FROM GameProfiles ORDER BY Name",
            r => new GameEntry
            {
                Id = r.GetInt64(0), Name = r.GetString(1), Platform = r.IsDBNull(2) ? "" : r.GetString(2), InstallPath = r.IsDBNull(3) ? "" : r.GetString(3),
                Executable = r.IsDBNull(4) ? "" : r.GetString(4), LaunchUri = r.IsDBNull(5) ? "" : r.GetString(5), PowerPlanGuid = r.IsDBNull(6) ? "" : r.GetString(6),
                RaisePriority = r.GetInt32(7) == 1, IsManual = r.GetInt32(8) == 1
            });

    public long SaveGame(GameEntry g)
    {
        if (g.Id > 0)
        {
            lock (_lock)
            {
                using var c = Open();
                Exec(c, "UPDATE GameProfiles SET Name=$n, Platform=$p, InstallPath=$i, Executable=$e, LaunchUri=$u, PowerPlanGuid=$g, RaisePriority=$r, IsManual=$m WHERE Id=$id",
                    ("$n", g.Name), ("$p", g.Platform), ("$i", g.InstallPath), ("$e", g.Executable), ("$u", g.LaunchUri), ("$g", g.PowerPlanGuid), ("$r", g.RaisePriority ? 1 : 0), ("$m", g.IsManual ? 1 : 0), ("$id", g.Id));
            }
            return g.Id;
        }
        return Insert("INSERT INTO GameProfiles (Name, Platform, InstallPath, Executable, LaunchUri, PowerPlanGuid, RaisePriority, IsManual) VALUES ($n,$p,$i,$e,$u,$g,$r,$m)",
            ("$n", g.Name), ("$p", g.Platform), ("$i", g.InstallPath), ("$e", g.Executable), ("$u", g.LaunchUri), ("$g", g.PowerPlanGuid), ("$r", g.RaisePriority ? 1 : 0), ("$m", g.IsManual ? 1 : 0));
    }

    public void DeleteGame(long id) { lock (_lock) { using var c = Open(); Exec(c, "DELETE FROM GameProfiles WHERE Id=$i", ("$i", id)); } }

    public void ApplyRetention(int days)
    {
        var cut = Iso(DateTime.Now.AddDays(-days));
        var auditCut = Iso(DateTime.Now.AddDays(-Math.Max(days, 365)));
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "DELETE FROM SensorReadings WHERE Timestamp < $t", ("$t", cut));
            Exec(c, "DELETE FROM Alerts WHERE Timestamp < $t", ("$t", cut));
            Exec(c, "DELETE FROM AIConversations WHERE Timestamp < $t", ("$t", cut));
            Exec(c, "DELETE FROM SystemSnapshots WHERE CreatedAt < $t", ("$t", cut));
            Exec(c, "DELETE FROM HardwareComponents WHERE SnapshotId NOT IN (SELECT Id FROM SystemSnapshots)");
            Exec(c, "DELETE FROM InstalledApplications WHERE CapturedAt < $t", ("$t", cut));
            Exec(c, "DELETE FROM DetectedIssues WHERE ScanId IN (SELECT Id FROM ScanResults WHERE StartedAt < $t)", ("$t", auditCut));
            Exec(c, "DELETE FROM ScanResults WHERE StartedAt < $t", ("$t", auditCut));
            // Histórico de alterações e registros de recuperação são mantidos por no mínimo 365 dias (auditoria).
            Exec(c, "DELETE FROM OptimizationHistory WHERE Timestamp < $t", ("$t", auditCut));
        }
    }

    public string ExportAllAsJson()
    {
        var data = new Dictionary<string, object>
        {
            ["exportadoEm"] = Now(),
            ["configuracoes"] = All().Where(k => !k.Key.StartsWith("secret:", StringComparison.Ordinal)).ToDictionary(k => k.Key, k => k.Value),
            ["historico"] = GetHistory(100000),
            ["analises"] = GetScans(1000),
            ["alertas"] = GetAlerts(100000),
            ["benchmarks"] = GetBenchmarks(null, 100000),
            ["recuperacao"] = GetRecords(100000),
            ["jogos"] = GetGames(),
            ["conversasIA"] = GetAiMessages(100000),
        };
        if (_protector != null) { data["clientes"] = GetClients(); data["atendimentos"] = GetVisits(); }
        return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public void DeleteAllData()
    {
        lock (_lock)
        {
            using var c = Open();
            foreach (var t in new[] { "ServiceVisits", "Clients", "SystemSnapshots", "HardwareComponents", "SensorReadings", "ScanResults", "DetectedIssues", "OptimizationHistory", "RecoveryRecords", "InstalledApplications", "GameProfiles", "BenchmarkResults", "Alerts", "ScheduledTasks", "UserSettings", "AIConversations", "GeneratedReports" })
                Exec(c, $"DELETE FROM {t}");
            Exec(c, "VACUUM");
        }
    }

    // ---------- IClientStore (edição Technician) ----------
    private IDataProtector P => _protector ?? throw new InvalidOperationException("Proteção de dados não configurada: clientes não podem ser gravados sem cifragem.");

    public long SaveClient(ClientRecord c)
    {
        if (string.IsNullOrWhiteSpace(c.Name)) throw new ArgumentException("Nome do cliente obrigatório.");
        if (c.Id > 0)
        {
            lock (_lock)
            {
                using var conn = Open();
                Exec(conn, "UPDATE Clients SET NameEnc=$n, ContactEnc=$c, NotesEnc=$o WHERE Id=$i", ("$n", P.Protect(c.Name.Trim())), ("$c", P.Protect(c.Contact ?? "")), ("$o", P.Protect(c.Notes ?? "")), ("$i", c.Id));
            }
            return c.Id;
        }
        return Insert("INSERT INTO Clients (CreatedAt, NameEnc, ContactEnc, NotesEnc) VALUES ($t,$n,$c,$o)",
            ("$t", Iso(c.CreatedAt)), ("$n", P.Protect(c.Name.Trim())), ("$c", P.Protect(c.Contact ?? "")), ("$o", P.Protect(c.Notes ?? "")));
    }

    public IReadOnlyList<ClientRecord> GetClients() =>
        Query("SELECT c.Id, c.CreatedAt, c.NameEnc, c.ContactEnc, c.NotesEnc, (SELECT COUNT(*) FROM ServiceVisits v WHERE v.ClientId=c.Id) FROM Clients c",
            r => new ClientRecord
            {
                Id = r.GetInt64(0), CreatedAt = ParseDate(r.GetString(1)),
                Name = P.Unprotect(r.GetString(2)) ?? "(não foi possível decifrar — outro usuário do Windows?)",
                Contact = r.IsDBNull(3) ? "" : P.Unprotect(r.GetString(3)) ?? "", Notes = r.IsDBNull(4) ? "" : P.Unprotect(r.GetString(4)) ?? "",
                VisitCount = r.GetInt32(5),
            }).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public void DeleteClient(long id)
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "DELETE FROM ServiceVisits WHERE ClientId=$i", ("$i", id));
            Exec(c, "DELETE FROM Clients WHERE Id=$i", ("$i", id));
        }
    }

    public long AddVisit(ServiceVisit v) => Insert("INSERT INTO ServiceVisits (ClientId, Timestamp, MachineName, MachineId, Summary, ScoreBefore, ScoreAfter, ReportPath) VALUES ($c,$t,$m,$i,$s,$b,$a,$r)",
        ("$c", v.ClientId), ("$t", Iso(v.Timestamp)), ("$m", v.MachineName), ("$i", v.MachineId), ("$s", v.Summary), ("$b", v.ScoreBefore), ("$a", v.ScoreAfter), ("$r", v.ReportPath));

    public IReadOnlyList<ServiceVisit> GetVisits(long? clientId = null) =>
        Query("SELECT Id, ClientId, Timestamp, MachineName, MachineId, Summary, ScoreBefore, ScoreAfter, ReportPath FROM ServiceVisits WHERE ($c IS NULL OR ClientId=$c) ORDER BY Timestamp DESC",
            r => new ServiceVisit
            {
                Id = r.GetInt64(0), ClientId = r.GetInt64(1), Timestamp = ParseDate(r.GetString(2)), MachineName = r.IsDBNull(3) ? "" : r.GetString(3),
                MachineId = r.IsDBNull(4) ? "" : r.GetString(4), Summary = r.IsDBNull(5) ? "" : r.GetString(5),
                ScoreBefore = r.IsDBNull(6) ? null : r.GetInt32(6), ScoreAfter = r.IsDBNull(7) ? null : r.GetInt32(7), ReportPath = r.IsDBNull(8) ? "" : r.GetString(8),
            }, ("$c", clientId));

    // ---------- IRecoveryStore ----------
    public long Record(RecoveryRecord r) => Insert("INSERT INTO RecoveryRecords (CreatedAt, ActionId, Target, OriginalValue, NewValue, Reversible, Notes) VALUES ($c,$a,$t,$o,$n,$r,$x)",
        ("$c", Iso(r.CreatedAt == default ? DateTime.Now : r.CreatedAt)), ("$a", r.ActionId), ("$t", r.Target), ("$o", r.OriginalValue), ("$n", r.NewValue), ("$r", r.Reversible ? 1 : 0), ("$x", r.Notes));

    public IReadOnlyList<RecoveryRecord> GetRecords(int limit = 500) =>
        Query("SELECT Id, CreatedAt, ActionId, Target, OriginalValue, NewValue, Reversible, RestoredAt, Notes FROM RecoveryRecords ORDER BY Id DESC LIMIT $l",
            r => new RecoveryRecord
            {
                Id = r.GetInt64(0), CreatedAt = ParseDate(r.GetString(1)), ActionId = r.GetString(2), Target = r.GetString(3),
                OriginalValue = r.IsDBNull(4) ? "" : r.GetString(4), NewValue = r.IsDBNull(5) ? "" : r.GetString(5), Reversible = r.GetInt32(6) == 1,
                RestoredAt = r.IsDBNull(7) ? null : ParseDate(r.GetString(7)), Notes = r.IsDBNull(8) ? "" : r.GetString(8)
            }, ("$l", limit));

    public void MarkRestored(long id, string notes)
    {
        lock (_lock) { using var c = Open(); Exec(c, "UPDATE RecoveryRecords SET RestoredAt=$t, Notes=COALESCE(Notes,'') || $n WHERE Id=$i", ("$t", Now()), ("$n", " " + notes), ("$i", id)); }
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
