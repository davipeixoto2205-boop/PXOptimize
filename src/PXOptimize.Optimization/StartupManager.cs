using System.Diagnostics;
using Microsoft.Win32;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Optimization;

/// <summary>
/// Gerencia itens de inicialização usando o mesmo mecanismo do Gerenciador de Tarefas (chaves StartupApproved),
/// o que é reversível e não apaga a entrada original. Itens de todos os usuários (HKLM) exigem o processo privilegiado.
/// </summary>
public sealed class StartupManager
{
    private const string RunPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOncePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Run32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private readonly IRecoveryStore _recovery;
    private readonly IHistoryStore _history;
    private readonly IElevationService _elevation;

    public StartupManager(IRecoveryStore recovery, IHistoryStore history, IElevationService elevation)
    {
        _recovery = recovery; _history = history; _elevation = elevation;
    }

    public Task<List<StartupEntry>> ListAsync(bool includeTasks, CancellationToken ct = default) => Task.Run(() =>
    {
        var list = new List<StartupEntry>();
        ReadRun(list, Registry.CurrentUser, RunPath, "HKCU", "Run", "Registro (Run) — usuário", "Usuário atual", false);
        ReadRun(list, Registry.LocalMachine, RunPath, "HKLM", "Run", "Registro (Run) — todos os usuários", "Todos os usuários", true);
        ReadRun(list, Registry.LocalMachine, Run32Path, "HKLM", "Run32", "Registro (Run 32 bits) — todos os usuários", "Todos os usuários", true);
        ReadRun(list, Registry.CurrentUser, RunOncePath, "", "", "Registro (RunOnce) — usuário", "Usuário atual", false, runOnce: true);
        ReadRun(list, Registry.LocalMachine, RunOncePath, "", "", "Registro (RunOnce) — todos os usuários", "Todos os usuários", true, runOnce: true);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU", "Pasta de inicialização — usuário", "Usuário atual", false);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM", "Pasta de inicialização — todos os usuários", "Todos os usuários", true);
        if (includeTasks) list.AddRange(ScheduledTaskReader.LogonTasks(ct));
        foreach (var e in list) { FillPublisher(e); e.Recommendation = Recommend(e); }
        return list.OrderByDescending(e => e.Enabled).ThenBy(e => e.Name).ToList();
    }, ct);

    private static void ReadRun(List<StartupEntry> list, RegistryKey hive, string path, string approvedHive, string approvedSub, string source, string scope, bool admin, bool runOnce = false)
    {
        try
        {
            using var k = hive.OpenSubKey(path);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = k.GetValue(name)?.ToString() ?? "";
                var e = new StartupEntry
                {
                    Name = name, Command = cmd, Path = ExtractExe(cmd), Source = source, Scope = scope,
                    RequiresAdmin = admin, ApprovedHive = approvedHive, ApprovedSubKey = approvedSub,
                    CanToggle = !runOnce, Reason = runOnce ? "Executa uma única vez na próxima inicialização" : "Registrado para iniciar a cada logon",
                };
                e.Enabled = runOnce || IsApproved(approvedHive, approvedSub, name);
                list.Add(e);
            }
        }
        catch { }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, string hive, string source, string scope, bool admin)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var f in Directory.GetFiles(folder))
        {
            var name = Path.GetFileName(f);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new StartupEntry
            {
                Name = name, Command = f, Path = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ResolveShortcut(f) ?? f : f,
                Source = source, Scope = scope, RequiresAdmin = admin, ApprovedHive = hive, ApprovedSubKey = "StartupFolder",
                CanToggle = true, Enabled = IsApproved(hive, "StartupFolder", name), Reason = "Atalho na pasta Inicializar",
            });
        }
    }

    /// <summary>Formato StartupApproved: 12 bytes; primeiro byte par = ativado, ímpar = desativado. Ausência = ativado.</summary>
    public static bool IsApproved(string hive, string sub, string name)
    {
        if (string.IsNullOrEmpty(hive)) return true;
        try
        {
            using var k = (hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(ApprovedBase + sub);
            return ParseApproved(k?.GetValue(name) as byte[]);
        }
        catch { return true; }
    }

    public static bool ParseApproved(byte[]? data) => data == null || data.Length == 0 || (data[0] & 1) == 0;

    public static byte[] BuildApproved(bool enabled, DateTime? when = null)
    {
        var b = new byte[12];
        if (enabled) { b[0] = 0x02; return b; }
        b[0] = 0x03;
        BitConverter.GetBytes((when ?? DateTime.Now).ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    public async Task<(bool ok, string message)> SetEnabledAsync(StartupEntry e, bool enabled, CancellationToken ct = default)
    {
        if (!e.CanToggle) return (false, "Este item não pode ser alterado por aqui.");
        if (e.Source.StartsWith("Tarefa agendada", StringComparison.Ordinal))
            return (false, "Tarefas agendadas devem ser alteradas pelo Agendador de Tarefas (Ferramentas avançadas).");
        var original = e.Enabled;
        if (e.ApprovedHive == "HKLM")
        {
            var r = await _elevation.RunAsync(PrivilegedCommand.Create("startup-approved-set", ("subkey", e.ApprovedSubKey), ("name", e.Name), ("enabled", enabled ? "true" : "false")), ct);
            if (!r.Success) return (false, r.Error);
        }
        else
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(ApprovedBase + e.ApprovedSubKey, true);
                k.SetValue(e.Name, BuildApproved(enabled), RegistryValueKind.Binary);
            }
            catch (Exception ex) { return (false, ex.Message); }
        }
        e.Enabled = enabled;
        _recovery.Record(new RecoveryRecord
        {
            ActionId = "startup.toggle", Target = $"{e.ApprovedHive}|{e.ApprovedSubKey}|{e.Name}",
            OriginalValue = original ? "enabled" : "disabled", NewValue = enabled ? "enabled" : "disabled", Reversible = true,
            Notes = $"Item de inicialização '{e.Name}' ({e.Source})",
        });
        _history.AddHistory(new HistoryEntry { Category = "Inicialização", Action = enabled ? "Item reativado" : "Item desativado", Details = $"{e.Name} — {e.Command}", Result = "Sucesso", Risk = RiskLevel.Reversivel });
        return (true, enabled ? $"'{e.Name}' voltará a iniciar com o Windows." : $"'{e.Name}' não iniciará mais com o Windows. A entrada original foi preservada e pode ser reativada.");
    }

    /// <summary>Restaura um registro de recuperação "startup.toggle" (usado pela Central de recuperação).</summary>
    public async Task<(bool ok, string message)> RestoreAsync(RecoveryRecord r, CancellationToken ct = default)
    {
        var p = r.Target.Split('|');
        if (p.Length != 3) return (false, "Registro inválido.");
        var entry = new StartupEntry { ApprovedHive = p[0], ApprovedSubKey = p[1], Name = p[2], CanToggle = true, Enabled = r.NewValue == "enabled", Source = "Recuperação" };
        return await SetEnabledAsync(entry, r.OriginalValue == "enabled", ct);
    }

    public static string ExtractExe(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : command.Trim('"');
        }
        var idx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? command[..(idx + 4)] : command.Split(' ')[0];
    }

    private static string? ResolveShortcut(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    private static void FillPublisher(StartupEntry e)
    {
        try { if (File.Exists(e.Path)) e.Publisher = FileVersionInfo.GetVersionInfo(e.Path).CompanyName ?? ""; } catch { }
        if (string.IsNullOrWhiteSpace(e.Publisher)) e.Publisher = File.Exists(e.Path) ? "Não informado" : "Arquivo não encontrado";
    }

    private static readonly string[] KeepHints = { "securityhealth", "defender", "windows security", "antivirus", "avast", "avg", "kaspersky", "eset", "norton", "bitdefender", "mcafee", "malwarebytes", "realtek", "rtkaud", "synaptics", "elan", "igfx", "nvidia", "amd", "radeon", "intel", "dolby", "waves", "touchpad", "audio" };
    private static readonly string[] OptionalHints = { "update", "updater", "steam", "epic", "discord", "spotify", "teams", "skype", "zoom", "ccleaner", "adobe", "acrobat", "itunes", "origin", "eaapp", "ubisoft", "battle.net", "gog", "riot", "opera", "chrome", "edge", "brave", "dropbox", "googledrive", "onedrive", "whatsapp", "telegram", "utorrent", "qbittorrent" };

    public static string Recommend(StartupEntry e)
    {
        var t = (e.Name + " " + e.Path + " " + e.Publisher).ToLowerInvariant();
        if (e.Publisher == "Arquivo não encontrado") return "O arquivo não existe mais: entrada órfã, pode ser desativada com segurança.";
        if (KeepHints.Any(t.Contains)) return "Recomendado manter: segurança, driver ou dispositivo.";
        if (t.Contains("onedrive")) return "Opcional: desative se não usa a sincronização automática do OneDrive.";
        if (OptionalHints.Any(t.Contains)) return "Opcional: pode ser desativado se você não precisa dele logo ao ligar o PC.";
        return "Revise: desative apenas se reconhecer o programa e não precisar dele na inicialização.";
    }
}

