using System.Security.Cryptography;
using PXOptimize.Core;

namespace PXOptimize.Cleaner;

public sealed class FoundFile
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime LastWrite { get; init; }
    public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
    public string Hash { get; set; } = "";
    public int Group { get; set; }
    public bool Selected { get; set; }
    public string SizeText => Fmt.Bytes(Size);
}

public sealed class FolderUsage
{
    public string Path { get; init; } = "";
    public long Size { get; set; }
    public int Files { get; set; }
    public string SizeText => Fmt.Bytes(Size);
}

public sealed class ExtensionUsage
{
    public string Extension { get; init; } = "";
    public long Size { get; set; }
    public int Files { get; set; }
    public string SizeText => Fmt.Bytes(Size);
}

/// <summary>Localizadores de arquivos grandes, antigos, duplicados e pastas vazias. Nenhum deles exclui nada automaticamente.</summary>
public static class FileFinders
{
    public static Task<List<FoundFile>> LargeFilesAsync(string root, long minBytes, int max, CancellationToken ct) => Task.Run(() =>
        CleanupEngine.SafeEnumerate(root, "*", true, ct)
            .Select(TryInfo).Where(f => f != null && f.Size >= minBytes).Select(f => f!)
            .OrderByDescending(f => f.Size).Take(max).ToList(), ct);

    public static Task<List<FoundFile>> OldFilesAsync(string root, TimeSpan olderThan, long minBytes, CancellationToken ct) => Task.Run(() =>
    {
        var cut = DateTime.Now - olderThan;
        return CleanupEngine.SafeEnumerate(root, "*", true, ct)
            .Select(TryInfo).Where(f => f != null && f.LastWrite < cut && f.Size >= minBytes).Select(f => f!)
            .OrderBy(f => f.LastWrite).Take(5000).ToList();
    }, ct);

    /// <summary>
    /// Duplicados por conteúdo: agrupa por tamanho, depois por hash parcial (primeiros 64 KB) e confirma com SHA-256 completo.
    /// O nome do arquivo não é usado como critério.
    /// </summary>
    public static Task<List<FoundFile>> DuplicatesAsync(string root, long minBytes, IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var bySize = CleanupEngine.SafeEnumerate(root, "*", true, ct)
            .Select(TryInfo).Where(f => f != null && f.Size >= minBytes).Select(f => f!)
            .GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
        var result = new List<FoundFile>();
        var group = 0;
        var done = 0;
        foreach (var sizeGroup in bySize)
        {
            ct.ThrowIfCancellationRequested();
            var byPartial = sizeGroup.GroupBy(f => HashFile(f.Path, 64 * 1024)).Where(g => g.Key != null && g.Count() > 1);
            foreach (var pg in byPartial)
            {
                foreach (var full in pg.GroupBy(f => HashFile(f.Path, null)).Where(g => g.Key != null && g.Count() > 1))
                {
                    group++;
                    var first = true;
                    foreach (var f in full.OrderBy(f => f.LastWrite))
                    {
                        f.Hash = full.Key!; f.Group = group;
                        f.Selected = !first; // mantém o mais antigo desmarcado por padrão
                        first = false;
                        result.Add(f);
                    }
                }
            }
            if (++done % 50 == 0) progress?.Report($"{done}/{bySize.Count} grupos de tamanho verificados…");
        }
        return result;
    }, ct);

    public static string? HashFile(string path, int? maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var sha = SHA256.Create();
            if (maxBytes is int m)
            {
                var buf = new byte[Math.Min(m, (int)Math.Min(int.MaxValue, fs.Length))];
                var read = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
                return Convert.ToHexString(sha.ComputeHash(buf, 0, read));
            }
            return Convert.ToHexString(sha.ComputeHash(fs));
        }
        catch { return null; }
    }

    public static Task<List<string>> EmptyFoldersAsync(string root, CancellationToken ct) => Task.Run(() =>
    {
        var list = new List<string>();
        void Walk(string d)
        {
            ct.ThrowIfCancellationRequested();
            string[] subs;
            try { subs = Directory.GetDirectories(d); } catch { return; }
            foreach (var s in subs)
            {
                try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                Walk(s);
                try { if (!Directory.EnumerateFileSystemEntries(s).Any() && !PathGuard.IsSensitive(s)) list.Add(s); } catch { }
            }
        }
        Walk(root);
        return list;
    }, ct);

    /// <summary>Consumo por subpasta de primeiro nível e por extensão (mapa de ocupação).</summary>
    public static Task<(List<FolderUsage> folders, List<ExtensionUsage> extensions, long total)> AnalyzeAsync(string root, CancellationToken ct) => Task.Run(() =>
    {
        var folders = new Dictionary<string, FolderUsage>(StringComparer.OrdinalIgnoreCase);
        var exts = new Dictionary<string, ExtensionUsage>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var rootNorm = PathGuard.Normalize(root);
        foreach (var f in CleanupEngine.SafeEnumerate(root, "*", true, ct))
        {
            var fi = TryInfo(f);
            if (fi == null) continue;
            total += fi.Size;
            var rel = PathGuard.Normalize(f)[rootNorm.Length..].TrimStart('\\');
            var top = rel.Contains('\\') ? Path.Combine(rootNorm, rel[..rel.IndexOf('\\')]) : "(arquivos na raiz)";
            if (!folders.TryGetValue(top, out var fu)) folders[top] = fu = new FolderUsage { Path = top };
            fu.Size += fi.Size; fu.Files++;
            var ext = string.IsNullOrEmpty(fi.Extension) ? "(sem extensão)" : fi.Extension;
            if (!exts.TryGetValue(ext, out var eu)) exts[ext] = eu = new ExtensionUsage { Extension = ext };
            eu.Size += fi.Size; eu.Files++;
        }
        return (folders.Values.OrderByDescending(x => x.Size).ToList(), exts.Values.OrderByDescending(x => x.Size).Take(50).ToList(), total);
    }, ct);

    private static FoundFile? TryInfo(string path)
    {
        try { var fi = new FileInfo(path); return new FoundFile { Path = path, Size = fi.Length, LastWrite = fi.LastWriteTime }; }
        catch { return null; }
    }
}
