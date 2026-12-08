using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace SexyIRC.Tests.Support;

/// <summary>Downstream IRC client for bouncer tests: TLS to 127.0.0.1, accepts any server certificate.</summary>
public sealed class TlsTestClient : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private readonly StreamReader _reader;

    private TlsTestClient(TcpClient tcp, SslStream ssl)
    {
        _tcp = tcp;
        _ssl = ssl;
        _reader = new StreamReader(ssl, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
    }

    public static async Task<TlsTestClient> ConnectAsync(int port)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("localhost");
        return new TlsTestClient(tcp, ssl);
    }

    public async Task SendAsync(params string[] lines)
    {
        foreach (string line in lines)
            await _ssl.WriteAsync(Utf8.GetBytes(line + "\r\n"));
        await _ssl.FlushAsync();
    }

    /// <summary>Next line from the bouncer. Throws <see cref="TimeoutException"/> or <see cref="EndOfStreamException"/>.</summary>
    public async Task<string> ReadLineAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            return await _reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException("Bouncer closed the connection.");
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

    /// <summary>Reads lines until <paramref name="pred"/> matches, returning every line read (including the match).</summary>
    public async Task<List<string>> ReadThroughAsync(Func<string, bool> pred, TimeSpan timeout)
    {
        var lines = new List<string>();
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException($"Expected line not received within {timeout}.");
            string line = await ReadLineAsync(left);
            lines.Add(line);
            if (pred(line)) return lines;
        }
    }

    /// <summary>Reads until the bouncer closes the connection and returns every line received.</summary>
    public async Task<List<string>> ReadUntilClosedAsync(TimeSpan timeout)
    {
        var lines = new List<string>();
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException($"Connection not closed within {timeout}.");
            try
            {
                lines.Add(await ReadLineAsync(left));
            }
            catch (Exception e) when (e is EndOfStreamException or IOException)
            {
                return lines;
            }
        }
    }

    /// <summary>Closes the socket abruptly (RST).</summary>
    public void Drop()
    {
        try { _tcp.Client.LingerState = new LingerOption(true, 0); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        _tcp.Close();
    }

    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        _ssl.Dispose();
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
