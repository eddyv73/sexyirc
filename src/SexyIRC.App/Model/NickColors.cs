using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

public static class NickColors
{
    // All entries have a contrast ratio >= 4.5:1 against the #0A0C0B background.
    public static readonly IReadOnlyList<string> Palette =
    [
        "#7FD1C2", "#E9A86F", "#A9B8FF", "#F2A0B5",
        "#B5E07A", "#E6D27A", "#D0A6F0", "#7FC4F0",
    ];

    /// <summary>FNV-1a 32-bit over the UTF-8 bytes of the nick folded with the network's casemapping.</summary>
    public static string For(string nick, CaseMapping mapping = CaseMapping.Rfc1459)
    {
        var hash = 2166136261u;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(IrcCaseMapping.ToLower(nick, mapping)))
        {
            hash ^= b;
            hash *= 16777619u;
        }
        return Palette[(int)(hash % (uint)Palette.Count)];
    }
}
