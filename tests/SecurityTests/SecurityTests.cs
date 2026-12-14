using PXOptimize.Cleaner;
using PXOptimize.Core;

namespace PXOptimize.SecurityTests;

/// <summary>Testes de segurança: lista de operações permitidas, validação de parâmetros, caminhos e catálogo de ações da IA.</summary>
public class PrivilegedCommandTests
{
    [Fact]
    public void UnknownOperation_IsRejected() => Assert.NotNull(PrivilegedCommand.Create("powershell-run", ("script", "Remove-Item C:\\")).Validate());

    [Theory]
    [InlineData("svc & del C:\\Windows")]
    [InlineData("svc\"; rm -rf")]
    [InlineData("svc|calc")]
    [InlineData("svc`n")]
    [InlineData("")]
    public void ServiceName_InjectionIsRejected(string name) =>
        Assert.NotNull(PrivilegedCommand.Create("service-set-start", ("name", name), ("mode", "Manual")).Validate());

    [Theory]
    [InlineData("WinDefend")] [InlineData("mpssvc")] [InlineData("wuauserv")] [InlineData("VSS")]
    public void ProtectedServices_CannotBeDisabledOrStopped(string name)
    {
        Assert.NotNull(PrivilegedCommand.Create("service-set-start", ("name", name), ("mode", "Disabled")).Validate());
        Assert.NotNull(PrivilegedCommand.Create("service-stop", ("name", name)).Validate());
    }

    [Fact]
    public void ProtectedService_CanBeSetToAutomatic() =>
        Assert.Null(PrivilegedCommand.Create("service-set-start", ("name", "wuauserv"), ("mode", "Manual")).Validate());

    [Theory]
    [InlineData("auto")] [InlineData("boot")] [InlineData("Disabled; sc delete x")]
    public void InvalidStartMode_IsRejected(string mode) =>
        Assert.NotNull(PrivilegedCommand.Create("service-set-start", ("name", "Spooler"), ("mode", mode)).Validate());

    [Theory]
    [InlineData("C")] [InlineData("C:\\")] [InlineData("C: /x")] [InlineData("CC:")] [InlineData("..")]
    public void DriveLetter_IsStrict(string drive) => Assert.NotNull(PrivilegedCommand.Create("chkdsk-scan", ("drive", drive)).Validate());

    [Fact] public void DriveLetter_Valid() => Assert.Null(PrivilegedCommand.Create("defrag-optimize", ("drive", "D:")).Validate());

    [Theory]
    [InlineData("C:\\Windows\\System32\\drivers")]
    [InlineData("relative\\path")]
    [InlineData("C:\\Users\\x\\..\\..\\Windows")]
    [InlineData("C:\\")]
    public void DriverExport_Destination_IsValidated(string dest) => Assert.NotNull(PrivilegedCommand.Create("driver-export", ("destination", dest)).Validate());

    [Fact]
    public void RestorePointDescription_RejectsSpecialCharacters() =>
        Assert.NotNull(PrivilegedCommand.Create("create-restore-point", ("description", "x\"; Remove-Item")).Validate());

    [Fact]
    public void StartupApproved_RejectsPathTraversal() =>
        Assert.NotNull(PrivilegedCommand.Create("startup-approved-set", ("subkey", "..\\Run"), ("name", "x"), ("enabled", "true")).Validate());

    [Fact]
    public void Serialization_RoundTrip_PreservesValidation()
    {
        var c = PrivilegedCommand.Create("service-start", ("name", "Spooler"));
        var back = PrivilegedCommand.FromBase64(c.ToBase64());
        Assert.NotNull(back);
        Assert.Equal("service-start", back!.Operation);
        Assert.Null(back.Validate());
        Assert.Null(PrivilegedCommand.FromBase64("isto não é base64"));
    }
}

public class PathGuardTests
{
    [Fact]
    public void TraversalOutOfRoot_IsBlocked()
    {
        var root = Path.Combine(Path.GetTempPath(), "pxroot");
        Assert.False(PathGuard.IsUnder(Path.Combine(root, "..", "outside.txt"), root));
        Assert.True(PathGuard.IsUnder(Path.Combine(root, "a", "b.txt"), root));
        Assert.False(PathGuard.IsUnder(root + "evil\\x.txt", root)); // prefixo parecido não conta
    }

