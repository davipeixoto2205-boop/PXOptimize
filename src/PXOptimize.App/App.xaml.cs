using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PXOptimize.AI;
using PXOptimize.App.Services;
using PXOptimize.App.ViewModels;
using PXOptimize.App.Views;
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
using PXOptimize.Reporting;

namespace PXOptimize.App;

public partial class App : Application
{
    public static AppServices? Services { get; private set; }
    private static ServiceProvider? _provider;
    private static System.Windows.Forms.NotifyIcon? _tray;
    private static CompactWindow? _compact;
    private Mutex? _mutex;
    private EventWaitHandle? _activate;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Fmt.PtBr;
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => _provider?.GetService<ILogService>()?.Error("App", "Exceção não tratada", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { _provider?.GetService<ILogService>()?.Error("App", "Tarefa com exceção não observada", a.Exception); a.SetObserved(); };

        var scheduled = e.Args.FirstOrDefault(a => a.StartsWith("--scheduled-", StringComparison.Ordinal));
        if (scheduled == null)
        {
            _mutex = new Mutex(true, "PXOptimize.SingleInstance", out var first);
            _activate = new EventWaitHandle(false, EventResetMode.AutoReset, "PXOptimize.Activate");
            if (!first) { _activate.Set(); Shutdown(); return; }
            new Thread(() => { while (_activate.WaitOne()) Dispatcher.BeginInvoke(ShowMain); }) { IsBackground = true }.Start();
        }

        try { BuildServices(); }
        catch (Exception ex)
        {
            MessageBox.Show("Não foi possível iniciar o PX Optimize:\n" + ex.Message, "PX Optimize", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        var s = Services!;
        ApplyTheme(s.Settings.Theme);

        if (scheduled != null) { await RunScheduledAsync(scheduled); Shutdown(); return; }

        s.Sampler.Start(s.Settings.RefreshIntervalMs);
        s.Alerts.AlertRaised += a => Dispatcher.BeginInvoke(() => Notify(a.Message, a.Severity >= Severity.Alta));
        CreateTray();

        var main = new MainWindow { DataContext = _provider!.GetRequiredService<MainViewModel>() };
        MainWindow = main;
        if (e.Args.Contains("--minimized") && s.Settings.MinimizeToTray) { s.Sampler.SetLowPower(true); _provider!.GetRequiredService<LiveData>().UiActive = false; }
        else main.Show();

        _ = Task.Run(() =>
        {
            try { s.Db.ApplyRetention(s.Settings.RetentionDays); FileLogService.CleanOldLogs(Math.Max(14, s.Settings.RetentionDays)); }
            catch (Exception ex) { s.Log.Error("App", "Falha ao aplicar retenção", ex); }
        });
        s.Log.Info("App", $"PX Optimize iniciado (elevado: {s.Elevation.IsElevated}).");
    }

    private static void BuildServices()
    {
        var sc = new ServiceCollection();
        sc.AddSingleton<ILogService, FileLogService>();
        sc.AddSingleton<IDataProtector, DpapiDataProtector>();
        sc.AddSingleton<PxDatabase>(p => new PxDatabase(null, p.GetRequiredService<IDataProtector>()));
        sc.AddSingleton<IClientStore>(p => p.GetRequiredService<PxDatabase>());
        sc.AddSingleton<UpdateService>(_ => new UpdateService());
        sc.AddSingleton<ISettingsStore>(p => p.GetRequiredService<PxDatabase>());
        sc.AddSingleton<IHistoryStore>(p => p.GetRequiredService<PxDatabase>());
        sc.AddSingleton<IRecoveryStore>(p => p.GetRequiredService<PxDatabase>());
        sc.AddSingleton<ISecretStore, DpapiSecretStore>();
        sc.AddSingleton<IElevationService, ElevationService>();
        sc.AddSingleton<AppSettings>();
        sc.AddSingleton<HardwareCollector>();
        sc.AddSingleton<MetricsSampler>();
        sc.AddSingleton<AlertService>();
        sc.AddSingleton<StartupManager>();
        sc.AddSingleton<ServiceManager>();
        sc.AddSingleton<PowerPlanManager>();
        sc.AddSingleton<ProgramsManager>();
        sc.AddSingleton<RecoveryService>();
        sc.AddSingleton<CleanupEngine>();
        sc.AddSingleton<AnalysisEngine>();
        sc.AddSingleton<BenchmarkRunner>();
        sc.AddSingleton<GameBooster>();
        sc.AddSingleton<PxAssistant>();
        sc.AddSingleton<RepairCenter>();
        sc.AddSingleton<AppServices>();
        sc.AddSingleton<ActionExecutor>();
        sc.AddSingleton<LiveData>();
        foreach (var t in typeof(PageViewModel).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(PageViewModel))))
            sc.AddSingleton(typeof(PageViewModel), t);
        sc.AddSingleton<MainViewModel>();
        _provider = sc.BuildServiceProvider();
        Services = _provider.GetRequiredService<AppServices>();
    }

