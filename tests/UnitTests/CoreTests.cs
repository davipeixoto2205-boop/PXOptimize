using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Gaming;
using PXOptimize.Optimization;

namespace PXOptimize.UnitTests;

public class HealthScoreTests
{
    [Fact]
    public void AllGood_IsExcellent()
    {
        var s = HealthScoreCalculator.Calculate(new HealthInputs
        {
            SystemDriveFreePercent = 40, WorstDiskHealth = "Healthy", RamPercent = 40, CpuPercent = 10, DefenderRealtime = true,
            FirewallAllOn = true, UacEnabled = true, CriticalEventsLast7Days = 0, DevicesWithErrors = 0, MaxTemperatureC = 60,
        });
        Assert.Equal(100, s.Score);
        Assert.Equal(HealthClass.Excelente, s.Class);
    }

    [Fact]
    public void NotEvaluatedFactors_DoNotReduceScore()
    {
        var s = HealthScoreCalculator.Calculate(new HealthInputs { SystemDriveFreePercent = 50 });
        Assert.Equal(100, s.Score);
        Assert.Contains(s.Factors, f => !f.Evaluated);
    }

    [Fact]
    public void UnhealthyDisk_AndLowSpace_ReduceScoreTransparently()
    {
        var s = HealthScoreCalculator.Calculate(new HealthInputs { SystemDriveFreePercent = 3, WorstDiskHealth = "Unhealthy" });
        Assert.Equal(0, s.Score);
        Assert.Equal(HealthClass.Critico, s.Class);
        Assert.All(s.Factors.Where(f => f.Evaluated), f => Assert.False(string.IsNullOrWhiteSpace(f.Explanation)));
    }

    [Theory]
    [InlineData(100, HealthClass.Excelente)] [InlineData(90, HealthClass.Excelente)] [InlineData(89, HealthClass.Bom)] [InlineData(75, HealthClass.Bom)]
    [InlineData(74, HealthClass.Atencao)] [InlineData(50, HealthClass.Atencao)] [InlineData(49, HealthClass.Ruim)] [InlineData(25, HealthClass.Ruim)]
    [InlineData(24, HealthClass.Critico)] [InlineData(0, HealthClass.Critico)]
    public void Classification_MatchesSpecification(int score, HealthClass expected) => Assert.Equal(expected, HealthScore.Classify(score));

    [Fact]
    public void ThirdPartyAntivirus_CountsAsProtection()
    {
        var s = HealthScoreCalculator.Calculate(new HealthInputs { DefenderRealtime = false, ThirdPartyAvActive = true });
        Assert.Equal(100, s.Score);
    }
}

