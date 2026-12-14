using System.Diagnostics;
using System.Runtime.InteropServices;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Monitoring;

namespace PXOptimize.Benchmarks;

public sealed class BenchmarkOptions
{
    public int DurationSeconds { get; set; } = 10;
    public double? ThermalLimitC { get; set; } = 95;
    public string DiskTestFolder { get; set; } = Path.GetTempPath();
    public int DiskFileMb { get; set; } = 512;
}

/// <summary>
/// Benchmarks com metodologia própria e documentada (PX-v1). Os resultados são exibidos em unidades físicas
/// (MB/s, GB/s, ns, operações/s) e comparados somente com resultados da mesma metodologia. Não há pontuação inventada.
/// </summary>
public sealed class BenchmarkRunner
{
    public const string Methodology = "PX-v1";
    private readonly MetricsSampler _sampler;
    private readonly IHistoryStore _history;

    public BenchmarkRunner(MetricsSampler sampler, IHistoryStore history) { _sampler = sampler; _history = history; }

    public static readonly IReadOnlyDictionary<string, string> Tests = new Dictionary<string, string>
    {
        ["cpu-single"] = "Processador single-core (Mandelbrot + ordenação, 1 thread)",
        ["cpu-multi"] = "Processador multi-core (mesma carga em todas as threads)",
        ["ram-bandwidth"] = "Memória RAM — largura de banda de cópia",
        ["ram-latency"] = "Memória RAM — latência de acesso aleatório",
        ["disk-write"] = "Disco — gravação sequencial (sem cache)",
        ["disk-read"] = "Disco — leitura sequencial (sem cache)",
        ["disk-4k"] = "Disco — leitura aleatória 4 KB (QD1)",
    };

    private void CheckThermal(BenchmarkOptions o, CancellationTokenSource cts, List<string> notes)
    {
        if (o.ThermalLimitC is not double limit) return;
        var s = _sampler.Latest;
        var t = s?.Temperatures.Count > 0 ? s.Temperatures.Max(x => x.Celsius) : (double?)null;
        if (t >= limit)
        {
            notes.Add($"Teste interrompido: temperatura {t:0} °C atingiu o limite de {limit:0} °C.");
            cts.Cancel();
        }
    }

    public async Task<BenchmarkResult> RunAsync(string test, BenchmarkOptions o, IProgress<string>? progress, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var notes = new List<string>();
        using var thermal = new Timer(_ => CheckThermal(o, cts, notes), null, 1000, 1000);
        BenchmarkResult r;
        try
        {
            r = test switch
            {
                "cpu-single" => await Task.Run(() => Cpu(1, o.DurationSeconds, cts.Token), cts.Token),
                "cpu-multi" => await Task.Run(() => Cpu(Environment.ProcessorCount, o.DurationSeconds, cts.Token), cts.Token),
                "ram-bandwidth" => await Task.Run(() => RamBandwidth(o.DurationSeconds, cts.Token), cts.Token),
                "ram-latency" => await Task.Run(() => RamLatency(cts.Token), cts.Token),
                "disk-write" or "disk-read" or "disk-4k" => await Task.Run(() => Disk(test, o, progress, cts.Token), cts.Token),
                _ => throw new ArgumentException("Teste desconhecido")
            };
        }
        catch (OperationCanceledException) when (notes.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", notes));
        }
        r.Test = test;
        r.Methodology = Methodology;
        r.Timestamp = DateTime.Now;
        _history.AddBenchmark(r);
        return r;
    }

