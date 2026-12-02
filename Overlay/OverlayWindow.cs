using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Telemetra.Core;

namespace Telemetra.Overlay;

/// <summary>
/// Finestra overlay: borderless, trasparente (alpha per-pixel), sempre in primo piano,
/// click-through e mai attivabile. Non tocca il processo del gioco in alcun modo.
///
/// Stili estesi applicati:
///   WS_EX_LAYERED     → trasparenza per-pixel (WPF AllowsTransparency)
///   WS_EX_TRANSPARENT → i click passano al gioco (rimosso solo in modalità trascinamento)
///   WS_EX_NOACTIVATE  → non ruba il focus, nemmeno quando la si trascina
///   WS_EX_TOOLWINDOW  → esclusa da Alt-Tab e taskbar
///   + Topmost riaffermato a ogni tick (alcuni giochi borderless si mettono anch'essi topmost).
///
/// Nota: è visibile sopra giochi in finestra, borderless e in "fullscreen" DXGI flip-model con
/// le ottimizzazioni a schermo intero di Windows 10/11 (il caso ormai standard). Il fullscreen
/// esclusivo "vecchio stile" (es. D3D9 legacy) non può mostrare finestre sopra senza iniezione.
/// </summary>
public sealed class OverlayWindow : Window
{
    private readonly Border _frame;
    private readonly StackPanel _panel;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly HudRenderer _renderer;
    // Colonne di widget: si va a capo in una nuova colonna quando lo schermo non basta.
    private readonly WrapPanel _dashPanel = new() { Orientation = Orientation.Vertical };
    private readonly DashboardRenderer _dashboard;
    private HudSettings _cfg;
    private HudPalette _palette;
    private IntPtr _hwnd;

    public bool IsDragMode { get; private set; }

    /// <summary>Sollevato all'uscita dalla modalità trascinamento con la nuova posizione (DIP).</summary>
    public event Action<double, double>? PositionCommitted;

    /// <summary>Rotellina sull'overlay in modalità spostamento: variazione di zoom richiesta.</summary>
    public event Action<double>? ZoomRequested;

    public OverlayWindow(HudSettings cfg)
    {
        _cfg = cfg;
        _palette = HudPalette.From(cfg.Theme);

        Title = "Telemetra HUD";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Left = 0;
        Top = 0;

        // Testo nitido su finestra layered: ClearType non è supportato con alpha → Grayscale.
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        _panel = new StackPanel();
        _frame = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Child = _panel,
            LayoutTransform = _scale,
        };
        Content = _frame;

