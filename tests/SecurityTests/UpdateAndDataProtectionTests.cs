using System.Net;
using System.Security.Cryptography;
using System.Text;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Infrastructure;

namespace PXOptimize.SecurityTests;

public class UpdateTests
{
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static string Pub => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    private static UpdateManifest Signed(string version = "99.0.0", string url = "https://exemplo.com/setup.exe", string sha = "")
    {
        var m = new UpdateManifest { Version = version, Url = url, Sha256 = sha.Length > 0 ? sha : new string('a', 64) };
        m.Signature = UpdateVerifier.Sign(m, Key);
        return m;
    }

    [Fact]
    public void EmbeddedPublisherKey_IsAValidP256Key()
    {
        using var k = ECDsa.Create();
        k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateVerifier.PublisherPublicKey), out _);
        Assert.Equal(256, k.KeySize);
    }

    [Fact] public void ValidManifest_Passes() => Assert.Null(UpdateVerifier.Validate(Signed(), Pub));

    [Fact]
    public void ChangedUrl_BreaksSignature()
    {
        var m = Signed();
        m.Url = "https://atacante.example/malware.exe";
        Assert.NotNull(UpdateVerifier.Validate(m, Pub));
    }

    [Fact]
    public void HttpUrl_IsRejected() => Assert.NotNull(UpdateVerifier.Validate(Signed(url: "http://exemplo.com/setup.exe"), Pub));

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _f;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> f) => _f = f;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(_f(r));
    }

    [Fact]
    public async Task Download_WithWrongHash_IsDiscarded()
    {
        var payload = Encoding.UTF8.GetBytes("instalador falso");
        var m = Signed(sha: new string('b', 64)); // hash assinado não confere com o conteúdo
        var svc = new UpdateService(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) })), Pub);
        var (path, msg) = await svc.DownloadAsync(m, null);
        Assert.Null(path);
        Assert.Contains("não confere", msg);
    }

    [Fact]
    public async Task Download_WithCorrectHash_IsAccepted()
    {
        var payload = Encoding.UTF8.GetBytes("instalador legítimo de teste");
        var m = Signed(version: "98.0.0", sha: Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
        var svc = new UpdateService(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) })), Pub);
        var (path, _) = await svc.DownloadAsync(m, null);
        Assert.NotNull(path);
        Assert.Equal(payload, File.ReadAllBytes(path!));
        File.Delete(path!);
    }

    [Fact]
    public async Task Check_RejectsNonHttpsManifestUrl()
    {
        var (m, msg) = await new UpdateService(new HttpClient(), Pub).CheckAsync("http://exemplo.com/update.json");
        Assert.Null(m);
        Assert.Contains("HTTPS", msg);
    }
}

public class ClientDataProtectionTests
{
    [Fact]
    public void ClientPersonalData_IsEncryptedAtRest()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pxcli-{Guid.NewGuid():N}.db");
        try
        {
            var db = new PxDatabase(file, new DpapiDataProtector());
            var id = db.SaveClient(new ClientRecord { Name = "Maria Exemplo", Contact = "maria@exemplo.com", Notes = "Notebook lento" });
            db.AddVisit(new ServiceVisit { ClientId = id, MachineName = "PC-TESTE", MachineId = "1111-2222", Summary = "Limpeza", ScoreBefore = 60, ScoreAfter = 85 });
            var c = db.GetClients().Single();
            Assert.Equal("Maria Exemplo", c.Name);
            Assert.Equal(1, c.VisitCount);
            Assert.Equal(85, db.GetVisits(id).Single().ScoreAfter);
            db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var raw = Encoding.UTF8.GetString(File.ReadAllBytes(file)) + (File.Exists(file + "-wal") ? Encoding.UTF8.GetString(File.ReadAllBytes(file + "-wal")) : "");
            Assert.DoesNotContain("Maria Exemplo", raw);
            Assert.DoesNotContain("maria@exemplo.com", raw);

            var db2 = new PxDatabase(file, new DpapiDataProtector());
            db2.DeleteClient(id);
            Assert.Empty(db2.GetClients());
            Assert.Empty(db2.GetVisits(id));
            db2.Dispose();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var f in new[] { file, file + "-wal", file + "-shm" }) try { File.Delete(f); } catch { } }
    }

    [Fact]
    public void ClientsWithoutProtector_AreRefused()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pxcli-{Guid.NewGuid():N}.db");
        try
        {
            var db = new PxDatabase(file);
            Assert.Throws<InvalidOperationException>(() => db.SaveClient(new ClientRecord { Name = "x" }));
            Assert.Equal(PxDatabase.Migrations.Length, db.SchemaVersion);
            db.Dispose();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { File.Delete(file); } catch { } }
    }

    [Fact]
    public void Protector_RejectsUnknownFormat() => Assert.Null(new DpapiDataProtector().Unprotect("texto-em-claro"));
}

public class ReportBrandingTests
{
    [Fact]
    public void Logo_IsEmbeddedOnlyWhenValid()
    {
        var png = Path.Combine(Path.GetTempPath(), $"logo-{Guid.NewGuid():N}.png");
        var txt = Path.ChangeExtension(png, ".txt");
        File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        File.WriteAllText(txt, "x");
        try
        {
            Assert.StartsWith("data:image/png;base64,", Reporting.ReportData.LogoDataUri(png));
            Assert.Null(Reporting.ReportData.LogoDataUri(txt));
            Assert.Null(Reporting.ReportData.LogoDataUri(@"C:\nao\existe.png"));
        }
        finally { File.Delete(png); File.Delete(txt); }
    }
}
