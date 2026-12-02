using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Telemetra.Overlay;

/// <summary>Elemento che avanza un'animazione a ogni frame. Restituisce false quando è fermo.</summary>
internal interface IAnimated
{
    bool Advance(double dtSeconds, bool animate);
}

/// <summary>
/// Ventola disegnata a vettori che gira a una velocità proporzionale agli RPM reali.
///
/// La rotazione reale (2000-5000 rpm = 33-83 giri/s) a 30 fps sarebbe pura aliasing ("effetto
/// ruota del carro"), quindi la velocità visiva è una curva monotona e saturante degli RPM:
/// più giri = più veloce, sempre sotto metà passo pala per frame. Le pale sono una geometria
/// congelata: a ogni frame cambia solo l'angolo della RotateTransform.
/// </summary>
internal sealed class FanGlyph : FrameworkElement, IAnimated
{
    private const int Blades = 7;
    private readonly HudPalette _p;
    private readonly RotateTransform _rotor = new();
    private Geometry? _bladeGeo;
    private double _builtFor;
    private double _rpm, _speed; // _speed in gradi/s, insegue il target
    private Brush _bladeBrush;

    public FanGlyph(HudPalette p)
    {
        _p = p;
        IsHitTestVisible = false;
        _bladeBrush = p.Dim;
    }

    public int AnimationFps { get; set; } = 30;

    public void SetRpm(double rpm, Brush tone)
    {
        _rpm = Math.Max(0, double.IsFinite(rpm) ? rpm : 0);
        if (!ReferenceEquals(tone, _bladeBrush))
        {
            _bladeBrush = tone;
            InvalidateVisual();
        }
    }

    /// <summary>RPM oltre i quali la scala deve ancora restare sotto il limite di aliasing.</summary>
    private const double MaxRealRpm = 7000;

    /// <summary>
    /// Rapporto di riduzione FISSO tra ventola reale e disegnata (es. 60 = 60 volte più lenta).
    /// È lineare: il doppio degli RPM reali fa girare il disegno esattamente al doppio.
    /// Il rapporto è il minimo (≥ 40) che, fino a 7000 rpm, mantiene la rotazione per frame sotto
    /// il 45% del passo tra due pale: oltre, l'occhio vedrebbe la ventola ferma o al contrario.
    /// </summary>
    public static double ReductionRatio(int fps)
    {
        double maxDegPerSec = 360.0 / Blades * 0.45 * Math.Max(1, fps);
        double needed = MaxRealRpm * 6.0 / maxDegPerSec; // rpm × 6 = gradi/s reali
        return Math.Max(40, Math.Ceiling(needed / 5) * 5);   // arrotondato a multipli di 5
    }

    /// <summary>Velocità angolare disegnata (gradi/s) per gli RPM correnti: rpm × 6 / rapporto.</summary>
    public double TargetSpeed() => _rpm * 6.0 / ReductionRatio(AnimationFps);

    /// <summary>Velocità angolare attualmente disegnata (gradi/s).</summary>
    public double CurrentSpeed => _speed;

    public bool Advance(double dt, bool animate)
    {
        double target = TargetSpeed();
        if (!animate)
        {
            _speed = 0;
            return false;
        }
        // Inseguimento rapido (costante di tempo ~0,2 s): segue la lettura RPM, che arriva ogni 0,5 s,
        // senza scatti visibili quando cambia.
        _speed += (target - _speed) * Math.Min(1, dt * 5);
        _statTime += dt;
        _statTarget += target * dt;
        if (_speed < 0.5 && target == 0) { _speed = 0; return false; }
        _rotor.Angle = (_rotor.Angle + _speed * dt) % 360;
        _statAngle += _speed * dt;
        return true;
    }

    private double _statTime, _statAngle, _statTarget;

