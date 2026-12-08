using System.Collections.Concurrent;
using SexyIRC.Bouncer;
using SexyIRC.Core.Bouncer;
using SexyIRC.Core.Irc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

/// <summary>
/// Live test against a real IRC server with TLS and SASL (a self-signed certificate is accepted). Runs only when
/// <c>SEXYIRC_LIVE_SASL_PASSWORD</c> is set; the server comes from <c>SEXYIRC_LIVE_HOST</c>,
/// <c>SEXYIRC_LIVE_ACCOUNT</c> and <c>SEXYIRC_LIVE_CHANNEL</c>, so nothing about it is stored in the repository.
/// </summary>
public class LiveIntegrationTests : IAsyncLifetime
{
    internal const string PasswordVariable = "SEXYIRC_LIVE_SASL_PASSWORD";
    private const string Net = "homelab";
    private static readonly string Host = Environment.GetEnvironmentVariable("SEXYIRC_LIVE_HOST") ?? "localhost";
    private static readonly string Account = Environment.GetEnvironmentVariable("SEXYIRC_LIVE_ACCOUNT") ?? "nova";
    private const int IrcPort = 6697;
    private static readonly string Channel = Environment.GetEnvironmentVariable("SEXYIRC_LIVE_CHANNEL") ?? "#lobby";
    private const string BouncerPassword = "integration-secret";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-homelab-" + Guid.NewGuid().ToString("N"));
    private readonly string _tag = Random.Shared.Next(10_000, 99_999).ToString();
    private BouncerHost? _host;
    private IrcClient? _probe;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_probe is not null)
        {
            if (_probe.State == ConnectionState.Registered)
            {
                _probe.Quit("sexyirc integration test done");
                await Task.Delay(500);
            }
            await _probe.DisposeAsync();
        }
        if (_host is not null) await _host.DisposeAsync();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [LiveFact]
    public async Task ClientAway_ReceivesExactlyMissedMessages_WithOriginalTime()
    {
        string sasl = Environment.GetEnvironmentVariable(PasswordVariable)!;
        var config = new BouncerConfig
        {
            Listen = new ListenConfig { Address = "127.0.0.1", Port = 0 },
            User = Account,
            PasswordHash = PasswordHasher.Hash(BouncerPassword),
            Networks =
            [
                new BouncerNetwork
                {
                    Name = Net, Host = Host, Port = IrcPort, Tls = true, AllowInvalidCertificate = true,
                    Nick = Account, User = Account, RealName = Account,
                    Sasl = new SaslConfig { Account = Account, Password = sasl },
                    Channels = [Channel],
                },
            ],
        };
        _host = await BouncerHost.StartAsync(config, _dir, TextWriter.Null, CancellationToken.None);
        var upstream = _host.Upstreams[Net];
        await WaitUntilAsync(() => upstream.Client?.GetChannel(Channel) is not null, "bouncer joined " + Channel);
        string bouncerNick = upstream.Client!.Nick;

        // The probe: an ordinary second user on homelab, recording the server's own time for each of its messages.
        var echoes = new ConcurrentDictionary<string, string>();
        _probe = new IrcClient(new IrcConnectionOptions
        {
            Host = Host, Port = IrcPort, UseTls = true, AllowInvalidCertificate = true,
            Nick = "xcv2probe" + _tag, User = "xcv2probe", RealName = "sexyirc probe",
            AutoJoinChannels = [Channel],
        });
        _probe.RawMessage += (_, e) =>
        {
            var m = e.Message;
            if (m.Command == "PRIVMSG" && m.SourceNick == _probe.Nick && m.Tags.TryGetValue("time", out var t) && t is not null)
                echoes[m.GetParam(1) ?? ""] = t;
        };
        await _probe.ConnectAsync();
        await WaitUntilAsync(() => _probe.GetChannel(Channel) is not null, "probe joined " + Channel);
        string probeNick = _probe.Nick;

        // Client A attaches and acknowledges a live line, so the bouncer knows what it has already seen.
        var a = await AttachAsync();
        string before = $"before {_tag}";
        _probe.SendMessage(Channel, before);
        await a.ReadThroughAsync(l => l.Contains(before, StringComparison.Ordinal), Timeout);
        await AnswerDeliveryPingAsync(a);
        await WaitUntilAsync(() => _host.State.GetLastDelivered(Net, "itest") is not null, "client A acknowledged");
        await a.SendAsync("QUIT :lid closed");
        await a.ReadUntilClosedAsync(Timeout);
        await a.DisposeAsync();

        // While A is away: two channel messages and one private message to the bouncer's nick.
        string[] texts = [$"uno {_tag}", $"dos {_tag}", $"privado {_tag}"];
        _probe.SendMessage(Channel, texts[0]);
        _probe.SendMessage(Channel, texts[1]);
        _probe.SendMessage(bouncerNick, texts[2]);
        await WaitUntilAsync(() => texts.All(echoes.ContainsKey), "probe echoes");
        await WaitUntilAsync(() =>
            _host.History.ReadLast(Net, Channel, 50).Count(m => m.SourceNick == probeNick && m.Command == "PRIVMSG") == 3
            && _host.History.ReadLast(Net, probeNick, 50).Any(m => m.Command == "PRIVMSG"), "bouncer stored the messages");

        // A comes back: exactly those three, in order, with the server's original time, no duplicates.
        var again = await AttachAsync();
        var lines = await again.ReadThroughAsync(IsPing, Timeout);
        var replayed = lines.Select(IrcMessageParser.Parse)
            .Where(m => m.Command == "PRIVMSG" && m.SourceNick == probeNick)
            .ToList();

        Assert.Equal(texts, replayed.Select(m => m.GetParam(1)));
        Assert.Equal([Channel, Channel, bouncerNick], replayed.Select(m => m.GetParam(0)));
        Assert.Equal(texts.Select(t => echoes[t]), replayed.Select(m => m.Tags["time"]));
        Assert.DoesNotContain(lines, l => l.Contains(before, StringComparison.Ordinal));
        await again.DisposeAsync();
    }

    private async Task<TlsTestClient> AttachAsync()
    {
        var c = await TlsTestClient.ConnectAsync(_host!.Port);
        await c.SendAsync("CAP LS 302", "CAP REQ :server-time", $"PASS {BouncerPassword}", $"NICK {Account}",
            $"USER {Account}/{Net}@itest 0 * :{Account}", "CAP END");
        await c.ExpectAsync(l => IrcMessageParser.Parse(l).Command is "376" or "422", Timeout);
        return c;
    }

    /// <summary>Answers the PING the bouncer sends after a delivery, which acknowledges what was received.</summary>
    private static async Task AnswerDeliveryPingAsync(TlsTestClient c)
    {
        string ping = await c.ExpectAsync(IsPing, Timeout);
        await c.SendAsync($"PONG :{IrcMessageParser.Parse(ping).Parameters[^1]}");
    }

    private static bool IsPing(string line) => IrcMessageParser.Parse(line).Command == "PING";

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (condition()) return;
            }
            catch (InvalidOperationException) { } // client state mutated concurrently; poll again
            await Task.Delay(50);
        }
        throw new TimeoutException($"Timed out waiting for: {what}.");
    }
}

/// <summary>A fact that is skipped unless the homelab SASL password is provided through the environment.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(LiveIntegrationTests.PasswordVariable)))
            Skip = $"Set {LiveIntegrationTests.PasswordVariable} to run the live homelab test.";
    }
}
