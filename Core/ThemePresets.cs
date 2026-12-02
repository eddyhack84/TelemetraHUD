namespace Telemetra.Core;

/// <summary>Temi di colore pronti. Applicarne uno sostituisce solo i colori (non font, opacità o dimensioni).</summary>
public static class ThemePresets
{
    public sealed record Preset(string Name, string Background, string Border, string Text, string Dim, string Accent,
                                string Good, string Warn, string Crit, string Graph, string Cpu, string Gpu, string Fan, string Card);

    public static readonly IReadOnlyList<Preset> All = new[]
    {
        new Preset("Notte (predefinito)", "#0E1116", "#2D333B", "#E6EDF3", "#8B949E", "#58A6FF",
                   "#3FB950", "#D29922", "#F85149", "#7EE787", "#58A6FF", "#7EE787", "#58A6FF", "#E6EDF3"),
        new Preset("ROG rosso", "#0B0B0D", "#3A1418", "#F2F2F2", "#9A9AA0", "#FF2E3D",
                   "#40C463", "#FFB020", "#FF2E3D", "#FF6B76", "#FF2E3D", "#FF8A3D", "#FF2E3D", "#FFFFFF"),
        new Preset("Cyber neon", "#0A0614", "#3B1F5C", "#F0E9FF", "#9C8DB8", "#00E5FF",
                   "#39FF88", "#FFD23F", "#FF3D7F", "#FF3DF5", "#00E5FF", "#FF3DF5", "#00E5FF", "#C9B8FF"),
        new Preset("Matrix verde", "#020A04", "#0F3318", "#C8FFD4", "#5E8F69", "#39FF6A",
                   "#39FF6A", "#E3F24A", "#FF5A4A", "#39FF6A", "#39FF6A", "#A8FF3E", "#39FF6A", "#39FF6A"),
        new Preset("Ambra", "#100B04", "#3A2A10", "#FFEBC7", "#A88F66", "#FFB000",
                   "#9BD35A", "#FFB000", "#FF5533", "#FFD27A", "#FFB000", "#FF7A1A", "#FFB000", "#FFE2A8"),
        new Preset("Ghiaccio", "#08121A", "#1F3A4D", "#EAF6FF", "#8AA4B8", "#7FDBFF",
                   "#5CE1B5", "#FFD166", "#FF6B6B", "#B5E8FF", "#7FDBFF", "#C3A6FF", "#7FDBFF", "#EAF6FF"),
        new Preset("Chiaro", "#F6F8FA", "#D0D7DE", "#1F2328", "#57606A", "#0969DA",
                   "#1A7F37", "#9A6700", "#CF222E", "#1A7F37", "#0969DA", "#8250DF", "#0969DA", "#1F2328"),
        new Preset("Monocromatico", "#0C0C0C", "#333333", "#F0F0F0", "#8C8C8C", "#FFFFFF",
                   "#D0D0D0", "#B0B0B0", "#FFFFFF", "#BDBDBD", "#FFFFFF", "#9E9E9E", "#E0E0E0", "#FFFFFF"),
    };

    public static void Apply(Preset p, ThemeSettings t)
    {
        t.Background = p.Background; t.Border = p.Border; t.Text = p.Text; t.Dim = p.Dim; t.Accent = p.Accent;
        t.Good = p.Good; t.Warn = p.Warn; t.Crit = p.Crit; t.Graph = p.Graph;
        t.Cpu = p.Cpu; t.Gpu = p.Gpu; t.Fan = p.Fan; t.Card = p.Card;
    }
}
