using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Telemetra.Core;

namespace Telemetra.Overlay;

/// <summary>
/// Modulo separato della dashboard: un solo widget in una finestra propria, con gli stessi stili
/// dell'overlay principale (trasparente, sempre in primo piano, click-through, mai attivabile).
/// In modalità spostamento (F11) si trascina dove si vuole; la rotellina cambia lo zoom del solo
/// modulo e il doppio clic lo riporta nella colonna principale.
/// </summary>
public sealed class ModuleWindow : Window
{
    private readonly Border _frame;
    private readonly ScaleTransform _scale = new(1, 1);
    private HudPalette _palette;
    private IntPtr _hwnd;

    public WidgetKind Kind { get; }
    public StackPanel Host { get; } = new();
    public bool IsDragMode { get; private set; }

    /// <summary>Rotellina sul modulo in modalità spostamento: variazione di zoom del modulo.</summary>
    public event Action<WidgetKind, double>? ZoomRequested;

    /// <summary>Doppio clic sul modulo in modalità spostamento: riportalo nella colonna principale.</summary>
    public event Action<WidgetKind>? AttachRequested;

    public ModuleWindow(WidgetKind kind, HudPalette palette)
    {
        Kind = kind;
        _palette = palette;

        Title = $"Telemetra HUD · {kind}";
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
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        _frame = new Border
        {
            Padding = new Thickness(5, 3, 5, 3),
            BorderThickness = new Thickness(1),
            Child = Host,
            LayoutTransform = _scale,
        };
        Content = _frame;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyExtendedStyle();
        };
        SizeChanged += (_, _) => ClampToScreen();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!IsDragMode || e.ButtonState != MouseButtonState.Pressed) return;
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                AttachRequested?.Invoke(Kind);
                return;
            }
            try { DragMove(); } catch (InvalidOperationException) { /* rilascio prematuro */ }
        };
        MouseWheel += (_, e) =>
        {
            if (!IsDragMode) return;
            ZoomRequested?.Invoke(Kind, e.Delta > 0 ? HudSettings.ScaleStep : -HudSettings.ScaleStep);
            e.Handled = true;
        };
    }

    /// <summary>Colori, zoom (generale × modulo) e opacità.</summary>
    public void Apply(HudPalette palette, HudSettings cfg, WidgetConfig w, bool fade = false)
    {
        _palette = palette;
        _frame.Background = palette.Background;
        _frame.BorderBrush = IsDragMode ? palette.Accent : palette.Border;
        _frame.CornerRadius = new CornerRadius(cfg.Theme.CornerRadius);
        _scale.ScaleX = _scale.ScaleY = Math.Clamp(cfg.Scale * w.Scale, 0.25, 6);
        if (fade)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(cfg.OverlayOpacity, new Duration(TimeSpan.FromMilliseconds(160)))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = cfg.OverlayOpacity;
        }
    }

    /// <summary>Posiziona il modulo (DIP) e lo tiene dentro lo schermo virtuale.</summary>
    public void Place(double left, double top)
    {
        if (IsDragMode) return; // durante il trascinamento comanda il mouse
        Left = left;
        Top = top;
        ClampToScreen();
    }

    public void SetDragMode(bool enabled)
    {
        if (enabled == IsDragMode) return;
        IsDragMode = enabled;
        ApplyExtendedStyle();
        _frame.BorderBrush = enabled ? _palette.Accent : _palette.Border;
        _frame.BorderThickness = new Thickness(enabled ? 2 : 1);
        Cursor = enabled ? Cursors.SizeAll : null;
    }

    public void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    private void ApplyExtendedStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        long always = Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (IsDragMode)
            Win32.SetExStyle(_hwnd, always, Win32.WS_EX_TRANSPARENT);
        else
            Win32.SetExStyle(_hwnd, always | Win32.WS_EX_TRANSPARENT, 0);
    }

    private void ClampToScreen()
    {
        if (IsDragMode || ActualWidth <= 0) return;
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        double l = Math.Clamp(Left, vl, Math.Max(vl, vl + vw - ActualWidth));
        double t = Math.Clamp(Top, vt, Math.Max(vt, vt + vh - ActualHeight));
        if (Math.Abs(l - Left) > 0.5) Left = l;
        if (Math.Abs(t - Top) > 0.5) Top = t;
    }
}
