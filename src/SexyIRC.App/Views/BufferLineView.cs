using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Views;

/// <summary>
/// One buffer line on the 44 | 84 | 14 | * grid (8 px gaps): time, right-aligned nick (or event arrow), "│", text.
/// Built in code because thousands of them are recycled while scrolling. Ctrl+F matches in the text are highlighted
/// from the inherited <see cref="HighlightProperty"/>, and the selected text from <see cref="SelectionProperty"/> (the
/// selection wins over a match). The link under the pointer (<see cref="HoverLink"/>) is underlined.
/// </summary>
public sealed class BufferLineView : Border
{
    /// <summary>The search to highlight, set on the list that hosts the lines (inherited down to each line).</summary>
    public static readonly AttachedProperty<SearchHighlight?> HighlightProperty =
        AvaloniaProperty.RegisterAttached<BufferLineView, Control, SearchHighlight?>("Highlight", inherits: true);

    public static void SetHighlight(Control c, SearchHighlight? value) => c.SetValue(HighlightProperty, value);

    public static SearchHighlight? GetHighlight(Control c) => c.GetValue(HighlightProperty);

    /// <summary>The text selection of the buffer, set on the list that hosts the lines (inherited like <see cref="HighlightProperty"/>).</summary>
    public static readonly AttachedProperty<BufferSelection?> SelectionProperty =
        AvaloniaProperty.RegisterAttached<BufferLineView, Control, BufferSelection?>("Selection", inherits: true);

    public static void SetSelection(Control c, BufferSelection? value) => c.SetValue(SelectionProperty, value);

    public static BufferSelection? GetSelection(Control c) => c.GetValue(SelectionProperty);

    /// <summary>The network casemapping used to fold nicks for colours (inherited like <see cref="HighlightProperty"/>).</summary>
    public static readonly AttachedProperty<CaseMapping> CaseMappingProperty =
        AvaloniaProperty.RegisterAttached<BufferLineView, Control, CaseMapping>("CaseMapping", CaseMapping.Rfc1459, inherits: true);

    public static void SetCaseMapping(Control c, CaseMapping value) => c.SetValue(CaseMappingProperty, value);

    public static CaseMapping GetCaseMapping(Control c) => c.GetValue(CaseMappingProperty);

    /// <summary>Whether mIRC colours and styles are drawn (set on the list, inherited down to each line).</summary>
    public static readonly AttachedProperty<bool> ShowFormattingProperty =
        AvaloniaProperty.RegisterAttached<BufferLineView, Control, bool>("ShowFormatting", true, inherits: true);

    public static void SetShowFormatting(Control c, bool value) => c.SetValue(ShowFormattingProperty, value);

    public static bool GetShowFormatting(Control c) => c.GetValue(ShowFormattingProperty);

    private readonly TextBlock _time = Cell(HorizontalAlignment.Left);
    private readonly TextBlock _nick = Cell(HorizontalAlignment.Right);
    private readonly TextBlock _bar = Cell(HorizontalAlignment.Left);
    private readonly TextBlock _text = Cell(HorizontalAlignment.Left);
    private IDisposable? _nickBrush;
    private IDisposable? _textBrush;
    private IDisposable? _background;
    private readonly List<IDisposable> _runBrushes = [];
    private BufferLine? _line;
    private (int Start, int Length)? _selected;
    private LinkSpan? _hover;

    private readonly Grid _grid = new() { ColumnDefinitions = new ColumnDefinitions("44,8,84,8,14,8,*") };

    public BufferLineView()
    {
        Padding = new Thickness(18, 1);
        Child = _grid;
        _nick.TextTrimming = TextTrimming.CharacterEllipsis;
        _text.TextWrapping = TextWrapping.Wrap;
        _bar.Text = "│";
        _time.Fg("MutedBrush");
        _bar.Fg("GridDecorBrush");
        Add(_time, 0);
        Add(_nick, 2);
        Add(_bar, 4);
        Add(_text, 6);
    }

    /// <summary>Number of highlighted matches drawn in the text (tests).</summary>
    public int HighlightedRuns { get; private set; }

    /// <summary>Number of mIRC styled runs drawn in the text (tests).</summary>
    public int FormattedRuns { get; private set; }