        _renderer = new HudRenderer(_panel, _palette, cfg.Layout);
        _dashboard = new DashboardRenderer(_dashPanel, _palette);
        IsVisibleChanged += (_, _) => _dashboard.SetActive(IsVisible && _cfg.Layout == HudLayout.Dashboard);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyExtendedStyle();
            UpdateDashboardMaxHeight(); // ora il DPI reale del monitor è noto
        };
        DpiChanged += (_, _) => UpdateDashboardMaxHeight();
        SizeChanged += (_, _) => Reposition();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!IsDragMode || e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { /* rilascio prematuro */ }
        };
        MouseWheel += (_, e) =>
        {
            if (!IsDragMode) return;
            ZoomRequested?.Invoke(e.Delta > 0 ? HudSettings.ScaleStep : -HudSettings.ScaleStep);
            e.Handled = true;
        };

        ApplySettings(cfg);
    }

    /// <summary>Crea l'HWND senza mostrare la finestra (avvio nascosto).</summary>
    public void EnsureCreated() => new WindowInteropHelper(this).EnsureHandle();

    public void ApplySettings(HudSettings cfg)
    {
        _cfg = cfg;
        _palette = HudPalette.From(cfg.Theme);
        _frame.Background = _palette.Background;
        _frame.BorderBrush = IsDragMode ? _palette.Accent : _palette.Border;
        _frame.CornerRadius = new CornerRadius(cfg.Theme.CornerRadius);
        _scale.ScaleX = _scale.ScaleY = cfg.Scale;
        Opacity = cfg.OverlayOpacity;
        bool dash = cfg.Layout == HudLayout.Dashboard;
        _frame.Padding = dash ? new Thickness(6, 4, 6, 4) : new Thickness(10, 6, 10, 6);
        _frame.Child = dash ? _dashPanel : _panel;
        if (dash)
        {
            UpdateDashboardMaxHeight();
            _dashboard.Configure(_palette, cfg);
            _panel.Children.Clear();
            _renderer.Configure(_palette, cfg.Layout); // forza la ricostruzione al ritorno al layout testuale
        }
        else
        {
            _renderer.Configure(_palette, cfg.Layout);
            _dashPanel.Children.Clear();
            _dashboard.Configure(_palette, cfg);
        }
        _dashboard.SetActive(dash && IsVisible);
        Reposition();
    }

    /// <summary>
    /// Altezza massima della colonna di widget = area di lavoro del monitor (in DIP, convertita con
    /// il DPI reale della finestra: SystemParameters non è affidabile con PerMonitorV2).
    /// </summary>
    private void UpdateDashboardMaxHeight()
    {
        double heightDip = SystemParameters.WorkArea.Height;
        if (_hwnd != IntPtr.Zero)
        {
            int px = Win32.WorkAreaHeightPx(_hwnd);
            uint dpi = Win32.GetDpiForWindow(_hwnd);
            if (px > 0 && dpi > 0) heightDip = px * 96.0 / dpi;
        }
        double usable = heightDip - 2 * Math.Max(0, _cfg.MarginY) - 16;
        double max = Math.Max(200, usable / Math.Max(0.1, _cfg.Scale));
        if (Math.Abs(max - _dashPanel.MaxHeight) > 0.5)
        {
            _dashPanel.MaxHeight = max;
            AppLog.Info($"Dashboard: area utile {heightDip:0} DIP, altezza massima colonna {max:0}");
        }
    }

    public void Render(IReadOnlyList<HudRow> rows) => _renderer.Render(rows);

    public void RenderDashboard(DashboardFrame frame) => _dashboard.Render(frame);

    /// <summary>Modalità trascinamento: overlay cliccabile e spostabile col mouse (F11).</summary>
    public void SetDragMode(bool enabled)
    {
        if (enabled == IsDragMode) return;
        if (!enabled) PositionCommitted?.Invoke(Left, Top); // prima di uscire, così Reposition usa la nuova posizione

        IsDragMode = enabled;
        ApplyExtendedStyle();
        _frame.BorderBrush = enabled ? _palette.Accent : _palette.Border;
        Cursor = enabled ? Cursors.SizeAll : null;
        if (!enabled) Reposition();
    }

    /// <summary>Riafferma la posizione topmost senza attivare la finestra.</summary>
    public void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    private void ApplyExtendedStyle()
    {
        long always = Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (IsDragMode)
            Win32.SetExStyle(_hwnd, always, Win32.WS_EX_TRANSPARENT);
        else
            Win32.SetExStyle(_hwnd, always | Win32.WS_EX_TRANSPARENT, 0);
    }

    /// <summary>Ancora l'overlay all'angolo scelto dello schermo principale (o alla posizione custom).</summary>
    private void Reposition()
    {
        if (IsDragMode || ActualWidth <= 0) return;

        if (_cfg.Corner == HudCorner.Custom)
        {
            // Clamp sullo schermo virtuale (multi-monitor) per non perdere l'overlay fuori schermo.
            double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
            Left = Math.Clamp(_cfg.CustomLeft, vl, Math.Max(vl, vl + vw - ActualWidth));
            Top = Math.Clamp(_cfg.CustomTop, vt, Math.Max(vt, vt + vh - ActualHeight));
            return;
        }

        // Area utile del monitor dell'overlay (esclude la taskbar), in DIP.
        var wa = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        if (_hwnd != IntPtr.Zero)
        {
            var r = Win32.WorkAreaPx(_hwnd);
            double k = 96.0 / Math.Max(1u, Win32.GetDpiForWindow(_hwnd));
            if (r.Right > r.Left) wa = new Rect(r.Left * k, r.Top * k, (r.Right - r.Left) * k, (r.Bottom - r.Top) * k);
        }
        bool left = _cfg.Corner is HudCorner.TopLeft or HudCorner.BottomLeft;
        bool top = _cfg.Corner is HudCorner.TopLeft or HudCorner.TopRight;
        Left = left ? wa.Left + _cfg.MarginX : wa.Right - ActualWidth - _cfg.MarginX;
        Top = top ? wa.Top + _cfg.MarginY : wa.Bottom - ActualHeight - _cfg.MarginY;
    }
}
