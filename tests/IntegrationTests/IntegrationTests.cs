using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Hardware;
using PXOptimize.Infrastructure;
using PXOptimize.Monitoring;
using PXOptimize.Reporting;

namespace PXOptimize.IntegrationTests;

public sealed class TempDb : IDisposable
{
    public string File { get; } = Path.Combine(Path.GetTempPath(), $"pxtest-{Guid.NewGuid():N}.db");
    public PxDatabase Db { get; }
    public TempDb() => Db = new PxDatabase(File);
    public void Dispose() { Db.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { System.IO.File.Delete(File); } catch { } }
}

public class DatabaseTests
{
    [Fact]
    public void Migrations_ApplyAndAreIdempotent()
    {
        using var t = new TempDb();
        Assert.Equal(PxDatabase.Migrations.Length, t.Db.SchemaVersion);
        var again = new PxDatabase(t.File); // reabrir não reaplica migrações
        Assert.Equal(PxDatabase.Migrations.Length, again.SchemaVersion);
    }

    [Fact]
    public void Settings_History_Recovery_RoundTrip()
    {
        using var t = new TempDb();
        var settings = new AppSettings(t.Db);
        settings.Theme = AppTheme.Claro;
        settings.AlertTempC = 85;
        Assert.Equal(AppTheme.Claro, new AppSettings(t.Db).Theme);
        Assert.Equal(85, new AppSettings(t.Db).AlertTempC);

        t.Db.AddHistory(new HistoryEntry { Category = "Teste", Action = "A", Details = "D", Result = "OK", Risk = RiskLevel.Reversivel });
        Assert.Single(t.Db.GetHistory(10, "Teste"));

        var id = t.Db.Record(new RecoveryRecord { ActionId = "power.plan", Target = "x", OriginalValue = "a", NewValue = "b", Reversible = true });
        var rec = t.Db.GetRecords().Single();
        Assert.Equal("a", rec.OriginalValue);
        t.Db.MarkRestored(id, "ok");
        Assert.NotNull(t.Db.GetRecords().Single().RestoredAt);

        settings.ResetDefaults();
        Assert.Equal(AppTheme.Escuro, settings.Theme);
    }

    [Fact]
    public void Scan_IsPersistedWithIssues()
    {
        using var t = new TempDb();
        var scan = new ScanResult { Mode = ScanMode.Rapida, StartedAt = DateTime.Now, FinishedAt = DateTime.Now, Health = new HealthScore { Score = 80, Class = HealthClass.Bom },
            Issues = { new DetectedIssue { Key = "k", Title = "Teste", Severity = Severity.Media, Evidence = { "e1" } } } };
        t.Db.SaveScan(scan);
        var back = t.Db.GetScans(1).Single();
        Assert.Equal(80, back.Health.Score);
        Assert.Equal("e1", back.Issues.Single().Evidence.Single());
    }

    [Fact]
    public void Retention_RemovesOldSensorReadings()
    {
        using var t = new TempDb();
        t.Db.AddSensorReadings(DateTime.Now.AddDays(-40), new[] { ("cpu", 10.0) });
        t.Db.AddSensorReadings(DateTime.Now, new[] { ("cpu", 20.0) });
        t.Db.ApplyRetention(30);
        var h = t.Db.GetSensorHistory("cpu", DateTime.Now.AddDays(-100));
        Assert.Single(h);
        Assert.Equal(20.0, h[0].Value);
    }

    [Fact]
    public void DeleteAllData_ClearsEverything()
    {
        using var t = new TempDb();
        t.Db.AddAlert(new AlertRecord { Timestamp = DateTime.Now, Kind = "x", Message = "m" });
        t.Db.Set("theme", "Claro");
        t.Db.DeleteAllData();
        Assert.Empty(t.Db.GetAlerts());
        Assert.Null(t.Db.Get("theme"));
    }
}