/// <summary>Lê tarefas agendadas com gatilho de logon ou inicialização via API COM do Agendador (somente leitura).</summary>
public static class ScheduledTaskReader
{
    public static List<StartupEntry> LogonTasks(CancellationToken ct)
    {
        var list = new List<StartupEntry>();
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t == null) return list;
            dynamic svc = Activator.CreateInstance(t)!;
            svc.Connect();
            Walk(svc.GetFolder("\\"), list, ct, 0);
        }
        catch { }
        return list;
    }

    private static void Walk(dynamic folder, List<StartupEntry> list, CancellationToken ct, int depth)
    {
        if (ct.IsCancellationRequested || depth > 8) return;
        try
        {
            string folderPath = folder.Path;
            if (!folderPath.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                foreach (dynamic task in folder.GetTasks(1))
                {
                    try
                    {
                        dynamic def = task.Definition;
                        var logon = false;
                        foreach (dynamic trig in def.Triggers) { int type = trig.Type; if (type is 8 or 9) logon = true; }
                        if (!logon) continue;
                        var exe = "";
                        foreach (dynamic act in def.Actions) { try { int at = act.Type; if (at == 0) { exe = Environment.ExpandEnvironmentVariables((string)act.Path).Trim('"'); break; } } catch { } }
                        list.Add(new StartupEntry
                        {
                            Name = (string)task.Name, Command = (string)task.Path, Path = exe, Source = "Tarefa agendada (logon/inicialização)", Scope = "Agendador de Tarefas",
                            Enabled = (bool)task.Enabled, CanToggle = false, Reason = "Gatilho de logon ou de inicialização do sistema",
                        });
                    }
                    catch { }
                }
            }
            foreach (dynamic sub in folder.GetFolders(0)) Walk(sub, list, ct, depth + 1);
        }
        catch { }
    }
}
