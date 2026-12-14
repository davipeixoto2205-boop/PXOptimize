using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PXOptimize.App.Controls;

/// <summary>Indicador circular leve (desenhado em OnRender, sem animações caras).</summary>
public sealed class Gauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Gauge), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(Gauge), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Gauge), new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Gauge), new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(Gauge), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AutoColorProperty = DependencyProperty.Register(nameof(AutoColor), typeof(bool), typeof(Gauge), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InvertColorsProperty = DependencyProperty.Register(nameof(InvertColors), typeof(bool), typeof(Gauge), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    /// <summary>Colore por faixa (verde/amarelo/vermelho). Com InvertColors, valores altos são bons (ex.: pontuação de saúde).</summary>
    public bool AutoColor { get => (bool)GetValue(AutoColorProperty); set => SetValue(AutoColorProperty, value); }
    public bool InvertColors { get => (bool)GetValue(InvertColorsProperty); set => SetValue(InvertColorsProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var t = Thickness;
        var r = size / 2 - t / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        const double start = 135, sweepAll = 270;
        dc.DrawGeometry(null, new Pen(Track, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, r, start, sweepAll));
        var frac = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
        var brush = Stroke;
        if (AutoColor)
        {
            var good = InvertColors ? frac >= 0.75 : frac < 0.7;
            var warn = InvertColors ? frac >= 0.5 : frac < 0.9;
            brush = (Brush)(TryFindResource(good ? "GreenBrush" : warn ? "YellowBrush" : "RedBrush") ?? Stroke);
        }
        if (frac > 0.001)
            dc.DrawGeometry(null, new Pen(brush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, r, start, sweepAll * frac));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var ft = new FormattedText(Text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, Math.Max(10, size * 0.2), Foreground, dpi);
        dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2 - (string.IsNullOrEmpty(Label) ? 0 : size * 0.06)));
        if (!string.IsNullOrEmpty(Label))
        {
            var lt = new FormattedText(Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), Math.Max(9, size * 0.09), (Brush)(TryFindResource("Text2Brush") ?? Brushes.Gray), dpi);
            lt.MaxTextWidth = size * 0.8;
            lt.TextAlignment = TextAlignment.Center;
            dc.DrawText(lt, new Point(c.X - lt.MaxTextWidth / 2, c.Y + size * 0.12));
        }
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        if (sweepDeg >= 359.9) sweepDeg = 359.9;
        Point P(double deg) { var a = deg * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>Gráfico de linha/área em tempo real. Recebe um array novo a cada atualização (imutável).</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline), new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AutoScaleProperty = DependencyProperty.Register(nameof(AutoScale), typeof(bool), typeof(Sparkline), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(nameof(Capacity), typeof(int), typeof(Sparkline), new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double> Values { get => (IReadOnlyList<double>)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool AutoScale { get => (bool)GetValue(AutoScaleProperty); set => SetValue(AutoScaleProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var grid = (Brush)(TryFindResource("LineBrush") ?? Brushes.Gray);
        var gridPen = new Pen(grid, 0.5);
        for (var i = 1; i < 4; i++) dc.DrawLine(gridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        var v = Values;
        if (v == null || v.Count < 2) return;
        var max = AutoScale ? Math.Max(1, v.Max() * 1.15) : Maximum;
        var cap = Math.Max(Capacity, v.Count);
        var step = w / (cap - 1);
        var x0 = w - step * (v.Count - 1);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(x0, h), true, true);
            for (var i = 0; i < v.Count; i++) ctx.LineTo(new Point(x0 + i * step, h - Math.Clamp(v[i] / max, 0, 1) * (h - 2)), true, false);
            ctx.LineTo(new Point(w, h), false, false);
        }
        g.Freeze();
        var fill = Stroke.Clone();
        fill.Opacity = 0.15;
        dc.DrawGeometry(fill, null, g);
        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(x0, h - Math.Clamp(v[0] / max, 0, 1) * (h - 2)), false, false);
            for (var i = 1; i < v.Count; i++) ctx.LineTo(new Point(x0 + i * step, h - Math.Clamp(v[i] / max, 0, 1) * (h - 2)), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}
