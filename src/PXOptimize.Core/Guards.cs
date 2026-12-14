namespace PXOptimize.Core;

/// <summary>Validação de caminhos e proteção contra exclusões acidentais.</summary>
public static class PathGuard
{
    private static readonly string[] ProtectedUserFolders =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
    };

    /// <summary>Trechos de caminho que nunca são alvo de limpeza automática (saves, credenciais, perfis de navegador, projetos).</summary>
    private static readonly string[] SensitiveFragments =
    {
        @"\Saved Games\", @"\.ssh\", @"\.gnupg\", @"\Microsoft\Credentials\", @"\Microsoft\Protect\",
        @"\Google\Chrome\User Data\", @"\Microsoft\Edge\User Data\", @"\Mozilla\Firefox\Profiles\",
        @"\BraveSoftware\", @"\Opera Software\", @"\OneDrive\", @"\.git\", @"\source\repos\",
        @"\KeePass", @"\Bitwarden\", @"\1Password\", @"\Microsoft\Vault\", @"\Cookies\",
    };

    private static readonly string[] SystemRoots =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    };

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>Verifica se <paramref name="path"/> está dentro de <paramref name="root"/> (sem escapar via "..").</summary>
    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var p = Normalize(path) + Path.DirectorySeparatorChar;
            var r = Normalize(root) + Path.DirectorySeparatorChar;
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool IsSensitive(string path)
    {
        var p = path.Replace('/', '\\') + "\\";
        return SensitiveFragments.Any(f => p.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsInProtectedUserFolder(string path) =>
        ProtectedUserFolders.Where(f => !string.IsNullOrEmpty(f)).Any(f => IsUnder(path, f));

    public static bool IsSystemPath(string path) =>
        SystemRoots.Where(f => !string.IsNullOrEmpty(f)).Any(f => IsUnder(path, f)) || IsDriveRoot(path);

    public static bool IsDriveRoot(string path)
    {
        try { var full = Path.GetFullPath(path); return Path.GetPathRoot(full)?.Equals(full, StringComparison.OrdinalIgnoreCase) == true || full.Length <= 3; }
        catch { return true; }
    }

    /// <summary>
    /// Arquivo pode ser removido por uma categoria de limpeza automática?
    /// Exige estar sob a raiz da categoria e não estar em pasta pessoal ou sensível.
    /// </summary>
    public static bool CanAutoClean(string file, string categoryRoot)
    {
        if (!IsUnder(file, categoryRoot)) return false;
        if (IsSensitive(file)) return false;
        if (IsInProtectedUserFolder(file)) return false;
        return true;
    }

    /// <summary>Arquivo escolhido manualmente pelo usuário pode ser enviado à Lixeira? Bloqueia pastas do sistema.</summary>
    public static bool CanUserRecycle(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        if (IsSystemPath(file)) return false;
        if (IsSensitive(file)) return false;
        return true;
    }

    public static bool IsSafeNewFolderTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        if (!Path.IsPathFullyQualified(path)) return false;
        if (path.Contains("..")) return false;
        return !IsSystemPath(path);
    }
}

/// <summary>Processos críticos do Windows protegidos contra encerramento.</summary>
public static class ProcessGuard
{
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "System Idle Process", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "lsaiso", "svchost", "dwm", "fontdrvhost", "Memory Compression", "MemCompression", "sihost", "LsaIso",
        "SecurityHealthService", "MsMpEng", "NisSrv", "spoolsv", "audiodg", "WUDFHost", "conhost", "ctfmon",
        "SgrmBroker", "MpDefenderCoreService", "Secure System", "vmmem", "dllhost", "RuntimeBroker", "taskhostw",
        "StartMenuExperienceHost", "ShellExperienceHost", "SearchHost", "TextInputHost", "explorer"
    };

    public static bool IsCritical(string name, int pid)
    {
        if (pid <= 4) return true;
        if (pid == Environment.ProcessId) return true;
        var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return Critical.Contains(n);
    }

    public static string Reason(string name) =>
        name.Equals("explorer", StringComparison.OrdinalIgnoreCase) || name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
            ? "O Explorador do Windows controla a área de trabalho e a barra de tarefas."
            : "Processo essencial do Windows. Encerrá-lo pode travar o sistema ou causar perda de dados.";
}

/// <summary>Classificação de serviços do Windows.</summary>
public static class ServiceCatalog
{
    public static readonly HashSet<string> Essential = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "Dhcp", "Dnscache", "EventLog", "LSM", "PlugPlay", "Power", "ProfSvc",
        "Schedule", "SENS", "Winmgmt", "CryptSvc", "nsi", "NlaSvc", "netprofm", "LanmanWorkstation", "gpsvc", "UserManager",
        "StateRepository", "CoreMessagingRegistrar", "SystemEventsBroker", "BrokerInfrastructure", "TimeBrokerSvc",
        "AudioSrv", "AudioEndpointBuilder", "Themes", "FontCache", "ShellHWDetection", "Appinfo", "msiserver",
        "TrustedInstaller", "BITS", "W32Time", "EventSystem", "camsvc", "Wcmsvc", "WinHttpAutoProxySvc", "iphlpsvc",
        "TokenBroker", "StorSvc", "DeviceInstall", "DsmSvc", "KeyIso", "SamSs", "VaultSvc", "AppXSvc", "ClipSVC",
        "LicenseManager", "InstallService", "seclogon", "mpssvc", "BFE", "WinDefend", "wuauserv", "UsoSvc", "WaaSMedicSvc"
    };

    public static readonly HashSet<string> Security = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "WdNisSvc", "WdNisDrv", "WdFilter", "WdBoot", "mpssvc", "BFE", "SecurityHealthService", "wscsvc", "Sense",
        "SgrmBroker", "KeyIso", "SamSs", "VaultSvc", "EFS", "BDESVC", "MDCoreSvc", "webthreatdefsvc", "webthreatdefusersvc", "wcncsvc"
    };

    /// <summary>Serviços que nunca podem ser desativados: essenciais, segurança, atualização e recuperação.</summary>
    public static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "VSS", "swprv", "SDRSVC", "TrustedInstaller", "wscsvc", "BITS"
    };

    public static bool IsProtected(string name)
    {
        var baseName = name.Split('_')[0];
        return Protected.Contains(baseName) || Essential.Contains(baseName) || Security.Contains(baseName);
    }

    private static readonly string[] HardwareHints = { "audio", "bluetooth", "bth", "nvidia", "nv", "amd", "intel", "realtek", "rtk", "hid", "tablet", "wia", "stisvc", "spooler", "sensor", "usb", "logitech", "razer", "corsair", "synaptics", "elan", "igfx", "dolby", "waves" };

    public static (string Category, string Importance) Classify(string name, string displayName, string company)
    {
        var baseName = name.Split('_')[0];
        if (Security.Contains(baseName)) return ("Segurança", "Essencial para a segurança");
        if (Essential.Contains(baseName) || Protected.Contains(baseName)) return ("Essencial", "Essencial para o Windows");
        var text = (name + " " + displayName).ToLowerInvariant();
        var isMicrosoft = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        if (HardwareHints.Any(h => text.Contains(h))) return ("Hardware", "Relacionado a dispositivos — recomendado manter");
        if (!isMicrosoft && !string.IsNullOrWhiteSpace(company)) return ("Terceiros", "Instalado por outro programa");
        if (!isMicrosoft && string.IsNullOrWhiteSpace(company)) return ("Terceiros", "Fabricante não identificado");
        return ("Opcional", "Recurso opcional do Windows");
    }
}