    // ---------- CPU ----------
    private static BenchmarkResult Cpu(int threads, int seconds, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        long totalOps = 0;
        var tasks = Enumerable.Range(0, threads).Select(i => Task.Factory.StartNew(() =>
        {
            long ops = 0;
            var rng = new Random(1234 + i);
            var arr = new int[4096];
            while (deadline.Elapsed.TotalSeconds < seconds)
            {
                ct.ThrowIfCancellationRequested();
                ops += Mandelbrot(64, 64, 200);
                for (var k = 0; k < arr.Length; k++) arr[k] = rng.Next();
                Array.Sort(arr);
                ops += arr.Length;
            }
            Interlocked.Add(ref totalOps, ops);
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Task.WaitAll(tasks, ct);
        var elapsed = deadline.Elapsed.TotalSeconds;
        var value = totalOps / elapsed / 1e6;
        return new BenchmarkResult { Value = Math.Round(value, 2), Unit = "milhões de operações/s", Details = $"{threads} thread(s), {elapsed:0.0} s. Carga: Mandelbrot 64x64 (200 iterações) + ordenação de 4096 inteiros." };
    }

    private static long Mandelbrot(int w, int h, int maxIter)
    {
        long iters = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double cr = x * 3.0 / w - 2.0, ci = y * 2.0 / h - 1.0, zr = 0, zi = 0;
                var n = 0;
                while (n < maxIter && zr * zr + zi * zi < 4) { var t = zr * zr - zi * zi + cr; zi = 2 * zr * zi + ci; zr = t; n++; }
                iters += n;
            }
        return iters;
    }

    // ---------- RAM ----------
    private static BenchmarkResult RamBandwidth(int seconds, CancellationToken ct)
    {
        const int size = 256 * 1024 * 1024;
        var src = GC.AllocateUninitializedArray<byte>(size);
        var dst = GC.AllocateUninitializedArray<byte>(size);
        new Random(1).NextBytes(src.AsSpan(0, 1 << 20));
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < Math.Max(3, seconds / 2))
        {
            ct.ThrowIfCancellationRequested();
            src.AsSpan().CopyTo(dst);
            bytes += size;
        }
        var gbps = bytes * 2 / sw.Elapsed.TotalSeconds / 1e9; // leitura + gravação
        return new BenchmarkResult { Value = Math.Round(gbps, 2), Unit = "GB/s", Details = "Cópia de buffer de 256 MB (leitura + gravação), uma thread." };
    }

    private static BenchmarkResult RamLatency(CancellationToken ct)
    {
        const int count = 32 * 1024 * 1024; // 32 M índices = 128 MB (excede caches)
        var next = new int[count];
        var perm = Enumerable.Range(0, count).ToArray();
        var rng = new Random(42);
        for (var i = count - 1; i > 0; i--) { var j = rng.Next(i + 1); (perm[i], perm[j]) = (perm[j], perm[i]); }
        for (var i = 0; i < count - 1; i++) next[perm[i]] = perm[i + 1];
        next[perm[count - 1]] = perm[0];
        ct.ThrowIfCancellationRequested();
        const int steps = 20_000_000;
        var p = 0;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < steps; i++) p = next[p];
        sw.Stop();
        GC.KeepAlive(p);
        return new BenchmarkResult { Value = Math.Round(sw.Elapsed.TotalMilliseconds * 1e6 / steps, 1), Unit = "ns por acesso", Details = "Encadeamento de ponteiros aleatório em 128 MB (inclui efeitos de TLB)." };
    }

    // ---------- Disco ----------
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    private static unsafe BenchmarkResult Disk(string test, BenchmarkOptions o, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(o.DiskTestFolder);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(o.DiskTestFolder))!).AvailableFreeSpace;
        long fileSize = (long)o.DiskFileMb * 1024 * 1024;
        if (free < fileSize * 2) throw new InvalidOperationException("Espaço livre insuficiente para o teste de disco.");
        var path = Path.Combine(o.DiskTestFolder, $"pxbench_{Guid.NewGuid():N}.tmp");
        const int block = 4 * 1024 * 1024;
        var buf = (byte*)NativeMemory.AlignedAlloc(block, 4096);
        try
        {
            var span = new Span<byte>(buf, block);
            new Random(7).NextBytes(span);
            progress?.Report("Gravando arquivo de teste…");
            var sw = Stopwatch.StartNew();
            using (var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, NoBuffering | FileOptions.WriteThrough))
            {
                for (long off = 0; off < fileSize; off += block) { ct.ThrowIfCancellationRequested(); RandomAccess.Write(h, span, off); }
            }
            var writeMbps = fileSize / sw.Elapsed.TotalSeconds / 1e6;
            if (test == "disk-write") return new BenchmarkResult { Value = Math.Round(writeMbps, 1), Unit = "MB/s", Details = $"Arquivo de {o.DiskFileMb} MB, blocos de 4 MB, sem cache do Windows, em {o.DiskTestFolder}." };

            if (test == "disk-read")
            {
                progress?.Report("Lendo arquivo de teste…");
                sw.Restart();
                using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, NoBuffering);
                for (long off = 0; off < fileSize; off += block) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, span, off); }
                return new BenchmarkResult { Value = Math.Round(fileSize / sw.Elapsed.TotalSeconds / 1e6, 1), Unit = "MB/s", Details = $"Arquivo de {o.DiskFileMb} MB, blocos de 4 MB, sem cache do Windows." };
            }

            progress?.Report("Leituras aleatórias de 4 KB…");
            var small = new Span<byte>(buf, 4096);
            var rng = new Random(9);
            var blocks = fileSize / 4096;
            long ops = 0;
            sw.Restart();
            using (var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, NoBuffering))
            {
                while (sw.Elapsed.TotalSeconds < Math.Max(3, o.DurationSeconds / 2))
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Read(h, small, rng.NextInt64(blocks) * 4096);
                    ops++;
                }
            }
            return new BenchmarkResult { Value = Math.Round(ops / sw.Elapsed.TotalSeconds, 0), Unit = "IOPS", Details = $"Leitura aleatória 4 KB, fila 1, arquivo de {o.DiskFileMb} MB, sem cache." };
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>Tempo de inicialização do último boot (evento 100 de Diagnostics-Performance), quando acessível.</summary>
    public static string LastBootDuration()
    {
        var e = Hardware.EventReader.BootPerformance(1).FirstOrDefault();
        if (e == null) return "Não disponível (o log de desempenho de inicialização exige administrador ou está desativado).";
        var m = System.Text.RegularExpressions.Regex.Match(e.Message, @"(\d[\d\.]*)\s*ms");
        return m.Success ? $"{m.Groups[1].Value} ms (boot de {e.Time:dd/MM/yyyy HH:mm})" : e.Message;
    }
}
