using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Telemetra.Core;
using Telemetra.Overlay;
using Telemetra.Sensors;
using WF = System.Windows.Forms;

namespace Telemetra.UI;

/// <summary>
/// Pannello impostazioni (costruito in codice, tema scuro). Lavora su una COPIA della config:
/// "Applica" la invia ad App senza chiudere (anteprima live sull'overlay), "Chiudi" scarta
/// le modifiche non applicate.
/// </summary>
public sealed class SettingsWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Brush BgBrush = Hex("#15181D");
    private static readonly Brush CardBrush = Hex("#1D2128");
    private static readonly Brush FgBrush = Hex("#E6EDF3");
    private static readonly Brush SubBrush = Hex("#8B949E");
    private static readonly Brush LineBrush = Hex("#30363D");
    private static readonly Brush AccentBrush = Hex("#58A6FF");
    private static readonly Brush ErrorBrush = Hex("#F85149");

    private static readonly (string Property, string Label)[] MetricItems =
    {
        (nameof(MetricToggles.Fps), "FPS correnti"),
        (nameof(MetricToggles.FpsLows), "1% / 0.1% low"),
        (nameof(MetricToggles.Frametime), "Frametime (ms)"),
        (nameof(MetricToggles.FrametimeGraph), "Grafico frametime ¹"),
        (nameof(MetricToggles.GpuLoad), "GPU utilizzo"),
        (nameof(MetricToggles.GpuTemp), "GPU temperatura core"),
        (nameof(MetricToggles.GpuHotspot), "GPU Hotspot"),
        (nameof(MetricToggles.GpuMemTemp), "GPU memoria / junction"),
        (nameof(MetricToggles.GpuClocks), "GPU clock core/memoria"),
        (nameof(MetricToggles.GpuPower), "GPU consumo (W)"),
        (nameof(MetricToggles.GpuVram), "VRAM usata / totale"),
        (nameof(MetricToggles.GpuFan), "Ventole GPU (RPM / %)"),
        (nameof(MetricToggles.CpuLoad), "CPU utilizzo"),
        (nameof(MetricToggles.CpuTemp), "CPU temperatura"),
        (nameof(MetricToggles.CpuClock), "CPU clock effettivo"),
        (nameof(MetricToggles.CpuPower), "CPU consumo (W)"),
        (nameof(MetricToggles.CpuPerCore), "CPU carico per-core ¹"),
        (nameof(MetricToggles.CpuVcore), "CPU Vcore"),
        (nameof(MetricToggles.Ram), "RAM (GB / %)"),
        (nameof(MetricToggles.SystemFans), "Ventole case / AIO"),
        (nameof(MetricToggles.ProcessInfo), "Processo e API ¹"),
    };

    private static readonly Dictionary<WidgetKind, (string Name, string Hint)> WidgetNames = new()
    {
        [WidgetKind.Fps] = ("FPS", "Numero grande, avg / 1% / 0.1% low, grafico frametime"),
        [WidgetKind.CpuGauges] = ("CPU", "Indicatori circolari: carico, temperatura, consumo"),
        [WidgetKind.GpuGauges] = ("GPU", "Indicatori circolari: carico, temperatura, hotspot, consumo"),
        [WidgetKind.Fans] = ("Ventole", "Ventole animate che girano in base agli RPM reali"),
        [WidgetKind.Memory] = ("Memoria", "Barre RAM e VRAM"),
        [WidgetKind.History] = ("Andamento", "Grafici storici di temperatura, carico e consumo"),
        [WidgetKind.CoreLoads] = ("Carico per core", "Istogramma del carico di ogni core"),
        [WidgetKind.CustomSensors] = ("Sensori personalizzati", "I sensori scelti qui sotto, con mini grafico"),
    };

    private readonly StackPanel _body = new() { Margin = new Thickness(22, 6, 22, 18) };
    private readonly StackPanel _widgetList = new();
    private readonly List<Action> _colorRefresh = new();
    private readonly StackPanel _customList = new();
    private readonly HardwareSensorHub _hub;
    private readonly IOverlayLive _live;
    private HudSettings _c;

    // Controlli sincronizzati con le modifiche dal vivo (rotellina, trascinamento, hotkey).
    private Slider? _zoomSlider;
    private TextBlock? _zoomLabel;
    private ComboBox? _layoutCombo;
    private readonly HashSet<WidgetKind> _colorsOpen = new();
    private readonly Dictionary<WidgetKind, (Slider Slider, TextBlock Label)> _moduleZoom = new();
    private Slider? _opacitySlider, _bgOpacitySlider;
    private TextBlock? _opacityLabel, _bgOpacityLabel;
    private Button? _dragButton;
    private ComboBox? _cornerCombo;
    private bool _syncing;

    /// <summary>Config applicata (copia indipendente).</summary>
    public event Action<HudSettings>? Applied;

    /// <summary>Apre l'editor delle curve ventole (impostato da App).</summary>
    public Action? OpenFanCurves { get; set; }

    public SettingsWindow(HudSettings current, HardwareSensorHub hub, IOverlayLive live)
    {
        _hub = hub;
        _live = live;
        _live.LiveChanged += SyncLive;
        Closed += (_, _) => _live.LiveChanged -= SyncLive;
        _c = SettingsStore.Clone(current);

        Title = "Telemetra HUD — Impostazioni";
        Width = 620;
        Height = 820;
        MinWidth = 500;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BgBrush;
        Foreground = FgBrush;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var footer = BuildFooter();
        var scroll = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var dock = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(scroll);
        Content = dock;

        BuildBody();
    }

    // ------------------------------------------------------------------ contenuto

    private void BuildBody()
    {
        _body.Children.Clear();
        _colorRefresh.Clear();

        BuildPlacementSection();

        Section("Generale");
        _layoutCombo = AddCombo("Layout", new[]
        {
            ("Compatto verticale", HudLayout.Compact),
            ("Barra orizzontale (stile MangoHud)", HudLayout.Horizontal),
            ("Dettagliato + grafico frametime", HudLayout.Detailed),
            ("Dashboard grafica (widget animati)", HudLayout.Dashboard),
        }, () => _c.Layout, v => _c.Layout = v);
        AddSlider("Aggiornamento (ms)", 250, 2000, 50, () => _c.UpdateIntervalMs, v => _c.UpdateIntervalMs = (int)v);
        AddSlider("Finestra statistiche FPS (s)", 5, 120, 5, () => _c.StatsWindowSeconds, v => _c.StatsWindowSeconds = (int)v);
        AddSlider("Campioni grafico frametime", 60, 600, 20, () => _c.GraphSamples, v => _c.GraphSamples = (int)v);
        AddText("GPU preferita (parte del nome)", () => _c.PreferredGpu, v => _c.PreferredGpu = v,
                "Es. \"4070\" o \"RX 7800\". Vuoto = scelta automatica della GPU dedicata.");
        AddCheckRow("Nascondi ventole a 0 RPM", () => _c.HideZeroRpmFans, v => _c.HideZeroRpmFans = v);
        AddCheckRow("Mostra overlay all'avvio", () => _c.StartVisible, v => _c.StartVisible = v);

        Section("Aspetto");
        _body.Children.Add(Note("L'opacità si regola in cima, nella sezione \"Posizione, zoom e opacità\"."));
        AddSlider("Dimensione font", 9, 24, 0.5, () => _c.Theme.FontSize, v => _c.Theme.FontSize = v, "0.0");
        AddSlider("Raggio angoli", 0, 20, 1, () => _c.Theme.CornerRadius, v => _c.Theme.CornerRadius = v);
        AddText("Font (monospazio)", () => _c.Theme.FontFamily, v => _c.Theme.FontFamily = v,
                "Lista separata da virgole, es. \"JetBrains Mono, Cascadia Mono, Consolas\".");

        Section("Metriche visibili");
        var grid = new UniformGrid { Columns = 2 };
        foreach (var (prop, label) in MetricItems)
        {
            var pi = typeof(MetricToggles).GetProperty(prop)!;
            grid.Children.Add(MakeCheck(label,
                () => (bool)pi.GetValue(_c.Metrics)!,
                v => pi.SetValue(_c.Metrics, v)));
        }
        _body.Children.Add(grid);
        _body.Children.Add(Note("¹ visibile solo nel layout Dettagliato (e nella Dashboard). " +
                                "Le stesse scelte valgono anche per i widget della Dashboard."));

        Section("Dashboard grafica e moduli");
        _body.Children.Add(Note("Spunta i widget da mostrare e usa ▲ ▼ per cambiarne l'ordine. " +
                                "\"Modulo separato\" stacca il widget dalla colonna: diventa un riquadro a sé da " +
                                "mettere dove vuoi sullo schermo. \"Colori…\" cambia i colori del solo widget."));
        _body.Children.Add(Note("Per spostare i moduli premi F11 (o \"Sposta overlay\" in alto) e trascinali. In modalità " +
                                "spostamento: doppio clic su un widget della colonna per staccarlo lì, doppio clic su un " +
                                "modulo per riattaccarlo, rotellina sopra un modulo per il suo zoom."));
        var moduleButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
        var split = MakeButton("Separa tutti i widget", false, () => _live.SetAllDetached(true));
        split.Margin = new Thickness(0);
        moduleButtons.Children.Add(split);
        moduleButtons.Children.Add(MakeButton("Riunisci tutti nella colonna", false, () => _live.SetAllDetached(false)));
        _body.Children.Add(moduleButtons);
        _body.Children.Add(_widgetList);
        RenderWidgetList();
        AddCheckRow("Animazioni (ventole che girano, indicatori che scorrono)", () => _c.Animations, v => _c.Animations = v);
        AddSlider("Fluidità animazioni (fps)", 10, 60, 5, () => _c.AnimationFps, v => _c.AnimationFps = (int)v);
        AddSlider("Durata grafici storici (s)", 20, 300, 10, () => _c.HistorySeconds, v => _c.HistorySeconds = (int)v);

        Section("Sensori personalizzati");
        _body.Children.Add(Note("Aggiungi qualsiasi sensore rilevato (temperature dischi, voltaggi, clock, " +
                                "traffico di rete...). Compaiono in tutti i layout e nel widget \"Sensori personalizzati\"."));
        _body.Children.Add(_customList);
        RenderCustomList();
        var add = MakeButton("Aggiungi / scegli sensori…", false, OpenSensorPicker);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 6, 0, 0);
        _body.Children.Add(add);

        Section("Curve ventole (CPU / GPU)");
        _body.Children.Add(Note("Decidi a che velocità girano le ventole in base alla temperatura, con un editor grafico. " +
                                "Disponibile sui notebook ASUS ROG / TUF."));
        var curves = MakeButton("Apri editor curve ventole…", false, () => OpenFanCurves?.Invoke());
        curves.HorizontalAlignment = HorizontalAlignment.Left;
        curves.Margin = new Thickness(0, 4, 0, 0);
        _body.Children.Add(curves);

        Section("Sorgenti hardware");
        AddCheckRow("Ventole notebook ASUS (ACPI ATK)", () => _c.AsusFans, v => _c.AsusFans = v);
        AddCheckRow("Sensori dischi (temperature SSD/HDD, utilizzo)", () => _c.EnableStorageSensors, v => _c.EnableStorageSensors = v);
        AddCheckRow("Sensori rete (velocità download/upload)", () => _c.EnableNetworkSensors, v => _c.EnableNetworkSensors = v);
        AddCheckRow("Sensori moduli RAM (temperature DIMM, se supportate)", () => _c.EnableMemorySensors, v => _c.EnableMemorySensors = v);
        _body.Children.Add(Note("Dischi, rete e moduli RAM sono disattivati di default: attivali, premi Applica " +
                                "e poi scegli i sensori che ti interessano."));

        Section("Soglie (colore giallo / rosso)");
        AddPair("GPU core °C", () => _c.Thresholds.GpuTempWarn, v => _c.Thresholds.GpuTempWarn = v,
                               () => _c.Thresholds.GpuTempCrit, v => _c.Thresholds.GpuTempCrit = v);
        AddPair("GPU Hotspot °C", () => _c.Thresholds.HotspotWarn, v => _c.Thresholds.HotspotWarn = v,
                                  () => _c.Thresholds.HotspotCrit, v => _c.Thresholds.HotspotCrit = v);
        AddPair("GPU memoria °C", () => _c.Thresholds.MemTempWarn, v => _c.Thresholds.MemTempWarn = v,
                                  () => _c.Thresholds.MemTempCrit, v => _c.Thresholds.MemTempCrit = v);
        AddPair("CPU °C", () => _c.Thresholds.CpuTempWarn, v => _c.Thresholds.CpuTempWarn = v,
                          () => _c.Thresholds.CpuTempCrit, v => _c.Thresholds.CpuTempCrit = v);
        AddPair("CPU carico %", () => _c.Thresholds.CpuLoadWarn, v => _c.Thresholds.CpuLoadWarn = v,
                                () => _c.Thresholds.CpuLoadCrit, v => _c.Thresholds.CpuLoadCrit = v);

        Section("Colori");
        _body.Children.Add(Note("Scegli un tema pronto oppure clicca sul quadratino di un colore per aprire il selettore " +
                                "(si può anche scrivere il codice #RRGGBB). Premi \"Applica\" per vedere il risultato."));
        var presetRow = new StackPanel { Orientation = Orientation.Horizontal };
        var preset = new ComboBox { MinWidth = 200 };
        foreach (var p in ThemePresets.All) preset.Items.Add(p.Name);
        preset.SelectedIndex = 0;
        presetRow.Children.Add(preset);
        var usePreset = MakeButton("Usa questo tema", false, () =>
        {
            if (preset.SelectedIndex < 0) return;
            ThemePresets.Apply(ThemePresets.All[preset.SelectedIndex], _c.Theme);
            foreach (var refresh in _colorRefresh) refresh(); // aggiorna i campi colore
            ApplyNow();                                       // anteprima immediata sull'overlay
        });
        usePreset.Margin = new Thickness(8, 0, 0, 0);
        presetRow.Children.Add(usePreset);
        Row("Tema pronto", presetRow);

        AddColor("Sfondo overlay", () => _c.Theme.Background, v => _c.Theme.Background = v);
        AddColor("Sfondo card (dashboard)", () => _c.Theme.Card, v => _c.Theme.Card = v);
        AddSlider("Opacità card", 0, 0.4, 0.01, () => _c.Theme.CardOpacity, v => _c.Theme.CardOpacity = v, "0.00");
        AddColor("Bordo", () => _c.Theme.Border, v => _c.Theme.Border = v);
        AddColor("Testo", () => _c.Theme.Text, v => _c.Theme.Text = v);
        AddColor("Testo secondario", () => _c.Theme.Dim, v => _c.Theme.Dim = v);
        AddColor("Accento / titoli", () => _c.Theme.Accent, v => _c.Theme.Accent = v);
        AddColor("CPU (grafici, consumo)", () => _c.Theme.Cpu, v => _c.Theme.Cpu = v);
        AddColor("GPU (grafici, consumo)", () => _c.Theme.Gpu, v => _c.Theme.Gpu = v);
        AddColor("Ventole", () => _c.Theme.Fan, v => _c.Theme.Fan = v);
        AddColor("Grafico frametime", () => _c.Theme.Graph, v => _c.Theme.Graph = v);
        AddColor("OK / temperature basse", () => _c.Theme.Good, v => _c.Theme.Good = v);
        AddColor("Attenzione", () => _c.Theme.Warn, v => _c.Theme.Warn = v);
        AddColor("Critico", () => _c.Theme.Crit, v => _c.Theme.Crit = v);

        Section("Hotkey globali");
        _body.Children.Add(Note("Clicca nel campo e premi la combinazione. Backspace/Canc = disattiva."));
        AddHotkey("Mostra / nascondi overlay", () => _c.Hotkeys.ToggleOverlay, v => _c.Hotkeys.ToggleOverlay = v);
        AddHotkey("Sblocca trascinamento", () => _c.Hotkeys.ToggleDrag, v => _c.Hotkeys.ToggleDrag = v);
        AddHotkey("Azzera statistiche FPS", () => _c.Hotkeys.ResetStats, v => _c.Hotkeys.ResetStats = v);
        AddHotkey("Cambia layout", () => _c.Hotkeys.CycleLayout, v => _c.Hotkeys.CycleLayout = v);
        AddHotkey("Zoom +", () => _c.Hotkeys.ZoomIn, v => _c.Hotkeys.ZoomIn = v);
        AddHotkey("Zoom −", () => _c.Hotkeys.ZoomOut, v => _c.Hotkeys.ZoomOut = v);
        AddHotkey("Opacità + (tieni premuto)", () => _c.Hotkeys.OpacityUp, v => _c.Hotkeys.OpacityUp = v);
        AddHotkey("Opacità − (tieni premuto)", () => _c.Hotkeys.OpacityDown, v => _c.Hotkeys.OpacityDown = v);

        Section("Avanzate");
        _body.Children.Add(Note(
            "Etichette personalizzate delle ventole: sezione \"FanLabels\" in config.json " +
            "(es. \"Fan #2\": \"Pompa AIO\", \"CPU Fan\": \"Ventola CPU\"). I nomi/ID dei sensori rilevati " +
            "sono in sensors.txt (menu tray → Apri cartella log / sensori)."));
    }

    private FrameworkElement BuildFooter()
    {
        var bar = new DockPanel { LastChildFill = false };

        var reset = MakeButton("Ripristina default", false, () =>
        {
            if (MessageBox.Show(this, "Ripristinare tutte le impostazioni predefinite?", "Telemetra HUD",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _c = new HudSettings();
                BuildBody();
            }
        });
        DockPanel.SetDock(reset, Dock.Left);
        bar.Children.Add(reset);

        // Dock.Right: il primo aggiunto finisce più a destra.
        foreach (var b in new[]
                 {
                     MakeButton("Salva e chiudi", true, () => { ApplyNow(); Close(); }),
                     MakeButton("Applica", false, ApplyNow),
                     MakeButton("Chiudi", false, Close),
                 })
        {
            DockPanel.SetDock(b, Dock.Right);
            bar.Children.Add(b);
        }

        return new Border
        {
            Background = CardBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = bar,
        };
    }

    // ------------------------------------------------------------------ posizione e zoom (dal vivo)

    private void BuildPlacementSection()
    {
        Section("Posizione, zoom e opacità");
        _body.Children.Add(Note("Zoom, opacità e spostamento si vedono e si salvano subito sull'overlay; ancoraggio e margini con \"Applica\"."));

        // Zoom: slider + pulsanti, applicato e salvato all'istante sull'overlay.
        _zoomLabel = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right, Foreground = FgBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _zoomSlider = new Slider
        {
            Minimum = HudSettings.MinScale,
            Maximum = HudSettings.MaxScale,
            TickFrequency = HudSettings.ScaleStep,
            IsSnapToTickEnabled = true,
            Value = _live.CurrentScale,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _zoomSlider.ValueChanged += (_, e) =>
        {
            _zoomLabel.Text = $"{e.NewValue * 100:0}%";
            if (_syncing) return;
            _c.Scale = e.NewValue;
            _live.PreviewScale(e.NewValue);
        };
        _zoomLabel.Text = $"{_live.CurrentScale * 100:0}%";

        var zoomRow = new DockPanel();
        var zoomButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        zoomButtons.Children.Add(SmallButton("−", true, () => _live.PreviewScale(_live.CurrentScale - HudSettings.ScaleStep)));
        zoomButtons.Children.Add(SmallButton("+", true, () => _live.PreviewScale(_live.CurrentScale + HudSettings.ScaleStep)));
        var reset = SmallButton("100%", true, () => _live.PreviewScale(1.0));
        reset.Width = 46;
        zoomButtons.Children.Add(reset);
        DockPanel.SetDock(zoomButtons, Dock.Right);
        DockPanel.SetDock(_zoomLabel, Dock.Right);
        zoomRow.Children.Add(zoomButtons);
        zoomRow.Children.Add(_zoomLabel);
        zoomRow.Children.Add(_zoomSlider);
        Row("Zoom informazioni", zoomRow);

        // Opacità: slider continuo (passo 1%) + pulsanti da 5%, con dissolvenza sull'overlay.
        (_opacitySlider, _opacityLabel) = LiveSlider("Opacità overlay", HudSettings.MinOpacity, 1.0,
            () => _live.CurrentOpacity, v => { _c.OverlayOpacity = v; _live.PreviewOpacity(v); },
            "Tutto l'overlay, testo compreso. Utile per vedere il gioco attraverso l'HUD.");
        (_bgOpacitySlider, _bgOpacityLabel) = LiveSlider("Opacità sfondo", 0.0, 1.0,
            () => _live.CurrentBackgroundOpacity, v => { _c.Theme.BackgroundOpacity = v; _live.PreviewBackgroundOpacity(v); },
            "Solo il riquadro scuro dietro ai valori: il testo resta pieno. 0% = solo testo sul gioco.");
        _body.Children.Add(Note("Durante il gioco: Ctrl+Alt+PagSu / Ctrl+Alt+PagGiù (tieni premuto per un cambio graduale). " +
                                "Con l'overlay sbloccato (F11): Shift+rotellina per l'opacità, Ctrl+rotellina per lo sfondo."));

        // Spostamento libero con il mouse.
        _dragButton = MakeButton("", false, () => _live.ToggleDragMode());
        _dragButton.HorizontalAlignment = HorizontalAlignment.Left;
        _dragButton.Margin = new Thickness(0);
        _dragButton.MinWidth = 260;
        Row("Posizione", _dragButton);
        _body.Children.Add(Note("Premi \"Sposta overlay\": il bordo diventa colorato, trascinalo dove vuoi con il mouse " +
                                "e usa la rotellina sopra l'overlay per lo zoom. Premi di nuovo il pulsante (o chiudi " +
                                "questa finestra) per salvare la posizione. Durante il gioco: F11 per spostare, " +
                                "Ctrl+Alt+più / Ctrl+Alt+meno per lo zoom."));

        _cornerCombo = AddCombo("Ancoraggio", new[]
        {
            ("In alto a sinistra", HudCorner.TopLeft),
            ("In alto a destra", HudCorner.TopRight),
            ("In basso a sinistra", HudCorner.BottomLeft),
            ("In basso a destra", HudCorner.BottomRight),
            ("Posizione libera (trascinata)", HudCorner.Custom),
        }, () => _c.Corner, v => _c.Corner = v);
        AddSlider("Margine orizzontale (px)", 0, 200, 2, () => _c.MarginX, v => _c.MarginX = v);
        AddSlider("Margine verticale (px)", 0, 200, 2, () => _c.MarginY, v => _c.MarginY = v);
        AddCheckRow("Apri questa finestra all'avvio del programma (per sistemare zoom e posizione prima di giocare)",
                    () => _c.OpenSettingsOnStartup, v => _c.OpenSettingsOnStartup = v);

        SyncLive();
    }

    /// <summary>Allinea la copia della config e i controlli a zoom/posizione cambiati dal vivo.</summary>
    private void SyncLive()
    {
        _syncing = true;
        try
        {
            _c.Scale = _live.CurrentScale;
            _c.Corner = _live.CurrentCorner;
            (_c.CustomLeft, _c.CustomTop) = _live.CustomPosition;
            if (_zoomSlider != null) _zoomSlider.Value = _live.CurrentScale;
            if (_zoomLabel != null) _zoomLabel.Text = $"{_live.CurrentScale * 100:0}%";
            _c.OverlayOpacity = _live.CurrentOpacity;
            _c.Theme.BackgroundOpacity = _live.CurrentBackgroundOpacity;
            if (_opacitySlider != null) _opacitySlider.Value = _live.CurrentOpacity;
            if (_opacityLabel != null) _opacityLabel.Text = Percent(_live.CurrentOpacity);
            if (_bgOpacitySlider != null) _bgOpacitySlider.Value = _live.CurrentBackgroundOpacity;
            if (_bgOpacityLabel != null) _bgOpacityLabel.Text = Percent(_live.CurrentBackgroundOpacity);

            // Moduli separati: stato, posizione e zoom cambiano dal vivo (doppio clic, trascinamento, rotellina).
            bool detachChanged = false;
            foreach (var lw in _live.CurrentWidgets)
            {
                var cw = _c.Widgets.FirstOrDefault(x => x.Kind == lw.Kind);
                if (cw == null) continue;
                if (cw.Detached != lw.Detached) { cw.Detached = lw.Detached; detachChanged = true; }
                cw.Left = lw.Left;
                cw.Top = lw.Top;
                cw.Scale = lw.Scale;
                if (_moduleZoom.TryGetValue(lw.Kind, out var z))
                {
                    z.Slider.Value = lw.Scale;
                    z.Label.Text = Percent(lw.Scale);
                }
            }
            // Staccare un widget passa alla Dashboard: la copia locale deve seguirla.
            if (_live.CurrentLayout == HudLayout.Dashboard && _c.Layout != HudLayout.Dashboard && _c.Widgets.Any(x => x.Detached))
            {
                _c.Layout = HudLayout.Dashboard;
                if (_layoutCombo != null) _layoutCombo.SelectedIndex = (int)HudLayout.Dashboard;
            }
            if (detachChanged && _widgetList.Children.Count > 0) RenderWidgetList();
            if (_cornerCombo != null) _cornerCombo.SelectedIndex = (int)_c.Corner;
            if (_dragButton != null)
            {
                _dragButton.Content = _live.IsDragMode ? "✓ Fine spostamento (salva posizione)" : "✥ Sposta overlay con il mouse";
                _dragButton.FontWeight = _live.IsDragMode ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private static string Percent(double v) => $"{v * 100:0}%";

    /// <summary>
    /// Riga con slider in percentuale (passo 1%) e pulsanti − / + da 5%, applicata subito sull'overlay.
    /// </summary>
    private (Slider, TextBlock) LiveSlider(string label, double min, double max, Func<double> get, Action<double> preview, string tooltip)
    {
        var value = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right, Foreground = FgBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = 0.01,
            IsSnapToTickEnabled = true,
            SmallChange = 0.01,
            LargeChange = HudSettings.OpacityStep,
            Value = Math.Clamp(get(), min, max),
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.Text = Percent(slider.Value);
        slider.ValueChanged += (_, e) =>
        {
            value.Text = Percent(e.NewValue);
            if (!_syncing) preview(Math.Round(e.NewValue, 2));
        };

        void Step(double delta)
        {
            // Allinea al multiplo di 5% più vicino nella direzione scelta (es. 37% → 40% / 35%).
            double steps = get() / HudSettings.OpacityStep;
            double target = (delta > 0 ? Math.Floor(steps + 1e-6) + 1 : Math.Ceiling(steps - 1e-6) - 1) * HudSettings.OpacityStep;
            slider.Value = Math.Clamp(target, min, max);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(SmallButton("−", true, () => Step(-1)));
        buttons.Children.Add(SmallButton("+", true, () => Step(+1)));
        var full = SmallButton("100%", true, () => slider.Value = max);
        full.Width = 46;
        buttons.Children.Add(full);

        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(value);
        row.Children.Add(slider);
        Row(label, row, tooltip);
        return (slider, value);
    }

    // ------------------------------------------------------------------ widget e sensori

    private void RenderWidgetList()
    {
        _widgetList.Children.Clear();
        _moduleZoom.Clear();
        for (int i = 0; i < _c.Widgets.Count; i++)
        {
            int index = i;
            var w = _c.Widgets[i];
            var (name, hint) = WidgetNames.TryGetValue(w.Kind, out var n) ? n : (w.Kind.ToString(), "");

            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(SmallButton("▲", index > 0, () => MoveWidget(index, -1)));
            buttons.Children.Add(SmallButton("▼", index < _c.Widgets.Count - 1, () => MoveWidget(index, +1)));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);

            var check = MakeCheck($"{index + 1}. {name}", () => w.Enabled, v => w.Enabled = v);
            check.ToolTip = hint;
            check.Margin = new Thickness(0, 2, 12, 2);
            var text = new StackPanel();
            text.Children.Add(check);
            text.Children.Add(new TextBlock { Text = hint, Foreground = SubBrush, FontSize = 11.5, Margin = new Thickness(20, -3, 0, 2) });

            // Stile, titolo e parti visibili del widget.
            var opts = new WrapPanel { Margin = new Thickness(20, 0, 0, 4) };
            var style = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 10, 0) };
            foreach (var s in new[] { "Grafica", "Compatta", "Solo testo" }) style.Items.Add(s);
            style.SelectedIndex = (int)w.Style;
            style.ToolTip = "Grafica: indicatori circolari, ventole animate, grafici. Compatta: barre e icone piccole. " +
                            "Solo testo: solo i valori in tempo reale.";
            style.SelectionChanged += (_, _) => { if (style.SelectedIndex >= 0) w.Style = (WidgetStyle)style.SelectedIndex; };
            opts.Children.Add(style);
            opts.Children.Add(PartCheck("titolo", () => w.ShowTitle, v => w.ShowTitle = v));
            foreach (var (part, label) in WidgetParts(w.Kind))
                opts.Children.Add(PartCheck(label, () => w.Shows(part), v =>
                {
                    w.Hidden.RemoveAll(h => h.Equals(part, StringComparison.OrdinalIgnoreCase));
                    if (!v) w.Hidden.Add(part);
                }));
            // Modulo separato (dal vivo) e pannello colori del widget.
            var detach = PartCheck("modulo separato", () => w.Detached, v =>
            {
                w.Detached = v;
                if (!_syncing) _live.SetWidgetDetached(w.Kind, v);
            });
            detach.FontWeight = FontWeights.SemiBold;
            detach.ToolTip = "Il widget esce dalla colonna e diventa un riquadro da trascinare dove vuoi (F11).";
            opts.Children.Add(detach);

            var colorsPanel = new StackPanel
            {
                Margin = new Thickness(20, 2, 0, 8),
                Visibility = _colorsOpen.Contains(w.Kind) ? Visibility.Visible : Visibility.Collapsed,
            };
            var colorsButton = new ToggleButton
            {
                Content = w.Colors.IsEmpty ? "Colori…" : "Colori… ●",
                IsChecked = _colorsOpen.Contains(w.Kind),
                Padding = new Thickness(8, 1, 8, 1),
                Margin = new Thickness(0, 2, 0, 2),
                ToolTip = "Colori di questo widget (● = personalizzati)",
            };
            colorsButton.Checked += (_, _) => { _colorsOpen.Add(w.Kind); colorsPanel.Visibility = Visibility.Visible; };
            colorsButton.Unchecked += (_, _) => { _colorsOpen.Remove(w.Kind); colorsPanel.Visibility = Visibility.Collapsed; };
            opts.Children.Add(colorsButton);
            text.Children.Add(opts);
            BuildWidgetColors(colorsPanel, w, () => colorsButton.Content = w.Colors.IsEmpty ? "Colori…" : "Colori… ●");
            text.Children.Add(colorsPanel);

            row.Children.Add(text);
            _widgetList.Children.Add(row);
        }
    }

    /// <summary>Colori che contano per ogni tipo di widget, oltre a titolo, valori, etichette e sfondo.</summary>
    private static (string Label, Func<WidgetColors, string?> Get, Action<WidgetColors, string?> Set, Func<ThemeSettings, string> Theme)[] ExtraColors(WidgetKind k)
    {
        var cpu = ("Colore CPU", (Func<WidgetColors, string?>)(c => c.Cpu), (Action<WidgetColors, string?>)((c, v) => c.Cpu = v), (Func<ThemeSettings, string>)(t => t.Cpu));
        var gpu = ("Colore GPU", (Func<WidgetColors, string?>)(c => c.Gpu), (Action<WidgetColors, string?>)((c, v) => c.Gpu = v), (Func<ThemeSettings, string>)(t => t.Gpu));
        var fan = ("Ventole", (Func<WidgetColors, string?>)(c => c.Fan), (Action<WidgetColors, string?>)((c, v) => c.Fan = v), (Func<ThemeSettings, string>)(t => t.Fan));
        var graph = ("Grafico frametime", (Func<WidgetColors, string?>)(c => c.Graph), (Action<WidgetColors, string?>)((c, v) => c.Graph = v), (Func<ThemeSettings, string>)(t => t.Graph));
        return k switch
        {
            WidgetKind.Fps => new[] { graph },
            WidgetKind.CpuGauges => new[] { cpu },
            WidgetKind.GpuGauges => new[] { gpu },
            WidgetKind.Fans => new[] { fan },
            WidgetKind.History => new[] { cpu, gpu },
            _ => Array.Empty<(string, Func<WidgetColors, string?>, Action<WidgetColors, string?>, Func<ThemeSettings, string>)>(),
        };
    }

    private void BuildWidgetColors(StackPanel panel, WidgetConfig w, Action changed)
    {
        panel.Children.Clear();
        var c = w.Colors;
        panel.Children.Add(Note("Campo vuoto = colore del tema. Premi \"Applica\" per vedere il risultato."));
        ColorOverride(panel, "Titolo e valore principale", () => c.Accent, v => { c.Accent = v; changed(); }, () => _c.Theme.Accent);
        ColorOverride(panel, "Valori (numeri)", () => c.Text, v => { c.Text = v; changed(); }, () => _c.Theme.Text);
        ColorOverride(panel, "Etichette", () => c.Dim, v => { c.Dim = v; changed(); }, () => _c.Theme.Dim);
        foreach (var (label, get, set, theme) in ExtraColors(w.Kind))
            ColorOverride(panel, label, () => get(c), v => { set(c, v); changed(); }, () => theme(_c.Theme));
        ColorOverride(panel, "Sfondo del riquadro", () => c.Card, v => { c.Card = v; changed(); }, () => _c.Theme.Card);

        // Opacità dello sfondo del riquadro: casella "usa il tema" + slider.
        var opacityRow = new DockPanel();
        var value = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = 0, Maximum = 1, TickFrequency = 0.01, IsSnapToTickEnabled = true,
            Value = c.CardOpacity ?? _c.Theme.CardOpacity, VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = c.CardOpacity.HasValue,
        };
        var own = new CheckBox { Content = "personalizzata", IsChecked = c.CardOpacity.HasValue, Foreground = FgBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        value.Text = Percent(slider.Value);
        slider.ValueChanged += (_, e) => { value.Text = Percent(e.NewValue); if (own.IsChecked == true) { c.CardOpacity = Math.Round(e.NewValue, 2); changed(); } };
        own.Checked += (_, _) => { slider.IsEnabled = true; c.CardOpacity = Math.Round(slider.Value, 2); changed(); };
        own.Unchecked += (_, _) => { slider.IsEnabled = false; c.CardOpacity = null; slider.Value = _c.Theme.CardOpacity; changed(); };
        DockPanel.SetDock(own, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        opacityRow.Children.Add(own);
        opacityRow.Children.Add(value);
        opacityRow.Children.Add(slider);
        Row("Opacità sfondo riquadro", opacityRow, null, panel);

        // Zoom del modulo separato (dal vivo).
        var zoomValue = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, Foreground = FgBrush, VerticalAlignment = VerticalAlignment.Center };
        var zoom = new Slider
        {
            Minimum = HudSettings.MinScale, Maximum = HudSettings.MaxScale, TickFrequency = HudSettings.ScaleStep,
            IsSnapToTickEnabled = true, Value = w.Scale, VerticalAlignment = VerticalAlignment.Center,
        };
        zoomValue.Text = Percent(w.Scale);
        zoom.ValueChanged += (_, e) =>
        {
            zoomValue.Text = Percent(e.NewValue);
            if (_syncing) return;
            w.Scale = e.NewValue;
            _live.SetWidgetScale(w.Kind, e.NewValue);
        };
        _moduleZoom[w.Kind] = (zoom, zoomValue);
        var zoomRow = new DockPanel();
        DockPanel.SetDock(zoomValue, Dock.Right);
        zoomRow.Children.Add(zoomValue);
        zoomRow.Children.Add(zoom);
        Row("Zoom del modulo separato", zoomRow, "Vale quando il widget è un modulo separato; si somma allo zoom generale.", panel);

        var reset = MakeButton("Usa i colori del tema", false, () =>
        {
            w.Colors = new WidgetColors();
            changed();
            BuildWidgetColors(panel, w, changed);
        });
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(reset);
    }

    /// <summary>Campo colore facoltativo: vuoto = colore del tema (mostrato nel quadratino).</summary>
    private void ColorOverride(Panel panel, string label, Func<string?> get, Action<string?> set, Func<string> theme)
    {
        var swatch = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(4),
            BorderBrush = LineBrush, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand, ToolTip = "Clicca per scegliere il colore",
        };
        var tb = MakeTextBox();
        tb.Width = 110;
        tb.Text = get() ?? "";
        var hint = new TextBlock { Foreground = SubBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

        void Refresh()
        {
            string text = tb.Text.Trim();
            if (text.Length == 0)
            {
                swatch.Background = new SolidColorBrush(HudPalette.ParseColor(theme(), Colors.Gray));
                swatch.Opacity = 0.55;
                hint.Text = "tema";
                tb.BorderBrush = LineBrush;
                set(null);
                return;
            }
            try
            {
                if (ColorConverter.ConvertFromString(text) is Color col)
                {
                    swatch.Background = new SolidColorBrush(col);
                    swatch.Opacity = 1;
                    hint.Text = "";
                    tb.BorderBrush = LineBrush;
                    set(text);
                    return;
                }
            }
            catch (Exception) { /* colore incompleto mentre si scrive */ }
            tb.BorderBrush = ErrorBrush;
        }

        tb.TextChanged += (_, _) => Refresh();
        Refresh();
        swatch.MouseLeftButtonUp += (_, _) =>
        {
            var current = HudPalette.ParseColor(tb.Text.Trim().Length > 0 ? tb.Text.Trim() : theme(), Colors.White);
            using var dlg = new WF.ColorDialog { FullOpen = true, AnyColor = true, Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B) };
            if (dlg.ShowDialog() == WF.DialogResult.OK)
                tb.Text = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        };
        var clear = SmallButton("↺", true, () => tb.Text = "");
        clear.ToolTip = "Torna al colore del tema";

        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(swatch);
        sp.Children.Add(tb);
        sp.Children.Add(clear);
        sp.Children.Add(hint);
        Row(label, sp, null, panel);
    }

    /// <summary>Parti di un widget che si possono nascondere singolarmente.</summary>
    private static (string Part, string Label)[] WidgetParts(WidgetKind k) => k switch
    {
        WidgetKind.Fps => new[] { ("graph", "grafico frametime") },
        WidgetKind.Fans => new[] { ("bar", "barra velocità") },
        WidgetKind.History => new[] { ("temp", "temperature"), ("load", "carico"), ("power", "consumo") },
        _ => Array.Empty<(string, string)>(),
    };

    private static CheckBox PartCheck(string label, Func<bool> get, Action<bool> set)
    {
        var cb = MakeCheck(label, get, set);
        cb.Margin = new Thickness(0, 3, 12, 3);
        cb.FontSize = 12;
        return cb;
    }

    private void MoveWidget(int index, int delta)
    {
        int j = index + delta;
        if (j < 0 || j >= _c.Widgets.Count) return;
        (_c.Widgets[index], _c.Widgets[j]) = (_c.Widgets[j], _c.Widgets[index]);
        RenderWidgetList();
    }

    private void RenderCustomList()
    {
        _customList.Children.Clear();
        if (_c.CustomSensors.Count == 0)
        {
            _customList.Children.Add(new TextBlock { Text = "Nessun sensore aggiunto.", Foreground = SubBrush, Margin = new Thickness(0, 2, 0, 2) });
            return;
        }

        var catalog = new Dictionary<string, SensorInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _hub.Catalog) catalog.TryAdd(s.Id, s);
        for (int i = 0; i < _c.CustomSensors.Count; i++)
        {
            int index = i;
            var cs = _c.CustomSensors[i];
            catalog.TryGetValue(cs.Id, out var info);

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(SmallButton("▲", index > 0, () => MoveCustom(index, -1)));
            buttons.Children.Add(SmallButton("▼", index < _c.CustomSensors.Count - 1, () => MoveCustom(index, +1)));
            buttons.Children.Add(SmallButton("✕", true, () => { _c.CustomSensors.RemoveAt(index); RenderCustomList(); }));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);

            var label = MakeTextBox();
            label.Width = 170;
            label.Text = cs.Label;
            label.ToolTip = "Etichetta mostrata nell'overlay (vuota = nome del sensore)";
            label.TextChanged += (_, _) => cs.Label = label.Text.Trim();
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);

            row.Children.Add(new TextBlock
            {
                Text = info != null ? $"{info.Hardware} › {info.Name} ({info.Kind})" : $"{cs.Id} (non trovato)",
                Foreground = info != null ? SubBrush : ErrorBrush,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                ToolTip = cs.Id,
            });
            _customList.Children.Add(row);
        }
    }

    private void MoveCustom(int index, int delta)
    {
        int j = index + delta;
        if (j < 0 || j >= _c.CustomSensors.Count) return;
        (_c.CustomSensors[index], _c.CustomSensors[j]) = (_c.CustomSensors[j], _c.CustomSensors[index]);
        RenderCustomList();
    }

    private void OpenSensorPicker()
    {
        var picker = new SensorPickerWindow(_hub, _c.CustomSensors.Select(s => s.Id)) { Owner = this };
        if (picker.ShowDialog() != true) return;

        var chosen = picker.SelectedSensors;
        var existing = _c.CustomSensors.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<CustomSensorConfig>();
        // Mantiene ordine ed etichette dei sensori già presenti, poi aggiunge i nuovi in coda.
        foreach (var s in _c.CustomSensors)
            if (chosen.Any(c => c.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase))) result.Add(s);
        foreach (var c in chosen)
            if (!existing.ContainsKey(c.Id)) result.Add(new CustomSensorConfig { Id = c.Id, Label = c.Name });
        _c.CustomSensors = result;

        // Il widget dei sensori si attiva da solo la prima volta che si aggiunge qualcosa.
        if (result.Count > 0)
        {
            var w = _c.Widgets.FirstOrDefault(x => x.Kind == WidgetKind.CustomSensors);
            if (w != null && !w.Enabled) { w.Enabled = true; RenderWidgetList(); }
        }
        RenderCustomList();
    }

    private static Button SmallButton(string text, bool enabled, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Width = 26,
            Height = 24,
            Margin = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(0),
            IsEnabled = enabled,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void ApplyNow()
    {
        _c.Normalize();
        Applied?.Invoke(SettingsStore.Clone(_c));
    }

    // ------------------------------------------------------------------ helper controlli

    private void Section(string title) => _body.Children.Add(new TextBlock
    {
        Text = title.ToUpperInvariant(),
        Foreground = AccentBrush,
        FontWeight = FontWeights.SemiBold,
        FontSize = 11.5,
        Margin = new Thickness(0, 20, 0, 6),
    });

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        Foreground = SubBrush,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 4),
    };

    private void Row(string label, UIElement control, string? tooltip = null, Panel? target = null)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(target == null ? 230 : 190) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        if (tooltip != null) { tb.ToolTip = tooltip; tb.Text += "  ⓘ"; }
        g.Children.Add(tb);
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        (target ?? _body).Children.Add(g);
    }

    private void AddSlider(string label, double min, double max, double step, Func<double> get, Action<double> set, string format = "0")
    {
        var value = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right, Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            Value = Math.Clamp(get(), min, max),
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.Text = slider.Value.ToString(format, Inv);
        slider.ValueChanged += (_, e) =>
        {
            set(e.NewValue);
            value.Text = e.NewValue.ToString(format, Inv);
        };
        var dp = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        dp.Children.Add(value);
        dp.Children.Add(slider);
        Row(label, dp);
    }

    private ComboBox AddCombo<T>(string label, (string Text, T Value)[] items, Func<T> get, Action<T> set)
    {
        var combo = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var it in items) combo.Items.Add(it.Text);
        var current = get();
        combo.SelectedIndex = Array.FindIndex(items, it => EqualityComparer<T>.Default.Equals(it.Value, current));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) set(items[combo.SelectedIndex].Value);
        };
        Row(label, combo);
        return combo;
    }

    private void AddText(string label, Func<string> get, Action<string> set, string? tooltip = null)
    {
        var tb = MakeTextBox();
        tb.Text = get();
        tb.TextChanged += (_, _) => set(tb.Text.Trim());
        Row(label, tb, tooltip);
    }

    private void AddCheckRow(string label, Func<bool> get, Action<bool> set) =>
        _body.Children.Add(MakeCheck(label, get, set));

    private static CheckBox MakeCheck(string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox
        {
            Content = label,
            IsChecked = get(),
            Foreground = FgBrush,
            Margin = new Thickness(0, 4, 12, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        cb.Checked += (_, _) => set(true);
        cb.Unchecked += (_, _) => set(false);
        return cb;
    }

    private void AddPair(string label, Func<double> getWarn, Action<double> setWarn, Func<double> getCrit, Action<double> setCrit)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "giallo ≥", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        sp.Children.Add(MakeNumberBox(getWarn, setWarn));
        sp.Children.Add(new TextBlock { Text = "rosso ≥", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) });
        sp.Children.Add(MakeNumberBox(getCrit, setCrit));
        Row(label, sp);
    }

    private TextBox MakeNumberBox(Func<double> get, Action<double> set)
    {
        var tb = MakeTextBox();
        tb.Width = 70;
        tb.Text = get().ToString("0.#", Inv);
        tb.TextChanged += (_, _) =>
        {
            if (double.TryParse(tb.Text, NumberStyles.Float, Inv, out var v)) { set(v); tb.BorderBrush = LineBrush; }
            else tb.BorderBrush = ErrorBrush;
        };
        return tb;
    }

    private void AddColor(string label, Func<string> get, Action<string> set)
    {
        var swatch = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0),
        };
        var tb = MakeTextBox();
        tb.Width = 110;
        tb.Text = get();

        void Refresh()
        {
            string text = tb.Text.Trim();
            try
            {
                if (ColorConverter.ConvertFromString(text) is Color c)
                {
                    swatch.Background = new SolidColorBrush(c);
                    tb.BorderBrush = LineBrush;
                    set(text);
                    return;
                }
            }
            catch (Exception) { /* stringa colore non valida mentre l'utente digita */ }
            tb.BorderBrush = ErrorBrush;
        }

        tb.TextChanged += (_, _) => Refresh();
        Refresh();
        _colorRefresh.Add(() => tb.Text = get());

        // Clic sul quadratino: selettore colore di Windows.
        swatch.Cursor = Cursors.Hand;
        swatch.ToolTip = "Clicca per scegliere il colore";
        swatch.MouseLeftButtonUp += (_, _) =>
        {
            var current = HudPalette.ParseColor(tb.Text.Trim(), Colors.White);
            using var dlg = new WF.ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B),
            };
            if (dlg.ShowDialog() == WF.DialogResult.OK)
                tb.Text = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        };

        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(swatch);
        sp.Children.Add(tb);
        Row(label, sp);
    }

    private void AddHotkey(string label, Func<string> get, Action<string> set)
    {
        var tb = MakeTextBox();
        tb.Width = 180;
        tb.HorizontalAlignment = HorizontalAlignment.Left;
        tb.IsReadOnly = true;
        tb.Text = get();
        tb.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key; // F10 e Alt+X arrivano come Key.System
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.Tab)
                return;
            if (key is Key.Back or Key.Delete)
            {
                tb.Text = "";
                set("");
                return;
            }
            string gesture = GlobalHotkeys.Format(Keyboard.Modifiers, key);
            tb.Text = gesture;
            set(gesture);
        };
        Row(label, tb);
    }

    private static TextBox MakeTextBox() => new()
    {
        Background = CardBrush,
        Foreground = FgBrush,
        CaretBrush = FgBrush,
        BorderBrush = LineBrush,
        Padding = new Thickness(6, 3, 6, 3),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static Button MakeButton(string text, bool primary, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 90,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            IsDefault = primary,
        };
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
