using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SexyIRC.Tests.Support;

/// <summary>Plain-text IRC server on 127.0.0.1 with an ephemeral port, scripted by tests.</summary>
public sealed class FakeIrcServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly ConcurrentBag<FakeIrcConnection> _connections = [];

    public FakeIrcServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    /// <summary>Waits for the next client connection; throws <see cref="TimeoutException"/> if none arrives in time.</summary>
    public async Task<FakeIrcConnection> AcceptAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var tcp = await _listener.AcceptTcpClientAsync(cts.Token);
            var conn = new FakeIrcConnection(tcp);
            _connections.Add(conn);
            return conn;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            throw new TimeoutException($"No connection accepted within {timeout}.");
        }
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        foreach (var c in _connections) c.Drop();
        return ValueTask.CompletedTask;
    }
}

/// <summary>One accepted client connection: read what the client sends, send it server lines.</summary>
public sealed class FakeIrcConnection
{
    public const string ServerName = "fake.server";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly TcpClient _tcp;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    internal FakeIrcConnection(TcpClient tcp)
    {
        _tcp = tcp;
        var stream = tcp.GetStream();
        _reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        _writer = new StreamWriter(stream, Utf8, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
    }

    /// <summary>Nick the client registered with (set by <see cref="RegisterAsync"/>).</summary>
    public string? Nick { get; private set; }

    /// <summary>Next line from the client. Throws <see cref="TimeoutException"/> or <see cref="EndOfStreamException"/>.</summary>
    public async Task<string> ReadLineAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            return await _reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException("Client closed the connection.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            throw new TimeoutException($"No line received within {timeout}.");
        }
    }

    /// <summary>Reads lines until one matches <paramref name="pred"/> and returns it; the timeout covers the whole wait.</summary>
    public async Task<string> ExpectAsync(Func<string, bool> pred, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException($"Expected line not received within {timeout}.");
            string line = await ReadLineAsync(left);
            if (pred(line)) return line;
        }
    }

    public async Task SendAsync(string line)
    {
        await _writeLock.WaitAsync();
        try { await _writer.WriteLineAsync(line); }
        finally { _writeLock.Release(); }
    }

    /// <summary>
    /// Answers the client's registration burst: <c>CAP LS</c> with <paramref name="caps"/> (space separated,
    /// may be empty), ACKs every <c>CAP REQ</c>, and once NICK, USER and <c>CAP END</c> have arrived sends
    /// RPL_WELCOME (001). Returns the registered nick.
    /// </summary>
    public async Task<string> RegisterAsync(string caps = "", TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        string? nick = null;
        bool user = false, capEnd = false;
        while (nick is null || !user || !capEnd)
        {
            string line = await ReadLineAsync(deadline - DateTime.UtcNow);
            string[] words = line.Split(' ');
            switch (words[0])
            {
                case "CAP" when words.Length > 1 && words[1] == "LS":
                    await SendAsync($":{ServerName} CAP * LS :{caps}");
                    break;
                case "CAP" when words.Length > 1 && words[1] == "REQ":
                    await SendAsync($":{ServerName} CAP * ACK {string.Join(' ', words[2..])}");
                    break;
                case "CAP" when words.Length > 1 && words[1] == "END":
                    capEnd = true;
                    break;
                case "NICK" when words.Length > 1:
                    nick = words[1];
                    break;
                case "USER":
                    user = true;
                    break;
            }
        }
        Nick = nick;
        await SendAsync($":{ServerName} 001 {nick} :Welcome to the fake network {nick}");
        return nick;
    }

    /// <summary>Closes the socket abruptly (RST), as a network failure would. Safe to call more than once.</summary>
    public void Drop()
    {
        if (_tcp.Client is { } socket)
        {
            try { socket.LingerState = new LingerOption(true, 0); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
        _tcp.Close();
    }
}
