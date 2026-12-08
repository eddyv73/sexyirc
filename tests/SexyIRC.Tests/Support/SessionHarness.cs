using System.Collections.Concurrent;
using System.Net;
using SexyIRC.App;
using SexyIRC.App.Model;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Core.Irc;
using Buffer = SexyIRC.App.Model.Buffer;

namespace SexyIRC.Tests.Support;

/// <param name="LogRoot">Folder of the local log (a temp folder); null: the manager gets no log.</param>
/// <param name="QueuedUi">UI posts wait in a queue until <see cref="SessionHarness.Pump"/> (a UI thread that lags behind the IRC thread).</param>
/// <param name="Sound">Alert sound of the manager (a fake); null: no sound.</param>
/// <param name="Dcc">DCC options; null: <see cref="SessionHarness.TestDcc"/> (temp download folder, loopback peers allowed).</param>
internal sealed record HarnessOptions(string? LogRoot = null, IAlertSound? Sound = null, bool QueuedUi = false, DccOptions? Dcc = null);

/// <summary>
/// A registered network "homelab" (nick nova) on a <see cref="SessionManager"/> with inline UI posting, an
/// <see cref="IrcClient"/> that writes to <see cref="Sent"/> instead of a socket, manual time and no disk access
/// (DCC saves into a temp folder that <see cref="Dispose"/> deletes).
/// </summary>
internal sealed class SessionHarness : IDisposable
{
    private static readonly string TempPrefix = Path.Combine(Path.GetTempPath(), "sexyirc-dcc-dl-");
    private static readonly string HomePrefix = Path.Combine(Path.GetTempPath(), "sexyirc-dcc-home-");

    private const string PrimaryNetwork = "homelab";
    private readonly Dictionary<string, List<string>> _sent = [];
    private readonly Dictionary<string, IrcClient> _clients = [];
    private int _saves;
    /// <summary>The next client creation throws (to test a failed connect).</summary>
    public bool FailClients { get; set; }
    // Sockets of DCC transfers post from pool threads.
    private readonly ConcurrentQueue<Action> _ui = new();
    private readonly bool _queued;

    private SessionHarness(HarnessOptions options)
    {
        _queued = options.QueuedUi;
        Time = new ManualTimeProvider();
        Config = new NetworkConfig { Nick = "nova", Networks = [Entry(PrimaryNetwork)] };
        Log = options.LogRoot is null ? null : new ChatLog(options.LogRoot, TimeZoneInfo.Utc);
        Dcc = options.Dcc ?? TestDcc();
        Manager = new SessionManager(Config, CreateClient, a => { if (_queued) _ui.Enqueue(a); else a(); }, Time, _ => _saves++, Log,
            options.Sound, Dcc);
        Errors = [];
        Manager.ReportError = (context, error) => Errors.Add($"{context}: {error}");
        Session = Manager.Sessions[0];
        Sent = _sent[PrimaryNetwork] = [];
    }

    /// <summary>DCC options for loopback tests: unique temp download and "~" folders (not created), loopback peers, no gateway lookup.</summary>
    public static DccOptions TestDcc() => new()
    {
        DownloadFolder = TempPrefix + Guid.NewGuid().ToString("N"),
        AllowLoopbackPeers = true,
        BindAddress = IPAddress.Loopback,
        GatewayAddress = () => null,
        FreeSpace = _ => long.MaxValue,
        IsOwnAddress = _ => false,
        HomeFolder = HomePrefix + Guid.NewGuid().ToString("N"),
    };

    public SessionManager Manager { get; }
    /// <summary>The DCC options of every session.</summary>
    public DccOptions Dcc { get; }
    /// <summary>What the manager sent to its error report instead of the real crash log.</summary>
    public List<string> Errors { get; }
    public NetworkSession Session { get; }
    /// <summary>The client of <see cref="Session"/>: after <see cref="Reconnect"/>, the newest one.</summary>
    public IrcClient Client => _clients[PrimaryNetwork];
    /// <summary>Lines sent by <see cref="Session"/>'s clients, across reconnects.</summary>
    public List<string> Sent { get; }
    public ManualTimeProvider Time { get; }
    public NetworkConfig Config { get; }
    /// <summary>The manager's local log (UTC), or null when <see cref="HarnessOptions.LogRoot"/> is null.</summary>
    public ChatLog? Log { get; }
    /// <summary>Times the config was saved since <see cref="ConnectedAsync"/> returned; never reset by <see cref="AddNetworkAsync"/> or <see cref="ReconnectAsync"/> (which save too).</summary>
    public int Saves => _saves;

