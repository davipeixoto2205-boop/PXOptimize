using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PXOptimize.Domain;

namespace PXOptimize.App.Services;

/// <summary>
/// Diálogos de confirmação com nível de risco explícito. Ações de nível 4 (críticas/irreversíveis)
/// exigem marcar uma caixa de ciência antes de confirmar.
/// </summary>
public static class Dialogs
{
    public static bool Confirm(string title, string message, RiskLevel risk, bool reversible, string? details = null, string confirmText = "Confirmar")
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        var win = new Window
        {
            Title = title, Width = 560, SizeToContent = SizeToContent.Height, MaxHeight = 720, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = (Brush)Application.Current!.FindResource("Bg2Brush"), ShowInTaskbar = false,
        };
        if (owner != null && owner.IsVisible) win.Owner = owner;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H2") });
        root.Children.Add(new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 12) });
        if (!string.IsNullOrWhiteSpace(details))
            root.Children.Add(new Border
            {
                Style = (Style)Application.Current.FindResource("Card"), Margin = new Thickness(0, 0, 0, 12),
                Child = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Text = details, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 } }
            });
        var riskBrush = risk switch { RiskLevel.Critica => "RedBrush", RiskLevel.Avancada => "YellowBrush", RiskLevel.Reversivel => "AccentBrush", _ => "GreenBrush" };
        var badge = new Border { Style = (Style)Application.Current.FindResource("Pill"), Background = (Brush)Application.Current.FindResource(riskBrush), Margin = new Thickness(0, 0, 0, 6) };
        badge.Child = new TextBlock { Text = risk.Text(), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        root.Children.Add(badge);
        root.Children.Add(new TextBlock { Text = reversible ? "Reversível: sim — a alteração fica registrada na Central de recuperação." : "Reversível: NÃO — esta operação não pode ser desfeita automaticamente.", Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 12) });
        CheckBox? ack = null;
        if (risk == RiskLevel.Critica || !reversible)
        {
            ack = new CheckBox { Content = "Entendo os riscos e quero continuar.", Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(ack);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = confirmText, IsDefault = ack == null, Style = (Style)Application.Current.FindResource(risk >= RiskLevel.Avancada ? (object)"Danger" : typeof(Button)) };
        var cancel = new Button { Content = "Cancelar", IsCancel = true, Style = (Style)Application.Current.FindResource("Ghost") };
        if (ack != null) { ok.IsEnabled = false; ack.Checked += (_, _) => ok.IsEnabled = true; ack.Unchecked += (_, _) => ok.IsEnabled = false; }
        ok.Click += (_, _) => win.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        win.Content = root;
        return win.ShowDialog() == true;
    }

    public static void Info(string title, string message, string? details = null)
    {
        var owner = Application.Current?.MainWindow;
        var win = new Window
        {
            Title = title, Width = 620, SizeToContent = SizeToContent.Height, MaxHeight = 760, ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = (Brush)Application.Current!.FindResource("Bg2Brush"), ShowInTaskbar = false,
        };
        if (owner is { IsVisible: true }) win.Owner = owner;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H2") });
        root.Children.Add(new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 12) });
        if (!string.IsNullOrWhiteSpace(details))
            root.Children.Add(new TextBox { Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 });
        var ok = new Button { Content = "Fechar", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => win.Close();
        root.Children.Add(ok);
        win.Content = root;
        win.ShowDialog();
    }

    public static string? PickFolder(string title)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = title };
        return d.ShowDialog() == true ? d.FolderName : null;
    }

    public static string? PickFile(string title, string filter = "Todos os arquivos|*.*")
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public static string? SaveFile(string title, string fileName, string filter)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Title = title, FileName = fileName, Filter = filter };
        return d.ShowDialog() == true ? d.FileName : null;
    }
}
