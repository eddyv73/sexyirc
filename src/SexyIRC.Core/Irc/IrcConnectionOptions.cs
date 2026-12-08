namespace SexyIRC.Core.Irc;

/// <summary>Connection and registration settings for a single IRC server.</summary>
public sealed class IrcConnectionOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 6697;
    public bool UseTls { get; init; } = true;

    /// <summary>Accept self-signed / invalid certificates (off by default).</summary>
    public bool AllowInvalidCertificate { get; init; } = false;

    /// <summary>
    /// SHA-256 fingerprint (hex, optional ':' separators) to pin. When set, the server certificate is
    /// accepted only if it matches, regardless of chain or name errors.
    /// </summary>
    public string? CertificateFingerprint { get; init; }

    public required string Nick { get; init; }
    public string User { get; init; } = "sexyirc";
    public string RealName { get; init; } = "SexyIRC user";

    /// <summary>Optional server password (PASS), null to skip.</summary>
    public string? ServerPassword { get; init; }

    /// <summary>Optional SASL PLAIN account name. When set with <see cref="SaslPassword"/>, SASL PLAIN is attempted.</summary>
    public string? SaslAccount { get; init; }
    public string? SaslPassword { get; init; }

    /// <summary>Channels to auto-join after registration.</summary>
    public IReadOnlyList<string> AutoJoinChannels { get; init; } = Array.Empty<string>();

    /// <summary>
    /// IRCv3 capabilities requested when the server advertises them. <c>sasl</c> is added
    /// automatically when SASL credentials are configured.
    /// </summary>
    public IReadOnlyList<string> RequestedCaps { get; init; } = ["server-time", "message-tags", "echo-message", "batch", "multi-prefix", "away-notify", "extended-join", "account-notify"];

    /// <summary>Friendly label used in the UI tree (defaults to Host).</summary>
    public string? DisplayName { get; init; }

    /// <summary>SOCKS5 proxy for this connection; null = direct. Only the app sets it, for direct networks.</summary>
    public Socks5Proxy? Proxy { get; init; }
    public TimeSpan ProxyTimeout { get; init; } = Socks5Client.DefaultTimeout;
}
