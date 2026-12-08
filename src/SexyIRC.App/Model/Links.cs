using System.Text.RegularExpressions;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Model;

public enum LinkKind { Url, Channel, Action }

/// <summary>
/// A clickable stretch of a line's <see cref="BufferRows.TextColumn"/>; <see cref="Target"/> is the URL, the channel or the
/// action name, and <see cref="ActionId"/> the line's <see cref="BufferLine.ActionId"/> for actions.
/// </summary>
public sealed record LinkSpan(int Start, int Length, LinkKind Kind, string Target, int ActionId = 0);

/// <summary>Finds the URLs, #channels and line actions in text.</summary>
public static partial class LinkFinder
{
    [GeneratedRegex("""(?i)\b(?:https?|ircs?)://[^\s<>"\u0000-\u001F]+""")]
    private static partial Regex UrlRegex();

    [GeneratedRegex("""(?:^|(?<=[\s(\[]))#[^\s,\u0007:]+""")]
    private static partial Regex ChannelRegex();

    public static IReadOnlyList<LinkSpan> Find(string text)
    {
        var found = new List<LinkSpan>();
        foreach (Match m in UrlRegex().Matches(text))
        {
            string url = Trim(m.Value);
            if (url.Length > 0) found.Add(new LinkSpan(m.Index, url.Length, LinkKind.Url, url));
        }
        int urls = found.Count;
        foreach (Match m in ChannelRegex().Matches(text))
        {
            string channel = Trim(m.Value);
            if (channel.Length < 2) continue;
            if (found.Take(urls).Any(u => m.Index < u.Start + u.Length && u.Start < m.Index + channel.Length)) continue;
            found.Add(new LinkSpan(m.Index, channel.Length, LinkKind.Channel, channel));
        }
        return found.OrderBy(l => l.Start).ToList();
    }

    /// <summary>
    /// The links of a line, over its text column (which already carries the nick of actions, so nothing is shifted here).
    /// A line with actions has only those: its last "[…]" (and with <see cref="BufferLine.Action2"/>, the one before it
    /// is <see cref="BufferLine.Action"/>). Its text may quote a stranger (a DCC file name), so no URL or channel is looked for;
    /// a <see cref="BufferLine.NoLinks"/> line has none at all.
    /// </summary>
    public static IReadOnlyList<LinkSpan> ForLine(BufferLine l)
    {
        if (l.NoLinks) return [];
        string text = BufferRows.TextColumn(l);
        if (l.Action == LineAction.None) return Find(text);
        var links = new List<LinkSpan>();
        int end = text.Length;
        foreach (var action in l.Action2 == LineAction.None ? [l.Action] : new[] { l.Action2, l.Action })
        {
            int open = end == 0 ? -1 : text.LastIndexOf('[', end - 1);
            int close = open < 0 ? -1 : text.IndexOf(']', open);
            if (close < 0 || close >= end) break;
            links.Add(new LinkSpan(open, close - open + 1, LinkKind.Action, action.ToString(), l.ActionId));
            end = open;
        }
        return links.OrderBy(x => x.Start).ToList();
    }

    public static LinkSpan? At(IReadOnlyList<LinkSpan> links, int charIndex) =>
        links.FirstOrDefault(l => charIndex >= l.Start && charIndex < l.Start + l.Length);

    /// <summary>Drops sentence punctuation and unbalanced closing brackets from the end, until nothing changes.</summary>
    static string Trim(string s)
    {
        while (s.Length > 0)
        {
            char c = s[^1];
            bool drop = ".,;:!?'\"".Contains(c)
                || (c == ')' && Count(s, ')') > Count(s, '('))
                || (c == ']' && Count(s, ']') > Count(s, '['));
            if (!drop) break;
            s = s[..^1];
        }
        return s;
    }

    static int Count(string s, char c) => s.Count(x => x == c);
}

/// <summary>Which targets may ever be launched: only absolute http, https, irc and ircs.</summary>
public static class LinkPolicy
{
    public static Uri? ToUri(string target)
    {
        if (string.IsNullOrEmpty(target) || target.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" or "irc" or "ircs" ? uri : null;
    }
}

/// <summary>Opens a link; never throws.</summary>
public interface ILinkLauncher { bool Open(Uri uri); }
