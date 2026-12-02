using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Telemetra.Core;

namespace Telemetra.Overlay;

/// <summary>
/// Converte le <see cref="HudRow"/> in controlli WPF. I controlli vengono creati una volta e poi
/// solo aggiornati (Text / Foreground / dati grafici); si ricostruisce l'albero solo quando cambia
/// la struttura delle righe (layout, metriche attive, comparsa/scomparsa di un sensore).
/// </summary>
public sealed class HudRenderer
{
    private readonly StackPanel _host;
    private readonly List<RowView> _views = new();
    private HudPalette _palette;
    private HudLayout _layout;
    private string _signature = "";

    public HudRenderer(StackPanel host, HudPalette palette, HudLayout layout)
    {
        _host = host;
        _palette = palette;
        _layout = layout;
        Grid.SetIsSharedSizeScope(_host, true); // stessa larghezza colonna valori per tutte le righe
    }

    public void Configure(HudPalette palette, HudLayout layout)
    {
        _palette = palette;
        _layout = layout;
        _host.Orientation = layout == HudLayout.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _signature = ""; // forza la ricostruzione al prossimo Render
    }

    public void Render(IReadOnlyList<HudRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 10);
        foreach (var r in rows) sb.Append(r.Signature).Append('|');
        string signature = sb.ToString();

        if (signature != _signature)
        {
            Rebuild(rows);
            _signature = signature;
        }

        for (int i = 0; i < rows.Count; i++) _views[i].Update(rows[i]);
    }

    private void Rebuild(IReadOnlyList<HudRow> rows)
    {
        _host.Children.Clear();
        _views.Clear();
        bool horizontal = _layout == HudLayout.Horizontal;

        for (int i = 0; i < rows.Count; i++)
        {
            if (horizontal && i > 0)
            {
                _host.Children.Add(new TextBlock
                {
                    Text = "│",
                    FontFamily = _palette.Font,
                    FontSize = _palette.FontSize,
                    Foreground = _palette.GridLine,
                    Margin = new Thickness(_palette.FontSize * 0.5, 0, _palette.FontSize * 0.5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            var view = new RowView(rows[i], _palette, horizontal);
            _views.Add(view);
            _host.Children.Add(view.Root);
        }
    }

    /// <summary>Controlli di una singola riga.</summary>
    private sealed class RowView
    {
        private readonly HudPalette _p;
        private readonly TextBlock _label;
        private readonly List<TextBlock> _cells = new();
        private readonly SlimBar? _bar;
        private readonly FrametimeChart? _chart;
        private readonly CoreLoadBars? _coreBars;

        public FrameworkElement Root { get; }

        public RowView(HudRow row, HudPalette p, bool horizontal)
        {
            _p = p;
            double fs = p.FontSize;

            _label = MakeText(FontWeights.Bold);
            var cellsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < row.Cells.Count; i++)
            {
                var tb = MakeText(FontWeights.Normal);
                if (i < row.Cells.Count - 1) tb.Margin = new Thickness(0, 0, fs * 0.7, 0);
                _cells.Add(tb);
                cellsPanel.Children.Add(tb);
            }

            FrameworkElement? extra = null;
            switch (row.Kind)
            {
                case HudRowKind.Graph:
                    _chart = new FrametimeChart(p)
                    {
                        Height = horizontal ? fs * 1.3 : fs * 3.6,
                        MinWidth = horizontal ? fs * 7 : fs * 18,
                        Margin = horizontal ? new Thickness(fs * 0.5, 0, 0, 0) : new Thickness(0, 2, 0, 3),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    extra = _chart;
                    break;
                case HudRowKind.CoreBars:
                    _coreBars = new CoreLoadBars(p)
                    {
                        Height = horizontal ? fs * 1.2 : fs * 1.5,
                        MinWidth = horizontal ? fs * 6 : fs * 10,
                        Margin = horizontal ? new Thickness(fs * 0.5, 0, 0, 0) : new Thickness(0, 2, 0, 3),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    extra = _coreBars;
                    break;
                default:
                    if (row.Bar.HasValue && !horizontal)
                    {
                        _bar = new SlimBar { Height = 3, Margin = new Thickness(0, 1, 0, 3), SnapsToDevicePixels = true };
                        extra = _bar;
                    }
                    break;
            }

            bool hasLabel = row.Label.Length > 0;
            if (horizontal)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (hasLabel)
                {
                    _label.Margin = new Thickness(0, 0, fs * 0.45, 0);
                    sp.Children.Add(_label);
                }
                sp.Children.Add(cellsPanel);
                if (extra != null) sp.Children.Add(extra);
                Root = sp;
            }
            else
            {
                // Colonna 0: etichetta a larghezza fissa. Colonna 1: valori, larghezza condivisa fra righe.
                var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fs * 4.4) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "HudValues" });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                if (hasLabel)
                {
                    g.Children.Add(_label);
                    Grid.SetColumn(cellsPanel, 1);
                }
                else
                {
                    Grid.SetColumnSpan(cellsPanel, 2); // intestazione (nome GPU/CPU, processo)
                }
                g.Children.Add(cellsPanel);

                if (extra != null)
                {
                    Grid.SetRow(extra, 1);
                    if (_chart != null) Grid.SetColumnSpan(extra, 2);
                    else Grid.SetColumn(extra, 1);
                    g.Children.Add(extra);
                }
                Root = g;
            }

            Update(row);
        }

        public void Update(HudRow row)
        {
            if (_label.Text != row.Label) _label.Text = row.Label;
            _label.Foreground = _p.Tone(row.LabelTone);

            int n = Math.Min(_cells.Count, row.Cells.Count);
            for (int i = 0; i < n; i++)
            {
                var cell = row.Cells[i];
                var tb = _cells[i];
                if (tb.Text != cell.Text) tb.Text = cell.Text;
                tb.Foreground = _p.Tone(cell.Tone);
            }

            _bar?.Set(row.Bar ?? 0, _p.Tone(row.BarTone), _p.Track);
            _chart?.SetData(row.Series);
            _coreBars?.SetData(row.Series);
        }

        private TextBlock MakeText(FontWeight weight) => new()
        {
            FontFamily = _p.Font,
            FontSize = _p.FontSize,
            FontWeight = weight,
            Foreground = _p.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
