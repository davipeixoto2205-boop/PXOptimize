using System.Diagnostics;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Hardware;

namespace PXOptimize.Optimization;

/// <summary>Serviços do Windows: leitura via WMI e alterações somente pelo processo privilegiado, com validação e proteção.</summary>
public sealed class ServiceManager
{
    private readonly IElevationService _elevation;
    private readonly IRecoveryStore _recovery;
    private readonly IHistoryStore _history;

    public ServiceManager(IElevationService elevation, IRecoveryStore recovery, IHistoryStore history)
    {
        _elevation = elevation; _recovery = recovery; _history = history;
    }

    public Task<List<ServiceEntry>> ListAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var companyCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ServiceEntry>();
        foreach (var r in Wmi.Query("SELECT Name, DisplayName, Description, State, StartMode, DelayedAutoStart, StartName, PathName FROM Win32_Service", timeoutSeconds: 30))
        {
            ct.ThrowIfCancellationRequested();
            var e = new ServiceEntry
            {
                Name = r.Str("Name") ?? "", DisplayName = r.Str("DisplayName") ?? "", Description = r.Str("Description") ?? "",
                State = r.Str("State") ?? "", StartMode = r.Str("StartMode") ?? "", DelayedAutoStart = r.Bool("DelayedAutoStart") == true,
                Account = r.Str("StartName") ?? "", PathName = r.Str("PathName") ?? "",
            };
            var exe = StartupManager.ExtractExe(e.PathName);
            if (!companyCache.TryGetValue(exe, out var company))
            {
                try { company = File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).CompanyName ?? "" : ""; } catch { company = ""; }
                companyCache[exe] = company;
            }
            e.Company = company;
            (e.Category, e.Importance) = ServiceCatalog.Classify(e.Name, e.DisplayName, e.Company);
            e.IsProtected = ServiceCatalog.IsProtected(e.Name);
            list.Add(e);
        }
        return list.OrderBy(s => s.Category).ThenBy(s => s.DisplayName).ToList();
    }, ct);

    public static void LoadDependencies(ServiceEntry e)
    {
        try
        {
            using var sc = new ServiceController(e.Name);
            e.DependsOn = sc.ServicesDependedOn.Select(s => s.DisplayName).ToList();
            e.Dependents = sc.DependentServices.Select(s => s.DisplayName).ToList();
        }
        catch { }
    }

    public async Task<(bool ok, string message)> SetStartModeAsync(ServiceEntry e, string mode, CancellationToken ct = default)
    {
        if (mode == "Disabled" && e.IsProtected) return (false, "Serviço protegido: o PX Optimize não desativa serviços essenciais, de segurança, de atualização ou de recuperação.");
        var original = e.StartMode == "Auto" ? (e.DelayedAutoStart ? "AutomaticDelayed" : "Automatic") : e.StartMode;
        var r = await _elevation.RunAsync(PrivilegedCommand.Create("service-set-start", ("name", e.Name), ("mode", mode)), ct);
        if (!r.Success) return (false, string.IsNullOrWhiteSpace(r.Error) ? r.Output : r.Error);
        _recovery.Record(new RecoveryRecord { ActionId = "service.startmode", Target = e.Name, OriginalValue = original, NewValue = mode, Reversible = original is "Automatic" or "AutomaticDelayed" or "Manual" or "Disabled", Notes = $"Serviço '{e.DisplayName}'" });
        _history.AddHistory(new HistoryEntry { Category = "Serviços", Action = "Tipo de inicialização alterado", Details = $"{e.DisplayName} ({e.Name}): {original} → {mode}", Result = "Sucesso", Risk = RiskLevel.Avancada });
        return (true, $"Tipo de inicialização de '{e.DisplayName}' alterado de {original} para {mode}.");
    }

    public async Task<(bool ok, string message)> StartStopAsync(ServiceEntry e, bool start, CancellationToken ct = default)
    {
        var r = await _elevation.RunAsync(PrivilegedCommand.Create(start ? "service-start" : "service-stop", ("name", e.Name)), ct);
        if (!r.Success) return (false, string.IsNullOrWhiteSpace(r.Error) ? r.Output : r.Error);
        _history.AddHistory(new HistoryEntry { Category = "Serviços", Action = start ? "Serviço iniciado" : "Serviço parado", Details = e.DisplayName, Result = "Sucesso", Risk = RiskLevel.Avancada });
        return (true, start ? $"'{e.DisplayName}' iniciado." : $"'{e.DisplayName}' parado.");
    }

    public Task<(bool ok, string message)> RestoreAsync(RecoveryRecord r, CancellationToken ct = default) =>
        SetStartModeAsync(new ServiceEntry { Name = r.Target, DisplayName = r.Target, IsProtected = false }, r.OriginalValue, ct);
}

