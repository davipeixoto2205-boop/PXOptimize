using System.Text;
using Microsoft.Win32;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Hardware;

namespace PXOptimize.Security;

public sealed class SecurityCheck
{
    public string Name { get; init; } = "";
    public string Status { get; init; } = "";
    /// <summary>true = ok, false = atenção, null = não verificável.</summary>
    public bool? Ok { get; init; }
    public string Detail { get; init; } = "";
    public string? SettingsUri { get; init; }
    public string StatusIcon => Ok switch { true => "✔", false => "⚠", _ => "?" };
}

public sealed class SecurityStatus
{
    public bool? DefenderRealtime { get; set; }
    public bool? ThirdPartyAv { get; set; }
    public bool? FirewallAllOn { get; set; }
    public bool? Uac { get; set; }
    public List<SecurityCheck> Checks { get; } = new();
}

public sealed record SignatureInfo(string Path, string Status, string Signer)
{
    public bool IsValid => Status == "Valid";
    public string StatusText => Status switch
    {
        "Valid" => "Assinatura válida",
        "NotSigned" => "Sem assinatura digital",
        "HashMismatch" => "Assinatura inválida (arquivo alterado)",
        "NotTrusted" => "Assinatura não confiável",
        "UnknownError" => "Não foi possível verificar",
        _ => Status
    };
}

