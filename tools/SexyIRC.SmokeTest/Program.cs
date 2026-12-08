using SexyIRC.Core.Irc;

// End-to-end smoke test: connect to Libera.Chat over TLS, register, join a channel,
// print everything we observe for a few seconds, then quit cleanly.
//
// Usage: dotnet run [nick] [#channel] [seconds]

string nick = args.Length > 0 ? args[0] : $"xcv2_{Random.Shared.Next(1000, 9999)}";
string channel = args.Length > 1 ? args[1] : "#sexyirc-test";
int seconds = args.Length > 2 && int.TryParse(args[2], out var s) ? s : 20;

var options = new IrcConnectionOptions
{
    Host = "irc.libera.chat",
    Port = 6697,
    UseTls = true,
    Nick = nick,
    User = "sexyirc",
    RealName = "SexyIRC smoke test",
    AutoJoinChannels = new[] { channel },
};

await using var client = new IrcClient(options);

client.StateChanged += (_, e) =>
    Console.WriteLine($"[state] {e.State}{(e.Detail is null ? "" : $" — {e.Detail}")}");

client.ServerNotice += (_, e) =>
{
    if (!string.IsNullOrWhiteSpace(e.Text)) Console.WriteLine($"[server] {e.Text}");
};

client.Joined += (_, e) =>
    Console.WriteLine($"[join]  {e.Nick} -> {e.Channel}");

client.Parted += (_, e) =>
    Console.WriteLine($"[part]  {e.Nick} <- {e.Channel}{(e.Reason is null ? "" : $" ({e.Reason})")}");

client.TopicChanged += (_, e) =>
    Console.WriteLine($"[topic] {e.Channel}: {e.Topic}");

client.UserListChanged += (_, e) =>
{
    var ch = client.GetChannel(e.Channel);
    Console.WriteLine($"[names] {e.Channel} has {ch?.UserCount ?? 0} users: " +
                      string.Join(", ", (ch?.Users ?? []).Take(15).Select(u => u.Display)));
};

client.ChatMessage += (_, e) =>
{
    string kind = e.IsNotice ? "notice" : e.IsAction ? "action" : "msg";
    string body = e.IsAction ? $"* {e.Sender} {e.Text}" : $"<{e.Sender}> {e.Text}";
    Console.WriteLine($"[{kind}] ({e.Target}) {body}");
};

Console.WriteLine($"Connecting to {options.Host}:{options.Port} as {nick}, joining {channel}...");
await client.ConnectAsync();

// Once registered, send a hello line to the channel as a round-trip check.
client.StateChanged += async (_, e) =>
{
    if (e.State == ConnectionState.Registered)
    {
        await Task.Delay(2000);
        client.SendMessage(channel, "hello from SexyIRC core 👋");
    }
};

await Task.Delay(TimeSpan.FromSeconds(seconds));

Console.WriteLine("Quitting...");
client.Quit("SexyIRC smoke test done");
await Task.Delay(500);
Console.WriteLine("Done.");
