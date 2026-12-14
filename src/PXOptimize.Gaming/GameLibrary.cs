using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Monitoring;
using PXOptimize.Optimization;

namespace PXOptimize.Gaming;

/// <summary>Detecção de jogos instalados lendo manifestos e registros oficiais de cada plataforma (somente leitura).</summary>
public static class GameLibrary
{
    public static Task<List<GameEntry>> DetectAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var list = new List<GameEntry>();
        void Safe(Action a) { try { a(); } catch { } }
        Safe(() => list.AddRange(Steam()));
        Safe(() => list.AddRange(Epic()));
        Safe(() => list.AddRange(Gog()));
        Safe(() => list.AddRange(Ubisoft()));
        Safe(() => list.AddRange(Xbox()));
        Safe(() => list.AddRange(ByPublisher()));
        return list.GroupBy(g => (g.Name.ToLowerInvariant(), g.Platform)).Select(g => g.First()).OrderBy(g => g.Name).ToList();
    }, ct);

    // ---- Steam: libraryfolders.vdf + appmanifest_*.acf ----
    public static IEnumerable<GameEntry> Steam()
    {
        var steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                        ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (string.IsNullOrEmpty(steamPath)) yield break;
        steamPath = steamPath.Replace('/', '\\');
        var libs = new List<string> { steamPath };
        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf)) libs.AddRange(VdfValues(File.ReadAllText(vdf), "path").Select(p => p.Replace(@"\\", @"\")));
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(acf);
                var name = VdfValues(text, "name").FirstOrDefault();
                var dir = VdfValues(text, "installdir").FirstOrDefault();
                var id = VdfValues(text, "appid").FirstOrDefault();
                if (name == null || dir == null || id == null) continue;
                if (Regex.IsMatch(name, @"Steamworks|Redistributable|Proton|Steam Linux Runtime|SteamVR", RegexOptions.IgnoreCase)) continue;
                long.TryParse(VdfValues(text, "SizeOnDisk").FirstOrDefault(), out var size);
                yield return new GameEntry { Name = name, Platform = "Steam", InstallPath = Path.Combine(apps, "common", dir), LaunchUri = $"steam://rungameid/{id}", SizeBytes = size > 0 ? size : null };
            }
        }
    }

    public static IEnumerable<string> VdfValues(string text, string key) =>
        Regex.Matches(text, "\"" + Regex.Escape(key) + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value);

    // ---- Epic Games: manifestos .item (JSON) ----
    public static IEnumerable<GameEntry> Epic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.GetFiles(dir, "*.item"))
        {
            GameEntry? g = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var r = doc.RootElement;
                var name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                var loc = r.TryGetProperty("InstallLocation", out var l) ? l.GetString() : null;
                var exe = r.TryGetProperty("LaunchExecutable", out var e) ? e.GetString() : null;
                var app = r.TryGetProperty("AppName", out var a) ? a.GetString() : null;
                if (name != null && loc != null)
                    g = new GameEntry { Name = name, Platform = "Epic Games", InstallPath = loc, Executable = exe != null ? Path.Combine(loc, exe) : "", LaunchUri = app != null ? $"com.epicgames.launcher://apps/{app}?action=launch&silent=true" : "" };
            }
            catch { }
            if (g != null) yield return g;
        }
    }

    // ---- GOG Galaxy ----
    public static IEnumerable<GameEntry> Gog()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            var name = k?.GetValue("gameName") as string;
            var path = k?.GetValue("path") as string;
            if (name == null || path == null) continue;
            yield return new GameEntry { Name = name, Platform = "GOG", InstallPath = path, Executable = k!.GetValue("exe") as string ?? "" };
        }
    }

    // ---- Ubisoft Connect ----
    public static IEnumerable<GameEntry> Ubisoft()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root == null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(id);
            var dir = (k?.GetValue("InstallDir") as string)?.Replace('/', '\\').TrimEnd('\\');
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            yield return new GameEntry { Name = Path.GetFileName(dir), Platform = "Ubisoft Connect", InstallPath = dir, LaunchUri = $"uplay://launch/{id}/0" };
        }
    }

    // ---- Xbox (pasta XboxGames nas unidades) ----
    public static IEnumerable<GameEntry> Xbox()
    {
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            var dir = Path.Combine(d.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(dir)) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var g in subs)
                if (Directory.Exists(Path.Combine(g, "Content")))
                    yield return new GameEntry { Name = Path.GetFileName(g), Platform = "Xbox", InstallPath = g };
        }
    }

    // ---- EA App, Battle.net, Riot, Rockstar: pelo editor registrado no desinstalador ----
    public static IEnumerable<GameEntry> ByPublisher()
    {
        var map = new (string publisher, string platform, string[] skip)[]
        {
            ("Electronic Arts", "EA App", new[] { "EA app", "Origin" }),
            ("Blizzard Entertainment", "Battle.net", new[] { "Battle.net" }),
            ("Riot Games", "Riot Games", new[] { "Riot Client", "Riot Vanguard" }),
            ("Rockstar Games", "Rockstar Games Launcher", new[] { "Rockstar Games Launcher", "Social Club" }),
        };
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var root = hive.OpenSubKey(path);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                var pub = k?.GetValue("Publisher") as string ?? "";
                var name = k?.GetValue("DisplayName") as string ?? "";
                var m = map.FirstOrDefault(x => pub.Contains(x.publisher, StringComparison.OrdinalIgnoreCase));
                if (m.platform == null || string.IsNullOrWhiteSpace(name) || m.skip.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;
                yield return new GameEntry { Name = name, Platform = m.platform, InstallPath = (k!.GetValue("InstallLocation") as string ?? "").Trim('"') };
            }
        }
    }
}

