using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Monitoring;

namespace PXOptimize.App.Services;

/// <summary>
/// Dados ao vivo para a interface: recebe amostras do MetricsSampler (thread de fundo) e publica no thread da interface.
/// Atualizações de tela são suspensas quando a janela está minimizada para economizar recursos.
/// </summary>
public sealed partial class LiveData : ObservableObject
{
    public const int Points = 120;
    private readonly Queue<double> _qCpu = new(), _qRam = new(), _qGpu = new(), _qDisk = new(), _qRx = new(), _qTx = new(), _qTemp = new();
    public bool UiActive { get; set; } = true;

    [ObservableProperty] private MetricsSample? _sample;
    [ObservableProperty] private double[] _cpuSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _ramSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _gpuSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _diskSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _rxSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _txSeries = Array.Empty<double>();
    [ObservableProperty] private double[] _tempSeries = Array.Empty<double>();
    [ObservableProperty] private string _cpuText = "—";
    [ObservableProperty] private string _ramText = "—";
    [ObservableProperty] private string _gpuText = "—";
    [ObservableProperty] private string _diskText = "—";
    [ObservableProperty] private string _netText = "—";
    [ObservableProperty] private string _tempText = "—";
    [ObservableProperty] private double _cpu;
    [ObservableProperty] private double _ram;
    [ObservableProperty] private double _gpu;
    [ObservableProperty] private double _maxTemp;
    [ObservableProperty] private bool _hasGpu;
    [ObservableProperty] private bool _hasTemp;

    public event Action<MetricsSample>? Updated;

    public LiveData(MetricsSampler sampler) => sampler.SampleReady += OnSample;

    private void OnSample(MetricsSample s)
    {
        if (!UiActive) return;
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(s));
    }

    private static double[] Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > Points) q.Dequeue();
        return q.ToArray();
    }

    private void Apply(MetricsSample s)
    {
        Sample = s;
        Cpu = s.CpuPercent; Ram = s.RamPercent; Gpu = s.GpuPercent ?? 0; HasGpu = s.GpuPercent.HasValue;
        CpuSeries = Push(_qCpu, s.CpuPercent);
        RamSeries = Push(_qRam, s.RamPercent);
        GpuSeries = Push(_qGpu, s.GpuPercent ?? 0);
        DiskSeries = Push(_qDisk, s.DiskActivePercent);
        RxSeries = Push(_qRx, s.NetRxBps);
        TxSeries = Push(_qTx, s.NetTxBps);
        CpuText = $"{s.CpuPercent:0}%" + (s.CpuFrequencyMhz is double f ? $" · {f / 1000:0.00} GHz" : "");
        RamText = $"{s.RamPercent:0}% · {Fmt.Bytes(s.RamUsedBytes)} / {Fmt.Bytes(s.RamTotalBytes)}";
        GpuText = s.GpuPercent is double g ? $"{g:0}%" + (s.VramUsedBytes is long v ? $" · VRAM {Fmt.Bytes(v)}" : "") : NA.Text;
        DiskText = $"{s.DiskActivePercent:0}% ativo · L {Fmt.Rate(s.DiskReadBps)} · G {Fmt.Rate(s.DiskWriteBps)}";
        NetText = $"↓ {Fmt.Bits(s.NetRxBps)}   ↑ {Fmt.Bits(s.NetTxBps)}";
        HasTemp = s.Temperatures.Count > 0;
        MaxTemp = HasTemp ? s.Temperatures.Max(t => t.Celsius) : 0;
        TempSeries = Push(_qTemp, MaxTemp);
        TempText = HasTemp ? string.Join("  ·  ", s.Temperatures.Select(t => $"{t.Sensor}: {t.Celsius:0} °C")) : "Nenhum sensor de temperatura acessível";
        Updated?.Invoke(s);
    }
}
