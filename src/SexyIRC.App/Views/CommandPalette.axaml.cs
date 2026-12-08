using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Views;

/// <summary>
/// The Ctrl+K overlay: a query field over the entries of <see cref="Source"/>. ↑↓ move, Enter (or a click) runs the
/// selected entry and closes, Esc closes.
/// </summary>
public partial class CommandPalette : UserControl
{
    private const double RowHeight = 30;

    private IReadOnlyList<PaletteItem> _items = [];
    private int _selected;

    public CommandPalette()
    {
        InitializeComponent();
        Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        Query.TextChanged += (_, _) => Refresh();
    }

    /// <summary>The entries for a query (<see cref="PaletteSearch.Search"/>).</summary>
    public Func<string, IReadOnlyList<PaletteItem>>? Source { get; set; }

    /// <summary>Raised when the palette closes (Esc, Ctrl+K, or after running an entry).</summary>
    public event EventHandler? Dismissed;

    public bool IsOpen => IsVisible;

    public IReadOnlyList<PaletteItem> Items => _items;

    public int SelectedIndex => _selected;

    public void Open()
    {
        IsVisible = true;
        Query.Text = "";
        Refresh();
        Query.Focus();
        // The first Focus can be lost while the overlay is being laid out.
        Dispatcher.UIThread.Post(() => Query.Focus(), DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Types <paramref name="text"/> as the query (tests and captures).</summary>
    public void SetQuery(string text) => Query.Text = text;

    /// <summary>Moves the selection by <paramref name="delta"/>, wrapping around.</summary>
    public void Move(int delta)
    {
        if (_items.Count == 0) return;
        _selected = ((_selected + delta) % _items.Count + _items.Count) % _items.Count;
        Render();
        Scroll.Offset = new Vector(0, Math.Clamp(Scroll.Offset.Y, (_selected + 1) * RowHeight - Scroll.MaxHeight, _selected * RowHeight));
    }

    /// <summary>Closes and runs the selected entry.</summary>
    public void RunSelected()
    {
        if (_selected < 0 || _selected >= _items.Count) return;
        var item = _items[_selected];
        Close();
        try
        {
            item.Run();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Paleta", ex);
        }
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None && e.Key != Key.Enter) return;
        switch (e.Key)
        {
            case Key.Up:
                Move(-1);
                break;
            case Key.Down:
                Move(+1);
                break;
            case Key.Enter:
                RunSelected();
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Refresh()
    {
        if (!IsVisible) return;
        try
        {
            _items = Source?.Invoke(Query.Text ?? "") ?? [];
        }
        catch (Exception ex)
        {
            CrashLog.Write("Paleta", ex);
            _items = [];
        }
        _selected = 0;
        Scroll.Offset = default;
        Render();
    }

    private void Render()
    {
        Rows.Children.Clear();
        if (_items.Count == 0)
        {
            Rows.Children.Add(new Border
            {
                Height = RowHeight,
                Padding = new Thickness(14, 0),
                Child = Res.Text("sin resultados", "MutedBrush", 12),
            });
            return;
        }
        for (int i = 0; i < _items.Count; i++) Rows.Children.Add(Row(_items[i], i, i == _selected));
    }

    private Border Row(PaletteItem item, int index, bool selected)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("74,10,*,10,Auto") };

        var kind = Res.Text(UiText.PaletteKind(item.Kind), "MutedBrush", 11);
        grid.Children.Add(kind);

        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Fg(selected ? "PaletteSelectedTextBrush" : "TextSoftBrush");
        label.Inlines!.Add(new Run(item.Label));
        var detail = UiText.PaletteDetail(item);
        if (detail.Length > 0) label.Inlines.Add(new Run("  " + detail) { FontSize = 12 }.Fg(label, "MutedBrush"));
        Grid.SetColumn(label, 2);
        grid.Children.Add(label);

        Control right = item.Kind == PaletteKind.Theme && Color.TryParse(item.Detail, out var swatch)
            ? new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(swatch), VerticalAlignment = VerticalAlignment.Center }
            : Res.Text(item.Shortcut, "MutedBrush", 11);
        Grid.SetColumn(right, 4);
        grid.Children.Add(right);

        var row = new Border
        {
            Height = RowHeight,
            Padding = new Thickness(14, 0),
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (selected) Res.Bind(row, Border.BackgroundProperty, "ActiveRowBrush");
        else row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _selected = index;
            RunSelected();
        };
        return row;
    }
}
