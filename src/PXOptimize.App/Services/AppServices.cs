using PXOptimize.AI;
using PXOptimize.Benchmarks;
using PXOptimize.Cleaner;
using PXOptimize.Core;
using PXOptimize.Diagnostics;
using PXOptimize.Domain;
using PXOptimize.Gaming;
using PXOptimize.Hardware;
using PXOptimize.Infrastructure;
using PXOptimize.Monitoring;
using PXOptimize.Optimization;
using PXOptimize.Recovery;

namespace PXOptimize.App.Services;

/// <summary>Fachada com os serviços registrados no contêiner de injeção de dependências, compartilhada pelos ViewModels.</summary>
public sealed class AppServices
{
    public AppServices(AppSettings settings, ILogService log, PxDatabase db, ISecretStore secrets, IElevationService elevation,
        HardwareCollector hardware, MetricsSampler sampler, AlertService alerts, AnalysisEngine analysis, StartupManager startup,
        ServiceManager services, PowerPlanManager power, ProgramsManager programs, RecoveryService recovery, BenchmarkRunner benchmarks,
        GameBooster booster, PxAssistant assistant, RepairCenter repair, CleanupEngine cleaner,
        IClientStore clients, UpdateService updates)
    {
        Clients = clients; Updates = updates;
        Settings = settings; Log = log; Db = db; Secrets = secrets; Elevation = elevation; Hardware = hardware; Sampler = sampler; Alerts = alerts;
        Analysis = analysis; Startup = startup; Services = services; Power = power; Programs = programs; Recovery = recovery; Benchmarks = benchmarks;
        Booster = booster; Assistant = assistant; Repair = repair; Cleaner = cleaner;
        LastScan = db.GetScans(1).FirstOrDefault();
    }

    public AppSettings Settings { get; }
    public ILogService Log { get; }
    public PxDatabase Db { get; }
    public ISecretStore Secrets { get; }
    public IElevationService Elevation { get; }
    public HardwareCollector Hardware { get; }
    public MetricsSampler Sampler { get; }
    public AlertService Alerts { get; }
    public AnalysisEngine Analysis { get; }
    public StartupManager Startup { get; }
    public ServiceManager Services { get; }
    public PowerPlanManager Power { get; }
    public ProgramsManager Programs { get; }
    public RecoveryService Recovery { get; }
    public BenchmarkRunner Benchmarks { get; }
    public GameBooster Booster { get; }
    public PxAssistant Assistant { get; }
    public RepairCenter Repair { get; }
    public CleanupEngine Cleaner { get; }
    public IClientStore Clients { get; }
    public UpdateService Updates { get; }

    private ScanResult? _lastScan;
    public ScanResult? LastScan
    {
        get => _lastScan;
        set { _lastScan = value; if (value != null) ScanCompleted?.Invoke(value); }
    }
    public event Action<ScanResult>? ScanCompleted;

    /// <summary>Navegação entre páginas (definida pela janela principal).</summary>
    public Action<string>? Navigate { get; set; }
    /// <summary>Mensagem rápida exibida na barra de status da janela principal.</summary>
    public Action<string>? Toast { get; set; }
}