    public static void ApplyTheme(AppTheme theme)
    {
        var dicts = Current.Resources.MergedDictionaries;
        dicts[0] = new ResourceDictionary { Source = new Uri(theme == AppTheme.Escuro ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative) };
        foreach (Window w in Current.Windows) SystemIntegration.ApplyTitleBarTheme(w, theme == AppTheme.Escuro);
    }

    // ---------------- Bandeja do sistema e janelas ----------------
    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/pxoptimize.ico"))?.Stream;
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = iconStream != null ? new System.Drawing.Icon(iconStream) : System.Drawing.SystemIcons.Application,
            Text = "PX Optimize",
            Visible = true,
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Abrir PX Optimize", null, (_, _) => Dispatcher.BeginInvoke(ShowMain));
        menu.Items.Add("Modo compacto", null, (_, _) => Dispatcher.BeginInvoke(ShowCompactWindow));
        menu.Items.Add("Análise rápida", null, (_, _) => Dispatcher.BeginInvoke(() => { ShowMain(); Services?.Navigate?.Invoke("analysis"); AnalysisViewModel.Instance?.StartQuick(); }));
        menu.Items.Add("Pausar/retomar monitoramento", null, (_, _) => { if (Services!.Sampler.Paused) Services.Sampler.Resume(); else Services.Sampler.Pause(); });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Dispatcher.BeginInvoke(ExitApp));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowMain);
    }

    public static void Notify(string message, bool important)
    {
        if (_tray == null) return;
        _tray.BalloonTipTitle = "PX Optimize";
        _tray.BalloonTipText = message.Length > 250 ? message[..250] + "…" : message;
        _tray.BalloonTipIcon = important ? System.Windows.Forms.ToolTipIcon.Warning : System.Windows.Forms.ToolTipIcon.Info;
        _tray.ShowBalloonTip(6000);
    }

    public static void ShowMain()
    {
        if (Current.MainWindow is not { } w) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    public static void ShowCompactWindow()
    {
        if (_compact == null || !_compact.IsLoaded) _compact = new CompactWindow { DataContext = _provider!.GetRequiredService<LiveData>() };
        _compact.Show();
        _compact.Activate();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { if (Services?.Booster.Active == true) Services.Booster.StopAsync("Aplicativo encerrado.").Wait(5000); } catch { }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Services?.Sampler.Dispose();
        _provider?.Dispose();
        _mutex?.Dispose();
        Shutdown();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services?.Log.Error("UI", "Erro na interface", e.Exception);
        e.Handled = true;
        Dialogs.Info("Ocorreu um erro", "O PX Optimize continuará funcionando. Detalhes foram gravados no log.", e.Exception.Message);
    }

    // ---------------- Manutenção agendada (sem interface) ----------------
    private static async Task RunScheduledAsync(string mode)
    {
        var s = Services!;
        var battery = BatteryCollector.Collect();
        var (allowed, reason) = SystemIntegration.CanRunMaintenance(battery);
        if (!allowed)
        {
            s.Db.AddHistory(new HistoryEntry { Category = "Manutenção agendada", Action = mode, Details = reason, Result = "Adiada (regra de execução)", Risk = RiskLevel.Leitura });
            return;
        }
        try
        {
            switch (mode)
            {
                case "--scheduled-scan":
                {
                    var r = await s.Analysis.RunAsync(ScanMode.Rapida, null, null, CancellationToken.None);
                    var critical = r.Issues.Count(i => i.Severity >= Severity.Alta);
                    if (critical > 0) s.Db.AddAlert(new AlertRecord { Timestamp = DateTime.Now, Kind = "scan", Severity = Severity.Alta, Message = $"Análise agendada: {critical} problema(s) importante(s). Pontuação {r.Health.Score}." });
                    break;
                }
                case "--scheduled-clean":
                {
                    var allowedIds = s.Settings.ScheduledCleanCategories.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
                    // A Lixeira e categorias que exigem administrador nunca são limpas automaticamente.
                    var cats = CleanupEngine.Categories().Where(c => allowedIds.Contains(c.Id) && !c.IsRecycleBin && !c.RequiresAdmin).ToList();
                    var scans = await s.Cleaner.ScanAsync(cats);
                    var rep = await s.Cleaner.DeleteAsync(scans);
                    s.Db.AddHistory(new HistoryEntry { Category = "Manutenção agendada", Action = "Limpeza autorizada", Details = $"{string.Join(", ", cats.Select(c => c.Name))}: {rep.FilesDeleted} arquivos, {Fmt.Bytes(rep.FreedBytes)}", Result = "Concluída", Risk = RiskLevel.Reversivel });
                    break;
                }
                case "--scheduled-report":
                {
                    var scans = s.Db.GetScans(2);
                    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PX Optimize");
                    var path = ReportGenerator.Generate(new ReportData { Snapshot = await s.Hardware.GetSnapshotAsync(), Scan = scans.FirstOrDefault(), PreviousScan = scans.Skip(1).FirstOrDefault(), Changes = s.Db.GetHistory(100), Anonymize = s.Settings.AnonymizeReports }, "HTML", folder);
                    s.Db.AddReport("HTML", path, s.Settings.AnonymizeReports);
                    break;
                }
            }
        }
        catch (Exception ex) { s.Log.Error("Scheduled", mode, ex); }
    }
}
