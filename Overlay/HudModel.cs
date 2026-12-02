namespace Telemetra.Overlay;

public enum HudTone { Normal, Dim, Accent, Good, Warn, Crit }

public enum HudRowKind
{
    /// <summary>Etichetta + celle di testo (+ barra sottile opzionale).</summary>
    Text,
    /// <summary>Grafico frametime (Series = frametime in ms).</summary>
    Graph,
    /// <summary>Mini istogramma per-core (Series = carico 0-100).</summary>
    CoreBars,
}

public readonly record struct HudCell(string Text, HudTone Tone);

/// <summary>
/// Una riga dell'HUD, indipendente da WPF. Il builder produce righe a ogni tick;
/// il renderer riusa i controlli esistenti finché la "forma" (Signature) non cambia.
/// </summary>
public sealed class HudRow
{
    public HudRow(string label, HudRowKind kind = HudRowKind.Text)
    {
        Label = label;
        Kind = kind;
    }

    public string Label { get; }
    public HudRowKind Kind { get; }
    public HudTone LabelTone { get; set; } = HudTone.Accent;
    public List<HudCell> Cells { get; } = new(6);

    /// <summary>Riempimento barra 0..1 (null = nessuna barra).</summary>
    public double? Bar { get; set; }
    public HudTone BarTone { get; set; } = HudTone.Accent;

    public double[]? Series { get; set; }

    public HudRow Add(string text, HudTone tone = HudTone.Normal)
    {
        Cells.Add(new HudCell(text, tone));
        return this;
    }

    /// <summary>Struttura della riga: se cambia, il renderer ricostruisce i controlli.</summary>
    public string Signature => $"{(int)Kind}.{Cells.Count}.{(Bar.HasValue ? 1 : 0)}.{(Label.Length == 0 ? 0 : 1)}";
}
