using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PXOptimize.App.Controls;
using PXOptimize.App.Services;

namespace PXOptimize.App.Views;

/// <summary>Widget flutuante (modo compacto): CPU, RAM, GPU e rede, sempre visível, leve.</summary>
public sealed class CompactWindow : Window
{
    public CompactWindow()
    {
        Title = "PX Optimize — compacto";
        Width = 250; SizeToContent = SizeToContent.Height; Topmost = true; ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.ToolWindow; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Bg2Brush");
        var sp = new StackPanel { Margin = new Thickness(12) };
        void Row(string label, string textPath, string seriesPath, string brush)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top };
            var right = new StackPanel();
            var t = new TextBlock { FontSize = 11.5 };
            t.SetBinding(TextBlock.TextProperty, new Binding(textPath));
            var chart = new Sparkline { Height = 26, Capacity = LiveData.Points };
            chart.SetBinding(Sparkline.ValuesProperty, new Binding(seriesPath));
            chart.SetResourceReference(Sparkline.StrokeProperty, brush);
            if (seriesPath == nameof(LiveData.RxSeries)) chart.AutoScale = true;
            right.Children.Add(t); right.Children.Add(chart);
            Grid.SetColumn(right, 1);
            g.Children.Add(l); g.Children.Add(right);
            sp.Children.Add(g);
        }
        Row("CPU", nameof(LiveData.CpuText), nameof(LiveData.CpuSeries), "AccentBrush");
        Row("RAM", nameof(LiveData.RamText), nameof(LiveData.RamSeries), "CyanBrush");
        Row("GPU", nameof(LiveData.GpuText), nameof(LiveData.GpuSeries), "GreenBrush");
        Row("Rede", nameof(LiveData.NetText), nameof(LiveData.RxSeries), "YellowBrush");
        var temp = new TextBlock { FontSize = 11 };
        temp.SetResourceReference(TextBlock.ForegroundProperty, "Text2Brush");
        temp.SetBinding(TextBlock.TextProperty, new Binding(nameof(LiveData.TempText)));
        sp.Children.Add(temp);
        Content = sp;
        SourceInitialized += (_, _) => SystemIntegration.ApplyTitleBarTheme(this, App.Services?.Settings.Theme != Domain.AppTheme.Claro);
    }
}

/// <summary>Teste de teclado e mouse: mostra teclas pressionadas, cliques, duplo clique e rolagem.</summary>
public sealed class InputTestWindow : Window
{
    private readonly TextBlock _keys = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _mouse = new() { FontSize = 15, Margin = new Thickness(0, 16, 0, 0) };
    private readonly HashSet<Key> _seen = new();
    private int _left, _right, _middle, _double, _wheel;

    public InputTestWindow()
    {
        Title = "Teste de teclado e mouse"; Width = 720; Height = 460; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Bg2Brush");
        var sp = new StackPanel { Margin = new Thickness(24) };
        sp.Children.Add(new TextBlock { Text = "Pressione teclas e use o mouse nesta janela. Teclas detectadas aparecem abaixo (Esc fecha).", TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock { Text = "Última tecla:", Margin = new Thickness(0, 16, 0, 4) });
        sp.Children.Add(_keys);
        sp.Children.Add(_mouse);
        var seen = new TextBlock { Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        sp.Children.Add(seen);
        Content = sp;
        PreviewKeyDown += (_, e) =>
        {
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.Escape) { Close(); return; }
            _seen.Add(k);
            _keys.Text = $"{k}  (código virtual {KeyInterop.VirtualKeyFromKey(k)})";
            seen.Text = $"Teclas distintas testadas ({_seen.Count}): " + string.Join(" ", _seen.Select(x => x.ToString()));
            e.Handled = true;
        };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) _left++; else if (e.ChangedButton == MouseButton.Right) _right++; else if (e.ChangedButton == MouseButton.Middle) _middle++;
            if (e.ClickCount == 2) _double++;
            UpdateMouse();
        };
        MouseWheel += (_, e) => { _wheel += e.Delta / 120; UpdateMouse(); };
        MouseMove += (_, e) => { var p = e.GetPosition(this); Title = $"Teste de teclado e mouse — cursor ({p.X:0}, {p.Y:0})"; };
        UpdateMouse();
    }

    private void UpdateMouse() => _mouse.Text = $"Cliques — esquerdo: {_left} · direito: {_right} · meio: {_middle} · duplos: {_double} · rolagem: {_wheel}";
}

/// <summary>Teste de monitor: cores sólidas em tela cheia para identificar pixels mortos ou presos. Clique/espaço avança; Esc sai.</summary>
public sealed class MonitorTestWindow : Window
{
    private static readonly Color[] Colors = { System.Windows.Media.Colors.Black, System.Windows.Media.Colors.White, System.Windows.Media.Colors.Red, System.Windows.Media.Colors.Lime, System.Windows.Media.Colors.Blue, Color.FromRgb(128, 128, 128) };
    private int _i;
    private readonly TextBlock _hint = new() { Text = "Clique ou pressione Espaço para trocar a cor · Esc para sair", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 30) };

    public MonitorTestWindow()
    {
        WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; Topmost = true; Cursor = Cursors.None;
        Background = new SolidColorBrush(Colors[0]);
        Content = new Grid { Children = { _hint } };
        MouseDown += (_, _) => Next();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); else if (e.Key is Key.Space or Key.Right or Key.Enter) Next(); };
    }

    private void Next()
    {
        _i = (_i + 1) % Colors.Length;
        Background = new SolidColorBrush(Colors[_i]);
        _hint.Visibility = Visibility.Collapsed;
    }
}
