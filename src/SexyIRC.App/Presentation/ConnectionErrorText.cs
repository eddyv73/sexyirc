using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using SexyIRC.Core.Irc;

namespace SexyIRC.App.Presentation;

/// <summary>Where a connection went, for wording its errors.</summary>
/// <param name="Host">The host connected to (the bouncer's for a bouncer network).</param>
/// <param name="ViaBouncer">Through a bouncer (remote or local): SASL is the bouncer login.</param>
/// <param name="Registered">The connection had reached RPL_WELCOME before it ended.</param>
public sealed record ConnectionContext(string Host, int Port, bool Tls, bool ViaBouncer, bool Registered = false);

/// <summary>What the user reads about a failed or lost connection: Spanish, short, with what to do about it.</summary>
public static class ConnectionErrorText
{
    public const string BouncerCredentials = "usuario o contraseña del bouncer incorrectos (formato usuario/red@cliente) · revísalos en ⋯ → editar";
    public const string BouncerCertificateChanged = "el certificado del bouncer cambió · si lo esperabas: ⋯ → editar → [olvidar huella]";
    public const string ClosedByServer = "Connection closed by server.";

    private const string TlsHint = "¿el puerto usa TLS? cámbialo en ⋯ → editar (TLS suele ser 6697, sin TLS 6667)";
    private const string LocalNetworkHint = "en macOS, permite «Red local» a SexyIRC en Ajustes del Sistema → Privacidad y seguridad";

    /// <summary>
    /// The line for a connection that failed or dropped. <paramref name="detail"/> is the raw reason (the error's
    /// message, or "Connection closed by server."); <paramref name="serverError"/> the text of the server's ERROR line.
    /// </summary>
    public static string Describe(Exception? error, string? detail, ConnectionContext ctx, string? serverError = null)
    {
        if (ctx.ViaBouncer && IsBouncerCredentialError(serverError)) return BouncerCredentials;

        switch (error)
        {
            case IrcRegistrationException { Failure: IrcRegistrationFailure.ErroneousNick } r:
                return $"nick no válido: {r.Nick}{Paren(r.Message)} · cámbialo en ⋯ → editar";
            case IrcRegistrationException { Failure: IrcRegistrationFailure.Timeout }:
                return "el servidor no completó el registro a tiempo" + (ctx.Tls ? "" : " · " + TlsHint);
            case IrcRegistrationException { Failure: IrcRegistrationFailure.NoResponse }:
                return "el servidor dejó de responder";
            case ConnectTimeoutException { DuringTls: true }:
                return $"{ctx.Host} no completó TLS · {TlsHint}";
            case ConnectTimeoutException:
                return $"{ctx.Host} no responde · revisa la dirección, el puerto y tu conexión" + LocalHint(ctx.Host);
            case TlsFailureException { CertificateRejected: true, Pinned: true }:
                return BouncerCertificateChanged;
            case TlsFailureException { CertificateRejected: true } t:
                return $"certificado no válido ({CertificateProblem(t.CertificateErrors)}) · si confías en el servidor: ⋯ → editar → aceptar certificado no válido";
            case AuthenticationException:
                return $"falló el cifrado TLS con {ctx.Host} · {TlsHint}";
            case Socks5Exception s:
                return s.Message;
        }

        // The server said why (ERROR) and then closed or reset the socket: its words are the reason.
        if (serverError is not null && error is null or IOException or SocketException)
            return "el servidor cerró la conexión" + Paren(serverError);

        if (FindSocketError(error) is { } socket)
            return SocketText(socket, ctx);

        if (detail == ClosedByServer || (error is null && detail is null))
        {
            string text = "el servidor cerró la conexión" + Paren(serverError);
            // A plain-text client on a TLS port is cut before the welcome, without a word.
            if (!ctx.Registered && !ctx.Tls && serverError is null) text += " · " + TlsHint;
            return text;
        }
        return string.IsNullOrWhiteSpace(detail) ? "se cortó la conexión" : $"se cortó la conexión ({detail})";
    }

    /// <summary>Retrying cannot fix it: the user has to change a setting first.</summary>
    public static bool IsPermanent(Exception? error, ConnectionContext ctx, string? serverError = null) =>
        (ctx.ViaBouncer && IsBouncerCredentialError(serverError))
        || error is IrcRegistrationException { Failure: IrcRegistrationFailure.ErroneousNick }
        || error is TlsFailureException { CertificateRejected: true };

    /// <summary>The bouncer's answers to a bad login: "Invalid credentials" or "Unknown network …".</summary>
    public static bool IsBouncerCredentialError(string? serverError) =>
        serverError is not null
        && (serverError.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase)
            || serverError.StartsWith("Unknown network", StringComparison.OrdinalIgnoreCase));

    /// <summary>The line for a SASL problem; null when there is nothing to say.</summary>
    public static string Sasl(IrcProblem kind, int? code, bool viaBouncer) => (kind, viaBouncer) switch
    {
        (IrcProblem.SaslFailed, true) => BouncerCredentials,
        (IrcProblem.SaslNotOffered, true) => "el bouncer no ofrece SASL: no se pudo identificar",
        (IrcProblem.SaslFailed, false) when code is 902 => "SASL: tu cuenta está bloqueada · sigues conectado sin identificarte",
        (IrcProblem.SaslFailed, false) when code is 904 or 905 =>
            "SASL: cuenta o contraseña incorrectas · sigues conectado sin identificarte · revísalas en ⋯ → editar",
        (IrcProblem.SaslFailed, false) => "SASL falló · sigues conectado sin identificarte",
        _ => "este servidor no ofrece SASL: no se identificó tu cuenta · desactiva SASL en ⋯ → editar o identifícate con NickServ",
    };

    private static string SocketText(SocketError e, ConnectionContext ctx) => e switch
    {
        SocketError.HostNotFound or SocketError.NoData => $"no se encontró el servidor {ctx.Host} · revisa la dirección",
        SocketError.TryAgain => $"no se pudo buscar {ctx.Host} · ¿tienes internet?",
        SocketError.ConnectionRefused => $"{ctx.Host}:{ctx.Port} rechazó la conexión · revisa el puerto o si el servidor está encendido",
        SocketError.TimedOut => $"{ctx.Host} no responde · revisa la dirección, el puerto y tu conexión" + LocalHint(ctx.Host),
        SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown =>
            $"no hay ruta hasta {ctx.Host} · revisa tu conexión" + LocalHint(ctx.Host),
        SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown => "se cortó la conexión con el servidor",
        _ => $"no se pudo conectar con {ctx.Host} ({e})",
    };

    // The macOS Local Network permission blocks LAN addresses silently ("no route to host").
    private static string LocalHint(string host) =>
        OperatingSystem.IsMacOS() && IsLocalHost(host) ? " · " + LocalNetworkHint : "";

    /// <summary>A private/LAN address (10/8, 172.16/12, 192.168/16, 169.254/16, fc00::/7, fe80::/10) or a .local name.</summary>
    public static bool IsLocalHost(string host)
    {
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local.", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
    }

    private static string CertificateProblem(SslPolicyErrors errors) =>
        errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) ? "el servidor no envió certificado"
        : errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) && errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
            ? "autofirmado o de otro nombre"
        : errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? "es de otro nombre"
        : errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ? "autofirmado, caducado o de una autoridad desconocida"
        : "rechazado";

    private static SocketError? FindSocketError(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is SocketException s) return s.SocketErrorCode;
        return null;
    }

    private static string Paren(string? text) => string.IsNullOrWhiteSpace(text) ? "" : $" ({text.Trim()})";
}
