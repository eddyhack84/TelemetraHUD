using System.Windows.Media;
using Telemetra.Core;

namespace Telemetra.Overlay;

/// <summary>Pennelli congelati (Freeze) derivati dal tema: thread-safe e senza costo di change-tracking.</summary>
public sealed class HudPalette
{
    public required Brush Background { get; init; }
    public required Brush Border { get; init; }
    public required Brush Text { get; init; }
    public required Brush Dim { get; init; }
    public required Brush Accent { get; init; }
    public required Brush Good { get; init; }
    public required Brush Warn { get; init; }
    public required Brush Crit { get; init; }
    public required Brush Graph { get; init; }
    public required Brush Track { get; init; }
    public required Brush GridLine { get; init; }
    public required Brush Card { get; init; }
    public required Brush Cpu { get; init; }
    public required Brush Gpu { get; init; }
    public required Brush Fan { get; init; }
    public required FontFamily Font { get; init; }
    public required double FontSize { get; init; }

    public Brush Tone(HudTone tone) => tone switch
    {
        HudTone.Dim => Dim,
        HudTone.Accent => Accent,
        HudTone.Good => Good,
        HudTone.Warn => Warn,
        HudTone.Crit => Crit,
        _ => Text,
    };

    public static HudPalette From(ThemeSettings t) => new()
    {
        Background = Solid(t.Background, t.BackgroundOpacity),
        Border = Solid(t.Border, Math.Min(1.0, t.BackgroundOpacity + 0.2)),
        Text = Solid(t.Text),
        Dim = Solid(t.Dim),
        Accent = Solid(t.Accent),
        Good = Solid(t.Good),
        Warn = Solid(t.Warn),
        Crit = Solid(t.Crit),
        Graph = Solid(t.Graph),
        Track = Solid(t.Text, 0.12),
        GridLine = Solid(t.Text, 0.22),
        Card = Solid(t.Card, t.CardOpacity),
        Cpu = Solid(t.Cpu),
        Gpu = Solid(t.Gpu),
        Fan = Solid(t.Fan),
        Font = new FontFamily(t.FontFamily),
        FontSize = t.FontSize,
    };

    public static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            return ColorConverter.ConvertFromString(hex) is Color c ? c : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static SolidColorBrush Solid(string hex, double alpha = 1.0)
    {
        var c = ParseColor(hex, Colors.White);
        c.A = (byte)Math.Round(c.A * Math.Clamp(alpha, 0, 1));
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
