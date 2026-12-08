namespace SexyIRC.Core.Irc;

/// <summary>A user present in a channel, with the highest membership prefix observed.</summary>
public sealed class IrcUser
{
    public required string Nick { get; set; }

    /// <summary>All membership prefixes, highest first (e.g. "@+"); empty for none.</summary>
    public string Prefixes { get; set; } = "";

    /// <summary>Highest membership prefix: '~' '&amp;' '@' '%' '+' or '\0' for none.</summary>
    public char Prefix => Prefixes.Length > 0 ? Prefixes[0] : '\0';

    public bool IsOp => Prefix is '@' or '&' or '~';
    public bool IsHalfOp => Prefix == '%';
    public bool IsVoice => Prefix == '+';
    public bool IsAway { get; set; }

    /// <summary>Nick with its prefix for display (e.g. "@alice").</summary>
    public string Display => Prefix == '\0' ? Nick : $"{Prefix}{Nick}";

    /// <summary>Nick with all its prefixes (e.g. "@+alice").</summary>
    public string DisplayAll => Prefixes + Nick;

    public override string ToString() => Display;
}
