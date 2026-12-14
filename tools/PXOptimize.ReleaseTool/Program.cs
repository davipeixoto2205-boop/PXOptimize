using System.Security.Cryptography;
using System.Text.Json;
using PXOptimize.Core;

// PXOptimize.ReleaseTool — uso do mantenedor que publica versões oficiais.
// A chave privada NUNCA deve ir para o repositório.
//
//   keygen   <pasta>      gera publisher-private.pem e publisher-public.txt
//   manifest --key <pem> --version 0.3.0 --url https://... --file <instalador.exe> [--notes "texto"] [--out update.json]
//
// Forks: gere sua própria chave e troque UpdateVerifier.PublisherPublicKey pelo conteúdo de publisher-public.txt.

static string Arg(string[] a, string name) { var i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : ""; }

if (args.Length == 0) { Console.WriteLine("Comandos: keygen <pasta> | manifest --key <pem> --version <v> --url <https> --file <exe> [--notes] [--out]"); return 1; }

switch (args[0])
{
    case "keygen":
    {
        var dir = args.Length > 1 ? args[1] : ".";
        Directory.CreateDirectory(dir);
        var priv = Path.Combine(dir, "publisher-private.pem");
        if (File.Exists(priv)) { Console.Error.WriteLine("Já existe uma chave privada nesta pasta. Não sobrescrevo."); return 2; }
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(priv, k.ExportPkcs8PrivateKeyPem());
        var pub = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
        File.WriteAllText(Path.Combine(dir, "publisher-public.txt"), pub);
        Console.WriteLine($"Chave privada: {priv} (guarde com backup seguro e fora do repositório)");
        Console.WriteLine($"Chave pública (coloque em UpdateVerifier.PublisherPublicKey):\n{pub}");
        return 0;
    }
    case "manifest":
    {
        using var k = ECDsa.Create();
        k.ImportFromPem(File.ReadAllText(Arg(args, "--key")));
        var m = new UpdateManifest
        {
            Version = Arg(args, "--version"), Url = Arg(args, "--url"), Notes = Arg(args, "--notes"),
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Arg(args, "--file")))).ToLowerInvariant(),
        };
        m.Signature = UpdateVerifier.Sign(m, k);
        var err = UpdateVerifier.Validate(m, Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
        if (err != null) { Console.Error.WriteLine(err); return 3; }
        var outFile = string.IsNullOrEmpty(Arg(args, "--out")) ? "update.json" : Arg(args, "--out");
        File.WriteAllText(outFile, JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine($"Manifesto assinado: {outFile}");
        return 0;
    }
}
Console.Error.WriteLine("Comando desconhecido.");
return 1;