    /// <summary>The line shown, null before a line row is set.</summary>
    public BufferLine? Line => _line;

    /// <summary>The URLs, channels and action of the line shown, over its text column.</summary>
    public IReadOnlyList<LinkSpan> Links { get; private set; } = [];

    /// <summary>The link drawn underlined (the one under the pointer); null for none.</summary>
    public LinkSpan? HoverLink
    {
        get => _hover;
        set
        {
            if (_hover == value) return;
            _hover = value;
            if (_line is { } l) ShowText(l);
        }
    }

    /// <summary>The link under <paramref name="pointInThisView"/>, only when the pointer is over one of its characters.</summary>
    public LinkSpan? LinkAt(Point pointInThisView)
    {
        if (Links.Count == 0 || this.TranslatePoint(pointInThisView, _text) is not { } p) return null;
        var hit = _text.TextLayout.HitTestPoint(p);
        return hit.IsInside ? LinkFinder.At(Links, hit.CharacterHit.FirstCharacterIndex) : null;
    }

    /// <summary>The centre of character <paramref name="index"/> of the text column, in this view (null when it is not shown).</summary>
    internal Point? PointOfChar(int index)
    {
        if (_line is not { } l || index < 0 || index >= BufferRows.TextColumn(l).Length) return null;
        var r = _text.TextLayout.HitTestTextPosition(index);
        return _text.TranslatePoint(r.Center, this);
    }

