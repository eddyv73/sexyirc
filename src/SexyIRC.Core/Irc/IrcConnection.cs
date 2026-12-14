using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;

namespace SexyIRC.Core.Irc;

/// <summary>
/// Low-level IRC transport: opens a TCP (optionally TLS) connection, reads CRLF-delimited
/// lines into parsed <see cref="IrcMessage"/> objects, and serialises outbound lines.
/// Knows nothing about IRC semantics — that lives in <see cref="IrcClient"/>.
/// </summary>
public sealed class IrcConnection : IAsyncDisposable
{
    private readonly IrcConnectionOptions _options;
    private readonly Channel<string> _sendQueue = System.Threading.Channels.Channel.CreateUnbounded<string>();
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    private TcpClient? _tcp;
    private bool _tlsStarted;
    private bool _certificateChecked;
    private Stream? _stream;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;
    private Task? _writeLoop;

    public IrcConnection(IrcConnectionOptions options) => _options = options;

    public bool IsConnected => _tcp?.Connected ?? false;

    /// <summary>Raised on the read-loop thread for every parsed line received.</summary>
    public event EventHandler<RawMessageEventArgs>? MessageReceived;

    /// <summary>Raised when the read loop ends (graceful or due to error).</summary>
    public event EventHandler<string?>? Disconnected;

    /// <summary>Local end of the TCP connection (to the proxy when there is one); null before connecting.</summary>
    public IPEndPoint? LocalEndPoint
    {
        get
        {
            try { return _tcp?.Client?.LocalEndPoint as IPEndPoint; }
            catch (ObjectDisposedException) { return null; }
        }
    }

    /// <summary>
    /// Opens the connection (and the TLS session). Throws <see cref="ConnectTimeoutException"/> when the TCP connection and
    /// the handshake together take longer than <see cref="IrcConnectionOptions.ConnectTimeout"/>.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var limit = new CancellationTokenSource();
        if (_options.ConnectTimeout > TimeSpan.Zero && _options.ConnectTimeout != Timeout.InfiniteTimeSpan)
            limit.CancelAfter(_options.ConnectTimeout);
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, limit.Token);
        try
        {
            await OpenAsync(connecting.Token).ConfigureAwait(false);
        }
        // Whatever a cut-off connect throws (a cancel, or an I/O error from the aborted handshake) is the timeout.
        catch (Exception) when (limit.IsCancellationRequested && !_cts.IsCancellationRequested)
        {
            _stream?.Dispose();
            _tcp?.Dispose();
            throw new ConnectTimeoutException(_options.ConnectTimeout, _tlsStarted);
        }

        _readLoop = Task.Run(() => ReadLoopAsync(_cts.Token));
        _writeLoop = Task.Run(() => WriteLoopAsync(_cts.Token));
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        if (_options.Proxy is { } proxy)
        {
            _tcp = await Socks5Client.ConnectAsync(proxy, _options.Host, _options.Port, _options.ProxyTimeout, ct).ConfigureAwait(false);
            _tcp.NoDelay = true;
        }
        else
        {
            _tcp = new TcpClient { NoDelay = true };
            await _tcp.ConnectAsync(_options.Host, _options.Port, ct).ConfigureAwait(false);
        }

        Stream stream = _tcp.GetStream();
        if (_options.UseTls)
        {
            _tlsStarted = true;
            var ssl = new SslStream(stream, leaveInnerStreamOpen: false, ValidateCertificate);
            try
            {
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = _options.Host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when ((ex is AuthenticationException or IOException) && !ct.IsCancellationRequested)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw new TlsFailureException(CertificateErrors, _certificateChecked,
                    !string.IsNullOrWhiteSpace(_options.CertificateFingerprint), ex);
            }
            stream = ssl;
        }
        _stream = stream;
    }

    /// <summary>The TCP connection was made and the TLS handshake had begun.</summary>
    public bool TlsStarted => _tlsStarted;

    /// <summary>Errors of the last certificate check (None when it passed or was not made).</summary>
    public SslPolicyErrors CertificateErrors { get; private set; }

    /// <summary>The exception that ended the read loop (null for a clean close or a cancel).</summary>
    public Exception? Error { get; private set; }

    private bool ValidateCertificate(object sender, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        CertificateErrors = errors;
        _certificateChecked = true;
        if (!string.IsNullOrWhiteSpace(_options.CertificateFingerprint))
            return cert is not null && CertificatePinning.Matches(cert, _options.CertificateFingerprint);
        return errors == SslPolicyErrors.None || _options.AllowInvalidCertificate;
    }

    /// <summary>Queues a raw line (without CRLF) for sending.</summary>
    public void Send(string line) => _sendQueue.Writer.TryWrite(line);

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        string? reason = null;
        try
        {
            using var reader = new StreamReader(_stream!, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) { reason = "Connection closed by server."; break; }
                if (line.Length == 0) continue;

                IrcMessage message;
                try { message = IrcMessageParser.Parse(line); }
                catch { continue; } // never let a malformed line kill the loop

                MessageReceived?.Invoke(this, new RawMessageEventArgs(message));
            }
        }
        catch (OperationCanceledException) { reason = null; }
        catch (Exception ex) { reason = ex.Message; Error = ex; }
        finally
        {
            Disconnected?.Invoke(this, reason);
        }
    }

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (string line in _sendQueue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_stream is null) break;
                byte[] bytes = Utf8.GetBytes(line + "\r\n");
                await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { /* surfaced via read-loop Disconnected */ }
    }

    public async Task DisconnectAsync()
    {
        // Let the queued lines (a QUIT) reach the server first; a stuck socket gets FlushTimeout, then is cut.
        _sendQueue.Writer.TryComplete();
        if (_writeLoop is not null)
            try { await _writeLoop.WaitAsync(FlushTimeout).ConfigureAwait(false); } catch { }
        try { _cts?.Cancel(); } catch { }
        try { if (_readLoop is not null) await _readLoop.ConfigureAwait(false); } catch { }
        try { if (_writeLoop is not null) await _writeLoop.ConfigureAwait(false); } catch { }
        _stream?.Dispose();
        _tcp?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _cts?.Dispose();
    }
}

/// <summary>The connection (TCP, then TLS) took longer than <see cref="IrcConnectionOptions.ConnectTimeout"/>.</summary>
public sealed class ConnectTimeoutException(TimeSpan limit, bool duringTls)
    : TimeoutException(duringTls ? $"TLS handshake not finished within {limit.TotalSeconds:0} s." : $"No connection within {limit.TotalSeconds:0} s.")
{
    /// <summary>The TCP connection was made: the TLS handshake is what did not finish (often a plain-text port).</summary>
    public bool DuringTls { get; } = duringTls;
}

/// <summary>The TLS handshake failed: the certificate was refused, or the other end does not speak TLS.</summary>
public sealed class TlsFailureException(SslPolicyErrors errors, bool certificateSeen, bool pinned, Exception inner)
    : AuthenticationException(inner.Message, inner)
{
    /// <summary>What was wrong with the certificate (None when it was fine or never arrived).</summary>
    public SslPolicyErrors CertificateErrors { get; } = errors;

    /// <summary>The server sent a certificate: TLS was spoken. False: the port most likely is plain text.</summary>
    public bool CertificateSeen { get; } = certificateSeen;

    /// <summary>The connection pins a fingerprint (a bouncer): a refusal means the certificate changed.</summary>
    public bool Pinned { get; } = pinned;

    /// <summary>The certificate was received and refused.</summary>
    public bool CertificateRejected => CertificateSeen && (Pinned || CertificateErrors != SslPolicyErrors.None);
}
