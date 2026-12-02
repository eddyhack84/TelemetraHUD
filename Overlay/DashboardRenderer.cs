using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Telemetra.Core;
using Telemetra.Frames;
using Telemetra.Sensors;

namespace Telemetra.Overlay;

/// <summary>Tutto ciò che serve a disegnare un aggiornamento della dashboard.</summary>
public sealed record DashboardFrame(
    HudSettings Cfg, SensorSnapshot? Hw, FrameMetrics? Fm,
    string? SensorStatus, string? FpsStatus, MetricHistory History);

/// <summary>Dove finiscono le card: la colonna principale o la finestra di un modulo separato.</summary>
public interface IDashboardHosts
{
    Panel MainHost { get; }
    /// <summary>Inizio ricostruzione: svuota tutti i contenitori.</summary>
    void BeginRebuild();
    /// <summary>Contenitore del modulo separato di questo widget (creato se serve).</summary>
    Panel ModuleHost(WidgetConfig w);
    /// <summary>Fine ricostruzione: chiude i moduli non più usati e mostra quelli nuovi.</summary>
    void EndRebuild();
}

/// <summary>
/// Layout "Dashboard": card (widget) nell'ordine scelto dall'utente, ognuna in stile Grafica,
/// Compatta o Solo testo. Le card vengono ricostruite solo quando cambia la struttura (widget, stili,
/// numero di ventole o sensori...); a ogni tick si aggiornano solo i valori. Un unico timer di
/// animazione fa girare le ventole e scorrere gli indicatori, e si ferma quando nulla si muove.
/// </summary>
public sealed class DashboardRenderer
{
    private readonly IDashboardHosts _hosts;
    private readonly List<Card> _cards = new();
    private ThemeSettings _theme = new();
    private readonly List<IAnimated> _animated = new();
    private readonly DispatcherTimer _anim;
    private readonly Stopwatch _clock = new();
    private readonly Stopwatch _selfCheck = Stopwatch.StartNew();
    private HudPalette _palette;
    private string _signature = "";
    private bool _active;
    private bool _animate = true;
    private int _fps = 30;

    public DashboardRenderer(IDashboardHosts hosts, HudPalette palette)
    {
        _hosts = hosts;
        _palette = palette;
        _anim = new DispatcherTimer(DispatcherPriority.Render);
        _anim.Tick += (_, _) => AnimationTick();
    }

    public void Configure(HudPalette palette, HudSettings cfg)
    {
        _palette = palette;
        _theme = cfg.Theme;
        _animate = cfg.Animations;
        _fps = cfg.AnimationFps;
        _anim.Interval = TimeSpan.FromMilliseconds(1000.0 / _fps);
        _signature = "";
    }

    /// <summary>Attiva/disattiva (overlay nascosto o altro layout → nessuna animazione).</summary>
    public void SetActive(bool active)
    {
        _active = active;
        if (!active) _anim.Stop();
    }

    public void Render(DashboardFrame f)
    {
        string sig = Signature(f);
        if (sig != _signature)
        {
            Rebuild(f);
            _signature = sig;
        }
        foreach (var c in _cards) c.Update(f);
        Kick();
    }

    private void Kick()
    {
        if (!_active || _animated.Count == 0 || _anim.IsEnabled) return;
        _clock.Restart();
        _anim.Start();
    }

    private void AnimationTick()
    {
        // dt reale (orologio, non numero di frame): se un frame salta, l'angolo recupera e la velocità
        // media resta quella giusta. Limite a 0,5 s solo per non "scattare" dopo una lunga pausa.
        double dt = Math.Min(0.5, _clock.Elapsed.TotalSeconds);
        _clock.Restart();
        bool moving = false;
        foreach (var a in _animated) moving |= a.Advance(dt, _animate);
        if (!moving || !_active) _anim.Stop();

        if (_selfCheck.Elapsed.TotalSeconds >= 30)
        {
            _selfCheck.Restart();
            foreach (var fc in _cards.OfType<FansCard>()) fc.LogSelfCheck();
        }
    }

    private static string Signature(DashboardFrame f)
    {
        var parts = new List<string>();
        foreach (var w in f.Cfg.Widgets.Where(w => w.Enabled))
        {
            string data = w.Kind switch
            {
                WidgetKind.Fans => $"{FansCard.Collect(f).Count}",
                WidgetKind.CustomSensors => $"{f.Hw?.Custom.Count ?? 0}",
                WidgetKind.CpuGauges => $"{(f.Hw?.Cpu != null ? 1 : 0)}{GaugeMask(f, false)}",
                WidgetKind.GpuGauges => $"{(f.Hw?.Gpu != null ? 1 : 0)}{GaugeMask(f, true)}{(f.Hw?.Gpu?.HotspotTemp.HasValue == true ? 1 : 0)}",
                WidgetKind.Memory => $"{(f.Hw?.Gpu?.VramUsedMb.HasValue == true ? 1 : 0)}",
                WidgetKind.Fps => $"{(f.Cfg.Metrics.FrametimeGraph ? 1 : 0)}",
                WidgetKind.CoreLoads => $"{f.Hw?.Cpu?.CoreLoads.Length ?? 0}",
                _ => "",
            };
            parts.Add($"{(int)w.Kind}.{(int)w.Style}.{(w.ShowTitle ? 1 : 0)}.{(w.Detached ? 1 : 0)}.{string.Join(",", w.Hidden)}.{data}");
        }
        parts.Add(f.Hw == null ? "nohw" : f.SensorStatus != null ? "st" : "");
        return string.Join("|", parts);
    }

