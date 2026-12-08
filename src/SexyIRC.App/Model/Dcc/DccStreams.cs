using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace SexyIRC.App.Model.Dcc;

/// <summary>A DCC failure; its message is shown after "falló …: ".</summary>
public sealed class DccException(string message) : IOException(message);

/// <summary>
/// DCC SEND over a connected stream. The peer is remote and hostile: we never read past the offered size, never write past
/// it, and every wait has a deadline. Timers come from the given TimeProvider and are created before the first await.
/// The caller owns (and disposes) the streams.
/// </summary>
internal static class DccStreams
{
    public const int ChunkSize = 16 * 1024;
    public static readonly TimeSpan FinalAckWait = TimeSpan.FromSeconds(30);
    static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(250);   // ≤ 4 UI updates per second

    /// Reads exactly size bytes into file, sending an ack after every read; extra bytes are ignored.
    /// progress is called at most 4 times per second (by time) and always once at the end.
    /// Throws DccException "incompleta: {got} de {size}" if the peer closes early, "sin datos durante {n} s" when idle.
    public static async Task<long> ReceiveFileAsync(Stream net, Stream file, long size, Action<long> progress,
        TimeProvider time, TimeSpan idle, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        using var idleCts = new CancellationTokenSource(idle, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, idleCts.Token);
        var report = new Throttle(time, progress);
        var buffer = new byte[ChunkSize];
        long got = 0;
        try
        {
            while (got < size)
            {
                int n;
                try
                {
                    n = await net.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ChunkSize, size - got)), linked.Token);
                }
                catch (IOException)
                {
                    n = 0;   // reset: same as a close
                }
                if (n == 0) throw Incomplete(got, size);
                await file.WriteAsync(buffer.AsMemory(0, n), linked.Token);
                got += n;
                idleCts.CancelAfter(idle);
                report.Maybe(got);
                try
                {
                    await net.WriteAsync(DccAck.Encode(got), linked.Token);
                }
                catch (IOException)
                {
                    // The peer went away: the next read says so, or we already have everything.
                }
            }
            await file.FlushAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && idleCts.IsCancellationRequested)
        {
            throw Idle(idle);
        }
        progress(got);
        return got;
    }

    /// Writes size bytes of file (stops there even if the file grew; if it ends early: DccException "el archivo cambió durante el envío") while draining acks; done when an ack
    /// completes the size, the peer closes, or FinalAckWait passes. A peer that acked part of it and closed: DccException
    /// "incompleta: {ack} de {size}" (one that never acks and closes is taken as done: old clients do that).
    public static async Task SendFileAsync(Stream net, Stream file, long size, Action<long> progress,
        TimeProvider time, TimeSpan idle, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        using var idleCts = new CancellationTokenSource(idle, time);
        using var finalCts = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);   // armed once everything is written
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, idleCts.Token);
        using var stopAcks = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        var report = new Throttle(time, progress);
        // Acks are read in parallel so a receiver that blocks on its ack writes never stalls; they do not rearm the idle
        // timer (a peer that only sends acks must not keep us waiting forever).
        var written = new StrongBox<long>();   // handed to the socket, read by the ack loop
        var acks = DrainAcksAsync(net, size, written, stopAcks.Token);
        var buffer = new byte[ChunkSize];
        long sent = 0;
        try
        {
            while (sent < size)
            {
                int n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ChunkSize, size - sent)), linked.Token);
                if (n == 0) throw new DccException("el archivo cambió durante el envío");
                Volatile.Write(ref written.Value, sent + n);   // before the write: its ack can come back before it returns
                try
                {
                    await net.WriteAsync(buffer.AsMemory(0, n), linked.Token);
                }
                catch (IOException e) when (e is not DccException)
                {
                    throw Incomplete(sent, size);
                }
                sent += n;
                idleCts.CancelAfter(idle);
                report.Maybe(sent);
            }
            progress(sent);
            finalCts.CancelAfter(FinalAckWait);
            try
            {
                long acked = await acks.WaitAsync(finalCts.Token);
                if (acked > 0 && acked < size) throw Incomplete(acked, size);
            }
            catch (OperationCanceledException) when (finalCts.IsCancellationRequested)
            {
                // No final ack and no close: old clients do that; everything was written.
            }
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && idleCts.IsCancellationRequested)
        {
            throw Idle(idle);
        }
        finally
        {
            stopAcks.Cancel();
            await acks;   // never throws
        }
    }

    /// TCP connect within timeout; DccException "no se pudo conectar ({mensaje})".
    public static async Task<Socket> ConnectAsync(IPEndPoint peer, TimeProvider time, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var socket = new Socket(peer.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(peer, linked.Token);
            return socket;
        }
        catch (Exception e)
        {
            socket.Dispose();
            if (e is OperationCanceledException && !ct.IsCancellationRequested)
                throw new DccException($"no se pudo conectar (sin respuesta en {Seconds(timeout)} s)");
            if (e is SocketException se) throw new DccException($"no se pudo conectar ({se.Message})");
            throw;
        }
    }

    /// Reads 4-byte acks until one (unwrapped past 4 GiB) reaches size, the peer closes or fails, or ct fires; returns the
    /// last total, never more than written (a backward or garbage ack would otherwise unwrap to a 4 GiB jump).
    static async Task<long> DrainAcksAsync(Stream net, long size, StrongBox<long> written, CancellationToken ct)
    {
        var ack = new byte[4];
        long total = 0;
        try
        {
            while (total < size)
            {
                if (await net.ReadAtLeastAsync(ack, 4, throwOnEndOfStream: false, ct) < 4) break;
                uint v = (uint)ack[0] << 24 | (uint)ack[1] << 16 | (uint)ack[2] << 8 | ack[3];
                // Acks are a running total modulo 2^32.
                total = Math.Min(total + unchecked(v - (uint)total), Volatile.Read(ref written.Value));
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        return total;
    }

    static DccException Incomplete(long got, long size) => new($"incompleta: {DccText.Size(got)} de {DccText.Size(size)}");

    static DccException Idle(TimeSpan idle) => new($"sin datos durante {Seconds(idle)} s");

    internal static string Seconds(TimeSpan t) => ((long)t.TotalSeconds).ToString(CultureInfo.InvariantCulture);

    /// Calls progress at most once per ProgressEvery (by the TimeProvider); the final call is the caller's.
    sealed class Throttle(TimeProvider time, Action<long> progress)
    {
        long _last = time.GetTimestamp();

        public void Maybe(long value)
        {
            if (time.GetElapsedTime(_last) < ProgressEvery) return;
            _last = time.GetTimestamp();
            progress(value);
        }
    }
}

/// <summary>Listens on bind:0 for one connection; stops listening as soon as AcceptOneAsync returns or throws.
/// The remote IP is not checked (cloaked hosts): a stranger that connects first within the window takes the slot (documented limit).</summary>
internal sealed class DccListener : IDisposable
{
    readonly Socket _socket;

    DccListener(Socket socket, int port)
    {
        _socket = socket;
        Port = port;
    }

    public static DccListener Start(IPAddress bind)
    {
        var socket = new Socket(bind.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(bind, 0));   // ephemeral port
            socket.Listen(1);
            return new DccListener(socket, ((IPEndPoint)socket.LocalEndPoint!).Port);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public int Port { get; }

    /// DccException "nadie se conectó en {n} s" on timeout.
    public async Task<Socket> AcceptOneAsync(TimeProvider time, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            return await _socket.AcceptAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DccException($"nadie se conectó en {DccStreams.Seconds(timeout)} s");
        }
        catch (SocketException e)
        {
            throw new DccException($"no se pudo recibir la conexión ({e.Message})");
        }
        finally
        {
            Dispose();   // one connection only: later ones are refused
        }
    }

    public void Dispose() => _socket.Dispose();
}
