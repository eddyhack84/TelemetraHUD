using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Telemetra.Core;
using Telemetra.Overlay;
using Telemetra.Sensors;

namespace Telemetra.UI;

/// <summary>
/// Editor delle curve ventole, con due sorgenti indipendenti dal produttore del PC:
///  1. Firmware ASUS (notebook ROG/TUF): curve scritte nel firmware, preset di fabbrica, limite =
///     curva "Silenziosa" ASUS.
///  2. Controllo software via LibreHardwareMonitor: qualsiasi ventola che il PC permette di pilotare
///     (Super I/O delle schede madre desktop, schede video, controller USB come Corsair/NZXT).
///     Telemetra calcola la velocità dalla temperatura scelta e la imposta di continuo.
/// </summary>
public sealed class FanCurveWindow : Window
{
    private static readonly Brush BgBrush = Hex("#15181D");
    private static readonly Brush CardBrush = Hex("#1D2128");
    private static readonly Brush FgBrush = Hex("#E6EDF3");
    private static readonly Brush SubBrush = Hex("#8B949E");
    private static readonly Brush LineBrush = Hex("#30363D");
    private static readonly Brush AccentBrush = Hex("#58A6FF");
    private static readonly Brush WarnBrush = Hex("#D29922");
    private static readonly Brush GoodBrush = Hex("#3FB950");

