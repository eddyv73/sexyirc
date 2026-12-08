using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SexyIRC.Tests.Support;

/// <summary>
/// How <see cref="FakeSocks5Server"/> answers: the method it picks, whether it accepts the login, the CONNECT
/// reply code and bound-address type, and the misbehaviours (silence, a close after the greeting, a raw
/// greeting reply, a non-zero RSV, a wrong sub-negotiation version).
/// </summary>
public sealed record Socks5Script(
    byte Method = 0x00,
    bool AcceptLogin = true,
    byte Reply = 0x00,
    byte BoundAddressType = 0x01,
    bool Silent = false,
    bool CloseAfterGreeting = false,
    byte[]? RawGreetingReply = null,
    byte Rsv = 0x00,
    byte AuthReplyVersion = 0x01);

/// <summary>
/// One-connection SOCKS5 proxy on 127.0.0.1 with an ephemeral port. It records what the client asked for
/// and, after a 0x00 reply, hands the stream to the test as <see cref="Tunnel"/> to play the IRC server.
/// </summary>
public sealed class FakeSocks5Server : IAsyncDisposable
{
    private readonly Socks5Script _script;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<Stream> _tunnel = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _loop;
    private TcpClient? _tcp;

    public FakeSocks5Server(Socks5Script script)
    {
        _script = script;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(RunAsync);
    }

    public int Port { get; }

    /// <summary>Methods offered in the client's greeting; null until it arrives.</summary>
    public byte[]? Methods { get; private set; }

    public byte AddressType { get; private set; }
    public string? RequestedHost { get; private set; }
    public int RequestedPort { get; private set; }
    public string? User { get; private set; }
    public string? Password { get; private set; }

    /// <summary>The connection after a 0x00 reply: whatever is written here reaches the client.</summary>
    public Task<Stream> Tunnel => _tunnel.Task;

    private async Task RunAsync()
    {
        var ct = _cts.Token;
        try
        {
            _tcp = await _listener.AcceptTcpClientAsync(ct);
            var s = _tcp.GetStream();

            var head = await ReadAsync(s, 2, ct);
            Methods = await ReadAsync(s, head[1], ct);

            if (_script.Silent) { await HoldAsync(ct); return; }
            if (_script.RawGreetingReply is { } raw)
            {
                await s.WriteAsync(raw, ct);
                _tcp.Client.Shutdown(SocketShutdown.Send);
                await HoldAsync(ct);
                return;
            }

            await s.WriteAsync(new byte[] { 0x05, _script.Method }, ct);
            if (_script.CloseAfterGreeting)
            {
                // Wait until the client's next message is here and close without reading it: an abortive
                // close with unread data is a reset, not a clean EOF.
                for (int i = 0; i < 200 && _tcp.Available == 0; i++) await Task.Delay(10, ct);
                _tcp.Client.LingerState = new LingerOption(true, 0);
                _tcp.Close();
                return;
            }
            if (_script.Method == 0xFF) { await HoldAsync(ct); return; }

            if (_script.Method == 0x02)
            {
                var ver = await ReadAsync(s, 2, ct);
                User = Encoding.UTF8.GetString(await ReadAsync(s, ver[1], ct));
                var plen = await ReadAsync(s, 1, ct);
                Password = Encoding.UTF8.GetString(await ReadAsync(s, plen[0], ct));
                await s.WriteAsync(new byte[] { _script.AuthReplyVersion, (byte)(_script.AcceptLogin ? 0x00 : 0x01) }, ct);
                if (!_script.AcceptLogin || _script.AuthReplyVersion != 0x01) { await HoldAsync(ct); return; }
            }

            var req = await ReadAsync(s, 4, ct);
            AddressType = req[3];
            RequestedHost = req[3] switch
            {
                0x01 => new IPAddress(await ReadAsync(s, 4, ct)).ToString(),
                0x04 => new IPAddress(await ReadAsync(s, 16, ct)).ToString(),
                0x03 => Encoding.ASCII.GetString(await ReadAsync(s, (await ReadAsync(s, 1, ct))[0], ct)),
                _ => null,
            };
            var port = await ReadAsync(s, 2, ct);
            RequestedPort = (port[0] << 8) | port[1];

            byte[] bound = _script.BoundAddressType switch
            {
                0x03 => [13, .. "proxy.example"u8],
                0x04 => IPAddress.IPv6Loopback.GetAddressBytes(),
                _ => IPAddress.Loopback.GetAddressBytes(),
            };
            await s.WriteAsync((byte[])[0x05, _script.Reply, _script.Rsv, _script.BoundAddressType, .. bound, 0x1F, 0x90], ct);
            if (_script.Reply == 0x00) _tunnel.TrySetResult(s);
            await HoldAsync(ct);
        }
        catch (Exception e)
        {
            _tunnel.TrySetException(e);
        }
    }

    private static async Task<byte[]> ReadAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    private static Task HoldAsync(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        _tcp?.Close();
        try { await _loop; }
        catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
