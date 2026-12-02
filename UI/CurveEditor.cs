using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Telemetra.Sensors;

namespace Telemetra.UI;

/// <summary>
/// Grafico interattivo di una curva ventola: asse X temperatura (20-110 °C), asse Y velocità (0-100%).
/// Trascinando un punto, i punti vicini vengono spinti per mantenere la curva non decrescente;
/// con un limite minimo (Floor) il punto non può scendere sotto la curva di sicurezza.
/// </summary>
internal sealed class CurveEditor : FrameworkElement
{
    private const double PadL = 40, PadR = 14, PadT = 12, PadB = 26;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Typeface Face = new("Segoe UI");

    private int _drag = -1, _hover = -1;
    private FanCurve _curve = new();
    private FanCurve? _floor;
    private double? _currentTemp;

    public event Action? Changed;

    public CurveEditor()
    {
        Cursor = Cursors.Arrow;
        Focusable = true;
    }

    public FanCurve Curve { get => _curve; set { _curve = value.Clone(); InvalidateVisual(); } }
    public FanCurve? Reference { get; set; }
    public FanCurve? Floor
    {
        get => _floor;
        set
        {
            _floor = value;
            if (value != null) SetCurve(_curve.Sanitized(value)); else InvalidateVisual();
        }
    }
    public double? CurrentTemp { get => _currentTemp; set { _currentTemp = value; InvalidateVisual(); } }

    public void SetCurve(FanCurve c)
    {
        _curve = c.Sanitized(_floor);
        InvalidateVisual();
        Changed?.Invoke();
    }

    private Rect Plot => new(PadL, PadT, Math.Max(10, ActualWidth - PadL - PadR), Math.Max(10, ActualHeight - PadT - PadB));
    private double X(double t) { var p = Plot; return p.Left + (t - FanCurve.MinTemp) / (FanCurve.MaxTemp - FanCurve.MinTemp) * p.Width; }
    private double Y(double pct) { var p = Plot; return p.Bottom - pct / 100.0 * p.Height; }
    private double T(double x) { var p = Plot; return FanCurve.MinTemp + (x - p.Left) / p.Width * (FanCurve.MaxTemp - FanCurve.MinTemp); }
    private double P(double y) { var p = Plot; return (p.Bottom - y) / p.Height * 100.0; }

