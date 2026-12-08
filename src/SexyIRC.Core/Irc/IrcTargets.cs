namespace SexyIRC.Core.Irc;

/// <summary>Helpers for the comma-separated target list of PRIVMSG/NOTICE (<c>NickServ,bob</c>).</summary>
public static class IrcTargets
{
    /// <summary>The individual targets of a list, without empty entries.</summary>
    public static string[] Split(string targets) =>
        targets.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Services nicks (<c>NickServ</c>, <c>ChanServ</c>, … i.e. ending in "Serv") and bouncer-style
    /// <c>*status</c> targets. Own messages to them are never stored nor shared, as they may carry passwords.
    /// </summary>
    public static bool IsServices(string target)
    {
        if (target.Length == 0 || target[0] is '#' or '&' or '+' or '!') return false;
        // Only the nick counts: "NickServ@services.example" and "NickServ!u@h" are services too.
        int cut = target.IndexOfAny(['@', '!']);
        string nick = cut >= 0 ? target[..cut] : target;
        return nick.EndsWith("serv", StringComparison.OrdinalIgnoreCase) || nick.StartsWith('*');
    }

    /// <summary>
    /// One channel or nick that can be a PRIVMSG target and a buffer name: not empty, no space, ',', ':' or control
    /// character (CR, LF, NUL…), and a channel ('#', '&amp;', '+', '!') has a name after its prefix.
    /// </summary>
    public static bool IsValidTarget(string target) =>
        target.Length > 0
        && !(target.Length == 1 && target[0] is '#' or '&' or '+' or '!')
        && !target.Any(c => c is ' ' or ',' or ':' || char.IsControl(c));

    /// <summary>A comma-separated list (<c>bob,carol</c>) whose every entry is a <see cref="IsValidTarget"/>.</summary>
    public static bool IsValidTargetList(string targets) =>
        targets.Split(',').All(IsValidTarget);

    /// <summary>True when any target of the list is a services target.</summary>
    public static bool AnyServices(string targets) => Split(targets).Any(IsServices);
}
