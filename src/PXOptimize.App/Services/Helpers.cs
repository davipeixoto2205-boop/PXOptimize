using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PXOptimize.Domain;

namespace PXOptimize.App.Services;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var b = value switch { bool x => x, null => false, string s => !string.IsNullOrWhiteSpace(s), int i => i != 0, System.Collections.ICollection col => col.Count > 0, _ => true };
        if (Invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class SeverityToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var key = value switch
        {
            Severity.Critica or Severity.Alta => "RedBrush",
            Severity.Media => "YellowBrush",
            Severity.Baixa => "AccentBrush",
            bool b => b ? "GreenBrush" : "YellowBrush",
            HealthClass.Excelente or HealthClass.Bom => "GreenBrush",
            HealthClass.Atencao => "YellowBrush",
            HealthClass.Ruim or HealthClass.Critico => "RedBrush",
            _ => "Text2Brush"
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullableOkToBrush : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        Application.Current.TryFindResource(value switch { true => "GreenBrush", false => "YellowBrush", _ => "Text2Brush" }) as Brush ?? Brushes.Gray;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        long l => Core.Fmt.Bytes(l),
        int i => Core.Fmt.Bytes(i),
        double d => Core.Fmt.Bytes(d),
        null => NA.Text,
        _ => value.ToString() ?? ""
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        double d => $"{d:0.#}%",
        null => "—",
        _ => value.ToString() ?? ""
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class DateConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        DateTime d when d > DateTime.MinValue => d.ToString("dd/MM/yyyy HH:mm", Core.Fmt.PtBr),
        _ => "—"
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Permite vincular PasswordBox a uma propriedade (usado apenas para chaves de API, que são cifradas com DPAPI).</summary>
public static class PasswordBinding
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached("Value", typeof(string), typeof(PasswordBinding),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));
    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached("Hooked", typeof(bool), typeof(PasswordBinding));

    public static string GetValue(DependencyObject d) => (string)d.GetValue(ValueProperty);
    public static void SetValue(DependencyObject d, string v) => d.SetValue(ValueProperty, v);

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox pb) return;
        if (!(bool)pb.GetValue(HookedProperty))
        {
            pb.SetValue(HookedProperty, true);
            pb.PasswordChanged += (_, _) => SetValue(pb, pb.Password);
        }
        var v = e.NewValue as string ?? "";
        if (pb.Password != v) pb.Password = v;
    }
}

public sealed record InfoRow(string Name, string Value);
