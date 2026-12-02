using System.Text.Json.Serialization;

namespace Telemetra.Core;

/// <summary>Layout dell'overlay.</summary>
public enum HudLayout
{
    /// <summary>Colonna verticale compatta (una riga per gruppo).</summary>
    Compact,
    /// <summary>Barra orizzontale singola (stile MangoHud / Steam).</summary>
    Horizontal,
    /// <summary>Verticale dettagliato con grafico frametime e barre per-core.</summary>
    Detailed,
    /// <summary>Dashboard grafica a widget: indicatori circolari, ventole animate, grafici storici.</summary>
    Dashboard,
}

/// <summary>Widget disponibili nel layout Dashboard.</summary>
public enum WidgetKind
{
    Fps,
    CpuGauges,
    GpuGauges,
    Fans,
    Memory,
    History,
    CoreLoads,
    CustomSensors,
}

/// <summary>Come viene disegnato un widget.</summary>
public enum WidgetStyle
{
    /// <summary>Grafica completa: indicatori circolari, ventole animate, grafici.</summary>
    Graphic,
    /// <summary>Compatta: barre orizzontali e icone piccole, meno spazio.</summary>
    Compact,
    /// <summary>Solo i numeri in tempo reale, nessuna grafica.</summary>
    Text,
}

/// <summary>Un widget della dashboard: l'ordine della lista è l'ordine a schermo.</summary>
public sealed class WidgetConfig
{
    public WidgetKind Kind { get; set; }
    public bool Enabled { get; set; } = true;
    public WidgetStyle Style { get; set; } = WidgetStyle.Graphic;
    public bool ShowTitle { get; set; } = true;
    /// <summary>Parti nascoste del widget (es. "temp", "load", "power" per Andamento; "bar" per Ventole).</summary>
    public List<string> Hidden { get; set; } = new();

    /// <summary>Modulo separato: finestra propria, trascinabile in qualsiasi punto dello schermo.</summary>
    public bool Detached { get; set; }
    /// <summary>Posizione del modulo separato (DIP). Null = non ancora piazzato.</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }
    /// <summary>Zoom del modulo separato, moltiplicato per lo zoom generale.</summary>
    public double Scale { get; set; } = 1.0;
    /// <summary>Colori del widget: i campi vuoti usano quelli del tema.</summary>
    public WidgetColors Colors { get; set; } = new();

