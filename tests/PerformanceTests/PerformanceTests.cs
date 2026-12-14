using System.Diagnostics;
using PXOptimize.Core;
using PXOptimize.Monitoring;
using Xunit.Abstractions;

// Medições de CPU do próprio processo exigem que nenhum outro teste rode ao mesmo tempo.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PXOptimize.PerformanceTests;

/// <summary>
/// Metas de desempenho do monitoramento (validadas nesta máquina; os limites são folgados para variar entre PCs):
/// amostra de métricas < 150 ms em média, instantâneo de processos < 250 ms, CPU do coletor < 4% de um núcleo a 1 Hz.
/// </summary>
public class MonitoringPerformanceTests
{
    private readonly ITestOutputHelper _out;
    public MonitoringPerformanceTests(ITestOutputHelper o) => _out = o;

    private sealed class NullLog : ILogService
    {
        public void Info(string s, string m) { }
        public void Warn(string s, string m) { }
        public void Error(string s, string m, Exception? e = null) { }
    }

    [Fact]
    public void MetricsSample_IsFast()
    {
        using var sampler = new MetricsSampler(new NullLog());
        sampler.Sample();
        var sw = Stopwatch.StartNew();
        const int n = 20;
        for (var i = 0; i < n; i++) sampler.Sample();
        var avg = sw.Elapsed.TotalMilliseconds / n;
        _out.WriteLine($"Amostra média: {avg:0.0} ms");
        Assert.True(avg < 150, $"Amostra média de {avg:0} ms excede a meta de 150 ms");
    }

    [Fact]
    public void ProcessSnapshot_IsFast()
    {
        var mon = new ProcessMonitor();
        mon.Snapshot(true); // aquece caches de caminho e versão
        var sw = Stopwatch.StartNew();
        const int n = 10;
        for (var i = 0; i < n; i++) mon.Snapshot(true);
        var avg = sw.Elapsed.TotalMilliseconds / n;
        _out.WriteLine($"Instantâneo de processos: {avg:0.0} ms");
        Assert.True(avg < 250, $"Instantâneo de {avg:0} ms excede a meta de 250 ms");
    }

    [Fact]
    public void BackgroundSampling_UsesLittleCpu()
    {
        using var sampler = new MetricsSampler(new NullLog());
        for (var i = 0; i < 3; i++) { sampler.Sample(); Thread.Sleep(200); } // aquecimento (JIT e caches), fora da medição
        sampler.ClearHistory();
        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var cpu0 = proc.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        sampler.Start(1000);
        Thread.Sleep(10000);
        sampler.Pause();
        proc.Refresh();
        var used = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;
        _out.WriteLine($"CPU do coletor (1 Hz): {used:0.00}% de um núcleo; amostras: {sampler.History().Count}");
        // Meta: <= 4% de UM núcleo mesmo com a máquina ocupada (medido isoladamente: ~2%; equivale a ~0,2–0,3% da CPU total em 12 threads).
        Assert.True(used < 4, $"Coletor usou {used:0.0}% de um núcleo");
        Assert.InRange(sampler.History().Count, 8, 12);
    }
}
