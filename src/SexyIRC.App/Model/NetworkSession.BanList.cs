using System.Globalization;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Model;

// /banlist: 367/368 (bans), 348/349 (excepts) and 346/347 (invites) fill a listing that MODE changes then keep current.
// Everything here runs on the UI thread: the numerics arrive through PostFor, so a dying client's are already dropped.
public sealed partial class NetworkSession
{
    private readonly Dictionary<string, BanListing> _banListings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks for the bans of <paramref name="channel"/> (and excepts and invites when CHANMODES announced them), or returns the list still loading.</summary>
    public BanListing RequestBanList(Buffer channel)
    {
        if (_banListings.TryGetValue(channel.Name, out var current) && current.Loading)
        {
            AddLine(ActiveOrServer(), LineKind.System, "", "la lista ya se está cargando");
            return current;
        }
        string modes = "b";
        if (_client is { } c && c.Isupport.ChanModesAnnounced)
            foreach (char m in "eI")
                if (c.Isupport.ListModes.Contains(m)) modes += m;
        var listing = new BanListing(channel.Name, modes);
        _banListings[channel.Name] = listing;
        if (!TryClient(out var client))
        {
            listing.EndAll();
            return listing;
        }
        foreach (char m in modes) client.Send($"MODE {channel.Name} +{m}");
        return listing;
    }

    /// <summary>True when we hold ops (or more) in <paramref name="channel"/>.</summary>
    public bool IsOpIn(Buffer channel) =>
        UsersOf(channel).Any(u => SameNick(u.Nick, Nick) && u.IsOp);

    public void RemoveListMode(Buffer channel, char mode, string mask) => SendRaw($"MODE {channel.Name} -{mode} {mask}");

    // True when the numeric belongs to a listing that is loading that mode (then it is not shown as server text).
    private bool HandleBanNumeric(int code, IrcMessage m)
    {
        char mode = code switch { 367 or 368 => 'b', 348 or 349 => 'e', 346 or 347 => 'I', _ => '\0' };
        if (mode == '\0' || m.GetParam(1) is not { } chan) return false;
        if (!_banListings.TryGetValue(chan, out var l) || !l.IsPending(mode)) return false;
        if (code is 368 or 349 or 347)
        {
            l.End(mode);
            return true;
        }
        if (m.GetParam(2) is not { Length: > 0 } mask) return true;
        string? setBy = null;
        DateTimeOffset? at = null;
        string? p3 = m.GetParam(3), p4 = m.GetParam(4);
        if (m.Parameters.Count >= 5)
        {
            setBy = Who(p3);
            at = Time(p4);
        }
        else if (p3 is not null)
        {
            // Servers differ: with four parameters a digits-only fourth is the time, anything else is who set it.
            if (p3.Length > 0 && p3.All(char.IsAsciiDigit)) at = Time(p3);
            else setBy = Who(p3);
        }
        l.Add(new BanEntry(mode, mask, setBy, at));
        return true;
    }

    private static string? Who(string? s) => s is { Length: > 0 } ? (s.IndexOf('!') is > 0 and var i ? s[..i] : s) : null;

    private static DateTimeOffset? Time(string? s) =>
        long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out long t) && t is >= 0 and <= 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(t) : null;

    // A refusal or unknown mode answers instead of the end of the list: it is the end (the numeric still shows as text).
    private void EndBanListOnError(int code, IrcMessage m)
    {
        if (code is not (403 or 442 or 477 or 482 or 472) || m.GetParam(1) is not { } p) return;
        if (code == 472)
        {
            if (p.Length == 1) foreach (var l in _banListings.Values) if (l.IsPending(p[0])) l.End(p[0]);
            return;
        }
        if (_banListings.TryGetValue(p, out var listing)) listing.EndAll();
    }

    private void ApplyBanModes(string channel, string setter, IReadOnlyList<ModeChange> changes)
    {
        if (!_banListings.TryGetValue(channel, out var l)) return;
        foreach (var ch in changes)
        {
            if (ch.Argument is not { Length: > 0 } arg || !l.Modes.Contains(ch.Mode)) continue;
            if (ch.Adding) l.Add(new BanEntry(ch.Mode, arg, setter, DateTimeOffset.UtcNow));
            else l.Remove(ch.Mode, arg);
        }
    }

    private void CloseBanListings()
    {
        foreach (var l in _banListings.Values) l.EndAll();
        _banListings.Clear();
    }
}
