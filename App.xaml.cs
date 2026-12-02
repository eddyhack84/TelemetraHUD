using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop; // RenderMode
using System.Windows.Media;
using System.Windows.Threading;
using Telemetra.Core;
using Telemetra.Frames;
using Telemetra.Overlay;
using Telemetra.Sensors;
using Telemetra.UI;

namespace Telemetra;

/// <summary>
/// Orchestratore: un solo processo con 3 thread di lavoro
///   - UI (WPF Dispatcher): overlay, tray, hotkey, impostazioni, tick di rendering
///   - Telemetra.Sensors: polling LibreHardwareMonitor
///   - Telemetra.ETW: consumer degli eventi Present
/// </summary>
public partial class App : Application, ITrayActions, IOverlayLive
{
    private Mutex? _singleInstance;
    private HudSettings _cfg = new();
    private HardwareSensorHub? _sensors;
    private EtwPresentCapture? _frames;
    private OverlayWindow? _overlay;
    private TrayController? _tray;
    private GlobalHotkeys? _hotkeys;
    private DispatcherTimer? _timer;
    private SettingsWindow? _settingsWindow;
    private readonly MetricHistory _history = new();
    private FanCurveManager? _fanCurves;
    private FanCurveWindow? _fanCurveWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Numeri con il punto decimale e larghezze stabili, indipendentemente dalla lingua di sistema.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

