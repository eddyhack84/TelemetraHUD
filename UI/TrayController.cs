using Telemetra.Core;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace Telemetra.UI;

/// <summary>Azioni esposte dal menu della tray (implementate da App).</summary>
public interface ITrayActions
{
    bool IsOverlayVisible { get; }
    bool IsDragMode { get; }
    HudLayout CurrentLayout { get; }
    void ToggleOverlay();
    void ToggleDragMode();
    void SetLayout(HudLayout layout);
    void ResetFrameStats();
    void OpenSettings();
    void OpenFanCurves();
    void OpenConfigFile();
    void OpenLogFolder();
    void Quit();
}

/// <summary>
/// Controllo dal vivo di zoom e posizione dell'overlay dalla finestra impostazioni
/// (applicati e salvati subito, senza premere Applica).
/// </summary>
public interface IOverlayLive
{
    double CurrentScale { get; }
    bool IsDragMode { get; }
    HudCorner CurrentCorner { get; }
    (double Left, double Top) CustomPosition { get; }
    void PreviewScale(double scale);
    /// <summary>Opacità dell'intero overlay (0,1-1), applicata e salvata subito.</summary>
    double CurrentOpacity { get; }
    void PreviewOpacity(double opacity);
    /// <summary>Opacità del solo sfondo (0-1): il testo resta pieno.</summary>
    double CurrentBackgroundOpacity { get; }
    void PreviewBackgroundOpacity(double opacity);
    /// <summary>Widget della config in uso (stato dal vivo: moduli separati, posizioni, zoom).</summary>
    IReadOnlyList<WidgetConfig> CurrentWidgets { get; }
    HudLayout CurrentLayout { get; }
    void SetWidgetDetached(WidgetKind kind, bool detached);
    void SetAllDetached(bool detached);
    void SetWidgetScale(WidgetKind kind, double scale);
    void ToggleDragMode();
    /// <summary>Zoom, opacità o posizione cambiati (rotellina, trascinamento, hotkey...).</summary>
    event Action? LiveChanged;
}

/// <summary>
/// Icona nella System Tray (WinForms NotifyIcon: funziona sul message loop del Dispatcher WPF).
/// L'icona è disegnata a runtime: nessun file .ico da distribuire.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly WF.NotifyIcon _notifyIcon;
    private readonly SD.Icon _icon;
    private readonly IntPtr _hIcon;

    public TrayController(ITrayActions actions)
    {
        _icon = DrawIcon(out _hIcon);

        var menu = new WF.ContextMenuStrip { ShowImageMargin = false };
        var miToggle = new WF.ToolStripMenuItem("Mostra overlay", null, (_, _) => actions.ToggleOverlay());
        var miDrag = new WF.ToolStripMenuItem("Sblocca posizione (trascina)", null, (_, _) => actions.ToggleDragMode());
        var miLayout = new WF.ToolStripMenuItem("Layout");
        foreach (var (text, layout) in new[]
                 {
                     ("Compatto verticale", HudLayout.Compact),
                     ("Barra orizzontale", HudLayout.Horizontal),
                     ("Dettagliato + grafico", HudLayout.Detailed),
                     ("Dashboard grafica (widget)", HudLayout.Dashboard),
                 })
        {
            miLayout.DropDownItems.Add(new WF.ToolStripMenuItem(text, null, (_, _) => actions.SetLayout(layout)) { Tag = layout });
        }

        menu.Items.Add(miToggle);
        menu.Items.Add(miDrag);
        menu.Items.Add(miLayout);
        menu.Items.Add(new WF.ToolStripMenuItem("Azzera statistiche FPS", null, (_, _) => actions.ResetFrameStats()));
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add(new WF.ToolStripMenuItem("Impostazioni…", null, (_, _) => actions.OpenSettings()) { Font = new SD.Font(menu.Font, SD.FontStyle.Bold) });
        menu.Items.Add(new WF.ToolStripMenuItem("Curve ventole…", null, (_, _) => actions.OpenFanCurves()));
        menu.Items.Add(new WF.ToolStripMenuItem("Apri config.json", null, (_, _) => actions.OpenConfigFile()));
        menu.Items.Add(new WF.ToolStripMenuItem("Apri cartella log / sensori", null, (_, _) => actions.OpenLogFolder()));
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add(new WF.ToolStripMenuItem("Esci", null, (_, _) => actions.Quit()));

        // Stato dei check aggiornato all'apertura del menu.
        menu.Opening += (_, _) =>
        {
            miToggle.Checked = actions.IsOverlayVisible;
            miDrag.Checked = actions.IsDragMode;
            foreach (WF.ToolStripMenuItem item in miLayout.DropDownItems)
                item.Checked = item.Tag is HudLayout l && l == actions.CurrentLayout;
        };

        _notifyIcon = new WF.NotifyIcon
        {
            Icon = _icon,
            Text = "Telemetra HUD",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WF.MouseButtons.Left) actions.OpenSettings();
        };
    }

    public void Notify(string title, string text, bool warning = false) =>
        _notifyIcon.ShowBalloonTip(5000, title, text, warning ? WF.ToolTipIcon.Warning : WF.ToolTipIcon.Info);

    /// <summary>Icona 32x32: cerchio scuro con una "traccia" stile frametime.</summary>
    private static SD.Icon DrawIcon(out IntPtr hIcon)
    {
        using var bmp = new SD.Bitmap(32, 32, SD.Imaging.PixelFormat.Format32bppArgb);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(SD.Color.Transparent);
            using var bg = new SD.SolidBrush(SD.Color.FromArgb(255, 14, 17, 22));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var ring = new SD.Pen(SD.Color.FromArgb(255, 45, 51, 59), 1.5f);
            g.DrawEllipse(ring, 1, 1, 30, 30);
            using var pen = new SD.Pen(SD.Color.FromArgb(255, 88, 166, 255), 2.6f)
            {
                LineJoin = SD.Drawing2D.LineJoin.Round,
                StartCap = SD.Drawing2D.LineCap.Round,
                EndCap = SD.Drawing2D.LineCap.Round,
            };
            g.DrawLines(pen, new SD.PointF[] { new(6, 18), new(11, 18), new(14, 9), new(18, 24), new(21, 14), new(26, 14) });
        }
        hIcon = bmp.GetHicon();
        return SD.Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _icon.Dispose();
        Win32.DestroyIcon(_hIcon);
    }
}