    /// <summary>
    /// Autoverifica: velocità media realmente disegnata (angolo percorso / tempo) e velocità media
    /// attesa dagli RPM nello stesso intervallo, in gradi/s. Azzera i contatori.
    /// </summary>
    public (double Drawn, double Expected, double Seconds) TakeStats()
    {
        var r = _statTime > 0 ? (_statAngle / _statTime, _statTarget / _statTime, _statTime) : (0, 0, 0);
        _statTime = _statAngle = _statTarget = 0;
        return r;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 8) return;
        double r = size / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);

        // Telaio: anello + 4 viti, come una ventola da case vista di fronte.
        var frame = new Pen(_p.GridLine, Math.Max(1, size * 0.045));
        dc.DrawEllipse(_p.Track, frame, c, r - frame.Thickness / 2, r - frame.Thickness / 2);

        if (_bladeGeo == null || Math.Abs(_builtFor - size) > 0.5)
        {
            _bladeGeo = BuildBlades(r * 0.86, r * 0.27);
            _builtFor = size;
        }

        _rotor.CenterX = 0;
        _rotor.CenterY = 0;
        dc.PushTransform(new TranslateTransform(c.X, c.Y));
        dc.PushTransform(_rotor);
        dc.DrawGeometry(_bladeBrush, null, _bladeGeo);
        dc.Pop();
        // Mozzo fisso sopra le pale.
        dc.DrawEllipse(_p.Background, new Pen(_bladeBrush, Math.Max(1, size * 0.035)), new Point(0, 0), r * 0.25, r * 0.25);
        dc.DrawEllipse(_bladeBrush, null, new Point(0, 0), r * 0.08, r * 0.08);
        dc.Pop();
    }

    /// <summary>Pale curve a falce attorno all'origine.</summary>
    private static Geometry BuildBlades(double outer, double inner)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            double step = 2 * Math.PI / Blades;
            for (int i = 0; i < Blades; i++)
            {
                double a = i * step;
                Point P(double radius, double ang) => new(radius * Math.Cos(ang), radius * Math.Sin(ang));

                var root1 = P(inner, a - step * 0.30);
                var root2 = P(inner, a + step * 0.18);
                var tip1 = P(outer, a + step * 0.10);
                var tip2 = P(outer, a + step * 0.48);

                ctx.BeginFigure(root1, true, true);
                ctx.QuadraticBezierTo(P(outer * 0.62, a - step * 0.12), tip1, true, true);
                ctx.ArcTo(tip2, new Size(outer, outer), 0, false, SweepDirection.Clockwise, true, true);
                ctx.QuadraticBezierTo(P(outer * 0.55, a + step * 0.40), root2, true, true);
                ctx.ArcTo(root1, new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true, true);
            }
        }
        geo.Freeze();
        return geo;
    }
}

/// <summary>
/// Indicatore circolare a 240°: arco di traccia, arco del valore colorato per soglia,
/// valore grande al centro e didascalia sotto. L'arco scorre verso il nuovo valore.
/// </summary>
internal sealed class ArcGauge : FrameworkElement, IAnimated
{
    private const double StartDeg = 150, SweepDeg = 240;
    private readonly HudPalette _p;
    private double _target, _shown = double.NaN;
    private double _max = 100;
    private string _text = "--", _caption = "";
    private Brush _tone;

    public ArcGauge(HudPalette p)
    {
        _p = p;
        _tone = p.Accent;
        IsHitTestVisible = false;
    }

    public void Set(double? value, double max, string text, string caption, Brush tone)
    {
        _max = max > 0 ? max : 100;
        _target = value is double v && double.IsFinite(v) ? Math.Clamp(v / _max, 0, 1) : 0;
        if (double.IsNaN(_shown)) _shown = _target;
        bool changed = text != _text || caption != _caption || !ReferenceEquals(tone, _tone);
        _text = text;
        _caption = caption;
        _tone = tone;
        if (changed) InvalidateVisual();
    }

    public bool Advance(double dt, bool animate)
    {
        if (double.IsNaN(_shown)) return false;
        double diff = _target - _shown;
        if (Math.Abs(diff) < 0.002)
        {
            if (_shown != _target) { _shown = _target; InvalidateVisual(); }
            return false;
        }
        _shown = animate ? _shown + diff * Math.Min(1, dt * 6) : _target;
        InvalidateVisual();
        return animate;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 16) return;
        double thick = Math.Max(3, size * 0.085);
        double r = size / 2 - thick / 2 - 1;
        var c = new Point(ActualWidth / 2, size / 2);

        var track = new Pen(_p.Track, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, StartDeg, SweepDeg));

        double frac = double.IsNaN(_shown) ? 0 : _shown;
        if (frac > 0.003)
        {
            var pen = new Pen(_tone, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, Arc(c, r, StartDeg, SweepDeg * frac));
            // Punto luminoso sulla punta dell'arco.
            double endRad = (StartDeg + SweepDeg * frac) * Math.PI / 180;
            dc.DrawEllipse(_p.Text, null, new Point(c.X + r * Math.Cos(endRad), c.Y + r * Math.Sin(endRad)), thick * 0.22, thick * 0.22);
        }

        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var big = Text(_text, size * 0.25, FontWeights.Bold, _p.Text, dip);
        dc.DrawText(big, new Point(c.X - big.Width / 2, c.Y - big.Height / 2 - size * 0.03));
        if (_caption.Length > 0)
        {
            var cap = Text(_caption, size * 0.14, FontWeights.SemiBold, _p.Dim, dip);
            dc.DrawText(cap, new Point(c.X - cap.Width / 2, c.Y + r * 0.62 - cap.Height / 2));
        }
    }

    private FormattedText Text(string s, double em, FontWeight w, Brush b, double dip) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(_p.Font, FontStyles.Normal, w, FontStretches.Normal), Math.Max(6, em), b, dip);

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        return geo;
    }
}