    private readonly FanCurveManager _mgr;
    private readonly HardwareSensorHub _hub;
    private readonly Func<SensorSnapshot?> _snapshot;
    private readonly FanCurveSettings _s;
    private readonly List<(AsusFan Fan, CurveEditor Editor, TextBlock Live)> _asus = new();
    private readonly List<(SoftwareFanCurve Cfg, CurveEditor Editor, TextBlock Live)> _soft = new();
    private readonly TextBlock _status = new() { Foreground = SubBrush, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1) };
    private CheckBox? _enableCheck;
    private readonly bool _hasAsus, _hasSoft;

    /// <summary>Impostazioni salvate (copia): App le persiste e le passa ai gestori.</summary>
    public event Action<FanCurveSettings>? Saved;

    public FanCurveWindow(FanCurveManager mgr, HardwareSensorHub hub, FanCurveSettings current, Func<SensorSnapshot?> snapshot)
    {
        _mgr = mgr;
        _hub = hub;
        _snapshot = snapshot;
        _s = Copy(current);
        _hasAsus = _mgr.IsAvailable;
        var controls = _hub.Controls;
        _hasSoft = controls.Count > 0;

        Title = "Telemetra HUD — Curve ventole";
        Width = 840;
        Height = 920;
        MinWidth = 640;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BgBrush;
        Foreground = FgBrush;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var body = new StackPanel { Margin = new Thickness(22, 14, 22, 18) };
        var footer = BuildFooter();
        var dock = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;

        if (!_hasAsus && !_hasSoft)
        {
            body.Children.Add(Text(
                "Su questo PC non è stata trovata nessuna ventola controllabile.\n\n" +
                "Telemetra può controllare le ventole in due modi:\n" +
                "• notebook ASUS ROG / TUF: tramite il firmware (driver ACPI ATK);\n" +
                "• qualsiasi altro PC: tramite LibreHardwareMonitor, se la ventola è collegata a un chip che lo " +
                "permette (Super I/O di molte schede madre desktop Nuvoton/ITE/Fintek, schede video NVIDIA/AMD, " +
                "controller USB come Corsair Commander o NZXT).\n\n" +
                "Su molti notebook (Dell, HP, Lenovo, MSI...) le ventole sono gestite dal controller del produttore " +
                "e non sono accessibili: in quel caso Telemetra le può solo mostrare, quando il firmware ne espone " +
                "gli RPM. Se sei su un desktop, controlla che Telemetra sia avviato come amministratore e che il " +
                "controllo ventole del BIOS non sia bloccato.", FgBrush));
            _status.Text = "";
            return;
        }

        body.Children.Add(Banner());

        _enableCheck = Check("Usa curve personalizzate (se spento, le ventole seguono BIOS / firmware / Armoury Crate)",
                             _s.Enabled, v => _s.Enabled = v);
        _enableCheck.FontWeight = FontWeights.SemiBold;
        _enableCheck.Margin = new Thickness(0, 12, 0, 6);
        body.Children.Add(_enableCheck);

        if (_hasAsus)
        {
            body.Children.Add(Section("Notebook ASUS · curve nel firmware"));
            foreach (var fan in _mgr.Fans) body.Children.Add(BuildAsusCard(fan));
        }

        if (_hasSoft)
        {
            body.Children.Add(Section("Ventole pilotate da Telemetra (scheda madre / GPU / controller)"));
            body.Children.Add(Text("Spunta \"Controlla questa ventola\", scegli la temperatura di riferimento e disegna la curva. " +
                                   "Telemetra aggiorna la velocità più volte al secondo, anche con l'overlay nascosto; " +
                                   "alla chiusura le ventole tornano al controllo automatico del BIOS.", SubBrush, 12));
            foreach (var c in controls) body.Children.Add(BuildSoftwareCard(c));
        }

        body.Children.Add(Section("Opzioni"));
        if (_hasAsus)
        {
            body.Children.Add(Check("Applica le curve ASUS all'avvio di Telemetra HUD", _s.ApplyOnStartup, v => _s.ApplyOnStartup = v));
            body.Children.Add(Check("Riapplica ogni minuto (Armoury Crate e Fn+F5 le sovrascrivono quando cambia modalità)", _s.KeepApplied, v => _s.KeepApplied = v));
            body.Children.Add(Check("Ripristina le curve ASUS di fabbrica quando chiudi Telemetra HUD", _s.RestoreOnExit, v => _s.RestoreOnExit = v));
        }
        var safety = Check(_hasAsus
                ? "Limite di sicurezza: mai sotto la curva \"Silenziosa\" ASUS né sotto la curva minima generica (zona rossa)"
                : "Limite di sicurezza: velocità minima crescente con la temperatura, 100% oltre 95 °C (zona rossa)",
            _s.SafetyFloor, _ => { });
        safety.Checked += (_, _) => { _s.SafetyFloor = true; RefreshFloors(); };
        safety.Unchecked += (_, _) =>
        {
            if (MessageBox.Show(this,
                    "Senza limite di sicurezza puoi impostare velocità molto basse, fino a fermare le ventole.\n\n" +
                    "Con carichi pesanti CPU e GPU possono scaldare molto e rallentare (thermal throttling). Continuare?",
                    "Limite di sicurezza", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _s.SafetyFloor = false;
                RefreshFloors();
            }
            else
            {
                safety.IsChecked = true;
            }
        };
        body.Children.Add(safety);

        if (_hasAsus)
        {
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            modeRow.Children.Add(new TextBlock { Text = "Ripristino ASUS con la modalità:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            var mode = new ComboBox { MinWidth = 160 };
            foreach (var m in new[] { AsusThermalMode.Balanced, AsusThermalMode.Turbo, AsusThermalMode.Silent }) mode.Items.Add(FanCurveManager.ModeName(m));
            mode.SelectedIndex = _s.RestoreMode;
            mode.SelectionChanged += (_, _) => _s.RestoreMode = Math.Max(0, mode.SelectedIndex);
            modeRow.Children.Add(mode);
            body.Children.Add(modeRow);
            body.Children.Add(Text("Il firmware non permette di leggere la modalità attiva: scegli quella che usi di solito. " +
                                   "Ripristinare reimposta quella modalità, che riporta le curve di serie.", SubBrush, 12));
        }

        _status.Text = _mgr.IsApplied || _s.Software.Any(x => x.Enabled) && _s.Enabled
            ? "Curve personalizzate attive."
            : "Curve personalizzate non attive: le ventole seguono BIOS / firmware.";

        _live.Tick += (_, _) => UpdateLive();
        _live.Start();
        Closed += (_, _) => _live.Stop();
        UpdateLive();
    }

    // ------------------------------------------------------------------ contenuto

    private UIElement Banner()
    {
        string text = "Ogni punto della curva dice a che velocità (%) deve girare la ventola a una certa temperatura. " +
                      "Trascina i punti con il mouse. Nulla cambia finché non premi \"Applica alle ventole\"; " +
                      "\"Ripristina fabbrica\" restituisce tutto al controllo automatico.";
        if (_hasAsus && FanCurveManager.ArmouryCrateRunning())
            text += "\n\n⚠ Armoury Crate è in esecuzione: quando cambi modalità (o con Fn+F5) riscrive le sue curve. " +
                    "Tieni attiva \"Riapplica ogni minuto\", oppure gestisci le ventole da un solo programma.";
        return new Border
        {
            Background = Hex("#2A2414"),
            BorderBrush = WarnBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Child = Text(text, FgBrush),
        };
    }

    private (StackPanel Card, TextBlock Live) CardHeader(string title)
    {
        var card = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var head = new DockPanel();
        var t = new TextBlock { Text = title.ToUpperInvariant(), Foreground = AccentBrush, FontWeight = FontWeights.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var live = new TextBlock { Foreground = FgBrush, HorizontalAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(live, Dock.Right);
        head.Children.Add(live);
        head.Children.Add(t);
        card.Children.Add(head);
        return (card, live);
    }

    private UIElement BuildAsusCard(AsusFan fan)
    {
        var (card, live) = CardHeader(FanName(fan));
        var editor = new CurveEditor
        {
            Height = 230,
            Margin = new Thickness(0, 6, 0, 6),
            Curve = _mgr.CurveFor(_s, fan),
            Reference = _mgr.Factory(fan, AsusThermalMode.Balanced),
            Floor = _s.SafetyFloor ? _mgr.Factory(fan, AsusThermalMode.Silent) : null,
        };
        editor.Changed += () => _s.Curves[fan.ToString()] = new CurveData { Temps = (int[])editor.Curve.Temps.Clone(), Percents = (int[])editor.Curve.Percents.Clone() };
        card.Children.Add(new Border { Background = CardBrush, CornerRadius = new CornerRadius(6), Child = editor });

        var presets = new WrapPanel();
        presets.Children.Add(new TextBlock { Text = "Parti da:", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var m in new[] { AsusThermalMode.Silent, AsusThermalMode.Balanced, AsusThermalMode.Turbo })
        {
            var mm = m;
            presets.Children.Add(Btn(FanCurveManager.ModeName(m), () => editor.SetCurve(_mgr.Factory(fan, mm))));
        }
        presets.Children.Add(Btn("Copia su tutte le ventole ASUS", () =>
        {
            foreach (var (_, e, _) in _asus.Where(x => x.Fan != fan)) e.SetCurve(editor.Curve.Clone());
        }));
        card.Children.Add(presets);

        _asus.Add((fan, editor, live));
        return card;
    }

    private UIElement BuildSoftwareCard(ControlInfo c)
    {
        var cfg = _s.Software.FirstOrDefault(x => x.ControlId.Equals(c.Id, StringComparison.OrdinalIgnoreCase));
        if (cfg == null)
        {
            var d = HardwareSensorHub.SoftwareDefaultCurve;
            cfg = new SoftwareFanCurve
            {
                ControlId = c.Id,
                Enabled = false,
                TempSource = c.Hardware.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                             c.Hardware.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "gpu" : "cpu",
                Curve = new CurveData { Temps = (int[])d.Temps.Clone(), Percents = (int[])d.Percents.Clone() },
            };
            _s.Software.Add(cfg);
        }

        var (card, live) = CardHeader($"{c.Hardware} › {c.Name}");
        var opts = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        opts.Children.Add(Check("Controlla questa ventola", cfg.Enabled, v => cfg.Enabled = v));
        opts.Children.Add(new TextBlock { Text = "   in base a:", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) });
        var source = new ComboBox { MinWidth = 200 };
        var sources = new List<(string Key, string Label)> { ("cpu", "Temperatura CPU"), ("gpu", "Temperatura GPU"), ("max", "La più alta tra CPU e GPU") };
        foreach (var t in _hub.Catalog.Where(x => x.Kind == "Temperature"))
            sources.Add((t.Id, $"{t.Hardware} › {t.Name}"));
        foreach (var (_, label) in sources) source.Items.Add(label);
        int idx = sources.FindIndex(x => x.Key.Equals(cfg.TempSource, StringComparison.OrdinalIgnoreCase));
        source.SelectedIndex = idx >= 0 ? idx : 0;
        source.SelectionChanged += (_, _) => { if (source.SelectedIndex >= 0) cfg.TempSource = sources[source.SelectedIndex].Key; };
        opts.Children.Add(source);
        card.Children.Add(opts);

        var editor = new CurveEditor
        {
            Height = 210,
            Margin = new Thickness(0, 6, 0, 6),
            Curve = new FanCurve { Temps = (int[])cfg.Curve.Temps.Clone(), Percents = (int[])cfg.Curve.Percents.Clone() },
            Reference = HardwareSensorHub.SoftwareDefaultCurve,
            Floor = _s.SafetyFloor ? HardwareSensorHub.SoftwareSafetyFloor : null,
        };
        editor.Changed += () => cfg.Curve = new CurveData { Temps = (int[])editor.Curve.Temps.Clone(), Percents = (int[])editor.Curve.Percents.Clone() };
        card.Children.Add(new Border { Background = CardBrush, CornerRadius = new CornerRadius(6), Child = editor });

        var presets = new WrapPanel();
        presets.Children.Add(new TextBlock { Text = "Preset:", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        presets.Children.Add(Btn("Silenziosa", () => editor.SetCurve(Preset(new[] { 20, 30, 40, 55, 65, 75, 85, 95 }, new[] { 20, 20, 25, 30, 40, 55, 80, 100 }))));
        presets.Children.Add(Btn("Bilanciata", () => editor.SetCurve(HardwareSensorHub.SoftwareDefaultCurve.Clone())));
        presets.Children.Add(Btn("Prestazioni", () => editor.SetCurve(Preset(new[] { 30, 40, 50, 60, 68, 75, 82, 88 }, new[] { 35, 40, 50, 60, 75, 90, 100, 100 }))));
        presets.Children.Add(Btn("Copia su tutte", () =>
        {
            foreach (var (_, e, _) in _soft.Where(x => x.Editor != editor)) e.SetCurve(editor.Curve.Clone());
        }));
        card.Children.Add(presets);

        _soft.Add((cfg, editor, live));
        return card;
    }

    private static FanCurve Preset(int[] t, int[] p) => new() { Temps = t, Percents = p };

    private void RefreshFloors()
    {
        foreach (var (fan, e, _) in _asus)
            e.Floor = _s.SafetyFloor ? _mgr.Factory(fan, AsusThermalMode.Silent) : null;
        foreach (var (_, e, _) in _soft)
            e.Floor = _s.SafetyFloor ? HardwareSensorHub.SoftwareSafetyFloor : null;
    }

    private void UpdateLive()
    {
        var hw = _snapshot();
        double? Temp(string source) => source switch
        {
            "cpu" => hw?.Cpu?.Temp,
            "gpu" => hw?.Gpu?.CoreTemp,
            "max" => Max(hw?.Cpu?.Temp, hw?.Gpu?.CoreTemp),
            _ => _hub.Catalog.FirstOrDefault(x => x.Id == source)?.Value,
        };

        foreach (var (fan, editor, live) in _asus)
        {
            double? temp = fan switch
            {
                AsusFan.Cpu => Temp("cpu"),
                AsusFan.Gpu => Temp("gpu"),
                _ => Temp("max"), // la ventola centrale raffredda entrambi
            };
            int rpm = 0;
            try { rpm = _mgr.ReadRpm(fan); } catch { /* lettura occasionale fallita */ }
            editor.CurrentTemp = temp;
            string target = temp.HasValue ? $"curva {editor.Curve.PercentAt(temp.Value),3:0}%" : "";
            live.Text = $"{(temp.HasValue ? $"{temp:0}°C" : "--°C")}  ·  {rpm,4} rpm  ·  {target}";
        }

        var controls = _hub.Controls;
        foreach (var (cfg, editor, live) in _soft)
        {
            double? temp = Temp(cfg.TempSource);
            editor.CurrentTemp = temp;
            var info = controls.FirstOrDefault(x => x.Id.Equals(cfg.ControlId, StringComparison.OrdinalIgnoreCase));
            string now = info?.Percent is float p ? $"ora {p:0}%" : "ora --";
            string target = temp.HasValue ? $"curva {editor.Curve.PercentAt(temp.Value):0}%" : "";
            live.Text = $"{(temp.HasValue ? $"{temp:0}°C" : "--°C")}  ·  {now}  ·  {target}";
        }
    }

    private static double? Max(float? a, float? b) => a.HasValue && b.HasValue ? Math.Max(a.Value, b.Value) : a ?? b;

    private FrameworkElement BuildFooter()
    {
        var bar = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (_mgr.IsAvailable || _hub.Controls.Count > 0)
        {
            var apply = Btn("Applica alle ventole", ApplyNow);
            apply.FontWeight = FontWeights.SemiBold;
            apply.IsDefault = true;
            buttons.Children.Add(Btn("Ripristina fabbrica", RestoreNow));
            buttons.Children.Add(apply);
        }
        buttons.Children.Add(Btn("Chiudi", Close));
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_status);
        return new Border
        {
            Background = CardBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = bar,
        };
    }

    private void ApplyNow()
    {
        if (!_s.Enabled)
        {
            if (MessageBox.Show(this, "Le curve personalizzate sono disattivate. Attivarle e applicarle adesso?",
                    "Curve ventole", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _s.Enabled = true;
        }

        // Salva le curve così come verranno usate (validate e sopra il limite di sicurezza).
        foreach (var (fan, e, _) in _asus)
        {
            var eff = e.Curve.Sanitized(_s.SafetyFloor ? _mgr.Factory(fan, AsusThermalMode.Silent) : null);
            e.SetCurve(eff);
            _s.Curves[fan.ToString()] = new CurveData { Temps = eff.Temps, Percents = eff.Percents };
        }
        foreach (var (cfg, e, _) in _soft)
        {
            var eff = e.Curve.Sanitized(_s.SafetyFloor ? HardwareSensorHub.SoftwareSafetyFloor : null);
            e.SetCurve(eff);
            cfg.Curve = new CurveData { Temps = eff.Temps, Percents = eff.Percents };
        }

        Saved?.Invoke(Copy(_s)); // App: salva la config e passa le curve software all'hub

        var msgs = new List<string>();
        if (_hasAsus) msgs.Add(_mgr.Apply(_s));
        int soft = _s.Software.Count(x => x.Enabled && _soft.Any(y => y.Cfg == x));
        if (_hasSoft) msgs.Add(soft > 0 ? $"{soft} ventol{(soft == 1 ? "a" : "e")} pilotat{(soft == 1 ? "a" : "e")} da Telemetra." : "Nessuna ventola software selezionata.");
        _status.Text = string.Join("  ", msgs);
        _status.Foreground = _mgr.IsApplied || soft > 0 ? GoodBrush : WarnBrush;
        if (_enableCheck != null) _enableCheck.IsChecked = _s.Enabled;
    }

    private void RestoreNow()
    {
        _s.Enabled = false;
        Saved?.Invoke(Copy(_s)); // l'hub restituisce le ventole software al BIOS
        var msgs = new List<string>();
        if (_hasAsus) msgs.Add(_mgr.Restore(_s));
        if (_hasSoft) msgs.Add("Ventole software restituite al controllo automatico.");
        _status.Text = string.Join("  ", msgs);
        _status.Foreground = SubBrush;
        if (_enableCheck != null) _enableCheck.IsChecked = false;
    }

    // ------------------------------------------------------------------ helper

    private static string FanName(AsusFan f) => f switch
    {
        AsusFan.Cpu => "Ventola CPU",
        AsusFan.Gpu => "Ventola GPU",
        _ => "Ventola centrale (CPU + GPU)",
    };

    internal static FanCurveSettings Copy(FanCurveSettings s) => new()
    {
        Enabled = s.Enabled,
        ApplyOnStartup = s.ApplyOnStartup,
        RestoreOnExit = s.RestoreOnExit,
        KeepApplied = s.KeepApplied,
        SafetyFloor = s.SafetyFloor,
        RestoreMode = s.RestoreMode,
        Curves = s.Curves.ToDictionary(kv => kv.Key,
            kv => new CurveData { Temps = (int[])kv.Value.Temps.Clone(), Percents = (int[])kv.Value.Percents.Clone() }),
        Software = s.Software.Select(x => new SoftwareFanCurve
        {
            ControlId = x.ControlId,
            Enabled = x.Enabled,
            TempSource = x.TempSource,
            Curve = new CurveData { Temps = (int[])x.Curve.Temps.Clone(), Percents = (int[])x.Curve.Percents.Clone() },
        }).ToList(),
    };

    private static TextBlock Section(string t) => new()
    {
        Text = t.ToUpperInvariant(),
        Foreground = AccentBrush,
        FontWeight = FontWeights.SemiBold,
        FontSize = 11.5,
        Margin = new Thickness(0, 20, 0, 6),
    };

    private static TextBlock Text(string t, Brush b, double size = 13) => new()
    {
        Text = t,
        Foreground = b,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 2),
    };

    private static CheckBox Check(string label, bool value, Action<bool> set)
    {
        var cb = new CheckBox { Content = label, IsChecked = value, Foreground = FgBrush, Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => set(true);
        cb.Unchecked += (_, _) => set(false);
        return cb;
    }

    private static Button Btn(string text, Action onClick)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 4, 0, 4), MinWidth = 80 };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Brush Hex(string hex)
    {
        var b = new SolidColorBrush(HudPalette.ParseColor(hex, Colors.Gray));
        b.Freeze();
        return b;
    }
}