    public bool Shows(string part) => !Hidden.Contains(part, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Colori personalizzati di un widget. Null = colore del tema.</summary>
public sealed class WidgetColors
{
    /// <summary>Titolo e valori principali (es. il numero degli FPS).</summary>
    public string? Accent { get; set; }
    /// <summary>Valori (numeri).</summary>
    public string? Text { get; set; }
    /// <summary>Etichette e testo secondario.</summary>
    public string? Dim { get; set; }
    /// <summary>Sfondo del modulo e relativa opacità.</summary>
    public string? Card { get; set; }
    public double? CardOpacity { get; set; }
    public string? Cpu { get; set; }
    public string? Gpu { get; set; }
    public string? Fan { get; set; }
    public string? Graph { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Accent == null && Text == null && Dim == null && Card == null && CardOpacity == null
                           && Cpu == null && Gpu == null && Fan == null && Graph == null;

    /// <summary>Applica le sostituzioni a una copia del tema.</summary>
    public ThemeSettings Over(ThemeSettings t)
    {
        var m = t.Copy();
        if (Accent != null) m.Accent = Accent;
        if (Text != null) m.Text = Text;
        if (Dim != null) m.Dim = Dim;
        if (Card != null) m.Card = Card;
        if (CardOpacity != null) m.CardOpacity = CardOpacity.Value;
        if (Cpu != null) m.Cpu = Cpu;
        if (Gpu != null) m.Gpu = Gpu;
        if (Fan != null) m.Fan = Fan;
        if (Graph != null) m.Graph = Graph;
        return m;
    }

    public void Normalize()
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        Accent = Clean(Accent); Text = Clean(Text); Dim = Clean(Dim); Card = Clean(Card);
        Cpu = Clean(Cpu); Gpu = Clean(Gpu); Fan = Clean(Fan); Graph = Clean(Graph);
        if (CardOpacity is double o) CardOpacity = Math.Clamp(o, 0, 1);
    }
}

/// <summary>Sensore LibreHardwareMonitor scelto dall'utente da mostrare nell'overlay.</summary>
public sealed class CustomSensorConfig
{
    /// <summary>Identificatore LHM, es. "/intelcpu/0/temperature/26".</summary>
    public string Id { get; set; } = "";
    /// <summary>Etichetta mostrata (vuota = nome del sensore).</summary>
    public string Label { get; set; } = "";
}

public enum HudCorner { TopLeft, TopRight, BottomLeft, BottomRight, Custom }

/// <summary>Metriche visibili. Ogni flag è serializzato in config.json.</summary>
public sealed class MetricToggles
{
    public bool Fps { get; set; } = true;
    public bool FpsLows { get; set; } = true;
    public bool Frametime { get; set; } = true;
    public bool FrametimeGraph { get; set; } = true;

    public bool GpuLoad { get; set; } = true;
    public bool GpuTemp { get; set; } = true;
    public bool GpuHotspot { get; set; } = true;
    public bool GpuMemTemp { get; set; } = true;
    public bool GpuClocks { get; set; } = true;
    public bool GpuPower { get; set; } = true;
    public bool GpuVram { get; set; } = true;
    public bool GpuFan { get; set; } = true;

    public bool CpuLoad { get; set; } = true;
    public bool CpuTemp { get; set; } = true;
    public bool CpuClock { get; set; } = true;
    public bool CpuPower { get; set; } = true;
    public bool CpuPerCore { get; set; } = true;
    public bool CpuVcore { get; set; } = false;

    public bool Ram { get; set; } = true;
    public bool SystemFans { get; set; } = true;
    public bool ProcessInfo { get; set; } = true;
}

/// <summary>Soglie per la codifica a colori (°C e %).</summary>
public sealed class Thresholds
{
    public double GpuTempWarn { get; set; } = 75;
    public double GpuTempCrit { get; set; } = 85;
    public double HotspotWarn { get; set; } = 90;
    public double HotspotCrit { get; set; } = 100;
    public double MemTempWarn { get; set; } = 90;
    public double MemTempCrit { get; set; } = 100;
    public double CpuTempWarn { get; set; } = 80;
    public double CpuTempCrit { get; set; } = 90;
    public double CpuLoadWarn { get; set; } = 85;
    public double CpuLoadCrit { get; set; } = 97;
}

/// <summary>Hotkey globali in formato "Ctrl+Shift+F10". Stringa vuota = disattivata.</summary>
public sealed class HotkeyBindings
{
    public string ToggleOverlay { get; set; } = "F10";
    public string ToggleDrag { get; set; } = "F11";
    public string ResetStats { get; set; } = "Ctrl+F9";
    public string CycleLayout { get; set; } = "Ctrl+F10";
    public string ZoomIn { get; set; } = "Ctrl+Alt+OemPlus";
    public string ZoomOut { get; set; } = "Ctrl+Alt+OemMinus";
    /// <summary>Opacità dell'overlay: tenendo premuto cambia in modo graduale.</summary>
    public string OpacityUp { get; set; } = "Ctrl+Alt+PageUp";
    public string OpacityDown { get; set; } = "Ctrl+Alt+PageDown";
}

/// <summary>Tema grafico. Colori in #RRGGBB o #AARRGGBB.</summary>
public sealed class ThemeSettings
{
    public string Background { get; set; } = "#0E1116";
    public string Border { get; set; } = "#2D333B";
    public string Text { get; set; } = "#E6EDF3";
    public string Dim { get; set; } = "#8B949E";
    public string Accent { get; set; } = "#58A6FF";
    public string Good { get; set; } = "#3FB950";
    public string Warn { get; set; } = "#D29922";
    public string Crit { get; set; } = "#F85149";
    public string Graph { get; set; } = "#7EE787";
    /// <summary>Colore delle serie CPU (grafici storici, indicatori in stile compatto).</summary>
    public string Cpu { get; set; } = "#58A6FF";
    /// <summary>Colore delle serie GPU.</summary>
    public string Gpu { get; set; } = "#7EE787";
    /// <summary>Colore delle ventole a regime normale (sopra soglia diventano gialle/rosse).</summary>
    public string Fan { get; set; } = "#58A6FF";
    /// <summary>Sfondo delle card della dashboard e relativa opacità.</summary>
    public string Card { get; set; } = "#E6EDF3";
    public double CardOpacity { get; set; } = 0.07;
    /// <summary>Lista di fallback separata da virgole; deve essere monospazio per evitare sfarfallio dei numeri.</summary>
    public string FontFamily { get; set; } = "Cascadia Mono, Consolas";
    public double FontSize { get; set; } = 12.5;
    public double BackgroundOpacity { get; set; } = 0.82;
    public double CornerRadius { get; set; } = 10;

    public ThemeSettings Copy() => (ThemeSettings)MemberwiseClone();
}

/// <summary>Curve personalizzate delle ventole (notebook ASUS con firmware ATK).</summary>
public sealed class FanCurveSettings
{
    /// <summary>Se false le curve non vengono mai scritte: restano quelle del firmware / Armoury Crate.</summary>
    public bool Enabled { get; set; } = false;
    public bool ApplyOnStartup { get; set; } = true;
    /// <summary>Alla chiusura riporta le curve di fabbrica (reimpostando la modalità termica).</summary>
    public bool RestoreOnExit { get; set; } = true;
    /// <summary>Riapplica periodicamente le curve (Armoury Crate o Fn+F5 le sovrascrivono).</summary>
    public bool KeepApplied { get; set; } = true;
    /// <summary>Nessun punto sotto la curva "Silenziosa" di fabbrica ASUS.</summary>
    public bool SafetyFloor { get; set; } = true;
    /// <summary>Modalità termica da reimpostare per tornare alle curve di fabbrica (0 bil., 1 turbo, 2 silenz.).</summary>
    public int RestoreMode { get; set; } = 0;

    /// <summary>Curve per ventola ("Cpu", "Gpu", "Mid"): 8 temperature e 8 percentuali.</summary>
    public Dictionary<string, CurveData> Curves { get; set; } = new();

    /// <summary>
    /// Curve software per ventole controllabili via LibreHardwareMonitor (scheda madre, GPU, controller USB):
    /// valide su qualsiasi PC che le esponga, indipendentemente dal produttore.
    /// </summary>
    public List<SoftwareFanCurve> Software { get; set; } = new();
}

/// <summary>Curva software applicata da Telemetra a un controllo PWM di LibreHardwareMonitor.</summary>
public sealed class SoftwareFanCurve
{
    /// <summary>Identificatore LHM del sensore di controllo, es. "/lpc/nct6798d/control/1".</summary>
    public string ControlId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Temperatura di riferimento: "cpu", "gpu", "max" oppure l'ID di un sensore di temperatura.</summary>
    public string TempSource { get; set; } = "cpu";
    public CurveData Curve { get; set; } = new();
}

public sealed class CurveData
{
    public int[] Temps { get; set; } = Array.Empty<int>();
    public int[] Percents { get; set; } = Array.Empty<int>();
}

/// <summary>Radice di config.json.</summary>
public sealed class HudSettings
{
    /// <summary>Intervallo di aggiornamento overlay e polling sensori (ms).</summary>
    public int UpdateIntervalMs { get; set; } = 500;
    public HudLayout Layout { get; set; } = HudLayout.Compact;

    public HudCorner Corner { get; set; } = HudCorner.TopLeft;
    public double MarginX { get; set; } = 14;
    public double MarginY { get; set; } = 14;
    public double CustomLeft { get; set; } = 40;
    public double CustomTop { get; set; } = 40;

    public double Scale { get; set; } = 1.0;
    public double OverlayOpacity { get; set; } = 1.0;
    public bool StartVisible { get; set; } = true;
    /// <summary>Apre la finestra impostazioni all'avvio (per sistemare zoom e posizione prima di giocare).</summary>
    public bool OpenSettingsOnStartup { get; set; } = false;

    public const double MinScale = 0.5, MaxScale = 2.5, ScaleStep = 0.05;
    /// <summary>Opacità minima dell'overlay (sotto il 10% sarebbe invisibile) e passo di hotkey / rotellina.</summary>
    public const double MinOpacity = 0.1, OpacityStep = 0.05;

    /// <summary>Finestra mobile (s) su cui calcolare FPS medi, 1% e 0.1% low.</summary>
    public int StatsWindowSeconds { get; set; } = 30;
    /// <summary>Numero di frame mostrati nel grafico frametime.</summary>
    public int GraphSamples { get; set; } = 240;

    /// <summary>Sottostringa del nome GPU da preferire (es. "4070"). Vuoto = scelta automatica (dGPU).</summary>
    public string PreferredGpu { get; set; } = "";
    public bool HideZeroRpmFans { get; set; } = true;
    /// <summary>Rinomina ventole: chiave = nome sensore ("Fan #2") o identificatore LHM ("/lpc/nct6798d/fan/1").</summary>
    public Dictionary<string, string> FanLabels { get; set; } = new();

    /// <summary>Legge le ventole dei notebook ASUS (ROG/TUF) tramite ACPI ATK, se presenti.</summary>
    public bool AsusFans { get; set; } = true;
    /// <summary>Sensori extra di LibreHardwareMonitor (servono per sceglierli tra i sensori personalizzati).</summary>
    public bool EnableStorageSensors { get; set; } = false;
    public bool EnableNetworkSensors { get; set; } = false;
    public bool EnableMemorySensors { get; set; } = false;

    /// <summary>Animazioni della dashboard (ventole che girano, indicatori che scorrono).</summary>
    public bool Animations { get; set; } = true;
    /// <summary>Frame al secondo delle animazioni: più alto = più fluido ma più CPU.</summary>
    public int AnimationFps { get; set; } = 30;
    /// <summary>Durata dei grafici storici della dashboard (s).</summary>
    public int HistorySeconds { get; set; } = 60;

    public List<WidgetConfig> Widgets { get; set; } = DefaultWidgets();
    public List<CustomSensorConfig> CustomSensors { get; set; } = new();
    public FanCurveSettings FanCurves { get; set; } = new();

    public MetricToggles Metrics { get; set; } = new();
    public Thresholds Thresholds { get; set; } = new();
    public HotkeyBindings Hotkeys { get; set; } = new();
    public ThemeSettings Theme { get; set; } = new();

    public static List<WidgetConfig> DefaultWidgets() =>
        Enum.GetValues<WidgetKind>().Select(k => new WidgetConfig
        {
            Kind = k,
            Enabled = k is not WidgetKind.CoreLoads,
        }).ToList();

    /// <summary>Riporta i valori in range sicuri (config.json può essere modificato a mano).</summary>
    public void Normalize()
    {
        UpdateIntervalMs = Math.Clamp(UpdateIntervalMs, 100, 5000);
        StatsWindowSeconds = Math.Clamp(StatsWindowSeconds, 2, 600);
        GraphSamples = Math.Clamp(GraphSamples, 30, 2000);
        Scale = Math.Clamp(Scale, MinScale, MaxScale);
        OverlayOpacity = Math.Clamp(OverlayOpacity, MinOpacity, 1.0);
        Metrics ??= new();
        Thresholds ??= new();
        Hotkeys ??= new();
        Theme ??= new();
        FanLabels ??= new();
        PreferredGpu ??= "";
        AnimationFps = Math.Clamp(AnimationFps, 10, 60);
        HistorySeconds = Math.Clamp(HistorySeconds, 10, 600);
        if (!Enum.IsDefined(Layout)) Layout = HudLayout.Compact;

        // Widget: ogni tipo esattamente una volta (config vecchie o modificate a mano).
        Widgets ??= new();
        var seen = new HashSet<WidgetKind>();
        Widgets = Widgets.Where(w => w != null && Enum.IsDefined(w.Kind) && seen.Add(w.Kind)).ToList();
        foreach (var k in Enum.GetValues<WidgetKind>())
            if (!seen.Contains(k)) Widgets.Add(new WidgetConfig { Kind = k, Enabled = false });

        FanCurves ??= new();
        FanCurves.Curves ??= new();
        FanCurves.RestoreMode = Math.Clamp(FanCurves.RestoreMode, 0, 2);
        foreach (var k in FanCurves.Curves.Where(kv => kv.Value?.Temps?.Length != 8 || kv.Value.Percents?.Length != 8)
                                          .Select(kv => kv.Key).ToList())
            FanCurves.Curves.Remove(k); // curve incomplete o modificate male a mano: si ignorano
        CustomSensors ??= new();
        CustomSensors = CustomSensors
            .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Id))
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        foreach (var s in CustomSensors) s.Label ??= "";
        Theme.BackgroundOpacity = Math.Clamp(Theme.BackgroundOpacity, 0.0, 1.0);
        Theme.FontSize = Math.Clamp(Theme.FontSize, 8, 32);
        Theme.CornerRadius = Math.Clamp(Theme.CornerRadius, 0, 30);
        Theme.CardOpacity = Math.Clamp(Theme.CardOpacity, 0, 1);
        Theme.Cpu ??= "#58A6FF"; Theme.Gpu ??= "#7EE787"; Theme.Fan ??= "#58A6FF"; Theme.Card ??= "#E6EDF3";
        foreach (var w in Widgets)
        {
            w.Hidden ??= new();
            if (!Enum.IsDefined(w.Style)) w.Style = WidgetStyle.Graphic;
            w.Scale = double.IsFinite(w.Scale) ? Math.Clamp(w.Scale, MinScale, MaxScale) : 1.0;
            if (w.Left is double l && !double.IsFinite(l)) w.Left = null;
            if (w.Top is double t && !double.IsFinite(t)) w.Top = null;
            w.Colors ??= new();
            w.Colors.Normalize();
        }
        FanCurves.Software ??= new();
        FanCurves.Software = FanCurves.Software
            .Where(s => s != null && !string.IsNullOrWhiteSpace(s.ControlId) && s.Curve?.Temps?.Length == 8 && s.Curve.Percents?.Length == 8)
            .GroupBy(s => s.ControlId).Select(g => g.First()).ToList();
        if (string.IsNullOrWhiteSpace(Theme.FontFamily)) Theme.FontFamily = "Consolas";
    }
}