        // Rendering WPF via CPU: per un HUD ridisegnato 1-2 volte al secondo costa pochissimo,
        // evita di caricare i driver D3D (centinaia di MB su sistemi ibridi) e non sottrae
        // nemmeno un ciclo di GPU al gioco.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        _singleInstance = new Mutex(true, @"Local\TelemetraHUD.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Telemetra HUD è già in esecuzione (icona nella System Tray).", "Telemetra HUD",
                MessageBoxButton.OK, MessageBoxImage.Information);
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            AppLog.Error("UI", ex.Exception);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            AppLog.Error("AppDomain", ex.ExceptionObject as Exception);
            // Crash: le ventole pilotate via software non devono restare bloccate a una velocità fissa.
            try { _sensors?.ReleaseAllControls(); } catch { /* best effort */ }
        };

        _cfg = SettingsStore.Load();
        bool elevated = IsElevated();
        AppLog.Info($"Avvio Telemetra HUD (admin={elevated}, config={SettingsStore.PathInUse})");

        _sensors = new HardwareSensorHub();
        _sensors.ApplySettings(_cfg);
        _sensors.Start();

        _frames = new EtwPresentCapture();
        _frames.Start();

        // Curve ventole: scritte nel firmware solo se l'utente le ha abilitate.
        _fanCurves = new FanCurveManager();
        if (_cfg.FanCurves.Enabled)
        {
            try { _fanCurves.Configure(_cfg.FanCurves, startup: true); }
            catch (Exception ex) { AppLog.Error("Applicazione curve ventole all'avvio", ex); }
        }

        _overlay = new OverlayWindow(_cfg);
        _overlay.PositionCommitted += OnPositionCommitted;
        _overlay.ZoomRequested += delta => PreviewScale(_cfg.Scale + delta);
        if (_cfg.StartVisible) _overlay.Show();
        else _overlay.EnsureCreated();

        _tray = new TrayController(this);
        _hotkeys = new GlobalHotkeys();
        RegisterHotkeys();

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(_cfg.UpdateIntervalMs),
        };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();

        // Diagnostica footprint dopo il warm-up (scritta nel log).
        var diag = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        diag.Tick += (_, _) =>
        {
            diag.Stop();
            using var self = Process.GetCurrentProcess();
            var gc = GC.GetGCMemoryInfo();
            AppLog.Info($"Footprint: heap gestito {GC.GetTotalMemory(false) / 1048576.0:0.0} MB, " +
                        $"GC committed {gc.TotalCommittedBytes / 1048576.0:0.0} MB, " +
                        $"privata {self.PrivateMemorySize64 / 1048576.0:0.0} MB, " +
                        $"working set {self.WorkingSet64 / 1048576.0:0.0} MB, thread {self.Threads.Count}");
        };
        diag.Start();

        if (_cfg.OpenSettingsOnStartup)
            Dispatcher.BeginInvoke(OpenSettings, DispatcherPriority.ApplicationIdle);

        if (!elevated)
        {
            _tray.Notify("Privilegi limitati",
                "Senza amministratore non sono disponibili FPS (ETW), temperature CPU e ventole della scheda madre.",
                warning: true);
        }
    }

    /// <summary>Tick di rendering: legge l'ultimo snapshot e le statistiche frame, aggiorna l'HUD.</summary>
    private void Tick()
    {
        if (_overlay == null || _sensors == null || _frames == null) return;

        bool visible = _overlay.IsVisible;
        _sensors.Paused = !visible && _fanCurveWindow == null; // overlay nascosto → niente polling hardware
        if (!visible) return;

        var metrics = _frames.GetMetrics(Win32.ForegroundProcessId(), _cfg.StatsWindowSeconds, _cfg.GraphSamples);
        var hw = _sensors.Latest;
        RecordHistory(hw);

        if (_cfg.Layout == HudLayout.Dashboard)
        {
            _overlay.RenderDashboard(new DashboardFrame(_cfg, hw, metrics, _sensors.Status, _frames.Status, _history));
        }
        else
        {
            var rows = HudComposer.Compose(_cfg, hw, metrics, _sensors.Status, _frames.Status);
            _overlay.Render(rows);
        }
        _overlay.KeepOnTop();
    }

    /// <summary>Campiona le metriche per i grafici storici della dashboard (un punto per tick).</summary>
    private void RecordHistory(SensorSnapshot? hw)
    {
        if (hw == null) return;
        _history.SetCapacity(_cfg.HistorySeconds * 1000 / Math.Max(1, _cfg.UpdateIntervalMs));
        _history.Push("cpu.t", hw.Cpu?.Temp);
        _history.Push("cpu.l", hw.Cpu?.Load);
        _history.Push("cpu.p", hw.Cpu?.Power);
        _history.Push("gpu.t", hw.Gpu?.CoreTemp);
        _history.Push("gpu.l", hw.Gpu?.Load);
        _history.Push("gpu.p", hw.Gpu?.Power);
        foreach (var c in hw.Custom) _history.Push("c:" + c.Id, c.Value);
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        _hotkeys.UnregisterAll();
        var failed = new List<string>();

        void Bind(string gesture, Action action)
        {
            if (string.IsNullOrWhiteSpace(gesture)) return;
            if (!_hotkeys.Register(gesture, action)) failed.Add(gesture);
        }

        Bind(_cfg.Hotkeys.ToggleOverlay, ToggleOverlay);
        Bind(_cfg.Hotkeys.ToggleDrag, ToggleDragMode);
        Bind(_cfg.Hotkeys.ResetStats, ResetFrameStats);
        Bind(_cfg.Hotkeys.CycleLayout, CycleLayout);
        Bind(_cfg.Hotkeys.ZoomIn, () => PreviewScale(_cfg.Scale + HudSettings.ScaleStep));
        Bind(_cfg.Hotkeys.ZoomOut, () => PreviewScale(_cfg.Scale - HudSettings.ScaleStep));

        if (failed.Count > 0)
            _tray?.Notify("Hotkey non registrate", $"{string.Join(", ", failed)}: non valide o già usate da un'altra app.", warning: true);
    }

    private void ApplySettings(HudSettings cfg)
    {
        cfg.FanCurves = _cfg.FanCurves; // gestite solo dalla finestra "Curve ventole"
        _cfg = cfg;
        SettingsStore.Save(_cfg);
        _sensors?.ApplySettings(_cfg);
        _overlay?.ApplySettings(_cfg);
        if (_timer != null) _timer.Interval = TimeSpan.FromMilliseconds(_cfg.UpdateIntervalMs);
        _history.Retain(new[] { "cpu.t", "cpu.l", "cpu.p", "gpu.t", "gpu.l", "gpu.p" }
            .Concat(_cfg.CustomSensors.Select(s => "c:" + s.Id)));
        // Con la finestra impostazioni aperta le hotkey restano sospese (servono per catturare i tasti).
        if (_settingsWindow == null) RegisterHotkeys();
        Tick();
    }

    private void OnPositionCommitted(double left, double top)
    {
        _cfg.Corner = HudCorner.Custom;
        _cfg.CustomLeft = left;
        _cfg.CustomTop = top;
        SettingsStore.Save(_cfg);
        LiveChanged?.Invoke();
    }

    // ------------------------------------------------------------------ IOverlayLive

    public event Action? LiveChanged;
    public double CurrentScale => _cfg.Scale;
    public HudCorner CurrentCorner => _cfg.Corner;
    public (double Left, double Top) CustomPosition => (_cfg.CustomLeft, _cfg.CustomTop);

    /// <summary>Zoom applicato e salvato subito (slider, rotellina in modalità spostamento, hotkey).</summary>
    public void PreviewScale(double scale)
    {
        scale = Math.Round(Math.Clamp(scale, HudSettings.MinScale, HudSettings.MaxScale) / HudSettings.ScaleStep) * HudSettings.ScaleStep;
        if (Math.Abs(scale - _cfg.Scale) < 0.001) return;
        _cfg.Scale = scale;
        _overlay?.ApplySettings(_cfg);
        SettingsStore.Save(_cfg);
        Tick();
        LiveChanged?.Invoke();
    }

    private void CycleLayout() => SetLayout((HudLayout)(((int)_cfg.Layout + 1) % Enum.GetValues<HudLayout>().Length));

    // ------------------------------------------------------------------ ITrayActions

    public bool IsOverlayVisible => _overlay?.IsVisible == true;
    public bool IsDragMode => _overlay?.IsDragMode == true;
    public HudLayout CurrentLayout => _cfg.Layout;

    public void ToggleOverlay()
    {
        if (_overlay == null) return;
        if (_overlay.IsVisible)
        {
            _overlay.SetDragMode(false);
            _overlay.Hide();
        }
        else
        {
            _overlay.Show();
            Tick();
        }
    }

    public void ToggleDragMode()
    {
        if (_overlay == null) return;
        if (!_overlay.IsVisible) { _overlay.Show(); Tick(); }
        _overlay.SetDragMode(!_overlay.IsDragMode);
        LiveChanged?.Invoke();
    }

    public void SetLayout(HudLayout layout)
    {
        _cfg.Layout = layout;
        SettingsStore.Save(_cfg);
        _overlay?.ApplySettings(_cfg);
        Tick();
    }

    public void ResetFrameStats() => _frames?.Reset();

    public void OpenSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        _hotkeys?.UnregisterAll();
        _settingsWindow = new SettingsWindow(_cfg, _sensors!, this);
        _settingsWindow.Applied += ApplySettings;
        _settingsWindow.OpenFanCurves = OpenFanCurves;
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            if (_overlay?.IsDragMode == true) ToggleDragMode(); // salva la posizione trascinata
            RegisterHotkeys();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void OpenFanCurves()
    {
        if (_fanCurves == null) return;
        if (_fanCurveWindow != null)
        {
            _fanCurveWindow.Activate();
            return;
        }
        _fanCurveWindow = new FanCurveWindow(_fanCurves, _sensors!, _cfg.FanCurves, () => _sensors?.Latest);
        _fanCurveWindow.Saved += s =>
        {
            _cfg.FanCurves = s;
            SettingsStore.Save(_cfg);
            _sensors?.SetSoftwareCurves(s); // ventole pilotate via software (qualsiasi PC)
        };
        _fanCurveWindow.Closed += (_, _) => _fanCurveWindow = null;
        // I sensori servono per mostrare le temperature attuali anche con l'overlay nascosto.
        if (_sensors != null) _sensors.Paused = false;
        _fanCurveWindow.Show();
        _fanCurveWindow.Activate();
    }

    public void OpenConfigFile()
    {
        SettingsStore.Save(_cfg);
        ShellOpen(SettingsStore.PathInUse);
    }

    public void OpenLogFolder()
    {
        Directory.CreateDirectory(AppLog.Folder);
        ShellOpen(AppLog.Folder);
    }

    public void Quit() => Shutdown();

    // ------------------------------------------------------------------ chiusura

    protected override void OnExit(ExitEventArgs e)
    {
        _timer?.Stop();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        try { _fanCurves?.Dispose(); } // se richiesto, riporta le curve di fabbrica
        catch (Exception ex) { AppLog.Error("Ripristino curve ventole alla chiusura", ex); }
        _frames?.Dispose();   // ferma la sessione ETW (importante: altrimenti resta attiva nel kernel)
        _sensors?.Dispose();  // chiude LHM e scarica il driver
        if (_singleInstance != null)
        {
            SettingsStore.Save(_cfg);
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void ShellOpen(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Apertura {path}", ex);
        }
    }
}