public class CleanerTests
{
    [Fact]
    public async Task Duplicates_AreFoundByContent_NotByName()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pxdup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var content = new byte[5000]; new Random(1).NextBytes(content);
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), content);
            File.WriteAllBytes(Path.Combine(dir, "nome-diferente.dat"), content);
            var other = (byte[])content.Clone(); other[^1] ^= 0xFF; // mesmo tamanho, conteúdo diferente
            File.WriteAllBytes(Path.Combine(dir, "a-copia.bin"), other);
            var dups = await FileFinders.DuplicatesAsync(dir, 1024, null, CancellationToken.None);
            Assert.Equal(2, dups.Count);
            Assert.Single(dups.Select(d => d.Group).Distinct());
            Assert.Single(dups, d => !d.Selected); // uma cópia sempre mantida desmarcada
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task CategoryScan_RespectsMinimumAge_AndExclusions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pxcat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var oldF = Path.Combine(dir, "velho.tmp"); File.WriteAllText(oldF, "x"); File.SetLastWriteTime(oldF, DateTime.Now.AddDays(-3));
            var newF = Path.Combine(dir, "novo.tmp"); File.WriteAllText(newF, "x");
            var excl = Path.Combine(dir, "manter.blend"); File.WriteAllText(excl, "x"); File.SetLastWriteTime(excl, DateTime.Now.AddDays(-3));
            using var t = new TempDb();
            var settings = new AppSettings(t.Db) { CleanupExclusions = ".blend" };
            var cat = new CleanupCategory { Id = "t", Roots = { dir }, MinAge = TimeSpan.FromHours(24) };
            var scan = (await new CleanupEngine(settings).ScanAsync(new[] { cat })).Single();
            Assert.Equal(new[] { oldF }, scan.Items.Select(i => i.Path).ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task FolderAnalysis_SumsByExtension()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pxana-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "sub", "a.mp4"), new byte[3000]);
            File.WriteAllBytes(Path.Combine(dir, "b.txt"), new byte[1000]);
            var (folders, exts, total) = await FileFinders.AnalyzeAsync(dir, CancellationToken.None);
            Assert.Equal(4000, total);
            Assert.Equal(3000, exts.First().Size);
            Assert.Equal(".mp4", exts.First().Extension);
            Assert.Contains(folders, f => f.Path.EndsWith("sub"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SystemCollectionTests
{
    [Fact]
    public void HardwareSnapshot_CollectsRealDataOrMarksUnavailable()
    {
        var s = new HardwareCollector().Collect();
        Assert.False(string.IsNullOrWhiteSpace(s.Os.Caption));
        Assert.True(s.Memory.TotalBytes > 0);
        Assert.NotEqual(NA.Text, s.Cpu.Name);
        Assert.True(s.Cpu.Threads is null or > 0);
        Assert.NotEmpty(s.Volumes);
        Assert.Contains(s.Volumes, v => v.IsSystem);
    }

    [Fact]
    public void Sampler_ProducesBoundedValues()
    {
        using var sampler = new MetricsSampler(new FileLogService());
        sampler.Sample();
        Thread.Sleep(500);
        var s = sampler.Sample();
        Assert.InRange(s.CpuPercent, 0, 100);
        Assert.InRange(s.RamPercent, 0.1, 100);
        Assert.True(s.RamTotalBytes > 0);
        Assert.True(s.CommitLimitBytes >= s.CommitUsedBytes);
        Assert.All(s.Temperatures, t => Assert.InRange(t.Celsius, 0, 150));
    }

    [Fact]
    public void ProcessMonitor_FindsCurrentProcess()
    {
        var mon = new ProcessMonitor();
        var list = mon.Snapshot(true);
        var me = list.FirstOrDefault(p => p.Pid == Environment.ProcessId);
        Assert.NotNull(me);
        Assert.True(me!.WorkingSetBytes > 0);
        Assert.True(me.IsCritical); // o próprio processo é protegido
        Assert.Contains(list, p => p.Pid == 4);
    }

    [Fact]
    public async Task Startup_ListIsReadable()
    {
        using var t = new TempDb();
        var m = new Optimization.StartupManager(t.Db, t.Db, new ElevationService(new FileLogService()));
        var list = await m.ListAsync(false);
        Assert.All(list, e => Assert.False(string.IsNullOrWhiteSpace(e.Name)));
    }

    [Fact]
    public void EventReader_ReturnsExplainedEvents()
    {
        var ev = EventReader.SystemProblems(30, 20);
        Assert.All(ev, e => Assert.True(e.EventId > 0));
    }
}

public class ReportTests
{
    [Theory]
    [InlineData("HTML")] [InlineData("PDF")] [InlineData("TXT")] [InlineData("CSV")] [InlineData("JSON")]
    public void AllFormats_AreGenerated(string format)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pxrep-" + Guid.NewGuid().ToString("N"));
        try
        {
            var data = new ReportData
            {
                Snapshot = new SystemSnapshot { Os = new OsInfo { ComputerName = Environment.MachineName, Caption = "Windows" } },
                Scan = new ScanResult { FinishedAt = DateTime.Now, Health = new HealthScore { Score = 77, Class = HealthClass.Bom }, Issues = { new DetectedIssue { Title = "Disco com pouco espaço", Severity = Severity.Media, Evidence = { "5% livre" } } } },
                Anonymize = true,
            };
            var path = ReportGenerator.Generate(data, format, dir);
            Assert.True(File.Exists(path));
            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 100);
            if (format == "PDF") Assert.StartsWith("%PDF-1.4", System.Text.Encoding.ASCII.GetString(bytes, 0, 8));
            else
            {
                var text = File.ReadAllText(path);
                if (Environment.MachineName.Length >= 3) Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
                if (format != "CSV") Assert.Contains("77", text);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