    private static int GaugeMask(DashboardFrame f, bool gpu)
    {
        var m = f.Cfg.Metrics;
        return gpu
            ? (m.GpuLoad ? 1 : 0) | (m.GpuTemp ? 2 : 0) | (m.GpuPower ? 4 : 0) | (m.GpuHotspot ? 8 : 0)
            : (m.CpuLoad ? 1 : 0) | (m.CpuTemp ? 2 : 0) | (m.CpuPower ? 4 : 0);
    }

    private void Rebuild(DashboardFrame f)
    {
        _hosts.BeginRebuild();
        _cards.Clear();
        _animated.Clear();

        foreach (var w in f.Cfg.Widgets.Where(w => w.Enabled))
        {
            // Colori propri del widget sopra quelli del tema.
            var p = w.Colors is { IsEmpty: false } ? HudPalette.From(w.Colors.Over(_theme)) : _palette;
            Card? card = w.Kind switch
            {
                WidgetKind.Fps => new FpsCard(p, w, f),
                WidgetKind.CpuGauges when f.Hw?.Cpu != null => new GaugeCard(p, w, f, gpu: false),
                WidgetKind.GpuGauges when f.Hw?.Gpu != null => new GaugeCard(p, w, f, gpu: true),
                WidgetKind.Fans => new FansCard(p, w, f, _fps),
                WidgetKind.Memory when f.Hw != null => new MemoryCard(p, w),
                WidgetKind.History when f.Hw != null => new HistoryCard(p, w, f),
                WidgetKind.CoreLoads when f.Hw?.Cpu?.CoreLoads.Length > 0 => new CoreCard(p, w),
                WidgetKind.CustomSensors when f.Hw?.Custom.Count > 0 => new CustomCard(p, w, f),
                _ => null,
            };
            if (card == null) continue;
            _cards.Add(card);
            _animated.AddRange(card.Animated);
            card.Root.Tag = w.Kind; // per riconoscere il widget al doppio clic
            (w.Detached ? _hosts.ModuleHost(w) : _hosts.MainHost).Children.Add(card.Root);
        }

        if (f.Hw == null || f.SensorStatus != null)
        {
            var st = new StatusCard(_palette);
            _cards.Add(st);
            _hosts.MainHost.Children.Add(st.Root);
        }
        _hosts.EndRebuild();
    }

    // ====================================================================== base card

    private abstract class Card
    {
        protected readonly HudPalette P;
        protected readonly double Fs;
        protected readonly WidgetConfig W;
        protected readonly StackPanel Body = new();
        public FrameworkElement Root { get; }
        public List<IAnimated> Animated { get; } = new();

        protected WidgetStyle Style => W.Style;
        /// <summary>Larghezza utile del contenuto di una card.</summary>
        protected double InnerWidth => Fs * (W.Style == WidgetStyle.Graphic ? 22 : 19);

        protected Card(HudPalette p, WidgetConfig w, string? title)
        {
            P = p;
            W = w;
            Fs = p.FontSize;
            if (title != null && w.ShowTitle)
            {
                Body.Children.Add(new TextBlock
                {
                    Text = title.ToUpperInvariant(),
                    FontFamily = p.Font,
                    FontSize = Fs * 0.78,
                    FontWeight = FontWeights.Bold,
                    Foreground = p.Accent,
                    Margin = new Thickness(0, 0, 0, Fs * 0.3),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = InnerWidth,
                });
            }
            double pad = Style == WidgetStyle.Graphic ? 0.7 : 0.55;
            Root = new Border
            {
                Background = p.Card,
                CornerRadius = new CornerRadius(Fs * 0.6),
                Padding = new Thickness(Fs * pad, Fs * pad * 0.7, Fs * pad, Fs * pad * 0.8),
                Margin = new Thickness(0, Fs * 0.2, Fs * 0.4, Fs * 0.2),
                Width = InnerWidth + Fs * pad * 2,
                Child = Body,
            };
        }

        public abstract void Update(DashboardFrame f);

        protected TextBlock Txt(double scale = 1, FontWeight? weight = null, Brush? brush = null) => new()
        {
            FontFamily = P.Font,
            FontSize = Fs * scale,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = brush ?? P.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };

        protected static void SetText(TextBlock tb, string text, Brush? brush = null)
        {
            if (tb.Text != text) tb.Text = text;
            if (brush != null && !ReferenceEquals(tb.Foreground, brush)) tb.Foreground = brush;
        }

        protected Brush TempBrush(double? v, double warn, double crit) =>
            !v.HasValue ? P.Dim : v >= crit ? P.Crit : v >= warn ? P.Warn : P.Good;

