using System.Text.Json;
using System.Text.RegularExpressions;

namespace PXOptimize.Core;

/// <summary>
/// Comando para o processo privilegiado. Só operações desta lista são aceitas, e os parâmetros são validados
/// tanto no aplicativo quanto no worker (defesa em profundidade). Nada é repassado a um shell.
/// </summary>
public sealed class PrivilegedCommand
{
    public string Operation { get; set; } = "";
    public Dictionary<string, string> Args { get; set; } = new();

    public static readonly IReadOnlyDictionary<string, string> AllowedOperations = new Dictionary<string, string>
    {
        ["service-set-start"] = "Alterar tipo de inicialização de serviço",
        ["service-start"] = "Iniciar serviço",
        ["service-stop"] = "Parar serviço",
        ["sfc-scan"] = "Verificador de arquivos do sistema (SFC)",
        ["dism-checkhealth"] = "DISM CheckHealth",
        ["dism-scanhealth"] = "DISM ScanHealth",
        ["dism-restorehealth"] = "DISM RestoreHealth",
        ["dism-component-cleanup"] = "Limpeza de componentes do Windows (DISM)",
        ["chkdsk-scan"] = "Verificação de disco online (chkdsk /scan)",
        ["defrag-optimize"] = "Otimizar unidade (TRIM em SSD / desfragmentação em HDD)",
        ["create-restore-point"] = "Criar ponto de restauração",
        ["driver-export"] = "Backup de drivers de terceiros (pnputil)",
        ["startup-approved-set"] = "Ativar/desativar item de inicialização (todos os usuários)",
        ["clean-system-temp"] = "Limpar pasta Temp do Windows",
        ["network-renew-ip"] = "Renovar endereço IP",
        ["network-winsock-reset"] = "Restaurar Winsock e pilha TCP/IP",
        ["storage-reliability"] = "Ler contadores de confiabilidade dos discos (SMART)",
    };

    public static readonly string[] AllowedStartModes = { "Automatic", "AutomaticDelayed", "Manual", "Disabled" };

    private static readonly Regex ServiceNameRx = new(@"^[A-Za-z0-9_.\-@$ ]{1,256}$", RegexOptions.Compiled);
    private static readonly Regex DriveRx = new(@"^[A-Za-z]:$", RegexOptions.Compiled);
    private static readonly Regex SafeTextRx = new(@"^[\p{L}\p{N} _.,()\-]{1,64}$", RegexOptions.Compiled);

    public static PrivilegedCommand Create(string op, params (string Key, string Value)[] args)
    {
        var c = new PrivilegedCommand { Operation = op };
        foreach (var (k, v) in args) c.Args[k] = v;
        return c;
    }

    public string Arg(string key) => Args.TryGetValue(key, out var v) ? v : "";

    /// <summary>Valida o comando. Retorna null se válido ou a mensagem de erro.</summary>
    public string? Validate()
    {
        if (!AllowedOperations.ContainsKey(Operation)) return $"Operação não permitida: '{Operation}'.";
        switch (Operation)
        {
            case "service-set-start":
                if (!ServiceNameRx.IsMatch(Arg("name"))) return "Nome de serviço inválido.";
                if (!AllowedStartModes.Contains(Arg("mode"))) return "Tipo de inicialização inválido.";
                if (Arg("mode") == "Disabled" && ServiceCatalog.IsProtected(Arg("name")))
                    return "Este serviço é protegido e não pode ser desativado pelo PX Optimize.";
                break;
            case "service-start":
                if (!ServiceNameRx.IsMatch(Arg("name"))) return "Nome de serviço inválido.";
                break;
            case "service-stop":
                if (!ServiceNameRx.IsMatch(Arg("name"))) return "Nome de serviço inválido.";
                if (ServiceCatalog.IsProtected(Arg("name"))) return "Este serviço é protegido e não pode ser parado pelo PX Optimize.";
                break;
            case "chkdsk-scan":
            case "defrag-optimize":
                if (!DriveRx.IsMatch(Arg("drive"))) return "Unidade inválida.";
                break;
            case "create-restore-point":
                if (!SafeTextRx.IsMatch(Arg("description"))) return "Descrição do ponto de restauração inválida.";
                break;
            case "driver-export":
                var dest = Arg("destination");
                if (!PathGuard.IsSafeNewFolderTarget(dest)) return "Destino do backup inválido.";
                break;
            case "startup-approved-set":
                if (Arg("subkey") is not ("Run" or "Run32" or "StartupFolder")) return "Subchave inválida.";
                if (Arg("name").Length is 0 or > 260 || Arg("name").IndexOfAny(new[] { '\\', '\0' }) >= 0) return "Nome de entrada inválido.";
                if (Arg("enabled") is not ("true" or "false")) return "Estado inválido.";
                break;
        }
        return null;
    }

    public string ToBase64() => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this));

    public static PrivilegedCommand? FromBase64(string b64)
    {
        try { return JsonSerializer.Deserialize<PrivilegedCommand>(Convert.FromBase64String(b64)); }
        catch { return null; }
    }
}