    /// <summary>
    /// The character of the text column under <paramref name="pointInThisView"/>: 0 left of the text column, the length
    /// of the text past its end.
    /// </summary>
    public int CharIndexAt(Point pointInThisView)
    {
        int length = _line is { } l ? BufferRows.TextColumn(l).Length : 0;
        if (this.TranslatePoint(pointInThisView, _text) is not { } p || p.X < 0) return 0;
        var hit = _text.TextLayout.HitTestPoint(p).CharacterHit;
        return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, length);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == HighlightProperty || change.Property == ShowFormattingProperty) && _line is { } l) ShowText(l);
        else if (change.Property == SelectionProperty && _line is { } s)
        {
            // Every visible line hears of each new selection: redraw only the lines whose selected part changed.
            if (Selected(change.GetNewValue<BufferSelection?>(), s) != _selected) ShowText(s);
        }
        else if (change.Property == CaseMappingProperty && _line is { } m) Show(m);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is LineRow { Line: var line }) Show(line);
    }

    private void Show(BufferLine l)
    {
        bool isEvent = BufferRows.IsEvent(l);
        _time.Text = UiText.Clock(l.Time.ToLocalTime());
        _nick.Text = BufferRows.NickColumn(l);
        if (!ReferenceEquals(_line, l)) _hover = null;      // a recycled view shows another line
        _line = l;
        Links = LinkFinder.ForLine(l);
        ShowText(l);
        _nick.FontWeight = isEvent ? FontWeight.Normal : FontWeight.Medium;

        _nickBrush?.Dispose();
        _nickBrush = null;
        if (isEvent)
            _nickBrush = Res.Bind(_nick, TextBlock.ForegroundProperty, l.Kind == LineKind.Join ? "AccentBrush" : "MutedBrush");
        else if (l.IsSelf || l.IsMention)
            _nickBrush = Res.Bind(_nick, TextBlock.ForegroundProperty, "AccentBrush");
        else
            _nick.Foreground = Res.Hex(NickColors.For(l.Nick, GetValue(CaseMappingProperty)));

        _textBrush?.Dispose();
        _textBrush = Res.Bind(_text, TextBlock.ForegroundProperty,
            isEvent ? "MutedBrush" : l.IsHistory || l.FromLog ? "TextSoftBrush" : "TextStrongBrush");

        _background?.Dispose();
        _background = null;
        if (l.IsMention) _background = Res.Bind(this, BackgroundProperty, "ActiveRowBrush");
        else Background = null;
    }

    private void ShowText(BufferLine l)
    {
        var text = BufferRows.TextColumn(l);
        var h = GetValue(HighlightProperty);
        var ranges = h is null ? [] : BufferSearch.Ranges(text, h.Term);
        _selected = Selected(GetValue(SelectionProperty), l);
        foreach (var d in _runBrushes) d.Dispose();
        _runBrushes.Clear();
        _text.Inlines?.Clear();
        HighlightedRuns = ranges.Count;
        // Mono-only runs have no visible effect (the font is monospace), so they never split the text.
        var spans = GetValue(ShowFormattingProperty)
            ? BufferRows.TextSpans(l).Where(s => s.Style with { Mono = false } != default).ToList()
            : [];
        FormattedRuns = spans.Count;
        var hover = _hover is { } hl && hl.Start + hl.Length <= text.Length ? hl : null;
        if (ranges.Count == 0 && _selected is null && spans.Count == 0 && hover is null)
        {
            _text.Text = text;
            return;
        }

        // Cut the text at every match, selection, style and hovered link edge; each piece is plain, styled, a match or
        // selected, and may be underlined as the hovered link.
        var cuts = new SortedSet<int> { 0, text.Length };
        foreach (var (start, length) in ranges) { cuts.Add(start); cuts.Add(start + length); }
        if (_selected is { } r) { cuts.Add(r.Start); cuts.Add(r.Start + r.Length); }
        foreach (var s in spans) { cuts.Add(s.Start); cuts.Add(s.Start + s.Length); }
        if (hover is not null) { cuts.Add(hover.Start); cuts.Add(hover.Start + hover.Length); }

        _text.Text = null;
        bool current = ReferenceEquals(h?.Current, l);
        int pos = -1;
        foreach (int cut in cuts)
        {
            if (pos >= 0 && cut > pos) _text.Inlines!.Add(Piece(text[pos..cut], pos, ranges, current, spans, hover));
            pos = cut;
        }
    }

    private static (int Start, int Length)? Selected(BufferSelection? selection, BufferLine l) =>
        selection?.RangeOf(l) is { Length: > 0 } r ? r : null;

    private Run Piece(string piece, int at, List<(int Start, int Length)> ranges, bool current, List<MircSpan> spans, LinkSpan? hover)
    {
        var run = new Run(piece);
        bool underline = hover is not null && at >= hover.Start && at < hover.Start + hover.Length;
        bool strike = false;
        if (spans.Find(s => at >= s.Start && at < s.Start + s.Length) is { Style: var st })
        {
            if (st.Bold) run.FontWeight = FontWeight.SemiBold;
            if (st.Italic) run.FontStyle = FontStyle.Italic;
            underline |= st.Underline;
            strike = st.Strike;
            var (fg, bg) = MircColors.Resolve(st);
            if (fg is not null) run.Foreground = Res.Hex(fg);
            if (bg is not null) run.Background = Res.Hex(bg);
        }
        if (underline || strike)
        {
            var decorations = new TextDecorationCollection();
            if (underline) decorations.AddRange(TextDecorations.Underline);
            if (strike) decorations.AddRange(TextDecorations.Strikethrough);
            run.TextDecorations = decorations;
        }
        if (_selected is { } s && at >= s.Start && at < s.Start + s.Length)
            _runBrushes.Add(run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("SelectionBrush")));
        else if (ranges.Exists(m => at >= m.Start && at < m.Start + m.Length))
        {
            _runBrushes.Add(run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable(current ? "AccentBrush" : "SearchMatchBrush")));
            _runBrushes.Add(run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable(current ? "OnAccentBrush" : "TextStrongBrush")));
        }
        return run;
    }

    private void Add(Control c, int column)
    {
        Grid.SetColumn(c, column);
        _grid.Children.Add(c);
    }

    private static TextBlock Cell(HorizontalAlignment align) => new()
    {
        HorizontalAlignment = align,
        VerticalAlignment = VerticalAlignment.Top,
        LineHeight = 22,
    };
}

/// <summary>A Ctrl+F search: the term, and the line of the selected match (drawn in the accent colour).</summary>
public sealed record SearchHighlight(string Term, BufferLine? Current)
{
    public bool Equals(SearchHighlight? other) =>
        other is not null && Term == other.Term && ReferenceEquals(Current, other.Current);

    public override int GetHashCode() => HashCode.Combine(Term, Current is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Current));
}
