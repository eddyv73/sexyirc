using System.Globalization;
using System.Net;

namespace SexyIRC.App.Model.Dcc;

public enum DccType { Send, Chat }

/// <summary>A DCC SEND or CHAT request (the CTCP arguments after "DCC"). Address is the raw field.</summary>
public sealed record DccRequest(DccType Type, string FileName, IPAddress Address, int Port, long Size, string? Token)
{
    public bool IsPassive => Port == 0;          // TryParse only accepts port 0 with a token
}

/// <summary>Parses and formats the arguments of a CTCP DCC request. Input is remote and hostile: never throws.</summary>
public static class DccMessage
{
    /// <summary>Longest CTCP argument string looked at (an IRC line is 512 bytes; leaves room for long tags).</summary>
    public const int MaxArgs = 1024;
    public const int MaxToken = 32;

    /// "SEND \"a b.png\" 2130706433 5000 1234 [token]" | "CHAT chat 2130706433 5000 [token]". False for anything
    /// else (RESUME, ACCEPT, missing fields, bad address, port > 65535, port 0 without token, SEND size <= 0).
    public static bool TryParse(string ctcpArgs, out DccRequest request)
    {
        request = null!;
        if (ctcpArgs is null || ctcpArgs.Length > MaxArgs) return false;
        string s = ctcpArgs.Trim(' ');
        int sp = s.IndexOf(' ');
        if (sp < 0) return false;
        string type = s[..sp];
        string rest = s[(sp + 1)..].TrimStart(' ');

        string name;
        if (rest.StartsWith('"'))
        {
            // Only the file name may be quoted; the closing quote must end the field.
            int close = rest.IndexOf('"', 1);
            if (close < 0 || (close + 1 < rest.Length && rest[close + 1] != ' ')) return false;
            name = rest[1..close];
            rest = rest[(close + 1)..];
        }
        else
        {
            int end = rest.IndexOf(' ');
            if (end < 0) return false;
            name = rest[..end];
            rest = rest[end..];
        }
        if (name.Length == 0) return false;

        var f = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool send = type.Equals("SEND", StringComparison.OrdinalIgnoreCase);
        bool chat = type.Equals("CHAT", StringComparison.OrdinalIgnoreCase);
        int need = send ? 3 : 2;   // address port [size]
        if (!(send || (chat && name.Equals("chat", StringComparison.OrdinalIgnoreCase)))) return false;
        if (f.Length != need && f.Length != need + 1) return false;

        var address = DccAddress.Parse(f[0]);
        if (address is null || !TryNumber(f[1], out long port) || port > IPEndPoint.MaxPort) return false;
        long size = 0;
        if (send && (!TryNumber(f[2], out size) || size <= 0)) return false;
        string? token = f.Length > need ? f[need] : null;
        if (token is not null && !ValidToken(token)) return false;
        if (port == 0 && token is null) return false;

        request = new DccRequest(send ? DccType.Send : DccType.Chat, send ? name : "chat", address, (int)port, size, token);
        return true;
    }

    /// True for a DCC type this client never answers (RESUME, ACCEPT, unknown): ignored silently, not "no válida".
    public static bool IsIgnoredType(string ctcpArgs)
    {
        if (ctcpArgs is null) return true;
        string s = ctcpArgs.TrimStart(' ');
        int sp = s.IndexOf(' ');
        string type = sp < 0 ? s : s[..sp];
        return !type.Equals("SEND", StringComparison.OrdinalIgnoreCase) && !type.Equals("CHAT", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatSend(string fileName, IPAddress address, int port, long size, string? token)
    {
        string name = fileName.Contains(' ') ? "\"" + fileName + "\"" : fileName;
        return Tail("SEND " + name + " " + DccAddress.Format(address) + " " + port.ToString(CultureInfo.InvariantCulture)
            + " " + size.ToString(CultureInfo.InvariantCulture), token);
    }

    public static string FormatChat(IPAddress address, int port, string? token) =>
        Tail("CHAT chat " + DccAddress.Format(address) + " " + port.ToString(CultureInfo.InvariantCulture), token);

    static string Tail(string s, string? token) => token is null ? s : s + " " + token;

    // Plain decimal digits only: no sign, no spaces, no overflow.
    static bool TryNumber(string s, out long value) =>
        long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    static bool ValidToken(string t) =>
        t.Length <= MaxToken && t.All(c => c > ' ' && c < '\u007F');
}

/// <summary>DCC SEND acknowledgements: the receiver's running byte count, 32-bit big-endian (wraps past 4 GiB).</summary>
public static class DccAck
{
    public static byte[] Encode(long total)
    {
        uint v = unchecked((uint)total);
        return [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    }

    public static bool Completes(uint ack, long size) => ack == unchecked((uint)size);
}
