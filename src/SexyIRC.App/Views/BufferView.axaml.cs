using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.App.Views;

/// <summary>
/// The active buffer: header (name, topic, buttons) and its lines, with the bouncer history separators. Follows the
/// end of the buffer unless the user scrolled up. Ctrl+F opens the search bar, which highlights and jumps between the
/// lines that match. Dragging over the lines selects text (double click a word, triple click a line), copied with
/// ⌘C / Ctrl+C or the "copiar" menu. A click on a link (without dragging) raises <see cref="LinkActivated"/>; the
/// link under the pointer is underlined, and "copiar enlace" copies the one right clicked.
/// </summary>
public partial class BufferView : UserControl
{
    private const double BottomSlack = 4;
    // How far a drag past the top or bottom edge scrolls the lines per pointer move.
    private const double DragScroll = 22;
    // One instance for every hover over a link (a Cursor holds a platform handle).
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    private readonly HistoryInfo _info = new();
    // Buffers whose read history the user unfolded again with [mostrar].
    private readonly HashSet<Buffer> _historyShown = new(ReferenceEqualityComparer.Instance);
    private ObservableCollection<BufferRow> _rows = [];
    private SessionManager? _sessions;
    private Buffer? _buffer;
    private ScrollViewer? _scroll;
    private bool _followEnd = true;
    private bool _refreshQueued;
    private bool _hideJoinParts;
    private List<int> _matches = [];
    private int _match = -1;
    private BufferLine? _matchLine;
    // The rows as last built (what a selection is made on), and the selection being shown.
    private IReadOnlyList<BufferRow> _built = [];
    private BufferSelection? _selection;
    private bool _dragging;
    // The last left press (where, on which link, how many clicks), the line view whose link is underlined, and the
    // link the context menu was opened on.
    private (Point At, LinkSpan? Link, int Clicks)? _press;
    private BufferLineView? _hoverView;
    private (BufferLine Line, LinkSpan Link)? _menuLink;

    public BufferView()
    {
        InitializeComponent();
        NicksKey.Text = UiText.NicksKey();
        ToolTip.SetTip(NicksButton, $"Mostrar u ocultar la lista de nicks ({UiText.NicksKey()})");
        Header.SizeChanged += OnHeaderSized;
        LinesList.ItemsSource = _rows;
        LinesList.TemplateApplied += (_, e) =>
        {
            _scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
            if (_scroll is not null) _scroll.ScrollChanged += OnScrollChanged;
        };
        LinesList.AddHandler(Button.ClickEvent, OnLinkClick);
        LinesList.AddHandler(PointerPressedEvent, OnLinesPressed, RoutingStrategies.Tunnel);
        LinesList.AddHandler(PointerMovedEvent, OnLinesMoved, RoutingStrategies.Tunnel);
        LinesList.AddHandler(PointerReleasedEvent, OnLinesReleased, RoutingStrategies.Tunnel);
        LinesList.PointerExited += (_, _) => SetHover(null, null);
        var copy = new MenuItem { Header = "copiar" };
        copy.Click += (_, _) => _ = CopySelectionAsync();
        var copyLink = new MenuItem { Header = "copiar enlace", IsVisible = false };
        copyLink.Click += (_, _) =>
        {
            if (_menuLink is var (line, link)) _ = CopyTextAsync(BufferRows.TextColumn(line).Substring(link.Start, link.Length));
        };
        var menu = new ContextMenu { ItemsSource = new[] { copy, copyLink } };
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = HasSelection;
            copyLink.IsVisible = _menuLink is { Link.Kind: not LinkKind.Action };   // [guardar red] is not a link to copy
        };
        LinesList.ContextMenu = menu;
        NicksButton.Click += (_, _) => NicksToggled?.Invoke(this, EventArgs.Empty);
        SearchButton.Click += (_, _) => OpenSearch();
        Search.TermChanged += (_, _) =>
        {
            _matchLine = null;
            UpdateMatches();
            MoveMatch(-1);
        };
        Search.MoveRequested += (_, delta) => MoveMatch(delta);
        Search.Dismissed += (_, _) => SearchClosed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? NicksToggled;

    /// <summary>A link of a line was clicked (the window opens the URL, the channel or runs the action).</summary>
    public event EventHandler<LinkActivation>? LinkActivated;

    /// <summary>The search bar closed (the window gives the focus back to the prompt).</summary>
    public event EventHandler? SearchClosed;

    /// <summary>Opens the Ctrl+F search bar (or focuses it again).</summary>
    public void OpenSearch() => Search.Open();