/// <summary>Planos de energia via powercfg (ferramenta oficial). GUIDs são validados antes do uso.</summary>
public sealed class PowerPlanManager
{
    public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string PowerSaver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private static readonly Regex GuidRx = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly IRecoveryStore _recovery;
    private readonly IHistoryStore _history;
    public PowerPlanManager(IRecoveryStore recovery, IHistoryStore history) { _recovery = recovery; _history = history; }

    public static async Task<List<PowerPlan>> ListAsync()
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("powercfg.exe"), new[] { "/list" }, TimeSpan.FromSeconds(10));
        var list = new List<PowerPlan>();
        foreach (var line in r.Output.Split('\n'))
        {
            var m = GuidRx.Match(line);
            if (!m.Success) continue;
            var name = Regex.Match(line, @"\((.+)\)").Groups[1].Value.Trim();
            list.Add(new PowerPlan { Guid = m.Value.ToLowerInvariant(), Name = name, Active = line.TrimEnd().EndsWith("*") });
        }
        return list;
    }

    public static async Task<PowerPlan?> ActiveAsync() => (await ListAsync()).FirstOrDefault(p => p.Active);

    public async Task<(bool ok, string message)> SetActiveAsync(string guid, string reason)
    {
        if (!Guid.TryParse(guid, out var g)) return (false, "GUID de plano inválido.");
        var plans = await ListAsync();
        var target = plans.FirstOrDefault(p => p.Guid == g.ToString());
        if (target == null) return (false, "Este plano de energia não existe neste computador.");
        var previous = plans.FirstOrDefault(p => p.Active);
        if (previous?.Guid == target.Guid) return (true, $"O plano '{target.Name}' já está ativo.");
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("powercfg.exe"), new[] { "/setactive", g.ToString() }, TimeSpan.FromSeconds(10));
        if (r.ExitCode != 0) return (false, r.Error + r.Output);
        if (previous != null)
            _recovery.Record(new RecoveryRecord { ActionId = "power.plan", Target = "Plano de energia", OriginalValue = previous.Guid, NewValue = target.Guid, Reversible = true, Notes = $"{previous.Name} → {target.Name} ({reason})" });
        _history.AddHistory(new HistoryEntry { Category = "Energia", Action = "Plano de energia alterado", Details = $"{previous?.Name ?? "?"} → {target.Name} ({reason})", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        return (true, $"Plano de energia alterado para '{target.Name}'.");
    }

    public static async Task<string?> BatteryReportAsync(string outputHtml)
    {
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemExe("powercfg.exe"), new[] { "/batteryreport", "/output", outputHtml }, TimeSpan.FromSeconds(60));
        return File.Exists(outputHtml) ? outputHtml : null;
    }
}

/// <summary>Programas instalados (Registro) e desinstalação pelos desinstaladores oficiais.</summary>
public sealed class ProgramsManager
{
    private readonly IHistoryStore _history;
    private static readonly Regex MsiGuid = new(@"\{[0-9A-Fa-f\-]{36}\}", RegexOptions.Compiled);
    public ProgramsManager(IHistoryStore history) => _history = history;

