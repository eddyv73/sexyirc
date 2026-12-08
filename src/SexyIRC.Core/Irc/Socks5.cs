using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace SexyIRC.Core.Irc;

/// <summary>A SOCKS5 proxy; <see cref="User"/> null = no authentication.</summary>
public sealed record Socks5Proxy(string Host, int Port, string? User = null, string? Password = null);

/// <summary>A SOCKS5 failure; <see cref="Exception.Message"/> is shown to the user as is.</summary>
public sealed class Socks5Exception(string message) : IOException(message);

/// <summary>
/// SOCKS5 client (RFC 1928 CONNECT, RFC 1929 user/password). Names are sent to the proxy unresolved
/// (ATYP 3), so the proxy resolves them — which is what lets Tor reach <c>.onion</c>. Every read has an
/// exact length bounded by the protocol, and every failure is a <see cref="Socks5Exception"/> in Spanish.
/// </summary>
public static partial class Socks5Client
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private const string Prefix = "proxy socks5: ";
    private const string TimeoutText = Prefix + "el proxy no respondió a tiempo";
    private const string ClosedText = Prefix + "el proxy cerró la conexión";
    private const string BadReplyText = Prefix + "respuesta no válida del proxy";

    [GeneratedRegex(@"^[0-9]{1,3}(\.[0-9]{1,3}){3}$")]
    private static partial Regex DottedQuad();

    /// <summary>Handshake over a stream already connected to the proxy; afterwards the stream is a tunnel to host:port.</summary>
    public static Task NegotiateAsync(Stream proxy, string host, int port, string? user, string? password, CancellationToken ct)
    {
        byte[] request = BuildRequest(host, port);
        byte[]? login = user is null ? null : BuildLogin(user, password ?? "");
        return NegotiateCoreAsync(proxy, request, login, ct);
    }

    /// <summary>TCP to the proxy plus the handshake, all within timeout; the returned client's stream is the tunnel.</summary>
    public static async Task<TcpClient> ConnectAsync(Socks5Proxy proxy, string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        // Validate everything before opening the socket; a blank user/password means no authentication.
        if (proxy.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(proxy.Host))
            throw new Socks5Exception(Prefix + "dirección del proxy no válida");
        byte[] request = BuildRequest(host, port);
        string? user = string.IsNullOrWhiteSpace(proxy.User) ? null : proxy.User;
        byte[]? login = user is null ? null : BuildLogin(user, string.IsNullOrEmpty(proxy.Password) ? "" : proxy.Password);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var tcp = new TcpClient();
        try
        {
            try
            {
                await tcp.ConnectAsync(proxy.Host, proxy.Port, cts.Token);
            }
            catch (SocketException e)
            {
                throw new Socks5Exception($"{Prefix}no se pudo conectar con el proxy ({e.Message})");
            }
            await NegotiateCoreAsync(tcp.GetStream(), request, login, cts.Token);
            return tcp;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new Socks5Exception(TimeoutText);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>The Spanish text for a CONNECT reply code other than 0x00.</summary>
    internal static string ReplyMessage(byte code) => Prefix + code switch
    {
        0x01 => "fallo general del proxy",
        0x02 => "conexión no permitida por el proxy",
        0x03 => "red inalcanzable",
        0x04 => "servidor inalcanzable",
        0x05 => "conexión rechazada",
        0x06 => "tiempo de vida agotado",
        0x07 => "comando no soportado",
        0x08 => "tipo de dirección no soportado",
        _ => $"respuesta desconocida (0x{code:X2})",
    };

    private static async Task NegotiateCoreAsync(Stream s, byte[] request, byte[]? login, CancellationToken ct)
    {
        try
        {
            byte[] greeting = login is null ? [0x05, 0x01, 0x00] : [0x05, 0x02, 0x00, 0x02];
            await s.WriteAsync(greeting, ct);
            await s.FlushAsync(ct);

            var choice = await ReadAsync(s, 2, ct);
            if (choice[0] != 0x05) throw new Socks5Exception(Prefix + "la respuesta no es socks5");
            switch (choice[1])
            {
                case 0x00:
                    break;
                case 0x02 when login is null:
                    throw new Socks5Exception(Prefix + "el proxy pide usuario y contraseña");
                case 0x02:
                    await s.WriteAsync(login, ct);
                    await s.FlushAsync(ct);
                    var auth = await ReadAsync(s, 2, ct);
                    if (auth[0] != 0x01) throw new Socks5Exception(Prefix + "respuesta de autenticación no válida");
                    if (auth[1] != 0x00) throw new Socks5Exception(Prefix + "usuario o contraseña rechazados");
                    break;
                case 0xFF:
                    throw new Socks5Exception(Prefix + "el proxy no acepta ningún método de autenticación ofrecido");
                default:
                    throw new Socks5Exception(BadReplyText);
            }

            await s.WriteAsync(request, ct);
            await s.FlushAsync(ct);

            var reply = await ReadAsync(s, 4, ct);
            if (reply[0] != 0x05) throw new Socks5Exception(Prefix + "la respuesta no es socks5");
            if (reply[1] != 0x00) throw new Socks5Exception(ReplyMessage(reply[1]));
            if (reply[2] != 0x00) throw new Socks5Exception(BadReplyText);
            int addressLength = reply[3] switch
            {
                0x01 => 4,
                0x04 => 16,
                0x03 => (await ReadAsync(s, 1, ct))[0],
                _ => throw new Socks5Exception(BadReplyText),
            };
            // BND.ADDR and BND.PORT are unused, but must be consumed so the tunnel starts clean.
            await ReadAsync(s, addressLength + 2, ct);
        }
        catch (Exception e) when (e is IOException or SocketException && e is not Socks5Exception)
        {
            // EOF, reset or any socket error mid-handshake; a cancellation that caused it wins.
            ct.ThrowIfCancellationRequested();
            throw new Socks5Exception(ClosedText);
        }
    }

    private static async Task<byte[]> ReadAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    /// <summary>The CONNECT request: IPv4/IPv6 literals by address, anything else as a name for the proxy.</summary>
    private static byte[] BuildRequest(string host, int port)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        byte[] address;
        if ((DottedQuad().IsMatch(host) || host.Contains(':')) && IPAddress.TryParse(host, out var ip))
        {
            address = ip.AddressFamily == AddressFamily.InterNetworkV6
                ? [0x04, .. ip.GetAddressBytes()]
                : [0x01, .. ip.GetAddressBytes()];
        }
        else
        {
            byte[] name = Encoding.ASCII.GetBytes(AsciiName(host));
            address = [0x03, (byte)name.Length, .. name];
        }
        return [0x05, 0x01, 0x00, .. address, (byte)(port >> 8), (byte)port];
    }

    /// <summary>The name in ASCII (IDN), with lengths checked on the raw name first so IdnMapping never sees them.</summary>
    private static string AsciiName(string host)
    {
        const string tooLong = Prefix + "el nombre del servidor es demasiado largo";
        if (Encoding.UTF8.GetByteCount(host) > 255 || host.Split('.').Any(l => Encoding.UTF8.GetByteCount(l) > 63))
            throw new Socks5Exception(tooLong);
        string ascii;
        try
        {
            ascii = new IdnMapping().GetAscii(host);
        }
        catch (ArgumentException)
        {
            throw new Socks5Exception(Prefix + "el nombre del servidor no es válido");
        }
        // Punycode can grow a name that fit in UTF-8.
        if (ascii.Length > 255) throw new Socks5Exception(tooLong);
        return ascii;
    }

    /// <summary>The RFC 1929 sub-negotiation: <c>01 ULEN UNAME PLEN PASSWD</c>.</summary>
    private static byte[] BuildLogin(string user, string password)
    {
        byte[] u = Encoding.UTF8.GetBytes(user);
        byte[] p = Encoding.UTF8.GetBytes(password);
        if (u.Length > 255 || p.Length > 255) throw new Socks5Exception(Prefix + "usuario o contraseña demasiado largos");
        return [0x01, (byte)u.Length, .. u, (byte)p.Length, .. p];
    }
}