    /// <summary>Line rows that match the search, and the selected one (index into them, -1 for none).</summary>
    public IReadOnlyList<int> SearchMatches => _matches;

    public int SearchMatch => _match;

    /// <summary>Marks the "nicks" button as pressed while the nick list is shown.</summary>
    public bool NicksShown
    {
        set => NicksButton.Classes.Set("on", value);
    }

    public void Attach(SessionManager sessions)
    {
        _sessions = sessions;
        sessions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionManager.Active)) Show(sessions.Active);
        };
        Show(sessions.Active);
    }

    private void Show(Buffer? b)
    {
        if (_buffer is not null)
        {
            _buffer.Lines.CollectionChanged -= OnLinesChanged;
            _buffer.PropertyChanged -= OnBufferChanged;
        }
        _buffer = b;
        if (b is not null)
        {
            b.Lines.CollectionChanged += OnLinesChanged;
            b.PropertyChanged += OnBufferChanged;
        }

        BufferLineView.SetCaseMapping(LinesList, b?.CaseMapping ?? CaseMapping.Rfc1459);
        _built = b is null ? [] : BuildRows(b);
        _rows = new ObservableCollection<BufferRow>(_built);
        LinesList.ItemsSource = _rows;
        _dragging = false;
        _press = null;
        _menuLink = null;
        SetHover(null, null);
        SetSelection(null);
        UpdateHeader();
        _followEnd = true;
        _matchLine = null;
        UpdateMatches();
        ScrollToEnd();
    }

    private List<BufferRow> BuildRows(Buffer b)
    {
        _info.Update(b.HistoryCount, b.HistorySince?.ToLocalTime());
        bool collapsed = b.HistoryCollapsed && !_historyShown.Contains(b);
        IReadOnlyList<BufferLine> lines = _hideJoinParts && b.Kind == BufferKind.Channel ? JoinPartFilter.Apply(b.Lines) : b.Lines;
        RefreshCount++;
        return BufferRows.Build(lines, b.HistoryCount, collapsed, _info);
    }

    /// <summary>How many times the rows were built (a burst of lines is one rebuild).</summary>
    public int RefreshCount { get; private set; }

    /// <summary>"ocultar entradas y salidas": hides the joins, parts, quits and nick changes of the quiet (see <see cref="JoinPartFilter"/>).</summary>
    public bool HideJoinParts
    {
        get => _hideJoinParts;
        set
        {
            if (_hideJoinParts == value) return;
            _hideJoinParts = value;
            QueueRefresh();
        }
    }

    /// <summary>Scrolls the lines one page up (<paramref name="direction"/> &lt; 0) or down; at the bottom they follow new lines again.</summary>
    public void ScrollPage(int direction)
    {
        if (_scroll is null || direction == 0) return;
        double page = Math.Max(DragScroll, _scroll.Viewport.Height - DragScroll);
        double max = Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height);
        double y = Math.Clamp(_scroll.Offset.Y + Math.Sign(direction) * page, 0, max);
        _scroll.Offset = _scroll.Offset.WithY(y);
        _followEnd = y >= max - BottomSlack;
    }

    /// <summary>Jumps to the newest line and follows new lines again.</summary>
    public void ScrollToBottom()
    {
        _followEnd = true;
        ScrollToEnd();
    }

    /// <summary>True while the view follows the newest line (not scrolled up).</summary>
    public bool FollowsEnd => _followEnd;

    // Below this header width the buttons drop their key hints (they stay in the tooltips), so they are never cut.
    private const double CompactHeaderWidth = 600;

    private void OnHeaderSized(object? sender, SizeChangedEventArgs e)
    {
        bool full = e.NewSize.Width >= CompactHeaderWidth;
        SearchKeyHint.IsVisible = full;
        NicksKeyHint.IsVisible = full;
    }

    private void UpdateHeader()
    {
        var b = _buffer;
        TitleText.Text = b?.Name ?? "";
        TopicText.Text = b?.Kind == BufferKind.Channel ? b.Topic ?? "" : "";
        ModesText.Text = b?.Kind == BufferKind.Channel ? UiText.HeaderModes(b) : "";
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRefresh();

    private void OnBufferChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Buffer.Name) or nameof(Buffer.Topic) or nameof(Buffer.Modes) or nameof(Buffer.IsJoined):
                UpdateHeader();
                break;
            case nameof(Buffer.CaseMapping):
                BufferLineView.SetCaseMapping(LinesList, _buffer?.CaseMapping ?? CaseMapping.Rfc1459);
                break;
            case nameof(Buffer.HistoryCount) or nameof(Buffer.HistorySince) or nameof(Buffer.HistoryCollapsed):
                QueueRefresh();
                break;
        }
    }

    // Lines arrive in bursts (bouncer replay): one rebuild per dispatcher pass.
    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        _refreshQueued = false;
        if (_buffer is not { } b) return;
        var rows = BuildRows(b);
        if (!BufferRows.Sync(_rows, rows))
        {
            // A large change (switching history folding, a new replay): one reset instead of thousands of events.
            _rows = new ObservableCollection<BufferRow>(rows);
            LinesList.ItemsSource = _rows;
        }
        _built = rows;
        // Only a visible selection follows the new rows (a line it touched may be gone); the same rows keep it as is.
        if (_selection is { IsEmpty: false } sel && !sel.Rows.SequenceEqual(rows))
            SetSelection(new BufferSelection(rows, sel.Anchor, sel.Focus, sel.WholeLines));
        UpdateMatches();
        if (_followEnd) ScrollToEnd();
    }

    // ---- selection ----------------------------------------------------------

    /// <summary>Some text is selected.</summary>
    public bool HasSelection => _selection is { IsEmpty: false };

    /// <summary>What <see cref="CopySelectionAsync"/> puts on the clipboard ("" without a selection).</summary>
    public string SelectedText => _selection?.CopyText() ?? "";

    /// <summary>A click on <paramref name="line"/>: 1 sets the anchor there, 2 selects the word, 3 (or more) the whole line.</summary>
    public void SelectAt(BufferLine line, int charIndex, int clickCount)
    {
        if (clickCount >= 3)
        {
            SetSelection(new BufferSelection(_built, new(line, 0), new(line, 0), wholeLines: true));
            return;
        }
        if (clickCount == 2)
        {
            var (start, length) = BufferSelection.WordAt(BufferRows.TextColumn(line), charIndex);
            SetSelection(new BufferSelection(_built, new(line, start), new(line, start + length)));
            return;
        }
        SetSelection(new BufferSelection(_built, new(line, charIndex), new(line, charIndex)));
    }

    /// <summary>Puts the selected text on the clipboard; nothing without a selection.</summary>
    public Task CopySelectionAsync() => HasSelection ? CopyTextAsync(SelectedText) : Task.CompletedTask;

    private async Task CopyTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            CrashLog.Write("BufferView copy", ex);
        }
    }

    /// <summary>Draw mIRC colours and styles in the lines (off: plain text).</summary>
    public bool ShowFormatting
    {
        set => BufferLineView.SetShowFormatting(LinesList, value);
    }

    private void SetSelection(BufferSelection? selection)
    {
        _selection = selection;
        BufferLineView.SetSelection(LinesList, selection);
    }

    private void OnLinesPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(LinesList).Properties;
        var view = LineViewAt(e.Source as Visual);
        if (!props.IsLeftButtonPressed)
        {
            // A right press remembers the link under it for "copiar enlace".
            if (props.IsRightButtonPressed)
                _menuLink = view is { Line: { } l } && view.LinkAt(e.GetPosition(view)) is { } menuLink ? (l, menuLink) : null;
            return;
        }
        _press = null;
        _menuLink = null;
        if (view is not { Line: { } line }) return;
        var link = view.LinkAt(e.GetPosition(view));
        _press = (e.GetPosition(LinesList), link, e.ClickCount);
        // A double click on a link selects no word (its text is selected by dragging): it only sets the anchor.
        SelectAt(line, view.CharIndexAt(e.GetPosition(view)), link is not null && e.ClickCount >= 2 ? 1 : e.ClickCount);
        e.Pointer.Capture(LinesList);
        _dragging = true;
        e.Handled = true;
    }

    private void OnLinesMoved(object? sender, PointerEventArgs e)
    {
        if (_dragging && !e.GetCurrentPoint(LinesList).Properties.IsLeftButtonPressed) _dragging = false;
        if (!_dragging)
        {
            var under = LineViewAt(e.Source as Visual);
            SetHover(under, under?.LinkAt(e.GetPosition(under)));
            return;
        }
        if (_selection is not { } sel) return;
        var p = e.GetPosition(LinesList);
        BufferLineView? view;
        if (p.Y < 0 || p.Y > LinesList.Bounds.Height)
        {
            // Past an edge: scroll that way and extend to the first or last line on screen.
            bool up = p.Y < 0;
            if (_scroll is not null) _scroll.Offset = _scroll.Offset.WithY(Math.Max(0, _scroll.Offset.Y + (up ? -DragScroll : DragScroll)));
            var visible = LinesList.GetVisualDescendants().OfType<BufferLineView>()
                .Select(v => (View: v, Top: v.TranslatePoint(default, LinesList)?.Y))
                .Where(v => v.Top is { } top && top + v.View.Bounds.Height > 0 && top < LinesList.Bounds.Height)
                .OrderBy(v => v.Top)
                .Select(v => v.View)
                .ToList();
            view = up ? visible.FirstOrDefault() : visible.LastOrDefault();
        }
        else
            view = LineViewAt(LinesList.InputHitTest(p) as Visual);
        if (view?.Line is not { } line) return;
        var focus = new SelectionPoint(line, view.CharIndexAt(e.GetPosition(view)));
        SetSelection(new BufferSelection(_built, sel.Anchor, focus, sel.WholeLines));
        e.Handled = true;
    }

    private void OnLinesReleased(object? sender, PointerReleasedEventArgs e)
    {
        // A press and release on a link that moved at most LinkGesture.MaxTravel is a click on it, even if the pointer
        // crossed into the next character (that selection is dropped). Raised last: it may switch buffers.
        LinkSpan? clicked = null;
        if (e.InitialPressMouseButton == MouseButton.Left && _press is { Link: { } link } press)
        {
            _press = null;
            if (LinkGesture.IsClick(press.At, e.GetPosition(LinesList), press.Clicks)) clicked = link;
        }
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        if (clicked is not null && _buffer is { } b)
        {
            SetSelection(null);
            LinkActivated?.Invoke(this, new LinkActivation(b, clicked));
        }
    }

    /// <summary>Underlines <paramref name="link"/> in <paramref name="view"/> (and nothing elsewhere) and shows the hand over it.</summary>
    private void SetHover(BufferLineView? view, LinkSpan? link)
    {
        if (_hoverView is not null && !ReferenceEquals(_hoverView, view)) _hoverView.HoverLink = null;
        _hoverView = view;
        if (view is not null) view.HoverLink = link;
        LinesList.Cursor = link is null ? null : Hand;
    }

    /// <summary>The line under <paramref name="v"/>: its own line view, or the one in the list item (the gaps between cells).</summary>
    private static BufferLineView? LineViewAt(Visual? v) =>
        v?.FindAncestorOfType<BufferLineView>(includeSelf: true)
        ?? v?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.GetVisualDescendants().OfType<BufferLineView>().FirstOrDefault();

    // ---- Ctrl+F -------------------------------------------------------------

    /// <summary>Finds the matching rows again, keeping the selected match on the same line when it is still there.</summary>
    private void UpdateMatches()
    {
        _matches = BufferSearch.Matches(_rows, Search.Term);
        _match = _matchLine is null ? -1 : _matches.FindIndex(i => _rows[i] is LineRow r && ReferenceEquals(r.Line, _matchLine));
        if (_match < 0) _matchLine = null;
        ShowMatches();
    }

    private void MoveMatch(int delta)
    {
        _match = BufferSearch.Step(_match, _matches.Count, delta);
        _matchLine = _match >= 0 && _rows[_matches[_match]] is LineRow r ? r.Line : null;
        ShowMatches();
        if (_match < 0) return;
        _followEnd = false;
        try
        {
            LinesList.ScrollIntoView(_matches[_match]);
        }
        catch (Exception ex)
        {
            CrashLog.Write("BufferView search", ex);
        }
    }

    private void ShowMatches()
    {
        var term = Search.Term;
        BufferLineView.SetHighlight(LinesList, string.IsNullOrWhiteSpace(term) ? null : new SearchHighlight(term, _matchLine));
        Search.SetCount(_match, _matches.Count);
    }

    private void OnLinkClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Control c || _buffer is not { } b) return;
        var button = c as Button ?? c.FindLogicalAncestorOfType<Button>();
        switch (button?.Tag as string)
        {
            case "mark-read":
                _historyShown.Remove(b);
                b.MarkHistoryRead();
                break;
            case "show-history":
                _historyShown.Add(b);
                break;
            default:
                return;
        }
        e.Handled = true;
        Refresh();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scroll is null || e.OffsetDelta.Y == 0) return;
        _followEnd = _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - BottomSlack;
    }

    private void ScrollToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_followEnd || _rows.Count == 0) return;
            try
            {
                LinesList.ScrollIntoView(_rows.Count - 1);
                _scroll?.ScrollToEnd();
            }
            catch (Exception ex)
            {
                CrashLog.Write("BufferView scroll", ex);
            }
        }, DispatcherPriority.Background);
    }
}

/// <summary>A click on <paramref name="Link"/> in a line of <paramref name="Buffer"/>.</summary>
public sealed record LinkActivation(Buffer Buffer, LinkSpan Link);