        protected Brush LoadBrush(double? v, double warn = 85, double crit = 97) =>
            !v.HasValue ? P.Dim : v >= crit ? P.Crit : v >= warn ? P.Warn : P.Accent;

        /// <summary>Riga "etichetta · barra · valore" per gli stili compatti.</summary>
        protected (TextBlock Value, SlimBar Bar) BarRow(Panel parent, string caption, double labelEm = 3.6, double valueEm = 4.6)
        {
            var g = new Grid { Margin = new Thickness(0, Fs * 0.1, 0, Fs * 0.1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Fs * labelEm) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Fs * valueEm) });
            var lbl = Txt(0.78, FontWeights.Bold, P.Dim);
            lbl.Text = caption;
            lbl.TextTrimming = TextTrimming.CharacterEllipsis;
            var bar = new SlimBar { Height = Fs * 0.45, VerticalAlignment = VerticalAlignment.Center };
            var val = Txt(0.9, FontWeights.SemiBold);
            val.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(val, 2);
            g.Children.Add(lbl);
            g.Children.Add(bar);
            g.Children.Add(val);
            parent.Children.Add(g);
            return (val, bar);
        }
    }

    // ---------------------------------------------------------------------- FPS

    private sealed class FpsCard : Card
    {
        private readonly TextBlock _fps, _stats, _proc;
        private readonly TextBlock? _avg, _low1, _low01, _ft;
        private readonly FrametimeChart? _chart;

        public FpsCard(HudPalette p, WidgetConfig w, DashboardFrame f) : base(p, w, w.Style == WidgetStyle.Text ? null : "FPS")
        {
            bool graph = f.Cfg.Metrics.FrametimeGraph && w.Shows("graph") && w.Style != WidgetStyle.Text;
            _stats = Txt(0.9);

            if (w.Style == WidgetStyle.Graphic)
            {
                var top = new DockPanel();
                var big = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
                _fps = Txt(3.0, FontWeights.Bold, p.Accent);
                _fps.Margin = new Thickness(0, -Fs * 0.4, 0, -Fs * 0.3);
                var unit = Txt(0.85, FontWeights.Bold, p.Dim);
                unit.Text = "FPS";
                unit.VerticalAlignment = VerticalAlignment.Bottom;
                unit.Margin = new Thickness(Fs * 0.35, 0, 0, Fs * 0.35);
                big.Children.Add(_fps);
                big.Children.Add(unit);
                DockPanel.SetDock(big, Dock.Left);
                top.Children.Add(big);

                var stats = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                _avg = Txt(0.9); _low1 = Txt(0.9); _low01 = Txt(0.9); _ft = Txt(0.9);
                foreach (var t in new[] { _avg, _low1, _low01, _ft })
                {
                    t.HorizontalAlignment = HorizontalAlignment.Right;
                    stats.Children.Add(t);
                }
                top.Children.Add(stats);
                Body.Children.Add(top);
            }
            else
            {
                // Compatta / testo: una riga con FPS in evidenza e statistiche a seguire.
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                _fps = Txt(w.Style == WidgetStyle.Compact ? 1.7 : 1.1, FontWeights.Bold, p.Accent);
                var unit = Txt(0.8, FontWeights.Bold, p.Dim);
                unit.Text = " FPS  ";
                line.Children.Add(_fps);
                line.Children.Add(unit);
                line.Children.Add(_stats);
                Body.Children.Add(line);
            }

            if (graph)
            {
                _chart = new FrametimeChart(p)
                {
                    Height = Fs * (w.Style == WidgetStyle.Graphic ? 3.4 : 1.8),
                    Margin = new Thickness(0, Fs * 0.3, 0, 0),
                };
                Body.Children.Add(_chart);
            }

            _proc = Txt(0.78, brush: p.Dim);
            _proc.Margin = new Thickness(0, Fs * 0.2, 0, 0);
            _proc.TextTrimming = TextTrimming.CharacterEllipsis;
            Body.Children.Add(_proc);
        }

        public override void Update(DashboardFrame f)
        {
            var fm = f.Fm;
            var m = f.Cfg.Metrics;
            if (fm == null)
            {
                SetText(_fps, "--");
                SetText(_stats, "");
                if (_avg != null) { SetText(_avg, ""); SetText(_low1!, ""); SetText(_low01!, ""); SetText(_ft!, ""); }
                SetText(_proc, f.FpsStatus ?? "in attesa di un gioco…", f.FpsStatus != null ? P.Warn : P.Dim);
                _chart?.SetData(null);
                return;
            }

            SetText(_fps, $"{fm.Fps:0}");
            if (_avg != null)
            {
                SetText(_avg, m.Fps ? $"avg {fm.AvgFps,4:0}" : "", P.Text);
                SetText(_low1!, m.FpsLows ? $"1% {fm.Low1,4:0}" : "", LowBrush(fm.Low1, fm.AvgFps));
                SetText(_low01!, m.FpsLows ? $".1% {fm.Low01,4:0}" : "", LowBrush(fm.Low01, fm.AvgFps));
                SetText(_ft!, m.Frametime ? $"{fm.FrametimeMs,5:0.0} ms" : "", P.Dim);
            }
            else
            {
                var parts = new List<string>();
                if (m.Fps) parts.Add($"avg {fm.AvgFps:0}");
                if (m.FpsLows) parts.Add($"1% {fm.Low1:0}  .1% {fm.Low01:0}");
                if (m.Frametime) parts.Add($"{fm.FrametimeMs:0.0}ms");
                SetText(_stats, string.Join("  ", parts));
            }
            SetText(_proc, m.ProcessInfo ? $"{fm.ProcessName} · {fm.Source} · max {fm.FrametimeMaxMs:0.0} ms" : "", P.Dim);
            _chart?.SetData(fm.Graph);
        }

        private Brush LowBrush(double low, double avg)
        {
            if (avg <= 0) return P.Text;
            double r = low / avg;
            return r < 0.5 ? P.Crit : r < 0.7 ? P.Warn : P.Text;
        }
    }

    // ---------------------------------------------------------------------- CPU / GPU

    private sealed class GaugeCard : Card
    {
        /// <summary>Una grandezza mostrata dal widget (carico, temperatura, hotspot, consumo).</summary>
        private sealed record Item(string Caption, Func<DashboardFrame, float?> Value, Func<DashboardFrame, float?, double> Max,
                                   Func<float?, string> Format, Func<DashboardFrame, float?, Brush> Tone);

        private readonly bool _gpu;
        private readonly List<(Item Item, ArcGauge? Gauge, TextBlock? Value, SlimBar? Bar)> _items = new();
        private readonly TextBlock _footer;
        private readonly TextBlock? _textLine;
        private double _powerMax;

        public GaugeCard(HudPalette p, WidgetConfig w, DashboardFrame f, bool gpu)
            : base(p, w, gpu ? $"GPU · {f.Hw!.Gpu!.Name}" : $"CPU · {f.Hw!.Cpu!.Name}")
        {
            _gpu = gpu;
            var m = f.Cfg.Metrics;
            var th = f.Cfg.Thresholds;
            var items = new List<Item>();
            if (gpu)
            {
                if (m.GpuLoad) items.Add(new("LOAD", x => x.Hw?.Gpu?.Load, (_, _) => 100, Pct, (_, v) => LoadBrush(v)));
                if (m.GpuTemp) items.Add(new("TEMP", x => x.Hw?.Gpu?.CoreTemp, (_, _) => 100, Deg, (_, v) => TempBrush(v, th.GpuTempWarn, th.GpuTempCrit)));
                if (m.GpuHotspot && f.Hw!.Gpu!.HotspotTemp.HasValue)
                    items.Add(new("HOTSPOT", x => x.Hw?.Gpu?.HotspotTemp, (_, _) => 110, Deg, (_, v) => TempBrush(v, th.HotspotWarn, th.HotspotCrit)));
                if (m.GpuPower) items.Add(new("WATT", x => x.Hw?.Gpu?.Power, (_, v) => PowerMax(v, 80), Watt, (_, _) => P.Gpu));
            }
            else
            {
                if (m.CpuLoad) items.Add(new("LOAD", x => x.Hw?.Cpu?.Load, (_, _) => 100, Pct, (_, v) => LoadBrush(v, th.CpuLoadWarn, th.CpuLoadCrit)));
                if (m.CpuTemp) items.Add(new("TEMP", x => x.Hw?.Cpu?.Temp, (_, _) => 105, Deg, (_, v) => TempBrush(v, th.CpuTempWarn, th.CpuTempCrit)));
                if (m.CpuPower) items.Add(new("WATT", x => x.Hw?.Cpu?.Power, (_, v) => PowerMax(v, 45), Watt, (_, _) => P.Cpu));
            }

            switch (w.Style)
            {
                case WidgetStyle.Graphic:
                    var row = new UniformGrid { Rows = 1, Columns = Math.Max(1, items.Count) };
                    foreach (var it in items)
                    {
                        var g = new ArcGauge(p) { Height = Fs * 5.0 };
                        row.Children.Add(g);
                        Animated.Add(g);
                        _items.Add((it, g, null, null));
                    }
                    if (items.Count > 0) Body.Children.Add(row);
                    break;
                case WidgetStyle.Compact:
                    foreach (var it in items)
                    {
                        var (val, bar) = BarRow(Body, it.Caption);
                        _items.Add((it, null, val, bar));
                    }
                    break;
                default:
                    _textLine = Txt(0.95);
                    _textLine.TextWrapping = TextWrapping.Wrap;
                    Body.Children.Add(_textLine);
                    foreach (var it in items) _items.Add((it, null, null, null));
                    break;
            }

            _footer = Txt(0.8, brush: p.Dim);
            _footer.HorizontalAlignment = w.Style == WidgetStyle.Graphic ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            _footer.Margin = new Thickness(0, Fs * 0.2, 0, 0);
            Body.Children.Add(_footer);
        }

        public override void Update(DashboardFrame f)
        {
            if ((_gpu ? (object?)f.Hw?.Gpu : f.Hw?.Cpu) == null) return;

            var line = new List<Inline>();
            foreach (var (it, gauge, val, bar) in _items)
            {
                float? v = it.Value(f);
                var tone = it.Tone(f, v);
                double max = it.Max(f, v);
                string text = it.Format(v);
                gauge?.Set(v, max, text, it.Caption, tone);
                if (val != null) SetText(val, text, tone);
                bar?.Set(v.HasValue ? v.Value / max : 0, tone, P.Track);
                if (_textLine != null)
                {
                    line.Add(new Run(it.Caption.ToLowerInvariant() + " ") { Foreground = P.Dim });
                    line.Add(new Run(text + "   ") { Foreground = tone == P.Dim ? P.Text : tone });
                }
            }
            if (_textLine != null)
            {
                string key = string.Concat(line.OfType<Run>().Select(r => r.Text));
                if ((_textLine.Tag as string) != key)
                {
                    _textLine.Tag = key;
                    _textLine.Inlines.Clear();
                    _textLine.Inlines.AddRange(line);
                }
            }

            var m = f.Cfg.Metrics;
            var parts = new List<string>();
            if (_gpu)
            {
                var g = f.Hw!.Gpu!;
                if (m.GpuClocks) parts.Add($"{Num(g.CoreClock)} MHz  mem {Num(g.MemClock)}");
                if (m.GpuMemTemp && g.MemTemp.HasValue) parts.Add($"MJ {g.MemTemp:0}°");
            }
            else
            {
                var c = f.Hw!.Cpu!;
                if (m.CpuClock) parts.Add($"{Num(c.ClockAvg)} MHz  max {Num(c.ClockMax)}");
                if (m.CpuVcore && c.Vcore.HasValue) parts.Add($"{c.Vcore:0.000} V");
            }
            SetText(_footer, string.Join("  ·  ", parts));
        }

        /// <summary>Fondo scala del consumo: il massimo visto (con margine), mai sotto un minimo sensato.</summary>
        private double PowerMax(float? w, double floor)
        {
            if (w is float v && v * 1.15 > _powerMax) _powerMax = v * 1.15;
            return Math.Max(floor, _powerMax);
        }

        private static string Pct(float? v) => v.HasValue ? $"{v:0}%" : "--";
        private static string Deg(float? v) => v.HasValue ? $"{v:0}°" : "--";
        private static string Watt(float? v) => v.HasValue ? $"{v:0}W" : "--";
        private static string Num(float? v) => v.HasValue ? $"{v:0}" : "--";
    }

    // ---------------------------------------------------------------------- ventole

    private sealed class FansCard : Card
    {
        private readonly List<(FanGlyph? Glyph, TextBlock Rpm, TextBlock Label, SlimBar? Bar)> _tiles = new();
        private readonly double _ratio;
        private readonly double[] _rpmSum = new double[16];
        private readonly int[] _rpmCount = new int[16];

        public static List<(string Label, float Rpm, float? Percent)> Collect(DashboardFrame f)
        {
            var list = new List<(string, float, float?)>();
            var m = f.Cfg.Metrics;
            if (m.GpuFan && f.Hw?.Gpu is { FanRpm: float grpm } g) list.Add(("GPU", grpm, g.FanPercent));
            if (m.SystemFans && f.Hw != null)
                foreach (var fan in f.Hw.Fans) list.Add((fan.Name, fan.Rpm, fan.Percent));
            return list;
        }

        // Nel titolo grafico si dichiara la scala: la ventola disegnata gira N volte più lenta di quella vera.
        public FansCard(HudPalette p, WidgetConfig w, DashboardFrame f, int fps)
            : base(p, w, w.Style == WidgetStyle.Graphic
                ? $"Ventole · velocità reale ÷ {FanGlyph.ReductionRatio(fps):0}"
                : "Ventole")
        {
            _ratio = FanGlyph.ReductionRatio(fps);
            var fans = Collect(f);
            if (fans.Count == 0)
            {
                var empty = Txt(0.85, brush: p.Dim);
                empty.Text = "nessuna ventola rilevata";
                Body.Children.Add(empty);
                return;
            }

            bool showBar = w.Shows("bar");
            if (w.Style == WidgetStyle.Graphic)
            {
                var grid = new UniformGrid { Columns = Math.Min(fans.Count, 4) };
                foreach (var _ in fans)
                {
                    var tile = new StackPanel { Margin = new Thickness(Fs * 0.15) };
                    var glyph = new FanGlyph(p) { Width = Fs * 3.6, Height = Fs * 3.6, HorizontalAlignment = HorizontalAlignment.Center, AnimationFps = fps };
                    var rpm = Txt(1.0, FontWeights.Bold);
                    rpm.HorizontalAlignment = HorizontalAlignment.Center;
                    rpm.Margin = new Thickness(0, Fs * 0.25, 0, 0);
                    var label = Txt(0.75, brush: p.Dim);
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    tile.Children.Add(glyph);
                    tile.Children.Add(rpm);
                    tile.Children.Add(label);
                    SlimBar? bar = null;
                    if (showBar)
                    {
                        bar = new SlimBar { Height = 3, Margin = new Thickness(Fs * 0.4, Fs * 0.2, Fs * 0.4, 0) };
                        tile.Children.Add(bar);
                    }
                    grid.Children.Add(tile);
                    _tiles.Add((glyph, rpm, label, bar));
                    Animated.Add(glyph);
                }
                Body.Children.Add(grid);
                return;
            }

            // Compatta: icona piccola che gira + etichetta + RPM (+ barra). Solo testo: nessuna icona.
            foreach (var _ in fans)
            {
                var g = new Grid { Margin = new Thickness(0, Fs * 0.1, 0, Fs * 0.1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Fs * 6.5) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Fs * 5.2) });
                FanGlyph? glyph = null;
                if (w.Style == WidgetStyle.Compact)
                {
                    glyph = new FanGlyph(p) { Width = Fs * 1.5, Height = Fs * 1.5, Margin = new Thickness(0, 0, Fs * 0.4, 0), AnimationFps = fps };
                    g.Children.Add(glyph);
                    Animated.Add(glyph);
                }
                var label = Txt(0.85, brush: p.Dim);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetColumn(label, 1);
                g.Children.Add(label);
                SlimBar? bar = null;
                if (showBar)
                {
                    bar = new SlimBar { Height = Fs * 0.35, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Fs * 0.4, 0) };
                    Grid.SetColumn(bar, 2);
                    g.Children.Add(bar);
                }
                var rpm = Txt(0.95, FontWeights.SemiBold);
                rpm.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(rpm, 3);
                g.Children.Add(rpm);
                Body.Children.Add(g);
                _tiles.Add((glyph, rpm, label, bar));
            }
        }

        /// <summary>
        /// Scrive nel log, per ogni ventola animata: RPM medi reali, velocità attesa (rpm × 6 / rapporto) e
        /// velocità effettivamente disegnata, più la posizione a schermo in pixel fisici
        /// (usata da tools\verify-fans.ps1 per la misura esterna sui pixel).
        /// </summary>
        public void LogSelfCheck()
        {
            for (int i = 0; i < _tiles.Count; i++)
            {
                var g = _tiles[i].Glyph;
                if (g == null) continue;
                var (drawn, expected, secs) = g.TakeStats();
                double rpm = i < _rpmCount.Length && _rpmCount[i] > 0 ? _rpmSum[i] / _rpmCount[i] : 0;
                if (i < _rpmCount.Length) { _rpmSum[i] = 0; _rpmCount[i] = 0; }
                if (secs <= 0) continue;
                string where = "";
                try
                {
                    if (PresentationSource.FromVisual(g) != null)
                    {
                        var tl = g.PointToScreen(new Point(0, 0));
                        var br = g.PointToScreen(new Point(g.ActualWidth, g.ActualHeight));
                        where = $" | schermo {tl.X:0},{tl.Y:0} {br.X - tl.X:0}x{br.Y - tl.Y:0}";
                    }
                }
                catch (InvalidOperationException) { /* non ancora nel visual tree */ }
                double err = expected > 0 ? (drawn - expected) / expected * 100 : 0;
                string name = _tiles[i].Label.Text.Split(" · ")[0];
                AppLog.Info($"Autoverifica ventola \"{name}\": {rpm:0} rpm medi, " +
                            $"attesi {expected:0.0}°/s, disegnati {drawn:0.0}°/s ({err:+0.0;-0.0;0.0}%) " +
                            $"in {secs:0} s, scala 1:{_ratio:0}{where}");
            }
        }

        public override void Update(DashboardFrame f)
        {
            var fans = Collect(f);
            for (int i = 0; i < fans.Count && i < _rpmSum.Length; i++) { _rpmSum[i] += fans[i].Rpm; _rpmCount[i]++; }
            for (int i = 0; i < _tiles.Count && i < fans.Count; i++)
            {
                var (label, rpm, pct) = fans[i];
                var t = _tiles[i];
                // Colore per regime: ferma (grigio), normale (colore ventole del tema), alta, massima.
                Brush tone = rpm < 1 ? P.Dim : rpm >= 5000 ? P.Crit : rpm >= 3800 ? P.Warn : P.Fan;
                t.Glyph?.SetRpm(rpm, tone);
                SetText(t.Rpm, rpm < 1 ? "STOP" : $"{rpm:0} rpm", rpm < 1 ? P.Dim : P.Text);
                SetText(t.Label, pct.HasValue ? $"{label} · {pct:0}%" : label);
                // Percentuale PWM se disponibile, altrimenti RPM rispetto a un massimo tipico di 6000.
                double frac = pct.HasValue ? pct.Value / 100.0 : rpm / 6000.0;
                t.Bar?.Set(frac, tone, P.Track);
            }
        }
    }

    // ---------------------------------------------------------------------- memoria

    private sealed class MemoryCard : Card
    {
        private readonly TextBlock _ramText, _vramText;
        private readonly SlimBar? _ramBar, _vramBar;
        private readonly FrameworkElement _vramRow;

        public MemoryCard(HudPalette p, WidgetConfig w) : base(p, w, "Memoria")
        {
            (_ramText, _ramBar, var ramRow) = Line("RAM");
            (_vramText, _vramBar, _vramRow) = Line("VRAM");
            Body.Children.Add(ramRow);
            Body.Children.Add(_vramRow);
        }

        private (TextBlock, SlimBar?, FrameworkElement) Line(string name)
        {
            var sp = new StackPanel { Margin = new Thickness(0, Fs * 0.1, 0, Fs * 0.1) };
            var dp = new DockPanel();
            var lbl = Txt(0.85, FontWeights.Bold, P.Dim);
            lbl.Text = name;
            DockPanel.SetDock(lbl, Dock.Left);
            var val = Txt(0.9);
            val.HorizontalAlignment = HorizontalAlignment.Right;
            dp.Children.Add(lbl);
            dp.Children.Add(val);
            sp.Children.Add(dp);
            SlimBar? bar = null;
            if (Style != WidgetStyle.Text)
            {
                bar = new SlimBar { Height = Fs * (Style == WidgetStyle.Graphic ? 0.5 : 0.3), Margin = new Thickness(0, Fs * 0.2, 0, 0) };
                sp.Children.Add(bar);
            }
            return (val, bar, sp);
        }

        public override void Update(DashboardFrame f)
        {
            var hw = f.Hw;
            if (hw == null) return;
            var ram = hw.Ram;
            bool showRam = f.Cfg.Metrics.Ram && ram.TotalGb > 0;
            SetText(_ramText, showRam ? $"{ram.UsedGb:0.0} / {ram.TotalGb:0.0} GB  {ram.Percent:0}%" : "--");
            _ramBar?.Set(ram.Percent / 100, Tone(ram.Percent, 80, 90), P.Track);

            var g = hw.Gpu;
            bool vram = f.Cfg.Metrics.GpuVram && g?.VramUsedMb != null && g.VramTotalMb is > 0;
            _vramRow.Visibility = vram ? Visibility.Visible : Visibility.Collapsed;
            if (vram)
            {
                double used = g!.VramUsedMb!.Value / 1024.0, total = g.VramTotalMb!.Value / 1024.0;
                double pct = used / total * 100;
                SetText(_vramText, $"{used:0.0} / {total:0.0} GB  {pct:0}%");
                _vramBar?.Set(pct / 100, Tone(pct, 85, 95), P.Track);
            }
        }

        private Brush Tone(double pct, double warn, double crit) => pct >= crit ? P.Crit : pct >= warn ? P.Warn : P.Accent;
    }

    // ---------------------------------------------------------------------- storico

    private sealed class HistoryCard : Card
    {
        private sealed record Series(string Part, string Title, string Unit, string CpuKey, string GpuKey,
                                     double? FixedMin, double? FixedMax, double MinSpan);

        private static readonly Series[] All =
        {
            new("temp", "TEMP °C", "°", "cpu.t", "gpu.t", null, null, 15),
            new("load", "CARICO %", "%", "cpu.l", "gpu.l", 0, 100, 10),
            new("power", "CONSUMO W", "W", "cpu.p", "gpu.p", 0, null, 10),
        };

        private readonly List<(Series S, Sparkline? Chart, TextBlock Legend)> _rows = new();

        public HistoryCard(HudPalette p, WidgetConfig w, DashboardFrame f) : base(p, w, $"Andamento · ultimi {f.Cfg.HistorySeconds} s")
        {
            foreach (var s in All.Where(s => w.Shows(s.Part)))
            {
                var dp = new DockPanel { Margin = new Thickness(0, Fs * 0.15, 0, 0) };
                var t = Txt(0.72, FontWeights.Bold, P.Dim);
                t.Text = s.Title;
                DockPanel.SetDock(t, Dock.Left);
                var leg = new TextBlock { FontFamily = P.Font, FontSize = Fs * 0.75, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                dp.Children.Add(t);
                dp.Children.Add(leg);
                Body.Children.Add(dp);

                Sparkline? chart = null;
                if (w.Style != WidgetStyle.Text)
                {
                    chart = new Sparkline(P)
                    {
                        Height = Fs * (w.Style == WidgetStyle.Graphic ? 2.6 : 1.4),
                        Margin = new Thickness(0, Fs * 0.1, 0, 0),
                        FixedMin = s.FixedMin,
                        FixedMax = s.FixedMax,
                        MinSpan = s.MinSpan,
                    };
                    Body.Children.Add(chart);
                }
                _rows.Add((s, chart, leg));
            }
        }

        public override void Update(DashboardFrame f)
        {
            var h = f.History;
            foreach (var (s, chart, leg) in _rows)
            {
                var cpu = h.Get(s.CpuKey);
                var gpu = h.Get(s.GpuKey);
                chart?.SetSeries((cpu, P.Cpu), (gpu, P.Gpu));
                // In "solo testo" la legenda riporta anche il massimo della finestra.
                Legend(leg, Last(cpu), Last(gpu), s.Unit, Style == WidgetStyle.Text ? Max(cpu) : null, Style == WidgetStyle.Text ? Max(gpu) : null);
            }
        }

        private static double? Last(double[]? d)
        {
            if (d == null) return null;
            for (int i = d.Length - 1; i >= 0; i--) if (double.IsFinite(d[i])) return d[i];
            return null;
        }

        private static double? Max(double[]? d)
        {
            var v = d?.Where(double.IsFinite).ToArray();
            return v is { Length: > 0 } ? v.Max() : null;
        }

        private void Legend(TextBlock tb, double? cpu, double? gpu, string unit, double? cpuMax, double? gpuMax)
        {
            string cs = cpu.HasValue ? $"{cpu:0}{unit}" + (cpuMax.HasValue ? $" ↑{cpuMax:0}" : "") : "--";
            string gs = gpu.HasValue ? $"{gpu:0}{unit}" + (gpuMax.HasValue ? $" ↑{gpuMax:0}" : "") : "--";
            string key = cs + "|" + gs;
            if ((tb.Tag as string) == key) return;
            tb.Tag = key;
            tb.Inlines.Clear();
            tb.Inlines.Add(new Run("● CPU ") { Foreground = P.Cpu });
            tb.Inlines.Add(new Run(cs + "   ") { Foreground = P.Text });
            tb.Inlines.Add(new Run("● GPU ") { Foreground = P.Gpu });
            tb.Inlines.Add(new Run(gs) { Foreground = P.Text });
        }
    }

    // ---------------------------------------------------------------------- per-core

    private sealed class CoreCard : Card
    {
        private readonly CoreLoadBars? _bars;
        private readonly TextBlock _info;

        public CoreCard(HudPalette p, WidgetConfig w) : base(p, w, "Carico per core")
        {
            if (w.Style != WidgetStyle.Text)
            {
                _bars = new CoreLoadBars(p) { Height = Fs * (w.Style == WidgetStyle.Graphic ? 2.6 : 1.4) };
                Body.Children.Add(_bars);
            }
            _info = Txt(0.8, brush: w.Style == WidgetStyle.Text ? p.Text : p.Dim);
            _info.Margin = new Thickness(0, Fs * 0.2, 0, 0);
            Body.Children.Add(_info);
        }

        public override void Update(DashboardFrame f)
        {
            var loads = f.Hw?.Cpu?.CoreLoads;
            if (loads == null) return;
            var data = new double[loads.Length];
            double max = 0;
            int busy = 0;
            for (int i = 0; i < loads.Length; i++)
            {
                data[i] = loads[i];
                max = Math.Max(max, loads[i]);
                if (loads[i] >= 50) busy++;
            }
            _bars?.SetData(data);
            SetText(_info, $"{loads.Length} core · max {max:0}% · media {(loads.Length > 0 ? loads.Average() : 0):0}% · {busy} oltre 50%");
        }
    }

    // ---------------------------------------------------------------------- sensori personalizzati

    private sealed class CustomCard : Card
    {
        private readonly List<(TextBlock Label, TextBlock Value, Sparkline? Spark)> _rows = new();

        public CustomCard(HudPalette p, WidgetConfig w, DashboardFrame f) : base(p, w, "Sensori")
        {
            bool spark = w.Style != WidgetStyle.Text;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (spark) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Fs * (w.Style == WidgetStyle.Graphic ? 6 : 4)) });
            int r = 0;
            foreach (var _ in f.Hw!.Custom)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = Txt(0.85, brush: p.Dim);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var value = Txt(0.9, FontWeights.Bold);
                value.Margin = new Thickness(Fs * 0.5, 0, spark ? Fs * 0.5 : 0, 0);
                value.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetRow(label, r); Grid.SetRow(value, r);
                Grid.SetColumn(value, 1);
                grid.Children.Add(label); grid.Children.Add(value);
                Sparkline? s = null;
                if (spark)
                {
                    s = new Sparkline(p) { Height = Fs * 1.2, Margin = new Thickness(0, Fs * 0.15, 0, Fs * 0.15), MinSpan = 1 };
                    Grid.SetRow(s, r);
                    Grid.SetColumn(s, 2);
                    grid.Children.Add(s);
                }
                _rows.Add((label, value, s));
                r++;
            }
            Body.Children.Add(grid);
        }

        public override void Update(DashboardFrame f)
        {
            var list = f.Hw?.Custom;
            if (list == null) return;
            for (int i = 0; i < _rows.Count && i < list.Count; i++)
            {
                var c = list[i];
                var (label, value, spark) = _rows[i];
                SetText(label, c.Label);
                SetText(value, c.Value.HasValue ? SensorUnits.Format(c.Value, c.Unit) : "n/d", c.Value.HasValue ? P.Text : P.Dim);
                spark?.SetSeries((f.History.Get("c:" + c.Id), P.Accent));
            }
        }
    }

    // ---------------------------------------------------------------------- stato

    private sealed class StatusCard : Card
    {
        private readonly TextBlock _text;

        public StatusCard(HudPalette p) : base(p, new WidgetConfig { Style = WidgetStyle.Compact }, null)
        {
            _text = Txt(0.85, brush: p.Warn);
            _text.TextWrapping = TextWrapping.Wrap;
            Body.Children.Add(_text);
        }

        public override void Update(DashboardFrame f) =>
            SetText(_text, f.Hw == null ? f.SensorStatus ?? "avvio sensori…" : f.SensorStatus ?? "", f.Hw == null ? P.Dim : P.Warn);
    }
}
