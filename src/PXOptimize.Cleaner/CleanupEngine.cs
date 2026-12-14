using System.Runtime.InteropServices;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Cleaner;

public sealed class CleanupCategory
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public List<string> Roots { get; init; } = new();
    public string Pattern { get; init; } = "*";
    public TimeSpan MinAge { get; init; } = TimeSpan.Zero;
    public bool DefaultSelected { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool IsRecycleBin { get; init; }
    public bool Recursive { get; init; } = true;
}

public sealed class CleanupItem
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime LastWrite { get; init; }
    public string CategoryId { get; init; } = "";
    public bool Selected { get; set; } = true;
}

public sealed class CategoryScan
{
    public CleanupCategory Category { get; init; } = new();
    public List<CleanupItem> Items { get; init; } = new();
    public long TotalBytes => Items.Sum(i => i.Size);
    public long RecycleBinBytes { get; set; }
    public long RecycleBinCount { get; set; }
    public string? Note { get; set; }
}

public sealed class CleanupReport
{
    public long FreedBytes { get; set; }
    public int FilesDeleted { get; set; }
    public int FilesSkipped { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>
/// Limpeza de arquivos com pré-visualização. Cada categoria tem raízes fixas; arquivos fora delas,
/// em pastas pessoais ou sensíveis, ou na lista de exclusões, nunca são removidos. Pontos de reparse não são seguidos.
/// </summary>
public sealed class CleanupEngine
{
    public static IReadOnlyList<CleanupCategory> Categories()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new List<CleanupCategory>
        {
            new() { Id = "user-temp", Name = "Arquivos temporários do usuário", Description = "Pasta %TEMP% do usuário. Arquivos em uso são ignorados; somente arquivos com mais de 24 h.", Roots = { Path.GetTempPath() }, MinAge = TimeSpan.FromHours(24), DefaultSelected = true },
            new() { Id = "win-temp", Name = "Arquivos temporários do Windows", Description = "C:\\Windows\\Temp (requer administrador). Somente arquivos com mais de 24 h.", Roots = { Path.Combine(win, "Temp") }, MinAge = TimeSpan.FromHours(24), RequiresAdmin = true },
            new() { Id = "thumbs", Name = "Cache de miniaturas", Description = "Banco de miniaturas do Explorador. É recriado automaticamente; arquivos em uso são ignorados.", Roots = { Path.Combine(local, @"Microsoft\Windows\Explorer") }, Pattern = "thumbcache_*.db", Recursive = false },
            new() { Id = "wer", Name = "Relatórios de erros do Windows", Description = "Relatórios de erros já processados (Windows Error Reporting).", Roots = { Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"), Path.Combine(progData, @"Microsoft\Windows\WER\ReportArchive") }, DefaultSelected = true },
            new() { Id = "shader", Name = "Cache de shaders", Description = "Caches de shaders do DirectX, NVIDIA e AMD. São recriados quando necessário (o primeiro carregamento de jogos pode ficar mais lento).",
                Roots = { Path.Combine(local, "D3DSCache"), Path.Combine(local, @"NVIDIA\DXCache"), Path.Combine(local, @"NVIDIA\GLCache"), Path.Combine(local, @"AMD\DxCache"), Path.Combine(local, @"AMD\GLCache"), Path.Combine(local, @"AMD\VkCache") } },
            new() { Id = "logs", Name = "Logs antigos de diagnóstico", Description = "Logs de diagnóstico do Windows com mais de 30 dias em pastas de log do usuário.", Roots = { Path.Combine(local, @"Microsoft\Windows\WebCache.old"), Path.Combine(local, "CrashDumps") }, MinAge = TimeSpan.FromDays(30) },
            new() { Id = "installer", Name = "Resíduos de instaladores", Description = "Pacotes baixados de atualizações de aplicativos já instalados (Downloaded Installations e Package Cache de usuário).", Roots = { Path.Combine(local, @"Downloaded Installations"), Path.Combine(local, @"Package Cache") }, MinAge = TimeSpan.FromDays(7) },
            new() { Id = "recycle", Name = "Lixeira", Description = "Esvazia a Lixeira. IRREVERSÍVEL: os itens não poderão ser recuperados.", IsRecycleBin = true },
        };
    }

    private readonly AppSettings? _settings;
    public CleanupEngine(AppSettings? settings = null) => _settings = settings;

    private bool IsExcluded(string path) => _settings != null && _settings.ExclusionList.Any(x => path.StartsWith(x, StringComparison.OrdinalIgnoreCase) || path.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    public Task<List<CategoryScan>> ScanAsync(IEnumerable<CleanupCategory> categories, CancellationToken ct = default) => Task.Run(() =>
    {
        var result = new List<CategoryScan>();
        foreach (var c in categories)
        {
            ct.ThrowIfCancellationRequested();
            var scan = new CategoryScan { Category = c };
            if (c.IsRecycleBin)
            {
                var info = RecycleBin.Query();
                scan.RecycleBinBytes = info.size; scan.RecycleBinCount = info.count;
            }
            else
            {
                foreach (var root in c.Roots.Where(Directory.Exists))
                {
                    foreach (var f in SafeEnumerate(root, c.Pattern, c.Recursive, ct))
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            if (c.MinAge > TimeSpan.Zero && DateTime.Now - fi.LastWriteTime < c.MinAge) continue;
                            if (!PathGuard.CanAutoClean(f, root) || IsExcluded(f)) continue;
                            scan.Items.Add(new CleanupItem { Path = f, Size = fi.Length, LastWrite = fi.LastWriteTime, CategoryId = c.Id });
                        }
                        catch { }
                    }
                }
                if (c.RequiresAdmin && scan.Items.Count == 0) scan.Note = "Sem acesso ou vazio. A limpeza desta categoria usa o processo de administrador.";
            }
            result.Add(scan);
        }
        return result;
    }, ct);

    /// <summary>Enumera arquivos sem seguir junções/links simbólicos e ignorando pastas inacessíveis.</summary>
    public static IEnumerable<string> SafeEnumerate(string root, string pattern, bool recursive, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
            try { files = Directory.GetFiles(dir, pattern); } catch { }
            foreach (var f in files) yield return f;
            if (!recursive) continue;
            try { dirs = Directory.GetDirectories(dir); } catch { }
            foreach (var d in dirs)
            {
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                stack.Push(d);
            }
        }
    }

    /// <summary>Remove os itens selecionados. Revalida cada caminho imediatamente antes da exclusão.</summary>
    public Task<CleanupReport> DeleteAsync(IEnumerable<CategoryScan> scans, IProgress<string>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        var report = new CleanupReport();
        foreach (var scan in scans)
        {
            var c = scan.Category;
            if (c.IsRecycleBin) continue; // a Lixeira é esvaziada por chamada dedicada, com confirmação própria
            foreach (var item in scan.Items.Where(i => i.Selected))
            {
                ct.ThrowIfCancellationRequested();
                var root = c.Roots.FirstOrDefault(r => PathGuard.IsUnder(item.Path, r));
                if (root == null || !PathGuard.CanAutoClean(item.Path, root) || IsExcluded(item.Path)) { report.FilesSkipped++; continue; }
                try
                {
                    var fi = new FileInfo(item.Path);
                    if (!fi.Exists) continue;
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) { report.FilesSkipped++; continue; }
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0) { report.FilesSkipped++; continue; }
                    var len = fi.Length;
                    fi.Delete();
                    report.FreedBytes += len;
                    report.FilesDeleted++;
                    if (report.FilesDeleted % 200 == 0) progress?.Report($"{report.FilesDeleted} arquivos removidos…");
                }
                catch (IOException) { report.FilesSkipped++; } // em uso
                catch (UnauthorizedAccessException) { report.FilesSkipped++; }
                catch (Exception ex) { report.Errors.Add($"{item.Path}: {ex.Message}"); }
            }
            foreach (var root in c.Roots.Where(Directory.Exists)) RemoveEmptyDirs(root, root);
        }
        return report;
    }, ct);

    private static void RemoveEmptyDirs(string dir, string root)
    {
        try
        {
            foreach (var d in Directory.GetDirectories(dir))
            {
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                RemoveEmptyDirs(d, root);
                if (!PathGuard.IsUnder(d, root) || PathGuard.Normalize(d).Equals(PathGuard.Normalize(root), StringComparison.OrdinalIgnoreCase)) continue;
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            }
        }
        catch { }
    }
}

public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    public static (long size, long count) Query()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    /// <summary>Esvazia a Lixeira. Deve ser chamado somente após confirmação explícita (nível 4, irreversível).</summary>
    public static bool Empty() => SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND) is 0 or unchecked((int)0x8000FFFF);

    /// <summary>Envia um arquivo para a Lixeira (recuperável pelo usuário).</summary>
    public static bool SendToRecycleBin(string path)
    {
        if (!PathGuard.CanUserRecycle(path)) return false;
        try
        {
            if (Directory.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return true;
        }
        catch { return false; }
    }
}