public class StartupApprovedTests
{
    [Fact] public void Null_IsEnabled() => Assert.True(StartupManager.ParseApproved(null));
    [Fact] public void Byte02_IsEnabled() => Assert.True(StartupManager.ParseApproved(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
    [Fact] public void Byte03_IsDisabled() => Assert.False(StartupManager.ParseApproved(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }));
    [Fact] public void Byte07_IsDisabled() => Assert.False(StartupManager.ParseApproved(new byte[] { 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));

    [Fact]
    public void Build_RoundTrips()
    {
        Assert.True(StartupManager.ParseApproved(StartupManager.BuildApproved(true)));
        var off = StartupManager.BuildApproved(false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.False(StartupManager.ParseApproved(off));
        Assert.Equal(12, off.Length);
        Assert.NotEqual(0L, BitConverter.ToInt64(off, 4));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --min", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe /background", "C:\\Tools\\tool.exe")]
    [InlineData("", "")]
    public void ExtractExe(string cmd, string expected) => Assert.Equal(expected, StartupManager.ExtractExe(cmd));

    [Fact]
    public void Recommendation_KeepsSecuritySoftware()
    {
        var e = new StartupEntry { Name = "SecurityHealth", Path = @"C:\Windows\System32\SecurityHealthSystray.exe", Publisher = "Microsoft Corporation" };
        Assert.StartsWith("Recomendado manter", StartupManager.Recommend(e));
    }

    [Fact]
    public void Recommendation_FlagsOrphans()
    {
        var e = new StartupEntry { Name = "Old", Path = @"C:\nao\existe.exe", Publisher = "Arquivo não encontrado" };
        Assert.Contains("não existe", StartupManager.Recommend(e));
    }
}

public class ServiceCatalogTests
{
    [Theory]
    [InlineData("WinDefend")] [InlineData("mpssvc")] [InlineData("wuauserv")] [InlineData("VSS")] [InlineData("RpcSs")] [InlineData("BFE")]
    public void CriticalServices_AreProtected(string name) => Assert.True(ServiceCatalog.IsProtected(name));

    [Fact]
    public void PerUserServiceSuffix_IsHandled() => Assert.True(ServiceCatalog.IsProtected("CDPUserSvc_1a2b3") == ServiceCatalog.IsProtected("CDPUserSvc"));

    [Fact]
    public void ThirdPartyService_IsClassified()
    {
        var (cat, _) = ServiceCatalog.Classify("SomeVendorUpdater", "Some Vendor Updater", "Some Vendor Inc.");
        Assert.Equal("Terceiros", cat);
    }

    [Fact]
    public void SecurityService_IsClassified() => Assert.Equal("Segurança", ServiceCatalog.Classify("WinDefend", "Microsoft Defender", "Microsoft Corporation").Category);
}

public class GamingTests
{
    private const string Acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"570\"\n\t\"name\"\t\t\"Dota 2\"\n\t\"installdir\"\t\t\"dota 2 beta\"\n\t\"SizeOnDisk\"\t\t\"123456\"\n}";

    [Fact]
    public void Vdf_ParsesValues()
    {
        Assert.Equal("Dota 2", GameLibrary.VdfValues(Acf, "name").Single());
        Assert.Equal("570", GameLibrary.VdfValues(Acf, "appid").Single());
        Assert.Equal("dota 2 beta", GameLibrary.VdfValues(Acf, "installdir").Single());
    }

    [Fact]
    public void Vdf_LibraryPaths_WithEscapedBackslashes()
    {
        var vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal(@"D:\\SteamLibrary", GameLibrary.VdfValues(vdf, "path").Single());
    }

    private static SystemSnapshot Snap() => new()
    {
        Cpu = new CpuInfo { Cores = 6, Name = "CPU teste" },
        Memory = new MemoryInfo { TotalBytes = 16L * 1024 * 1024 * 1024 },
        Gpus = { new GpuInfo { Name = "GPU teste", VramBytes = 8L * 1024 * 1024 * 1024 } },
    };

    [Fact]
    public void Requirements_Compatible()
    {
        var (v, _) = RequirementsChecker.Check(Snap(), new GameRequirements { MinCores = 4, MinRamGb = 8, MinVramGb = 4, MinStorageGb = 50, RecCores = 6, RecRamGb = 16, RecVramGb = 8 }, 100L * 1024 * 1024 * 1024);
        Assert.Equal("Compatível", v);
    }

    [Fact]
    public void Requirements_Partial()
    {
        var (v, _) = RequirementsChecker.Check(Snap(), new GameRequirements { MinCores = 4, MinRamGb = 32 }, 100L * 1024 * 1024 * 1024);
        Assert.Equal("Compatibilidade parcial", v);
    }

    [Fact]
    public void Requirements_InsufficientInformation()
    {
        var (v, _) = RequirementsChecker.Check(Snap(), new GameRequirements(), 0);
        Assert.Equal("Informações insuficientes", v);
    }
}

public class FormattingTests
{
    [Theory]
    [InlineData(0, "0 B")] [InlineData(1023, "1023 B")] [InlineData(1024, "1 KB")] [InlineData(1536, "1,5 KB")] [InlineData(1073741824, "1 GB")]
    public void Bytes(long value, string expected) => Assert.Equal(expected, Fmt.Bytes(value));

    [Fact] public void NA_ReturnsPlaceholder() => Assert.Equal("Não disponível", NA.Or("  "));

    [Fact]
    public void Anonymizer_RemovesUserAndMachineAndMac()
    {
        var user = Environment.UserName; var machine = Environment.MachineName;
        var text = $@"C:\Users\{user}\Desktop {machine} AA:BB:CC:DD:EE:FF";
        var a = Anonymizer.Apply(text);
        if (user.Length >= 3) Assert.DoesNotContain(user, a, StringComparison.OrdinalIgnoreCase);
        if (machine.Length >= 3) Assert.DoesNotContain(machine, a, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<MAC>", a);
    }

    [Fact]
    public void PsLiteral_EscapesQuotes() => Assert.Equal("'a''b'", ProcessRunner.PsLiteral("a'b"));
}

public class PriorityTextTests
{
    [Theory]
    [InlineData(4, "Ociosa")] [InlineData(6, "Abaixo do normal")] [InlineData(8, "Normal")] [InlineData(9, "Normal")] [InlineData(11, "Acima do normal")] [InlineData(13, "Alta")] [InlineData(24, "Tempo real")]
    public void Maps(int basePriority, string text) => Assert.Equal(text, new ProcessEntry { BasePriority = basePriority }.PriorityText);
}

public class UpgradeAdvisorTests
{
    [Fact]
    public void HddSystemDisk_RecommendsSsd()
    {
        var s = new SystemSnapshot { Memory = new MemoryInfo { TotalBytes = 16L << 30 }, Cpu = new CpuInfo { Cores = 8 }, Disks = { new PhysicalDiskInfo { Media = DiskMediaKind.HDD } } };
        var advice = PXOptimize.Diagnostics.UpgradeAdvisor.Analyze(s, Array.Empty<MetricsSample>(), "Uso cotidiano", null);
        Assert.Contains(advice, a => a.Component.Contains("SSD"));
    }

    [Fact]
    public void NoGenericBottleneckPercentages()
    {
        var s = new SystemSnapshot { Memory = new MemoryInfo { TotalBytes = 4L << 30 }, Cpu = new CpuInfo { Cores = 2 } };
        var advice = PXOptimize.Diagnostics.UpgradeAdvisor.Analyze(s, Array.Empty<MetricsSample>(), "Jogos", 3000m);
        Assert.DoesNotContain(advice, a => a.Justification.Contains("% de gargalo"));
        Assert.Contains(advice, a => a.Component == "Memória RAM");
    }
}