    protected override void OnRender(DrawingContext dc)
    {
        var plot = Plot;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(40, 230, 237, 243)), 1);
        var axisText = new SolidColorBrush(Color.FromRgb(139, 148, 158));
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // area cliccabile

        for (int t = FanCurve.MinTemp; t <= FanCurve.MaxTemp; t += 10)
        {
            dc.DrawLine(grid, new Point(X(t), plot.Top), new Point(X(t), plot.Bottom));
            var ft = Label($"{t}°", 10.5, axisText, dip);
            dc.DrawText(ft, new Point(X(t) - ft.Width / 2, plot.Bottom + 5));
        }
        for (int p = 0; p <= 100; p += 20)
        {
            dc.DrawLine(grid, new Point(plot.Left, Y(p)), new Point(plot.Right, Y(p)));
            var ft = Label($"{p}%", 10.5, axisText, dip);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, Y(p) - ft.Height / 2));
        }

        // Zona proibita sotto la curva di sicurezza.
        if (_floor != null)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(plot.Left, plot.Bottom), true, true);
                for (double t = FanCurve.MinTemp; t <= FanCurve.MaxTemp; t += 1)
                    ctx.LineTo(new Point(X(t), Y(_floor.PercentAt(t))), true, false);
                ctx.LineTo(new Point(plot.Right, plot.Bottom), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(55, 248, 81, 73)), null, geo);
        }

        if (Reference != null)
            DrawCurve(dc, Reference, new Pen(new SolidColorBrush(Color.FromArgb(140, 139, 148, 158)), 1.2) { DashStyle = DashStyles.Dash });

        // Temperatura attuale.
        if (_currentTemp is double ct && ct >= FanCurve.MinTemp && ct <= FanCurve.MaxTemp)
        {
            var warn = new SolidColorBrush(Color.FromRgb(210, 153, 34));
            dc.DrawLine(new Pen(warn, 1.2) { DashStyle = DashStyles.Dot }, new Point(X(ct), plot.Top), new Point(X(ct), plot.Bottom));
            double pc = _curve.PercentAt(ct);
            dc.DrawEllipse(warn, null, new Point(X(ct), Y(pc)), 4, 4);
            var ft = Label($"ora {ct:0}° → {pc:0}%", 11, warn, dip);
            double lx = Math.Min(X(ct) + 6, plot.Right - ft.Width);
            dc.DrawText(ft, new Point(lx, plot.Top + 2));
        }

        var accent = new SolidColorBrush(Color.FromRgb(88, 166, 255));
        DrawCurve(dc, _curve, new Pen(accent, 2.2) { LineJoin = PenLineJoin.Round });
        for (int i = 0; i < FanCurve.Points; i++)
        {
            var pt = new Point(X(_curve.Temps[i]), Y(_curve.Percents[i]));
            bool active = i == _drag || i == _hover;
            dc.DrawEllipse(active ? Brushes.White : accent, new Pen(new SolidColorBrush(Color.FromRgb(21, 24, 29)), 2), pt, active ? 7 : 5.5, active ? 7 : 5.5);
            if (active)
            {
                var ft = Label($"{_curve.Temps[i]}°C  {_curve.Percents[i]}%", 12, Brushes.White, dip);
                double lx = Math.Clamp(pt.X - ft.Width / 2, plot.Left, plot.Right - ft.Width);
                double ly = pt.Y - ft.Height - 10 < plot.Top ? pt.Y + 10 : pt.Y - ft.Height - 10;
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(220, 13, 17, 23)), null, new Rect(lx - 4, ly - 1, ft.Width + 8, ft.Height + 2), 3, 3);
                dc.DrawText(ft, new Point(lx, ly));
            }
        }
    }

    private void DrawCurve(DrawingContext dc, FanCurve c, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            // Prima del primo punto e dopo l'ultimo il firmware mantiene il valore costante.
            ctx.BeginFigure(new Point(X(FanCurve.MinTemp), Y(c.Percents[0])), false, false);
            for (int i = 0; i < FanCurve.Points; i++) ctx.LineTo(new Point(X(c.Temps[i]), Y(c.Percents[i])), true, true);
            ctx.LineTo(new Point(X(FanCurve.MaxTemp), Y(c.Percents[FanCurve.Points - 1])), true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static FormattedText Label(string s, double size, Brush b, double dip) =>
        new(s, Inv, FlowDirection.LeftToRight, Face, size, b, dip);

    private int HitPoint(Point p)
    {
        int best = -1;
        double bestD = 14 * 14;
        for (int i = 0; i < FanCurve.Points; i++)
        {
            double dx = X(_curve.Temps[i]) - p.X, dy = Y(_curve.Percents[i]) - p.Y, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _drag = HitPoint(e.GetPosition(this));
        if (_drag >= 0) { CaptureMouse(); e.Handled = true; InvalidateVisual(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_drag < 0)
        {
            int h = HitPoint(pos);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Arrow;
            if (h != _hover) { _hover = h; InvalidateVisual(); }
            return;
        }

        int t = (int)Math.Round(Math.Clamp(T(pos.X), FanCurve.MinTemp, FanCurve.MaxTemp));
        int pct = (int)Math.Round(Math.Clamp(P(pos.Y), 0, 100));
        var c = _curve.Clone();
        c.Temps[_drag] = t;
        c.Percents[_drag] = pct;
        // Spinge i vicini per restare non decrescente: prima abbassa i precedenti, poi alza i successivi.
        for (int j = _drag - 1; j >= 0; j--)
        {
            c.Temps[j] = Math.Min(c.Temps[j], c.Temps[j + 1]);
            c.Percents[j] = Math.Min(c.Percents[j], c.Percents[j + 1]);
        }
        for (int j = _drag + 1; j < FanCurve.Points; j++)
        {
            c.Temps[j] = Math.Max(c.Temps[j], c.Temps[j - 1]);
            c.Percents[j] = Math.Max(c.Percents[j], c.Percents[j - 1]);
        }
        _curve = c.Sanitized(_floor);
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover >= 0 && _drag < 0) { _hover = -1; InvalidateVisual(); }
    }
}