    public Task<List<InstalledApp>> ListAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var map = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        void Read(RegistryKey hive, string path, string scope)
        {
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root == null) return;
                foreach (var sub in root.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k == null) continue;
                        var name = k.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (k.GetValue("ParentKeyName") != null || (k.GetValue("ReleaseType") as string) is "Update" or "Hotfix" or "Security Update") continue;
                        var uninst = k.GetValue("UninstallString") as string ?? "";
                        if (string.IsNullOrWhiteSpace(uninst)) continue;
                        var app = new InstalledApp
                        {
                            Name = name.Trim(),
                            Version = k.GetValue("DisplayVersion") as string ?? "",
                            Publisher = k.GetValue("Publisher") as string ?? "",
                            SizeBytes = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null,
                            InstallDate = ParseDate(k.GetValue("InstallDate") as string),
                            InstallLocation = (k.GetValue("InstallLocation") as string ?? "").Trim('"'),
                            UninstallString = uninst,
                            QuietUninstallString = k.GetValue("QuietUninstallString") as string ?? "",
                            Kind = k.GetValue("WindowsInstaller") is int wi && wi == 1 ? "MSI" : "Win32",
                            Scope = scope,
                            RegistryKey = $@"{(hive == Registry.LocalMachine ? "HKLM" : "HKCU")}\{path}\{sub}",
                        };
                        map.TryAdd(app.Name + "|" + app.Version, app);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        Read(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "Todos os usuários (64 bits)");
        Read(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "Todos os usuários (32 bits)");
        Read(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "Usuário atual");
        return map.Values.OrderBy(a => a.Name).ToList();
    }, ct);

    private static DateTime? ParseDate(string? s) =>
        s != null && DateTime.TryParseExact(s, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>
    /// Inicia o desinstalador oficial. Para MSI usa msiexec /x {GUID} validado; para os demais,
    /// separa executável e argumentos do UninstallString sem usar shell de comandos.
    /// </summary>
    public async Task<(bool ok, string message)> UninstallAsync(InstalledApp app, CancellationToken ct = default)
    {
        Process? proc = null;
        try
        {
            ProcessStartInfo psi;
            var m = MsiGuid.Match(app.UninstallString);
            if (app.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase) && m.Success)
            {
                psi = new ProcessStartInfo(ProcessRunner.SystemExe("msiexec.exe")) { UseShellExecute = false };
                psi.ArgumentList.Add("/x");
                psi.ArgumentList.Add(m.Value);
            }
            else
            {
                var exe = StartupManager.ExtractExe(app.UninstallString);
                if (!File.Exists(exe)) return (false, $"Desinstalador não encontrado: {exe}");
                var args = app.UninstallString.Trim();
                args = args.StartsWith('"') ? args[(args.IndexOf('"', 1) + 1)..] : args[Math.Min(args.Length, exe.Length)..];
                psi = new ProcessStartInfo(exe) { UseShellExecute = true, Arguments = args.Trim() };
            }
            proc = Process.Start(psi);
            _history.AddHistory(new HistoryEntry { Category = "Programas", Action = "Desinstalador iniciado", Details = $"{app.Name} {app.Version}", Result = "Desinstalador oficial aberto", Risk = RiskLevel.Critica });
            if (proc != null) { try { await proc.WaitForExitAsync(ct); } catch (InvalidOperationException) { } }
            return (true, $"O desinstalador oficial de '{app.Name}' foi executado. Siga as instruções exibidas por ele, se houver.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, "A elevação foi cancelada."); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Resíduo: pasta de instalação que ainda existe após a desinstalação e cujo caminho contém o nome do app.</summary>
    public static string? FindResidue(InstalledApp app)
    {
        var loc = app.InstallLocation;
        if (string.IsNullOrWhiteSpace(loc) || !Directory.Exists(loc) || PathGuard.IsDriveRoot(loc)) return null;
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var underKnown = new[] { pf, pf86, local }.Any(r => PathGuard.IsUnder(loc, r) && !PathGuard.Normalize(loc).Equals(PathGuard.Normalize(r), StringComparison.OrdinalIgnoreCase));
        var firstWord = app.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return underKnown && firstWord.Length >= 3 && loc.Contains(firstWord, StringComparison.OrdinalIgnoreCase) ? loc : null;
    }

    public static async Task<string> WingetUpgradeListAsync(CancellationToken ct)
    {
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        if (!File.Exists(winget)) return "O Winget (Gerenciador de Pacotes do Windows) não está instalado. Ele pode ser obtido pelo aplicativo 'Instalador de Aplicativo' na Microsoft Store.";
        var r = await ProcessRunner.RunAsync(winget, new[] { "upgrade", "--include-unknown", "--disable-interactivity" }, TimeSpan.FromMinutes(3), ct, System.Text.Encoding.UTF8);
        return string.IsNullOrWhiteSpace(r.Output) ? r.Error : Regex.Replace(r.Output, @"[▀-▟\-\\|/]{0,3}\r", "");
    }

    /// <summary>Abre o Winget em uma janela visível para atualizar um pacote; o usuário vê e responde aos avisos do Winget.</summary>
    public static (bool ok, string message) WingetUpgrade(string packageId)
    {
        if (!Regex.IsMatch(packageId, @"^[A-Za-z0-9][A-Za-z0-9.\-_+]{1,127}$")) return (false, "Identificador de pacote inválido.");
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
        if (!File.Exists(winget)) return (false, "Winget não encontrado.");
        var psi = new ProcessStartInfo(winget) { UseShellExecute = false, CreateNoWindow = false };
        psi.ArgumentList.Add("upgrade");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(packageId);
        psi.ArgumentList.Add("--exact");
        Process.Start(psi);
        return (true, $"Winget aberto para atualizar '{packageId}'.");
    }
}
