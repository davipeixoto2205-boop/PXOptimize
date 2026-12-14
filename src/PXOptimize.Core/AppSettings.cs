using System.Globalization;
using PXOptimize.Domain;

namespace PXOptimize.Core;

public static class AppPaths
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PXOptimize");
    public static string Data => Ensure(Path.Combine(Root, "data"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Reports => Ensure(Path.Combine(Root, "reports"));
    public static string Worker => Ensure(Path.Combine(Root, "worker"));
    public static string Exports => Ensure(Path.Combine(Root, "exports"));
    public static string DatabaseFile => Path.Combine(Data, "pxoptimize.db");
    private static string Ensure(string p) { Directory.CreateDirectory(p); return p; }
}

/// <summary>Configurações tipadas sobre o armazenamento chave/valor (tabela UserSettings).</summary>
public sealed class AppSettings
{
    private readonly ISettingsStore _store;
    public event Action<string>? Changed;
    public AppSettings(ISettingsStore store) => _store = store;

    private string S(string key, string def) => _store.Get(key) ?? def;
    private int I(string key, int def) => int.TryParse(_store.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def;
    private bool B(string key, bool def) => bool.TryParse(_store.Get(key), out var v) ? v : def;
    private void Put(string key, string value) { _store.Set(key, value); Changed?.Invoke(key); }

    public AppTheme Theme { get => Enum.TryParse<AppTheme>(S("theme", "Escuro"), out var t) ? t : AppTheme.Escuro; set => Put("theme", value.ToString()); }
    public UserMode Mode { get => Enum.TryParse<UserMode>(S("mode", "Iniciante"), out var m) ? m : UserMode.Iniciante; set => Put("mode", value.ToString()); }
    public string Language { get => S("language", "pt-BR"); set => Put("language", value); }
    public int RefreshIntervalMs { get => Math.Clamp(I("refreshMs", 1000), 250, 10000); set => Put("refreshMs", value.ToString(CultureInfo.InvariantCulture)); }
    public bool StartWithWindows { get => B("startWithWindows", false); set => Put("startWithWindows", value.ToString()); }
    public bool MinimizeToTray { get => B("minimizeToTray", true); set => Put("minimizeToTray", value.ToString()); }
    public bool BackgroundMonitoring { get => B("backgroundMonitoring", true); set => Put("backgroundMonitoring", value.ToString()); }
    public bool StoreSensorHistory { get => B("storeSensorHistory", true); set => Put("storeSensorHistory", value.ToString()); }
    public int RetentionDays { get => Math.Clamp(I("retentionDays", 30), 1, 3650); set => Put("retentionDays", value.ToString(CultureInfo.InvariantCulture)); }
    public bool AlertsEnabled { get => B("alertsEnabled", true); set => Put("alertsEnabled", value.ToString()); }
    public int AlertCpuPercent { get => I("alertCpu", 95); set => Put("alertCpu", value.ToString(CultureInfo.InvariantCulture)); }
    public int AlertRamPercent { get => I("alertRam", 92); set => Put("alertRam", value.ToString(CultureInfo.InvariantCulture)); }
    public int AlertTempC { get => I("alertTemp", 90); set => Put("alertTemp", value.ToString(CultureInfo.InvariantCulture)); }
    public int AlertDiskFreePercent { get => I("alertDiskFree", 8); set => Put("alertDiskFree", value.ToString(CultureInfo.InvariantCulture)); }
    public int AlertCooldownMinutes { get => Math.Clamp(I("alertCooldown", 30), 5, 1440); set => Put("alertCooldown", value.ToString(CultureInfo.InvariantCulture)); }
    public bool AnonymizeReports { get => B("anonymizeReports", true); set => Put("anonymizeReports", value.ToString()); }
    public string AiProvider { get => S("aiProvider", "Local"); set => Put("aiProvider", value); }
    public string AiModel { get => S("aiModel", ""); set => Put("aiModel", value); }
    public string AiEndpoint { get => S("aiEndpoint", ""); set => Put("aiEndpoint", value); }
    public bool AiShareHardwareContext { get => B("aiShareContext", false); set => Put("aiShareContext", value.ToString()); }
    public string CleanupExclusions { get => S("cleanupExclusions", ""); set => Put("cleanupExclusions", value); }
    public string LastScan { get => S("lastScan", ""); set => Put("lastScan", value); }
    public string LastOptimization { get => S("lastOptimization", ""); set => Put("lastOptimization", value); }
    public string ScheduledCleanCategories { get => S("scheduledClean", "user-temp;wer;shader"); set => Put("scheduledClean", value); }
    public bool SpeedTestConsent { get => B("speedTestConsent", false); set => Put("speedTestConsent", value.ToString()); }
    /// <summary>URL HTTPS do manifesto de atualização (JSON assinado). Vazio = verificação desativada.</summary>
    public string UpdateManifestUrl { get => S("updateManifestUrl", ""); set => Put("updateManifestUrl", value); }
    /// <summary>Logotipo usado nos relatórios para clientes.</summary>
    public string ReportLogoPath { get => S("reportLogo", ""); set => Put("reportLogo", value); }
    public string TechnicianName { get => S("technicianName", ""); set => Put("technicianName", value); }

    public IEnumerable<string> ExclusionList => CleanupExclusions.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public void ResetDefaults()
    {
        // Segredos (chaves de API cifradas) não são configurações: são mantidos.
        foreach (var k in _store.All().Keys.Where(k => !k.StartsWith("secret:", StringComparison.Ordinal)).ToList()) _store.Remove(k);
        Changed?.Invoke("*");
    }
}