    /// <summary>"homelab" registered as nova and joined to <paramref name="channels"/>; <see cref="Sent"/> starts empty.</summary>
    public static Task<SessionHarness> ConnectedAsync(params string[] channels) =>
        ConnectedAsync(new HarnessOptions(), channels);

    /// <summary>As <see cref="ConnectedAsync(string[])"/>, with <paramref name="options"/>.</summary>
    public static async Task<SessionHarness> ConnectedAsync(HarnessOptions options, params string[] channels)
    {
        var h = new SessionHarness(options);
        await h.Manager.ConnectAsync(h.Session);
        h.Receive(":srv 001 nova :Welcome");
        h.Pump();
        foreach (var ch in channels) h.Receive($":nova!u@h JOIN {ch}");
        h.Sent.Clear();
        h._saves = 0;
        return h;
    }

    /// <summary>A second network, registered as nova, so that "another active network" can be tested.</summary>
    public async Task<NetworkSession> AddNetworkAsync(string name)
    {
        var s = Manager.AddNetwork(Entry(name));
        _sent[name] = [];
        await Manager.ConnectAsync(s);
        _clients[name].Receive(":srv 001 nova :Welcome");
        return s;
    }

    /// <summary>
    /// The connection drops and the same <see cref="NetworkSession"/> connects again with a new client, registered
    /// as nova (channels are not rejoined: send the JOINs). <see cref="Sent"/> keeps what was sent, minus the QUIT
    /// this call caused.
    /// </summary>
    public async Task ReconnectAsync()
    {
        int before = Sent.Count;
        await Session.DisconnectAsync();
        for (int i = Sent.Count - 1; i >= before; i--)
            if (Sent[i].StartsWith("QUIT", StringComparison.Ordinal)) Sent.RemoveAt(i);
        await Session.ConnectAsync();
        Client.Receive(":srv 001 nova :Welcome");
    }

    /// <summary>Runs the UI posts that are waiting (only with <see cref="HarnessOptions.QueuedUi"/>).</summary>
    public void Pump()
    {
        while (_ui.TryDequeue(out var a)) a();
    }

    /// <summary>Pumps every 10 ms until <paramref name="done"/> or <paramref name="timeout"/>; returns done().</summary>
    public async Task<bool> PumpUntilAsync(Func<bool> done, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            Pump();
            if (done()) return true;
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(10);
        }
    }

    /// <summary>Stops the manager's transfers and deletes the temp download and "~" folders (only ones made by <see cref="TestDcc"/>).</summary>
    public void Dispose()
    {
        Manager.Dispose();
        Pump();
        DeleteTemp(Dcc.DownloadFolder, TempPrefix);
        DeleteTemp(Dcc.HomeFolder, HomePrefix);
    }

    private static void DeleteTemp(string folder, string prefix)
    {
        if (!folder.StartsWith(prefix, StringComparison.Ordinal) || !Directory.Exists(folder)) return;
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }          // a transfer still closing its file: the OS temp cleanup takes it
        catch (UnauthorizedAccessException) { }
    }

    public void Receive(string line) => Client.Receive(line);

    /// <summary>Lines sent by the clients of <paramref name="network"/>.</summary>
    public List<string> SentOn(string network) => _sent[network];

    public IrcClient ClientOf(string network) => _clients[network];

    public Buffer Buffer(string name) =>
        Session.Buffers.Single(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<string> Texts(Buffer b) => b.Lines.Select(l => l.Text).ToList();

    private static NetworkEntry Entry(string name) => new() { Name = name, Host = $"irc.{name}.example" };

    private IrcClient CreateClient(IrcConnectionOptions options)
    {
        // NetworkEntry.ToConnectionOptions always sets DisplayName to the network name.
        string name = options.DisplayName ?? throw new InvalidOperationException("connection options without DisplayName");
        if (FailClients) throw new InvalidOperationException("harness: client creation fails");
        // A network the test did not register (a /connect one) is accepted.
        _sent.TryAdd(name, []);
        var client = new IrcClient(options, _sent[name].Add, Time);
        _clients[name] = client;
        return client;
    }
}
