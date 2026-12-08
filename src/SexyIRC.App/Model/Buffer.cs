using System.Collections.ObjectModel;
using System.ComponentModel;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

/// <summary>UI-thread-only conversation buffer (server, channel or query).</summary>
public sealed class Buffer : INotifyPropertyChanged
{
    public const int MaxLines = 5000;

    private string _network;
    private string _name;
    private bool _isOpen;
    private static long s_unreadCounter;
    private int _unread;
    private long _firstUnreadOrder;
    private bool _hasMention;
    private string? _topic;
    private string? _modes;
    private bool _isJoined;
    private int _historyStart = -1;   // index in Lines of the latest history run, -1 if none
    private int _historyCount;
    private DateTimeOffset? _historySince;
    private bool _historyCollapsed;
    private CaseMapping _caseMapping = CaseMapping.Rfc1459;

    public Buffer(string network, string name, BufferKind kind)
    {
        _network = network;
        _name = name;
        Kind = kind;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a line was added (and the cap applied), on the UI thread.</summary>
    public event EventHandler<BufferLine>? LineAdded;

    public string Network { get => _network; private set => Set(ref _network, value); }
    public string Name { get => _name; private set => Set(ref _name, value); }
    public BufferKind Kind { get; }

    /// <summary>A DCC CHAT buffer: a query named "=nick" (never an IRC target, never logged).</summary>
    public bool IsDccChat => Kind == BufferKind.Query && Name.StartsWith('=');
    public ObservableCollection<BufferLine> Lines { get; } = [];

    public int Unread { get => _unread; private set => Set(ref _unread, value); }
    /// <summary>0 without unread lines; else a global increasing number given when <see cref="Unread"/> went from 0 to 1 (lower = older).</summary>
    public long FirstUnreadOrder { get => _firstUnreadOrder; private set => Set(ref _firstUnreadOrder, value); }
    public bool HasMention { get => _hasMention; private set => Set(ref _hasMention, value); }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!Set(ref _isOpen, value)) return;
            if (value)
            {
                Unread = 0;
                FirstUnreadOrder = 0;
                HasMention = false;
            }
        }
    }

    /// <summary>The network's CASEMAPPING (ISUPPORT), used to fold nicks for colours.</summary>
    public CaseMapping CaseMapping { get => _caseMapping; set => Set(ref _caseMapping, value); }

    /// <summary>Header text of the channel modes ("+lnt 50"); null while they are not known.</summary>
    public string? Modes { get => _modes; set => Set(ref _modes, value); }

    /// <summary>Channel only: we are in it. True with our own JOIN, false after our PART or KICK (and for a channel opened by /msg).</summary>
    public bool IsJoined { get => _isJoined; set => Set(ref _isJoined, value); }

    public string? Topic { get => _topic; set => Set(ref _topic, value); }
    public int HistoryCount { get => _historyCount; private set => Set(ref _historyCount, value); }
    public DateTimeOffset? HistorySince { get => _historySince; private set => Set(ref _historySince, value); }
    public bool HistoryCollapsed { get => _historyCollapsed; private set => Set(ref _historyCollapsed, value); }

    public void Add(BufferLine line)
    {
        // A history line extends the run only if it directly follows another history line.
        var continuesRun = line.IsHistory && _historyStart >= 0
                           && Lines.Count > 0 && Lines[^1].IsHistory;

        Lines.Add(line);

        if (line.IsHistory)
        {
            if (continuesRun)
                HistoryCount++;
            else
            {
                _historyStart = Lines.Count - 1;
                HistoryCount = 1;
                HistorySince = line.Time;
                HistoryCollapsed = false;
            }
        }

        if (!_isOpen && !line.FromLog && !line.IsSelf && line.Kind is LineKind.Message or LineKind.Action or LineKind.Notice)
        {
            if (Unread == 0) FirstUnreadOrder = Interlocked.Increment(ref s_unreadCounter);
            Unread++;
            if (line.IsMention) HasMention = true;
        }

        while (Lines.Count > MaxLines)
            DropOldest();

        LineAdded?.Invoke(this, line);
    }

    /// <summary>Empties the buffer on screen: lines, history run, unread count and mention mark.</summary>
    public void Clear()
    {
        Lines.Clear();
        _historyStart = -1;
        HistoryCount = 0;
        HistorySince = null;
        HistoryCollapsed = false;
        Unread = 0;
        FirstUnreadOrder = 0;
        HasMention = false;
    }

    /// <summary>The network was renamed: updates <see cref="Network"/>, and <see cref="Name"/> of a server buffer.</summary>
    internal void Rename(string network)
    {
        Network = network;
        if (Kind == BufferKind.Server) Name = network;
    }

    public void MarkHistoryRead()
    {
        HistoryCollapsed = true;
        Unread = 0;
        FirstUnreadOrder = 0;
    }

    private void DropOldest()
    {
        Lines.RemoveAt(0);
        if (_historyStart < 0) return;
        _historyStart--;
        if (_historyStart >= 0) return;
        // The oldest line of the run was dropped.
        if (HistoryCount > 0 && Lines.Count > 0 && Lines[0].IsHistory && HistoryCount > 1)
        {
            _historyStart = 0;
            HistoryCount--;
            HistorySince = Lines[0].Time;
        }
        else
        {
            _historyStart = -1;
            HistoryCount = 0;
            HistorySince = null;
        }
    }

    public static bool IsMention(string text, string myNick)
    {
        if (string.IsNullOrEmpty(myNick) || string.IsNullOrEmpty(text)) return false;
        var from = 0;
        while (from <= text.Length - myNick.Length)
        {
            var i = text.IndexOf(myNick, from, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            var end = i + myNick.Length;
            if ((i == 0 || !IsNickChar(text[i - 1])) && (end == text.Length || !IsNickChar(text[end])))
                return true;
            from = i + 1;
        }
        return false;
    }

    private static bool IsNickChar(char c)
        => char.IsAsciiLetterOrDigit(c) || c is '[' or ']' or '\\' or '`' or '_' or '^' or '{' or '|' or '}' or '-';

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
