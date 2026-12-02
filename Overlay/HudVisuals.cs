using System.Windows;
using System.Windows.Media;

namespace Telemetra.Overlay;

/// <summary>
/// Elementi disegnati direttamente in OnRender (nessun albero visuale figlio):
/// costo di layout ~zero, ridisegno solo quando i dati cambiano.
/// </summary>
internal sealed class SlimBar : FrameworkElement
{
    private double _fraction = -1;
    private Brush? _fill;
    private Brush? _track;

    public SlimBar() => IsHitTestVisible = false;

    public void Set(double fraction, Brush fill, Brush track)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        if (Math.Abs(fraction - _fraction) < 0.002 && ReferenceEquals(fill, _fill) && ReferenceEquals(track, _track)) return;
        _fraction = fraction;
        _fill = fill;
        _track = track;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _fill == null) return;
        double r = h / 2;
        dc.DrawRoundedRectangle(_track, null, new Rect(0, 0, w, h), r, r);
        if (_fraction > 0)
            dc.DrawRoundedRectangle(_fill, null, new Rect(0, 0, Math.Max(h, w * _fraction), h), r, r);
    }
}

/// <summary>Grafico frametime (ms) con linee guida a 120/60/30 FPS.</summary>
internal sealed class FrametimeChart : FrameworkElement
{
    private static readonly double[] Guides = { 8.33, 16.67, 33.33 };
    private readonly Pen _line;
    private readonly Pen _spike;
    private readonly Pen _guide;
    private readonly Brush _track;
    private double[]? _data;

    public FrametimeChart(HudPalette p)
    {
        IsHitTestVisible = false;
        _line = new Pen(p.Graph, 1.25) { LineJoin = PenLineJoin.Round };
        _line.Freeze();
        _spike = new Pen(p.Crit, 1.25);
        _spike.Freeze();
        _guide = new Pen(p.GridLine, 1) { DashStyle = DashStyles.Dot };
        _guide.Freeze();
        _track = p.Track;
    }

    public void SetData(double[]? data)
    {
        if (ReferenceEquals(data, _data)) return;
        _data = data;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        dc.DrawRoundedRectangle(_track, null, new Rect(0, 0, w, h), 3, 3);

        var d = _data;
        if (d == null || d.Length < 2) return;

        double max = 0, sum = 0;
        foreach (var v in d) { sum += v; if (v > max) max = v; }
        double avg = sum / d.Length;
        double scale = Math.Clamp(max * 1.15, 20.0, 250.0); // asse Y adattivo, min 20 ms
        double step = w / (d.Length - 1);
        double Y(double v) => h - Math.Min(v, scale) / scale * (h - 2) - 1;

        foreach (var g in Guides)
        {
            if (g >= scale) continue;
            double y = Math.Round(Y(g)) + 0.5;
            dc.DrawLine(_guide, new Point(0, y), new Point(w, y));
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0, Y(d[0])), false, false);
            var pts = new List<Point>(d.Length - 1);
            for (int i = 1; i < d.Length; i++) pts.Add(new Point(i * step, Y(d[i])));
            ctx.PolyLineTo(pts, true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, _line, geo);

        // Evidenzia gli stutter (frame > 2.5x la media) con un tick rosso.
        for (int i = 0; i < d.Length; i++)
        {
            if (d[i] > avg * 2.5 && d[i] > 12)
            {
                double x = i * step;
                dc.DrawLine(_spike, new Point(x, h), new Point(x, Y(d[i])));
            }
        }
    }
}

/// <summary>Mini istogramma del carico per-core (0-100).</summary>
internal sealed class CoreLoadBars : FrameworkElement
{
    private readonly HudPalette _p;
    private double[]? _values;

    public CoreLoadBars(HudPalette p)
    {
        _p = p;
        IsHitTestVisible = false;
    }

    public void SetData(double[]? values)
    {
        _values = values;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var v = _values;
        double w = ActualWidth, h = ActualHeight;
        if (v == null || v.Length == 0 || w <= 0 || h <= 0) return;

        double gap = v.Length > 24 ? 1 : 2;
        double bw = Math.Max(1, (w - gap * (v.Length - 1)) / v.Length);
        for (int i = 0; i < v.Length; i++)
        {
            double x = i * (bw + gap);
            double frac = Math.Clamp(v[i] / 100.0, 0, 1);
            double bh = Math.Max(1, frac * h);
            dc.DrawRectangle(_p.Track, null, new Rect(x, 0, bw, h));
            var brush = v[i] >= 90 ? _p.Crit : v[i] >= 70 ? _p.Warn : _p.Accent;
            dc.DrawRectangle(brush, null, new Rect(x, h - bh, bw, bh));
        }
    }
}