    [Fact]
    public void PersonalFolders_AreNeverAutoCleaned()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(docs)) return;
        Assert.False(PathGuard.CanAutoClean(Path.Combine(docs, "relatorio.docx"), Path.GetPathRoot(docs)!));
    }

    [Theory]
    [InlineData(@"C:\Users\x\AppData\Local\Google\Chrome\User Data\Default\Cookies")]
    [InlineData(@"C:\Users\x\Saved Games\save.dat")]
    [InlineData(@"C:\Users\x\.ssh\id_rsa")]
    [InlineData(@"C:\Users\x\source\repos\proj\a.cs")]
    public void SensitivePaths_AreDetected(string path) => Assert.True(PathGuard.IsSensitive(path));

    [Fact]
    public void SystemFolders_CannotBeRecycled()
    {
        Assert.False(PathGuard.CanUserRecycle(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")));
        Assert.False(PathGuard.CanUserRecycle("C:\\"));
    }
}

public class ProcessGuardTests
{
    [Theory]
    [InlineData("csrss", 500)] [InlineData("lsass.exe", 600)] [InlineData("System", 4)] [InlineData("svchost", 1000)] [InlineData("anything", 0)]
    public void CriticalProcesses_AreProtected(string name, int pid) => Assert.True(ProcessGuard.IsCritical(name, pid));

    [Fact] public void OwnProcess_IsProtected() => Assert.True(ProcessGuard.IsCritical("testhost", Environment.ProcessId));
    [Fact] public void NormalApp_IsNotProtected() => Assert.False(ProcessGuard.IsCritical("notepad", 12345));
}

public class CleanupProtectionTests
{
    [Fact]
    public async Task Cleanup_NeverDeletesOutsideCategoryRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "pxsec-" + Guid.NewGuid().ToString("N"));
        var outside = Path.Combine(Path.GetTempPath(), "pxsec-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(outside, "manter");
            var inside = Path.Combine(root, "lixo.tmp");
            File.WriteAllText(inside, "apagar");
            var cat = new CleanupCategory { Id = "t", Name = "teste", Roots = { root } };
            // Item forjado apontando para fora da raiz deve ser ignorado na revalidação.
            var scan = new CategoryScan { Category = cat, Items = { new CleanupItem { Path = inside, Size = 6 }, new CleanupItem { Path = outside, Size = 6 } } };
            var rep = await new CleanupEngine().DeleteAsync(new[] { scan });
            Assert.False(File.Exists(inside));
            Assert.True(File.Exists(outside));
            Assert.Equal(1, rep.FilesSkipped);
        }
        finally { try { File.Delete(outside); Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void RecycleBin_RefusesSystemPaths() => Assert.False(RecycleBin.SendToRecycleBin(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));
}

public class AiCatalogTests
{
    [Fact] public void UnknownAction_IsNotInCatalog() => Assert.Null(ActionCatalog.Find("system.format-disk"));

    [Fact]
    public void Catalog_HasNoActionThatDisablesSecurity()
    {
        foreach (var a in ActionCatalog.All)
        {
            Assert.DoesNotContain("desativar defender", a.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("desativar firewall", a.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("update.disable", a.Id);
        }
    }

    [Fact]
    public void IrreversibleActions_AreMarkedCritical() =>
        Assert.All(ActionCatalog.All.Where(a => a.Id == "recyclebin.empty"), a => { Assert.False(a.Reversible); Assert.Equal(Domain.RiskLevel.Critica, a.Risk); });
}

public class SecretStoreTests
{
    [Fact]
    public void ApiKeys_AreNotStoredInPlainText()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pxsec-{Guid.NewGuid():N}.db");
        try
        {
            var db = new Infrastructure.PxDatabase(file);
            var secrets = new Infrastructure.DpapiSecretStore(db);
            secrets.SetSecret("openai", "sk-test-1234567890");
            Assert.Equal("sk-test-1234567890", secrets.GetSecret("openai"));
            var raw = db.Get("secret:openai")!;
            Assert.DoesNotContain("sk-test", raw);
            Assert.False(db.ExportAllAsJson().Contains("secret:"), "A exportação de dados não pode incluir segredos.");
            secrets.SetSecret("openai", null);
            Assert.Null(secrets.GetSecret("openai"));
            db.Dispose();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { File.Delete(file); } catch { } }
    }
}