public sealed class GameRequirements
{
    public int? MinCores { get; set; }
    public double? MinRamGb { get; set; }
    public double? MinVramGb { get; set; }
    public double? MinStorageGb { get; set; }
    public int? RecCores { get; set; }
    public double? RecRamGb { get; set; }
    public double? RecVramGb { get; set; }
}

public sealed record RequirementCheck(string Item, string Yours, string Minimum, string Recommended, string Verdict);

/// <summary>Compara o hardware detectado com requisitos informados pelo usuário (copiados da página oficial do jogo).</summary>
public static class RequirementsChecker
{
    public static (string verdict, List<RequirementCheck> rows) Check(SystemSnapshot s, GameRequirements r, long freeBytesOnTarget)
    {
        var rows = new List<RequirementCheck>();
        var states = new List<int>(); // 2 = recomendado, 1 = mínimo, 0 = abaixo, -1 = sem dados
        void Row(string item, double? mine, double? min, double? rec, string unit)
        {
            string Fmt(double? v) => v.HasValue ? $"{v:0.#} {unit}" : "—";
            int st;
            if (mine == null || (min == null && rec == null)) st = -1;
            else if (rec != null && mine >= rec) st = 2;
            else if (min == null || mine >= min) st = 1;
            else st = 0;
            states.Add(st);
            rows.Add(new RequirementCheck(item, Fmt(mine), Fmt(min), Fmt(rec), st switch { 2 => "Atende ao recomendado", 1 => "Atende ao mínimo", 0 => "Abaixo do mínimo", _ => "Informações insuficientes" }));
        }
        Row("Núcleos do processador", s.Cpu.Cores, r.MinCores, r.RecCores, "núcleos");
        Row("Memória RAM", s.Memory.TotalBytes > 0 ? s.Memory.TotalBytes / 1073741824.0 : null, r.MinRamGb, r.RecRamGb, "GB");
        var vram = s.Gpus.Where(g => g.VramBytes.HasValue).Select(g => g.VramBytes!.Value).DefaultIfEmpty(0).Max();
        Row("VRAM (placa de vídeo)", vram > 0 ? vram / 1073741824.0 : null, r.MinVramGb, r.RecVramGb, "GB");
        Row("Espaço livre", freeBytesOnTarget > 0 ? freeBytesOnTarget / 1073741824.0 : null, r.MinStorageGb, null, "GB");
        var known = states.Where(x => x >= 0).ToList();
        string verdict = known.Count == 0 ? "Informações insuficientes"
            : known.Any(x => x == 0) ? (known.All(x => x == 0) ? "Abaixo dos requisitos" : "Compatibilidade parcial")
            : states.Contains(-1) ? "Compatível nos itens verificados (há itens sem dados)"
            : "Compatível";
        rows.Add(new RequirementCheck("Modelo da CPU/GPU", $"{s.Cpu.Name} / {string.Join(", ", s.Gpus.Select(g => g.Name))}", "Compare o modelo", "manualmente", "Desempenho relativo entre modelos não é estimado sem base de dados confiável"));
        return (verdict, rows);
    }
}

