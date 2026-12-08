using System.Net.Sockets;
using System.Text;

namespace SexyIRC.App.Model.Dcc;

/// <summary>A DCC CHAT line connection; callbacks run on pool threads (the caller posts them to the UI).</summary>
public sealed class DccChatConnection : IAsyncDisposable
{
    public const int MaxLineBytes = 4096;

    readonly Socket _socket;
    readonly NetworkStream _stream;
    readonly Action<string> _lineReceived;
    readonly Action<string?> _closed;
    readonly Action? _lineTruncated;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    Task _reading = Task.CompletedTask;
    int _closedOnce;
    int _disposed;

    /// closed runs exactly once: null when the peer or we closed the connection, otherwise the error text.
    public DccChatConnection(Socket socket, Action<string> lineReceived, Action<string?> closed, Action? lineTruncated = null)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _lineReceived = lineReceived;
        _closed = closed;
        _lineTruncated = lineTruncated;
    }

    public void Start() => _reading = Task.Run(ReadLoopAsync);

    /// UTF-8 + "\n"; anything from the first CR, LF or NUL on is dropped (as IrcClient.Send). Serialized with a SemaphoreSlim: concurrent calls never interleave.
    public async Task SendLineAsync(string text)
    {
        int cut = text.AsSpan().IndexOfAny('\r', '\n', '\0');
        byte[] bytes = Encoding.UTF8.GetBytes((cut < 0 ? text : text[..cut]) + "\n");
        try
        {
            await _sendLock.WaitAsync(_stop.Token);
            try
            {
                await _stream.WriteAsync(bytes, _stop.Token);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException && e is not DccException)
        {
            throw new DccException("la conexión está cerrada");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Shutdown();
        await _reading;   // never throws
        RaiseClosed(null);
    }

    async Task ReadLoopAsync()
    {
        string? error = null;
        var chunk = new byte[4096];
        // One more byte than the limit so a 4096-byte line can still end in "\r\n".
        var line = new byte[MaxLineBytes + 1];
        int len = 0;
        bool discarding = false;
        try
        {
            while (true)
            {
                int n = await _stream.ReadAsync(chunk, _stop.Token);
                if (n == 0) break;
                for (int i = 0; i < n; i++)
                {
                    byte b = chunk[i];
                    if (b == (byte)'\n')
                    {
                        if (!discarding)
                        {
                            int end = len > 0 && line[len - 1] == (byte)'\r' ? len - 1 : len;
                            if (end > MaxLineBytes) Truncated(line, end);
                            else _lineReceived(Encoding.UTF8.GetString(line, 0, end));
                        }
                        discarding = false;
                        len = 0;
                    }
                    else if (discarding)
                    {
                    }
                    else if (len == line.Length)
                    {
                        // Too long: keep the first 4096 bytes, drop the rest up to the next line break.
                        Truncated(line, len);
                        discarding = true;
                        len = 0;
                    }
                    else
                    {
                        line[len++] = b;
                    }
                }
            }
            if (len > 0 && !discarding)
            {
                if (len > MaxLineBytes) Truncated(line, len);
                else _lineReceived(Encoding.UTF8.GetString(line, 0, len));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception e)
        {
            // A reset, or a callback that threw: either way this chat is over.
            if (!_stop.IsCancellationRequested) error = e.InnerException is SocketException se ? se.Message : e.Message;
        }
        finally
        {
            Shutdown();
        }
        RaiseClosed(error);
    }

    // Shows the first MaxLineBytes bytes, backed up to a whole UTF-8 character, and reports the cut.
    void Truncated(byte[] line, int len)
    {
        int cut = MaxLineBytes;
        while (cut > 0 && cut < len && (line[cut] & 0xC0) == 0x80) cut--;
        _lineReceived(Encoding.UTF8.GetString(line, 0, cut));
        _lineTruncated?.Invoke();
    }

    void Shutdown()
    {
        _stop.Cancel();
        _stream.Dispose();
        _socket.Dispose();
    }

    void RaiseClosed(string? reason)
    {
        if (Interlocked.Exchange(ref _closedOnce, 1) == 0) _closed(reason);
    }
}
