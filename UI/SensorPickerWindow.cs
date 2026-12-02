using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Telemetra.Overlay;
using Telemetra.Sensors;

namespace Telemetra.UI;

/// <summary>
/// Elenco di tutti i sensori rilevati da LibreHardwareMonitor, raggruppati per hardware,
/// con ricerca testuale, filtro per tipo e valori aggiornati in tempo reale.
/// L'utente spunta quelli da mostrare nell'overlay.
/// </summary>
public sealed class SensorPickerWindow : Window
{
    private static readonly Brush BgBrush = Hex("#15181D");
    private static readonly Brush CardBrush = Hex("#1D2128");
    private static readonly Brush FgBrush = Hex("#E6EDF3");
    private static readonly Brush SubBrush = Hex("#8B949E");
    private static readonly Brush LineBrush = Hex("#30363D");
    private static readonly Brush AccentBrush = Hex("#58A6FF");

    private readonly HardwareSensorHub _hub;
    private readonly HashSet<string> _selected;
    private readonly StackPanel _list = new() { Margin = new Thickness(16, 4, 16, 12) };
    private readonly TextBox _search;
    private readonly ComboBox _kind;
    private readonly TextBlock _count;
    private readonly Dictionary<string, TextBlock> _valueCells = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _refresh;
    private IReadOnlyList<SensorInfo> _catalog = Array.Empty<SensorInfo>();

    /// <summary>Sensori spuntati alla conferma (ordine del catalogo).</summary>
    public IReadOnlyList<SensorInfo> SelectedSensors { get; private set; } = Array.Empty<SensorInfo>();

    public SensorPickerWindow(HardwareSensorHub hub, IEnumerable<string> preselected)
    {
        _hub = hub;
        _selected = new HashSet<string>(preselected, StringComparer.OrdinalIgnoreCase);

        Title = "Scegli i sensori da mostrare";
        Width = 760;
        Height = 720;
        MinWidth = 520;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = BgBrush;
        Foreground = FgBrush;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        _search = new TextBox
        {
            Background = CardBrush,
            Foreground = FgBrush,
            CaretBrush = FgBrush,
            BorderBrush = LineBrush,
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 260,
            ToolTip = "Cerca per nome del sensore o dell'hardware (es. \"temp\", \"SSD\", \"fan\", \"P-Core\")",
        };
        _search.TextChanged += (_, _) => Rebuild();

        _kind = new ComboBox { MinWidth = 160, Margin = new Thickness(10, 0, 0, 0) };
        _kind.Items.Add("Tutti i tipi");
        foreach (var k in new[] { "Temperature", "Load", "Clock", "Power", "Voltage", "Fan", "Control", "Data", "SmallData", "Throughput", "Current", "Level", "Energy" })
            _kind.Items.Add(k);
        _kind.SelectedIndex = 0;
        _kind.SelectionChanged += (_, _) => Rebuild();

        _count = new TextBlock { Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 14, 16, 8) };
        top.Children.Add(new TextBlock { Text = "Cerca", Foreground = SubBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        top.Children.Add(_search);
        top.Children.Add(_kind);
        top.Children.Add(_count);

        var footer = new DockPanel { LastChildFill = false };
        var ok = Btn("Conferma", true, Confirm);
        var cancel = Btn("Annulla", false, () => { DialogResult = false; });
        var none = Btn("Deseleziona tutto", false, () => { _selected.Clear(); Rebuild(); });
        DockPanel.SetDock(ok, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(none, Dock.Left);
        footer.Children.Add(ok);
        footer.Children.Add(cancel);
        footer.Children.Add(none);
        var footerBorder = new Border
        {
            Background = CardBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = footer,
        };

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        dock.Children.Add(top);
        dock.Children.Add(footerBorder);
        dock.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;

        // Catalogo con valori freschi: subito quello disponibile, poi aggiornamento periodico dei soli valori.
        _hub.RequestCatalogRefresh();
        _catalog = _hub.Catalog;
        Rebuild();
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _refresh.Tick += (_, _) => RefreshValues();
        _refresh.Start();
        Closed += (_, _) => _refresh.Stop();
        Loaded += (_, _) => _search.Focus();
    }

    private void RefreshValues()
    {
        _hub.RequestCatalogRefresh();
        var fresh = _hub.Catalog;
        bool structureChanged = fresh.Count != _catalog.Count;
        _catalog = fresh;
        if (structureChanged) { Rebuild(); return; }
        foreach (var s in fresh)
            if (_valueCells.TryGetValue(s.Id, out var tb)) tb.Text = SensorUnits.Format(s.Value, s.Unit);
    }

    private void Rebuild()
    {
        _list.Children.Clear();
        _valueCells.Clear();
        string q = _search.Text.Trim();
        string? kind = _kind.SelectedIndex > 0 ? _kind.SelectedItem as string : null;

        var filtered = _catalog.Where(s =>
            (kind == null || s.Kind == kind) &&
            (q.Length == 0 ||
             s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.Hardware.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.Kind.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

        _count.Text = $"{filtered.Count} sensori · {_selected.Count} selezionati";

        if (_catalog.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "Sensori in caricamento… (riapri tra qualche secondo)", Foreground = SubBrush, Margin = new Thickness(0, 10, 0, 0) });
            return;
        }

        foreach (var group in filtered.GroupBy(s => s.Hardware))
        {
            _list.Children.Add(new TextBlock
            {
                Text = group.Key,
                Foreground = AccentBrush,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 14, 0, 4),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            foreach (var s in group)
            {
                var g = new Grid { Margin = new Thickness(6, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

                var cb = new CheckBox
                {
                    Content = s.Name,
                    IsChecked = _selected.Contains(s.Id),
                    Foreground = FgBrush,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = s.Id,
                };
                string id = s.Id;
                cb.Checked += (_, _) => { _selected.Add(id); UpdateCount(filtered.Count); };
                cb.Unchecked += (_, _) => { _selected.Remove(id); UpdateCount(filtered.Count); };

                var kindTb = new TextBlock { Text = s.Kind, Foreground = SubBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                var val = new TextBlock
                {
                    Text = SensorUnits.Format(s.Value, s.Unit),
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _valueCells[s.Id] = val;
                Grid.SetColumn(kindTb, 1);
                Grid.SetColumn(val, 2);
                g.Children.Add(cb);
                g.Children.Add(kindTb);
                g.Children.Add(val);
                _list.Children.Add(g);
            }
        }
    }

    private void UpdateCount(int shown) => _count.Text = $"{shown} sensori · {_selected.Count} selezionati";

    private void Confirm()
    {
        var byId = new Dictionary<string, (SensorInfo Info, int Order)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _catalog.Count; i++) byId.TryAdd(_catalog[i].Id, (_catalog[i], i));
        // I sensori già scelti ma non più presenti nel catalogo (hardware scollegato) restano selezionati.
        SelectedSensors = _selected
            .Select(id => byId.TryGetValue(id, out var e) ? e : (new SensorInfo(id, "", "", id, "", null), int.MaxValue))
            .OrderBy(e => e.Item2)
            .Select(e => e.Item1)
            .ToList();
        DialogResult = true;
    }

    private static Button Btn(string text, bool primary, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 90,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            IsDefault = primary,
            IsCancel = !primary && text == "Annulla",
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
