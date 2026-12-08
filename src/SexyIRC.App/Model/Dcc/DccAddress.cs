using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SexyIRC.App.Model.Dcc;

/// <summary>DCC address fields (IPv4 as a decimal uint32, or an IPv6 literal) and which peers we agree to connect to.</summary>
public static class DccAddress
{
    const int MaxField = 64;

    /// <summary>uint32 decimal (IPv4), dotted IPv4 or IPv6 literal; null for anything else.</summary>
    public static IPAddress? Parse(string field)
    {
        if (string.IsNullOrEmpty(field) || field.Length > MaxField) return null;
        if (field.All(char.IsAsciiDigit))
        {
            if (!uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out uint v)) return null;
            return new IPAddress([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        }
        return ParseLiteral(field);
    }

    /// <summary>IPv4 → uint32 decimal (also for an IPv4-mapped IPv6); IPv6 → literal.</summary>
    public static string Format(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return ip.ToString();
        var b = ip.GetAddressBytes();
        uint v = (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];
        return v.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Whether we may connect to ip:port offered by a remote user. Refuses the unspecified address, multicast, broadcast,
    /// link-local and ports below 1024 (no reaching local services); loopback only with <paramref name="allowLoopback"/>.
    /// Private LAN ranges are allowed: DCC between machines on the same LAN is common.
    /// </summary>
    public static bool IsAcceptablePeer(IPAddress ip, int port, bool allowLoopback)
    {
        if (port < 1024 || port > IPEndPoint.MaxPort) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return allowLoopback;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0                         // 0.0.0.0/8 ("this network")
                || b[0] >= 224                         // multicast 224/4, reserved 240/4 and broadcast
                || (b[0] == 169 && b[1] == 254));      // link-local
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            bool zero96 = b.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0;                        // ::/96 IPv4-compatible (and ::)
            bool siit = b.AsSpan(0, 8).IndexOfAnyExcept((byte)0) < 0 && b[8] == 0xFF && b[9] == 0xFF
                && b[10] == 0 && b[11] == 0;                                                     // ::ffff:0:0/96
            return !(zero96 || siit || ip.IsIPv6Multicast || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal);  // fe80::/10, fec0::/10
        }
        return false;
    }

    /// configured (any parseable IP) → connectionLocal if neither loopback nor unspecified → gateway() → null.
    public static IPAddress? Choose(string? configured, IPAddress? connectionLocal, Func<IPAddress?> gateway)
    {
        if (configured is not null && ParseLiteral(configured.Trim()) is { } c) return c;
        if (connectionLocal is not null)
        {
            var l = connectionLocal.IsIPv4MappedToIPv6 ? connectionLocal.MapToIPv4() : connectionLocal;
            if (!IPAddress.IsLoopback(l) && !l.Equals(IPAddress.Any) && !l.Equals(IPAddress.IPv6Any)) return l;
        }
        return gateway();
    }

    /// /dcc ip: a unicast address that is not loopback, unspecified or multicast.
    public static bool TryParseConfigured(string text, out IPAddress ip)
    {
        ip = IPAddress.None;
        var p = text is null ? null : ParseLiteral(text.Trim());
        if (p is null) return false;
        var m = p.IsIPv4MappedToIPv6 ? p.MapToIPv4() : p;
        if (IPAddress.IsLoopback(m) || m.Equals(IPAddress.Any) || m.Equals(IPAddress.IPv6Any) || m.Equals(IPAddress.Broadcast)
            || m.IsIPv6Multicast || (m.AddressFamily == AddressFamily.InterNetwork && m.GetAddressBytes()[0] >= 224))
            return false;
        ip = p;
        return true;
    }

    /// IPv4 unicast of the first up, non-loopback interface with an IPv4 gateway (NetworkInterface only, no sockets).
    public static IPAddress? DefaultGatewayAddress()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = ni.GetIPProperties();
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                    continue;
                var a = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address));
                if (a is not null) return a.Address;
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
        }
        return null;
    }

    /// Whether ip (IPv4-mapped compared as IPv4) is one of this machine's interface addresses (NetworkInterface only, no sockets):
    /// an offer pointing at us would reach our own local services.
    public static bool IsOwnAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                {
                    var a = u.Address.IsIPv4MappedToIPv6 ? u.Address.MapToIPv4() : u.Address;
                    if (a.AddressFamily == AddressFamily.InterNetworkV6 && a.ScopeId != 0)
                        a = new IPAddress(a.GetAddressBytes());                     // fe80::1%en0 equals fe80::1
                    if (a.Equals(ip)) return true;
                }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
        }
        return false;
    }

    /// <summary>Strict literal: four canonical dotted decimals (no leading zeros, no shorthand) or an IPv6 literal without scope.</summary>
    static IPAddress? ParseLiteral(string s)
    {
        if (s.Length == 0 || s.Length > MaxField) return null;
        if (s.Contains(':'))
        {
            if (s.Contains('%') || !s.All(c => char.IsAsciiHexDigit(c) || c is ':' or '.')) return null;
            return IPAddress.TryParse(s, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6 ? v6 : null;
        }
        var parts = s.Split('.');
        if (parts.Length != 4) return null;
        var bytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            var p = parts[i];
            if (p.Length == 0 || p.Length > 3 || (p.Length > 1 && p[0] == '0')
                || !byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
                return null;
        }
        return new IPAddress(bytes);
    }
}