/// <summary>
/// Grafico storico a più serie (es. CPU e GPU) con riempimento sfumato sotto la prima serie.
/// I NaN interrompono la linea. Intervallo Y fisso (min/max) o automatico.
/// </summary>
internal sealed class Sparkline : FrameworkElement
{
    private readonly HudPalette _p;
    private readonly List<(double[] Data, Brush Brush)> _series = new();

    public Sparkline(HudPalette p)
    {
        _p = p;
        IsHitTestVisible = false;
    }

    public double? FixedMin { get; set; }
    public double? FixedMax { get; set; }
    /// <summary>Ampiezza minima dell'asse Y in modalità automatica (evita di ingigantire il rumore).</summary>
    public double MinSpan { get; set; } = 10;
    public bool Background { get; set; } = true;

    public void SetSeries(params (double[]? Data, Brush Brush)[] series)
    {
        _series.Clear();
        foreach (var (d, b) in series)
            if (d != null && d.Length > 0) _series.Add((d, b));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        if (Background) dc.DrawRoundedRectangle(_p.Track, null, new Rect(0, 0, w, h), 3, 3);
        if (_series.Count == 0) return;

        double lo = double.MaxValue, hi = double.MinValue;
        int n = 0;
        foreach (var (d, _) in _series)
        {
            n = Math.Max(n, d.Length);
            foreach (var v in d)
            {
                if (!double.IsFinite(v)) continue;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
        }
        if (lo > hi) return; // nessun dato valido
        double dataLo = lo;
        if (FixedMin.HasValue) lo = FixedMin.Value;
        if (FixedMax.HasValue) hi = FixedMax.Value;
        if (!FixedMin.HasValue || !FixedMax.HasValue)
        {
            double span = Math.Max(MinSpan, hi - lo);
            double mid = (hi + lo) / 2;
            if (!FixedMin.HasValue) lo = mid - span * 0.6;
            if (!FixedMax.HasValue) hi = mid + span * 0.6;
            if (!FixedMin.HasValue && dataLo >= 0 && lo < 0) lo = 0; // grandezze mai negative
        }
        double range = Math.Max(1e-6, hi - lo);
        double step = n > 1 ? w / (n - 1) : w;
        double Y(double v) => h - 1 - (Math.Clamp(v, lo, hi) - lo) / range * (h - 2);

        // Linea guida centrale.
        double ym = Math.Round(h / 2) + 0.5;
        var guide = new Pen(_p.GridLine, 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(guide, new Point(0, ym), new Point(w, ym));

        for (int s = _series.Count - 1; s >= 0; s--) // la prima serie sopra le altre
        {
            var (d, brush) = _series[s];
            double offset = (n - d.Length) * step; // serie più corte allineate a destra (presente)
            var pen = new Pen(brush, 1.4) { LineJoin = PenLineJoin.Round };

            var line = new StreamGeometry();
            var fill = s == 0 ? new StreamGeometry() : null;
            using (var lc = line.Open())
            using (var fc = fill?.Open())
            {
                bool open = false;
                double lastX = 0;
                for (int i = 0; i < d.Length; i++)
                {
                    double v = d[i];
                    double x = offset + i * step;
                    if (!double.IsFinite(v))
                    {
                        if (open && fc != null) { fc.LineTo(new Point(lastX, h), false, false); }
                        open = false;
                        continue;
                    }
                    var pt = new Point(x, Y(v));
                    if (!open)
                    {
                        lc.BeginFigure(pt, false, false);
                        if (fc != null) { fc.BeginFigure(new Point(x, h), true, true); fc.LineTo(pt, false, false); }
                        open = true;
                    }
                    else
                    {
                        lc.LineTo(pt, true, true);
                        fc?.LineTo(pt, false, false);
                    }
                    lastX = x;
                }
                if (open && fc != null) fc.LineTo(new Point(lastX, h), false, false);
            }
            line.Freeze();

            if (fill != null)
            {
                fill.Freeze();
                var col = brush is SolidColorBrush sc ? sc.Color : Colors.White;
                var grad = new LinearGradientBrush(
                    Color.FromArgb(90, col.R, col.G, col.B), Color.FromArgb(0, col.R, col.G, col.B), 90);
                grad.Freeze();
                dc.DrawGeometry(grad, null, fill);
            }
            dc.DrawGeometry(null, pen, line);
        }
    }
}
