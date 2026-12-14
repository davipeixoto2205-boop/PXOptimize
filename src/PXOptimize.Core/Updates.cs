using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PXOptimize.Core;

/// <summary>Manifesto publicado pelo emissor. A assinatura cobre versão, URL e hash do instalador.</summary>
public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Signature { get; set; } = "";

    public string Canonical() => $"PXUPD1|{Version}|{Url}|{Sha256.ToLowerInvariant()}";
}

public static class UpdateVerifier
{
    /// <summary>Chave pública (ECDSA P-256) do mantenedor que assina as versões oficiais. Forks devem gerar a própria chave com PXOptimize.ReleaseTool.</summary>
    public const string PublisherPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEpknVajgJBNZBidEun+kHaIZQOivvLTPqPz7bA1P+62U11sJ5dWcbRdLYazJ/R977GwT+uv0PfYc1yY2epgTMpA==";

    public static string Sign(UpdateManifest m, ECDsa privateKey) =>
        Base64Url.Encode(privateKey.SignData(Encoding.UTF8.GetBytes(m.Canonical()), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    public static string? Validate(UpdateManifest m, string publicKeyBase64)
    {
        if (!System.Version.TryParse(m.Version, out _)) return "Versão inválida no manifesto.";
        if (!Uri.TryCreate(m.Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return "O instalador precisa ser baixado por HTTPS.";
        if (m.Sha256.Length != 64 || !m.Sha256.All(Uri.IsHexDigit)) return "Hash SHA-256 inválido no manifesto.";
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return key.VerifyData(Encoding.UTF8.GetBytes(m.Canonical()), Base64Url.Decode(m.Signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? null : "Assinatura do manifesto inválida: a atualização foi rejeitada.";
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return "Assinatura do manifesto ilegível."; }
    }
}

/// <summary>
/// Verificação e download de atualizações. Só aceita manifesto HTTPS assinado pelo emissor, confere o SHA-256 do arquivo
/// baixado e nunca instala sem confirmação do usuário (a instalação é feita pelo instalador oficial).
/// </summary>
public sealed class UpdateService
{
    private readonly HttpClient _http;
    private readonly string _publicKey;
    public UpdateService(HttpClient? http = null, string? publicKey = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _publicKey = publicKey ?? UpdateVerifier.PublisherPublicKey;
    }

    public static Version CurrentVersion => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);

    public async Task<(UpdateManifest? manifest, string message)> CheckAsync(string manifestUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return (null, "Configure uma URL HTTPS de manifesto em Configurações > Atualizações.");
        UpdateManifest? m;
        try { m = JsonSerializer.Deserialize<UpdateManifest>(await _http.GetStringAsync(u, ct), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { return (null, "Não foi possível consultar atualizações: " + ex.Message); }
        if (m == null) return (null, "Manifesto vazio.");
        var err = UpdateVerifier.Validate(m, _publicKey);
        if (err != null) return (null, err);
        return Version.Parse(m.Version) > CurrentVersion
            ? (m, $"Nova versão disponível: {m.Version} (atual {CurrentVersion.ToString(3)}).")
            : (null, $"Você já usa a versão mais recente ({CurrentVersion.ToString(3)}).");
    }

    public async Task<(string? path, string message)> DownloadAsync(UpdateManifest m, IProgress<string>? progress, CancellationToken ct = default)
    {
        var err = UpdateVerifier.Validate(m, _publicKey);
        if (err != null) return (null, err);
        var dir = Path.Combine(AppPaths.Root, "updates");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"PXOptimize-Setup-{m.Version}.exe");
        using (var resp = await _http.GetAsync(m.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(file);
            var buf = new byte[81920]; long total = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); total += n; if (total % (4 << 20) < n) progress?.Report($"Baixados {Fmt.Bytes(total)}…"); }
        }
        string hash;
        await using (var fs = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        if (!hash.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(file);
            return (null, "O arquivo baixado não confere com o hash assinado. Download descartado.");
        }
        return (file, "Instalador baixado e verificado (assinatura do manifesto e SHA-256).");
    }
}
