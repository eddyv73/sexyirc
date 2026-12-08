using System.Text.Json;
using System.Text.Json.Serialization;
using SexyIRC.Core.Irc;

namespace SexyIRC.Core.Bouncer;

public sealed class BouncerConfigException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class ListenConfig
{
    public string Address { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 6697;
}

public sealed class SaslConfig
{
    public string Account { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class BouncerNetwork
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 6697;
    public bool Tls { get; set; } = true;
    public bool AllowInvalidCertificate { get; set; }
    public string Nick { get; set; } = "";
    public string User { get; set; } = "sexyirc";
    public string RealName { get; set; } = "SexyIRC user";
    public SaslConfig? Sasl { get; set; }
    public List<string> Channels { get; set; } = new();

    public IrcConnectionOptions ToConnectionOptions(IEnumerable<string> channels) => new()
    {
        Host = Host,
        Port = Port,
        UseTls = Tls,
        AllowInvalidCertificate = AllowInvalidCertificate,
        Nick = Nick,
        User = User,
        RealName = RealName,
        SaslAccount = Sasl?.Account,
        SaslPassword = Sasl?.Password,
        AutoJoinChannels = channels.ToList(),
        DisplayName = Name,
    };
}

public sealed class BouncerConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public ListenConfig Listen { get; set; } = new();
    public string User { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public int RetentionDays { get; set; } = 30;
    public int NewClientBacklog { get; set; } = 200;
    public List<BouncerNetwork> Networks { get; set; } = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "sexyirc-bouncer", "bouncer.json");

    public static BouncerConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new BouncerConfigException($"Bouncer config not found: {path}");
        try
        {
            var config = JsonSerializer.Deserialize<BouncerConfig>(File.ReadAllText(path), JsonOptions)
                         ?? throw new BouncerConfigException($"Bouncer config is empty: {path}");
            config.Normalize(path);
            return config;
        }
        catch (JsonException ex)
        {
            throw new BouncerConfigException($"Invalid bouncer config {path}: {ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new BouncerConfigException($"Cannot read bouncer config {path}: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new BouncerConfigException($"Cannot read bouncer config {path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Replaces JSON <c>null</c>s that would otherwise surface later as crashes: a null list is empty, a null
    /// <c>listen</c> is the default, null or blank channel names are dropped; a null network entry is an error.
    /// </summary>
    private void Normalize(string path)
    {
        Listen ??= new ListenConfig();
        Networks ??= [];
        for (int i = 0; i < Networks.Count; i++)
        {
            var network = Networks[i]
                ?? throw new BouncerConfigException($"Invalid bouncer config {path}: \"networks\"[{i}] is null.");
            network.Channels = (network.Channels ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        }
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) OwnerOnly.CreateDirectory(dir);
        // Create with 600 up front so secrets are never briefly world-readable.
        if (!OperatingSystem.IsWindows() && !File.Exists(path))
        {
            using var _ = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