/// <summary>
/// Game Booster: aplica um plano de energia autorizado, eleva a prioridade do jogo (opcional), suspende tarefas próprias
/// do PX Optimize e restaura tudo quando o jogo é fechado. Não injeta código em jogos (compatível com anticheat).
/// </summary>
public sealed class GameBooster
{
    private readonly PowerPlanManager _power;
    private readonly ProcessMonitor _procs = new();
    private readonly AlertService _alerts;
    private string? _previousPlan;
    private CancellationTokenSource? _watch;
    public bool Active { get; private set; }
    public string Status { get; private set; } = "Inativo";
    public event Action<string>? StatusChanged;

    public GameBooster(PowerPlanManager power, AlertService alerts) { _power = power; _alerts = alerts; }

    private void Set(string s) { Status = s; StatusChanged?.Invoke(s); }

    public async Task<(bool ok, string message)> LaunchAsync(GameEntry g, string? powerPlanGuid)
    {
        if (Active) return (false, "Já existe um jogo com o Booster ativo.");
        var current = await PowerPlanManager.ActiveAsync();
        _previousPlan = current?.Guid;
        if (!string.IsNullOrEmpty(powerPlanGuid) && powerPlanGuid != current?.Guid)
        {
            var (ok, msg) = await _power.SetActiveAsync(powerPlanGuid, $"Modo Gamer: {g.Name}");
            if (!ok) return (false, msg);
        }
        _alerts.Quiet = true;
        Active = true;
        try
        {
            if (!string.IsNullOrEmpty(g.LaunchUri)) Process.Start(new ProcessStartInfo(g.LaunchUri) { UseShellExecute = true });
            else if (File.Exists(g.Executable)) Process.Start(new ProcessStartInfo(g.Executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(g.Executable)! });
            else { await StopAsync("Executável não encontrado."); return (false, "Não há executável nem link de inicialização para este jogo. Edite o perfil e informe o executável."); }
        }
        catch (Exception ex) { await StopAsync(ex.Message); return (false, ex.Message); }
        _watch = new CancellationTokenSource();
        _ = WatchAsync(g, _watch.Token);
        Set($"Booster ativo: {g.Name}");
        return (true, $"'{g.Name}' iniciado com o Booster. As configurações serão restauradas quando o jogo for fechado.");
    }

    private async Task WatchAsync(GameEntry g, CancellationToken ct)
    {
        var root = g.InstallPath;
        var seen = false;
        var goneSince = DateTime.MinValue;
        var started = DateTime.Now;
        var prioritized = new HashSet<int>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(3000, ct);
                var running = string.IsNullOrEmpty(root) ? new List<ProcessEntry>() :
                    _procs.Snapshot().Where(p => p.Path.Length > 0 && PathGuard.IsUnder(p.Path, root)).ToList();
                if (running.Count > 0)
                {
                    seen = true; goneSince = DateTime.MinValue;
                    if (g.RaisePriority)
                        foreach (var p in running.Where(p => prioritized.Add(p.Pid)))
                            ProcessMonitor.SetPriority(p, ProcessPriorityClass.AboveNormal);
                }
                else if (seen)
                {
                    if (goneSince == DateTime.MinValue) goneSince = DateTime.Now;
                    else if ((DateTime.Now - goneSince).TotalSeconds >= 15) break;
                }
                else if ((DateTime.Now - started).TotalMinutes > 10) break; // o jogo nunca foi detectado
            }
        }
        catch (OperationCanceledException) { }
        await StopAsync(seen ? "Jogo fechado." : "O processo do jogo não foi detectado na pasta de instalação.");
    }

    public async Task StopAsync(string reason)
    {
        _watch?.Cancel();
        if (_previousPlan != null)
        {
            var now = await PowerPlanManager.ActiveAsync();
            if (now?.Guid != _previousPlan) await _power.SetActiveAsync(_previousPlan, "Modo Gamer finalizado");
            _previousPlan = null;
        }
        _alerts.Quiet = false;
        Active = false;
        Set($"Inativo — {reason} Configurações restauradas.");
    }
}
