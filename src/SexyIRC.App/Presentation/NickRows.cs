using SexyIRC.Core.Irc;

namespace SexyIRC.App.Presentation;

/// <summary>One entry of the nick list.</summary>
public sealed record NickRow(string Prefix, string Nick, string Note, bool IsSelf, bool IsOp, bool IsVoice, bool IsAway = false);

public static class NickRows
{
    /// <summary>
    /// Rows for <paramref name="users"/> (already sorted): "@" for operators (also ~ and &amp;), "%" for half-ops, "+" for voiced; the note is
    /// "tú" for <paramref name="myNick"/>, "op" for other operators.
    /// </summary>
    public static List<NickRow> From(IEnumerable<IrcUser> users, string myNick) =>
        users.Select(u =>
        {
            bool self = string.Equals(u.Nick, myNick, StringComparison.OrdinalIgnoreCase);
            string prefix = u.IsOp ? "@" : u.IsHalfOp ? "%" : u.IsVoice ? "+" : "";
            string note = self ? "tú" : u.IsOp ? "op" : "";
            return new NickRow(prefix, u.Nick, note, self, u.IsOp, u.IsVoice, u.IsAway);
        }).ToList();
}
