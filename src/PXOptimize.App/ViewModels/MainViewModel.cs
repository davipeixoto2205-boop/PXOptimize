using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Domain;

namespace PXOptimize.App.ViewModels;

public sealed record NavItem(string Key, string Title, string Glyph, string Group, bool ExpertOnly, PageViewModel Page);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _s;
    private readonly List<NavItem> _all;

    public ObservableCollection<NavItem> Items { get; } = new();
    public LiveData Live { get; }

    [ObservableProperty] private NavItem? _selected;
    [ObservableProperty] private PageViewModel? _current;
    [ObservableProperty] private bool _sidebarExpanded = true;
    [ObservableProperty] private string _toast = "";
    [ObservableProperty] private bool _isExpert;
    [ObservableProperty] private bool _isDark;

    public string AdminText => _s.Elevation.IsElevated ? "Executando como administrador" : "Usuário padrão · elevação sob demanda";
    public string EditionText => $"Código aberto (MIT) · v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    public MainViewModel(AppServices s, LiveData live, IEnumerable<PageViewModel> pages)
    {
        _s = s; Live = live;
        var p = pages.ToDictionary(x => x.Key);
        NavItem N(string key, string glyph, string group, bool expert = false) => new(key, p[key].Title, glyph, group, expert, p[key]);
        _all = new List<NavItem>
        {
            N("dashboard", "", "Geral"), N("analysis", "", "Geral"), N("hardware", "", "Geral"), N("monitoring", "", "Geral"),
            N("optimization", "", "Manutenção"), N("cleanup", "", "Manutenção"), N("gaming", "", "Manutenção"), N("processes", "", "Manutenção"),
            N("startup", "", "Manutenção"), N("services", "", "Manutenção", true), N("memory", "", "Manutenção"), N("storage", "", "Manutenção"),
            N("drivers", "", "Sistema", true), N("network", "", "Sistema"), N("security", "", "Sistema"), N("repair", "", "Sistema"),
            N("battery", "", "Sistema"), N("benchmarks", "", "Sistema"), N("programs", "", "Sistema"), N("tools", "", "Sistema", true),
            N("assistant", "", "Inteligência"), N("clients", "", "Inteligência"), N("history", "", "Inteligência"), N("reports", "", "Inteligência"), N("recovery", "", "Inteligência"),
            N("settings", "", "Inteligência"),
        };
        IsExpert = s.Settings.Mode == UserMode.Especialista;
        IsDark = s.Settings.Theme == AppTheme.Escuro;
        RebuildMenu();
        s.Navigate = key => Navigate(key);
        s.Toast = msg => Application.Current.Dispatcher.BeginInvoke(() => ShowToast(msg));
        s.Settings.Changed += k => { if (k is "mode" or "*") Application.Current.Dispatcher.BeginInvoke(() => { IsExpert = s.Settings.Mode == UserMode.Especialista; RebuildMenu(); }); };
        Selected = Items.First();
    }

    private void RebuildMenu()
    {
        var key = Selected?.Key;
        Items.Clear();
        foreach (var i in _all.Where(i => IsExpert || !i.ExpertOnly)) Items.Add(i);
        if (key != null) Selected = Items.FirstOrDefault(i => i.Key == key) ?? Items.First();
    }

    partial void OnSelectedChanged(NavItem? oldValue, NavItem? newValue)
    {
        if (newValue == null) return;
        oldValue?.Page.OnNavigatedFrom();
        Current = newValue.Page;
        _ = newValue.Page.OnNavigatedToAsync();
    }

    public void Navigate(string key)
    {
        var item = Items.FirstOrDefault(i => i.Key == key);
        if (item == null)
        {
            // Página de modo especialista: muda o modo temporariamente visível para atender o pedido explícito.
            item = _all.FirstOrDefault(i => i.Key == key);
            if (item == null) return;
            Items.Add(item);
        }
        Selected = item;
    }

    private CancellationTokenSource? _toastCts;
    private async void ShowToast(string msg)
    {
        Toast = msg;
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        try { await Task.Delay(6000, _toastCts.Token); Toast = ""; } catch (OperationCanceledException) { }
    }

    [RelayCommand] private void ToggleSidebar() => SidebarExpanded = !SidebarExpanded;

    [RelayCommand]
    private void ToggleMode()
    {
        _s.Settings.Mode = IsExpert ? UserMode.Iniciante : UserMode.Especialista;
        ShowToast(_s.Settings.Mode == UserMode.Especialista ? "Modo especialista ativado: informações técnicas e ferramentas avançadas visíveis." : "Modo iniciante ativado: interface simplificada.");
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        _s.Settings.Theme = IsDark ? AppTheme.Claro : AppTheme.Escuro;
        IsDark = _s.Settings.Theme == AppTheme.Escuro;
        App.ApplyTheme(_s.Settings.Theme);
    }

    [RelayCommand] private void OpenCompact() => App.ShowCompactWindow();
}
