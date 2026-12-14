namespace SexyIRC.App.Model;

public enum BufferKind { Server, Channel, Query }

/// <summary>What clicking a bracketed part of a system line does.</summary>
public enum LineAction { None, SaveNetwork, DccAccept, DccReject, DccContinue, DccCancel, DccActive, SaveNick }

public enum LineKind { Message, Action, Notice, Join, Part, Quit, Nick, Topic, System, Kick, Mode }

/// <summary>
/// A line of a buffer. <see cref="Text"/> is always clean (log, copy, search); <see cref="Formatted"/> keeps the mIRC codes
/// for the screen, only when they differ. Only the app sets <see cref="Action"/>/<see cref="Action2"/> (the last one or two
/// "[…]" of a system line); <see cref="ActionId"/> says which DCC transfer they act on. A <see cref="NoLinks"/> line
/// quotes a stranger (a DCC file name) and gets no links at all.
/// </summary>
public sealed record BufferLine(
    DateTimeOffset Time,
    LineKind Kind,
    string Nick,
    string Text,
    bool IsSelf,
    bool IsHistory,
    bool IsMention,
    bool FromLog = false,
    bool NoLog = false,
    string? Formatted = null,
    LineAction Action = LineAction.None,
    LineAction Action2 = LineAction.None,
    int ActionId = 0,
    bool NoLinks = false);
