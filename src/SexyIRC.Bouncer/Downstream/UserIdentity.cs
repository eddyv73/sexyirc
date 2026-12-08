namespace SexyIRC.Bouncer.Downstream;

/// <summary>
/// Who a downstream client is: <c>&lt;user&gt;/&lt;network&gt;[@&lt;client&gt;]</c>. The client name separates the
/// replay position of each device; it defaults to <see cref="DefaultClient"/>.
/// </summary>
public readonly record struct UserIdentity(string User, string Network, string Client)
{
    public const string DefaultClient = "default";

    /// <summary>Parses <c>nova/homelab@laptop</c> or <c>nova/homelab</c>; every present part must be non-empty.</summary>
    public static bool TryParse(string? value, out UserIdentity id)
    {
        id = default;
        if (string.IsNullOrEmpty(value)) return false;

        int slash = value.IndexOf('/');
        if (slash <= 0) return false;
        string user = value[..slash];
        string rest = value[(slash + 1)..];

        string network = rest, client = DefaultClient;
        int at = rest.IndexOf('@');
        if (at >= 0)
        {
            network = rest[..at];
            client = rest[(at + 1)..];
            if (client.Length == 0) return false;
        }
        if (network.Length == 0) return false;

        id = new UserIdentity(user, network, client);
        return true;
    }

    public override string ToString() => $"{User}/{Network}@{Client}";
}
