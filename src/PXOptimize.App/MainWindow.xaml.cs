using System.ComponentModel;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using PXOptimize.App.Services;
using PXOptimize.Domain;

namespace PXOptimize.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => SystemIntegration.ApplyTitleBarTheme(this, App.Services?.Settings.Theme != AppTheme.Claro);
        StateChanged += (_, _) => UpdatePower();
        IsVisibleChanged += (_, _) => UpdatePower();
    }

    /// <summary>Reduz a frequência de coleta e suspende atualizações de tela quando a janela não está visível.</summary>
    private void UpdatePower()
    {
        var s = App.Services;
        if (s == null || DataContext is not ViewModels.MainViewModel vm) return;
        var hidden = WindowState == WindowState.Minimized || !IsVisible;
        vm.Live.UiActive = !hidden;
        s.Sampler.SetLowPower(hidden);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var s = App.Services;
        if (s != null && s.Settings.MinimizeToTray && s.Settings.BackgroundMonitoring)
        {
            e.Cancel = true;
            Hide();
            App.Notify("O PX Optimize continua monitorando na bandeja do sistema. Use o menu do ícone para sair.", false);
            return;
        }
        base.OnClosing(e);
        ((App)Application.Current).ExitApp();
    }
}