/// <summary>
/// Avaliação da segurança usando as fontes oficiais do Windows. O PX Optimize não é antivírus
/// e não altera configurações de segurança.
/// </summary>
public static class SecurityCenter
{
    public static Task<SecurityStatus> EvaluateAsync() => Task.Run(() =>
    {
        var s = new SecurityStatus();

        var mp = Wmi.First("SELECT AMServiceEnabled, AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated, QuickScanEndTime, IsTamperProtected FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender");
        var avProducts = Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2");
        var third = avProducts.Where(a => !(a.Str("displayName") ?? "").Contains("Defender", StringComparison.OrdinalIgnoreCase)).ToList();
        if (third.Count > 0)
        {
            // productState: bits 12-15 = estado (0x1000 ativo)
            var active = third.Any(a => ((a.Long("productState") ?? 0) & 0x1000) != 0);
            s.ThirdPartyAv = active;
            s.Checks.Add(new SecurityCheck { Name = "Antivírus de terceiros", Ok = active, Status = active ? "Ativo" : "Instalado, mas inativo", Detail = string.Join(", ", third.Select(a => a.Str("displayName"))), SettingsUri = "windowsdefender:" });
        }
        if (mp != null)
        {
            s.DefenderRealtime = mp.Bool("RealTimeProtectionEnabled");
            var sig = Wmi.ParseCimDate(mp.Str("AntivirusSignatureLastUpdated"));
            var scan = Wmi.ParseCimDate(mp.Str("QuickScanEndTime"));
            s.Checks.Add(new SecurityCheck
            {
                Name = "Microsoft Defender — proteção em tempo real",
                Ok = s.DefenderRealtime == true || s.ThirdPartyAv == true,
                Status = s.DefenderRealtime == true ? "Ativada" : s.ThirdPartyAv == true ? "Desativada (outro antivírus ativo)" : "Desativada",
                Detail = $"Definições atualizadas em {Fmt.Date(sig)}. Última verificação rápida: {Fmt.Date(scan)}. Proteção contra violações: {(mp.Bool("IsTamperProtected") == true ? "ativada" : "desativada ou não informada")}.",
                SettingsUri = "windowsdefender://threat",
            });
            if (sig.HasValue && (DateTime.Now - sig.Value).TotalDays > 7)
                s.Checks.Add(new SecurityCheck { Name = "Definições de vírus", Ok = false, Status = "Desatualizadas", Detail = $"Última atualização há {(int)(DateTime.Now - sig.Value).TotalDays} dias.", SettingsUri = "windowsdefender://threat" });
        }
        else if (third.Count == 0)
            s.Checks.Add(new SecurityCheck { Name = "Microsoft Defender", Ok = null, Status = NA.Text, Detail = "Não foi possível consultar o status do Defender.", SettingsUri = "windowsdefender:" });

        // Firewall: WMI (MSFT_NetFirewallProfile) com fallback para o Registro.
        var fw = Wmi.Query("SELECT Name, Enabled FROM MSFT_NetFirewallProfile", @"root\StandardCimv2");
        var profiles = new List<(string name, bool on)>();
        if (fw.Count > 0) profiles = fw.Select(p => (p.Str("Name") ?? "", (p.Long("Enabled") ?? 0) == 1)).ToList();
        else
        {
            foreach (var (key, label) in new[] { ("DomainProfile", "Domínio"), ("StandardProfile", "Privada"), ("PublicProfile", "Pública") })
                if (RegistryUtil.ReadInt(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{key}", "EnableFirewall") is int v)
                    profiles.Add((label, v == 1));
        }
        if (profiles.Count > 0)
        {
            s.FirewallAllOn = profiles.All(p => p.on);
            s.Checks.Add(new SecurityCheck { Name = "Firewall do Windows", Ok = s.FirewallAllOn, Status = s.FirewallAllOn == true ? "Ativo em todos os perfis" : "Desativado em algum perfil", Detail = string.Join(", ", profiles.Select(p => $"{p.name}: {(p.on ? "ativo" : "desativado")}")), SettingsUri = "windowsdefender://network" });
        }
        else s.Checks.Add(new SecurityCheck { Name = "Firewall do Windows", Ok = null, Status = NA.Text, SettingsUri = "windowsdefender://network" });

        s.Uac = SecurityFlags.UacEnabled();
        s.Checks.Add(new SecurityCheck { Name = "Controle de Conta de Usuário (UAC)", Ok = s.Uac, Status = s.Uac switch { true => "Ativado", false => "Desativado", _ => NA.Text }, Detail = "O UAC solicita confirmação antes de alterações administrativas.", SettingsUri = "ms-settings:signinoptions" });

        var sb = SecurityFlags.SecureBootEnabled();
        s.Checks.Add(new SecurityCheck { Name = "Secure Boot", Ok = sb, Status = SecurityFlags.SecureBootText(), Detail = "Impede carregadores de inicialização não assinados. Alterado somente na configuração do firmware (UEFI).", SettingsUri = "windowsdefender://devicesecurity" });

        var tpm = HardwareCollector.TpmText();
        s.Checks.Add(new SecurityCheck { Name = "TPM", Ok = tpm.StartsWith("Presente") || tpm.StartsWith("Presença") ? true : null, Status = tpm, SettingsUri = "windowsdefender://devicesecurity" });

        var bl = BitLockerStatus(Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:");
        s.Checks.Add(new SecurityCheck { Name = "Criptografia de disco (BitLocker)", Ok = bl.on, Status = bl.text, Detail = "Protege os dados caso o computador seja perdido ou roubado.", SettingsUri = "ms-settings:deviceencryption" });

        var lastHotfix = RegistryUtil.LastHotfixDate();
        if (lastHotfix.HasValue)
        {
            var days = (int)(DateTime.Now - lastHotfix.Value).TotalDays;
            s.Checks.Add(new SecurityCheck { Name = "Atualizações do Windows", Ok = days <= 45, Status = $"Última atualização instalada há {days} dias", Detail = $"Data: {lastHotfix:dd/MM/yyyy} (Win32_QuickFixEngineering).", SettingsUri = "ms-settings:windowsupdate" });
        }
        else s.Checks.Add(new SecurityCheck { Name = "Atualizações do Windows", Ok = null, Status = NA.Text, SettingsUri = "ms-settings:windowsupdate" });

        if (RegistryUtil.PendingReboot(out var reasons))
            s.Checks.Add(new SecurityCheck { Name = "Reinicialização pendente", Ok = false, Status = "Sim", Detail = string.Join("; ", reasons) });
        return s;
    });

    /// <summary>Estado do BitLocker pela propriedade de shell System.Volume.BitLockerProtection (não requer administrador).</summary>
    public static (bool? on, string text) BitLockerStatus(string drive)
    {
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return (null, NA.Text);
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic folder = shell.NameSpace(17);
            dynamic item = folder.ParseName(drive + "\\");
            object v = item.ExtendedProperty("System.Volume.BitLockerProtection");
            var i = v == null ? -1 : Convert.ToInt32(v);
            return i switch
            {
                1 or 3 or 5 => (true, i == 3 ? "Criptografando" : "Ativado"),
                2 => (false, "Desativado"),
                4 => (false, "Descriptografando"),
                6 => (false, "Ativado, proteção suspensa"),
                _ => (null, "Não suportado ou não disponível nesta edição"),
            };
        }
        catch { return (null, NA.Text); }
    }

    /// <summary>
    /// Verifica assinaturas Authenticode (incluindo assinaturas por catálogo) com Get-AuthenticodeSignature.
    /// Os caminhos entram como literais do PowerShell com aspas simples escapadas: não há interpolação nem injeção.
    /// </summary>
    public static async Task<List<SignatureInfo>> VerifySignaturesAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var valid = paths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToList();
        if (valid.Count == 0) return new();
        var script = new StringBuilder("[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ErrorActionPreference='SilentlyContinue'; @(");
        script.Append(string.Join(",", valid.Select(ProcessRunner.PsLiteral)));
        script.Append(") | ForEach-Object { $s = Get-AuthenticodeSignature -LiteralPath $_; $n = ''; if ($s.SignerCertificate) { $n = $s.SignerCertificate.GetNameInfo('SimpleName', $false) }; \"$($_)`t$($s.Status)`t$n\" }");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script.ToString()));
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var r = await ProcessRunner.RunAsync(ps, new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded }, TimeSpan.FromMinutes(2), ct, Encoding.UTF8);
        var list = new List<SignatureInfo>();
        foreach (var line in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.TrimEnd('\r').Split('\t');
            if (p.Length >= 2) list.Add(new SignatureInfo(p[0], p[1], p.Length > 2 ? p[2] : ""));
        }
        return list;
    }

    public static async Task<(bool ok, string output)> DefenderQuickScanAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        if (!File.Exists(exe)) return (false, "MpCmdRun.exe não encontrado. Use o aplicativo Segurança do Windows.");
        progress?.Report("Verificação rápida do Microsoft Defender em andamento…");
        var r = await ProcessRunner.RunAsync(exe, new[] { "-Scan", "-ScanType", "1" }, TimeSpan.FromMinutes(30), ct);
        var text = (r.Output + r.Error).Trim();
        return (r.ExitCode == 0, string.IsNullOrWhiteSpace(text) ? $"Código de saída {r.ExitCode}" : text);
    }

    /// <summary>Serviços instalados recentemente (evento 7045 do log Sistema), úteis para identificar alterações inesperadas.</summary>
    public static List<EventEntry> RecentServiceInstalls(int days = 14) =>
        EventReader.Query("System", $"*[System[(EventID=7045) and TimeCreated[timediff(@SystemTime) <= {days * 86400000L}]]]", 50);
}
