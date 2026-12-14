using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SexyIRC.App.Model.Dcc;
using SexyIRC.Tests.Support;

namespace SexyIRC.Tests;

public sealed class DccStreamsTests : IDisposable
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sexyirc-dcc-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _owned = [];

    public DccStreamsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in _owned) d.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A connected loopback pair (a, b); both are disposed with the test.</summary>
    private async Task<(Socket A, Socket B)> PairAsync()
    {
        using var listener = DccListener.Start(IPAddress.Loopback);
        var accept = listener.AcceptOneAsync(TimeProvider.System, Ten, default);
        var a = await DccStreams.ConnectAsync(new(IPAddress.Loopback, listener.Port), TimeProvider.System, Ten, default);
        _owned.Add(a);
        var b = await accept;
        _owned.Add(b);
        return (a, b);
    }

    private static async Task<string> ReadLineAsync(Stream s)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        using var cts = new CancellationTokenSource(Ten);
        while (await s.ReadAsync(one, cts.Token) == 1 && one[0] != (byte)'\n') bytes.Add(one[0]);
        return Encoding.UTF8.GetString([.. bytes]) + "\n";
    }

    private static Task WithinAsync(Task t) => t.WaitAsync(Ten);

    private static Task<T> WithinAsync<T>(Task<T> t) => t.WaitAsync(Ten);

    [Fact] public async Task SendAndReceive_100KB_IdenticalBytes()
    {
        var data = RandomNumberGenerator.GetBytes(100_000);
        using var listener = DccListener.Start(IPAddress.Loopback);
        var accept = listener.AcceptOneAsync(TimeProvider.System, Ten, default);
        using var client = await DccStreams.ConnectAsync(new(IPAddress.Loopback, listener.Port), TimeProvider.System, Ten, default);
        using var server = await accept;
        var received = new MemoryStream();
        long last = 0;
        await WithinAsync(Task.WhenAll(
            DccStreams.SendFileAsync(new NetworkStream(server), new MemoryStream(data), data.Length, _ => { }, TimeProvider.System, Ten, default),
            DccStreams.ReceiveFileAsync(new NetworkStream(client), received, data.Length, n => last = n, TimeProvider.System, Ten, default)));
        Assert.Equal(data, received.ToArray());
        Assert.Equal(100_000, last);
    }

    [Fact] public async Task SendAndReceive_ThroughFilesInTheTempFolder()
    {
        var data = RandomNumberGenerator.GetBytes(70_000);
        string src = Path.Combine(_dir, "a.bin"), dst = Path.Combine(_dir, "b.bin");
        await File.WriteAllBytesAsync(src, data);
        var (a, b) = await PairAsync();
        await using (var input = File.OpenRead(src))
        await using (var output = File.Create(dst))
        {
            await WithinAsync(Task.WhenAll(
                DccStreams.SendFileAsync(new NetworkStream(a), input, data.Length, _ => { }, TimeProvider.System, Ten, default),
                DccStreams.ReceiveFileAsync(new NetworkStream(b), output, data.Length, _ => { }, TimeProvider.System, Ten, default)));
        }
        Assert.Equal(data, await File.ReadAllBytesAsync(dst));
    }

    [Fact] public async Task Receiver_AcksTheRunningTotal()
    {
        var (sender, receiver) = await PairAsync();
        var raw = new NetworkStream(sender);
        var receive = DccStreams.ReceiveFileAsync(new NetworkStream(receiver), new MemoryStream(), 3000, _ => { }, TimeProvider.System, Ten, default);
        for (int i = 0; i < 3; i++)
        {
            await raw.WriteAsync(new byte[1000]);
            await Task.Delay(20);
        }
        Assert.Equal(3000, await WithinAsync(receive));
        receiver.Shutdown(SocketShutdown.Both);

        var acks = new MemoryStream();
        await WithinAsync(raw.CopyToAsync(acks));
        var all = acks.ToArray();
        Assert.True(all.Length >= 4 && all.Length % 4 == 0);
        Assert.Equal(new byte[] { 0, 0, 0x0B, 0xB8 }, all[^4..]);
    }

    [Fact] public async Task PeerClosesEarly_ThrowsIncomplete()
    {
        var (sender, receiver) = await PairAsync();
        var receive = DccStreams.ReceiveFileAsync(new NetworkStream(receiver), new MemoryStream(), 1000, _ => { }, TimeProvider.System, Ten, default);
        await sender.SendAsync(new byte[500]);
        await Task.Delay(50);
        sender.Shutdown(SocketShutdown.Both);
        sender.Close();
        var ex = await Assert.ThrowsAsync<DccException>(() => WithinAsync(receive));
        Assert.Equal("incompleta: 500 B de 1000 B", ex.Message);
    }

    [Fact] public async Task PeerSendsMore_StopsAtSize()
    {
        var (sender, receiver) = await PairAsync();
        var file = new MemoryStream();
        await sender.SendAsync(new byte[1500]);
        long got = await WithinAsync(DccStreams.ReceiveFileAsync(new NetworkStream(receiver), file, 1000, _ => { }, TimeProvider.System, Ten, default));
        Assert.Equal(1000, got);
        Assert.Equal(1000, file.Length);
    }

    [Fact] public async Task Idle_TimesOut()
    {
        var (_, receiver) = await PairAsync();
        var time = new ManualTimeProvider();
        var receive = DccStreams.ReceiveFileAsync(new NetworkStream(receiver), new MemoryStream(), 1000, _ => { }, time, TimeSpan.FromSeconds(60), default);
        time.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(50);
        Assert.False(receive.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));
        var ex = await Assert.ThrowsAsync<DccException>(() => WithinAsync(receive));
        Assert.Equal("sin datos durante 60 s", ex.Message);
    }

    [Fact] public async Task Cancel_ThrowsOperationCanceled()
    {
        var (_, receiver) = await PairAsync();
        using var cts = new CancellationTokenSource();
        var receive = DccStreams.ReceiveFileAsync(new NetworkStream(receiver), new MemoryStream(), 1000, _ => { }, TimeProvider.System, Ten, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithinAsync(receive));
    }

    [Fact] public async Task Listener_TimesOut_AndStopsListening()
    {
        var time = new ManualTimeProvider();
        using var listener = DccListener.Start(IPAddress.Loopback);
        var accept = listener.AcceptOneAsync(time, TimeSpan.FromSeconds(120), default);
        time.Advance(TimeSpan.FromSeconds(120));
        var ex = await Assert.ThrowsAsync<DccException>(() => WithinAsync(accept));
        Assert.Equal("nadie se conectó en 120 s", ex.Message);
        using var late = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await Assert.ThrowsAsync<SocketException>(() => late.ConnectAsync(IPAddress.Loopback, listener.Port));
    }

    [Fact] public async Task Listener_TakesOnlyOneConnection()
    {
        using var listener = DccListener.Start(IPAddress.Loopback);
        var accept = listener.AcceptOneAsync(TimeProvider.System, Ten, default);
        using var first = await DccStreams.ConnectAsync(new(IPAddress.Loopback, listener.Port), TimeProvider.System, Ten, default);
        using var server = await WithinAsync(accept);
        var ex = await Assert.ThrowsAsync<DccException>(() =>
            DccStreams.ConnectAsync(new(IPAddress.Loopback, listener.Port), TimeProvider.System, Ten, default));
        Assert.StartsWith("no se pudo conectar (", ex.Message);
    }

    [Fact] public async Task Connect_NobodyListening_Fails()
    {
        int port;
        using (var l = DccListener.Start(IPAddress.Loopback)) port = l.Port;
        var ex = await Assert.ThrowsAsync<DccException>(() =>
            DccStreams.ConnectAsync(new(IPAddress.Loopback, port), TimeProvider.System, Ten, default));
        Assert.StartsWith("no se pudo conectar (", ex.Message);
    }

    [Fact] public async Task Sender_PeerCloseAfterAllBytes_IsDone()
    {
        var (sender, receiver) = await PairAsync();
        var send = DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[50_000]), 50_000, _ => { }, TimeProvider.System, Ten, default);
        var buf = new byte[50_000];
        await new NetworkStream(receiver).ReadExactlyAsync(buf);
        receiver.Shutdown(SocketShutdown.Both);
        receiver.Close();
        await WithinAsync(send);
    }

    [Fact] public async Task Sender_NoAckNoClose_IsDoneAfterFinalAckWait()
    {
        var (sender, receiver) = await PairAsync();
        var time = new ManualTimeProvider();
        var start = time.GetUtcNow();
        var send = DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[1000]), 1000, _ => { }, time, TimeSpan.FromHours(1), default);
        var buf = new byte[1000];
        await new NetworkStream(receiver).ReadExactlyAsync(buf);
        await Task.Delay(50);
        Assert.False(send.IsCompleted);
        // The final wait starts once everything is written; step the clock until it gives up.
        for (int i = 0; i < 200 && !send.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }
        await WithinAsync(send);
        Assert.True(time.GetUtcNow() - start >= DccStreams.FinalAckWait);
    }

    [Fact] public async Task Sender_AckOfTheWholeSize_IsDone()
    {
        var (sender, receiver) = await PairAsync();
        var time = new ManualTimeProvider();
        var send = DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[3000]), 3000, _ => { }, time, TimeSpan.FromHours(1), default);
        var net = new NetworkStream(receiver);
        await net.ReadExactlyAsync(new byte[3000]);
        await net.WriteAsync(DccAck.Encode(3000));
        await WithinAsync(send);
    }

    // An ack below the size and then a close: the receiver did not get (or keep) everything.
    [Fact] public async Task Sender_PartialAckThenClose_IsIncomplete()
    {
        var (sender, receiver) = await PairAsync();
        var send = DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[3000]), 3000, _ => { }, TimeProvider.System, Ten, default);
        var net = new NetworkStream(receiver);
        await net.ReadExactlyAsync(new byte[3000]);
        await net.WriteAsync(DccAck.Encode(1000));
        receiver.Shutdown(SocketShutdown.Both);
        receiver.Close();
        var e = await Assert.ThrowsAsync<DccException>(() => WithinAsync(send));
        Assert.Equal($"incompleta: {DccText.Size(1000)} de {DccText.Size(3000)}", e.Message);
    }

    // An ack that goes backwards would unwrap to a 4 GiB jump: it is clamped to what was sent, never "done".
    [Fact] public async Task Sender_BackwardAck_IsClampedToWhatWasSent()
    {
        var (sender, receiver) = await PairAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderNet = new AckReadWatch(new NetworkStream(sender), ackBytes: 8);
        var send = DccStreams.SendFileAsync(senderNet, new GatedStream(3000, 1000, gate.Task), 3000, _ => { }, TimeProvider.System, Ten, default);
        var net = new NetworkStream(receiver);
        await net.ReadExactlyAsync(new byte[1000]);
        await net.WriteAsync(DccAck.Encode(500));
        await net.WriteAsync(DccAck.Encode(400));
        await WithinAsync(senderNet.Consumed);   // the sender has applied both acks while only 1000 bytes are out
        gate.SetResult();
        await net.ReadExactlyAsync(new byte[2000]);
        receiver.Shutdown(SocketShutdown.Both);
        receiver.Close();
        var e = await Assert.ThrowsAsync<DccException>(() => WithinAsync(send));
        Assert.Equal($"incompleta: {DccText.Size(1000)} de {DccText.Size(3000)}", e.Message);
    }

    /// <summary>
    /// Passes everything through; <see cref="Consumed"/> completes when a read starts after <c>ackBytes</c> were read,
    /// i.e. once the ack loop has applied all of them (it computes the total before reading again).
    /// </summary>
    private sealed class AckReadWatch(Stream inner, long ackBytes) : Stream
    {
        private readonly TaskCompletionSource _consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _read;
        public Task Consumed => _consumed.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => inner.WriteAsync(buffer, ct);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Interlocked.Read(ref _read) >= ackBytes) _consumed.TrySetResult();
            int n = await inner.ReadAsync(buffer, ct);
            Interlocked.Add(ref _read, n);
            return n;
        }
    }

    /// <summary>size zero bytes; reads past <c>gate</c> wait for <c>open</c>.</summary>
    private sealed class GatedStream(long size, long gate, Task open) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => size;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_position >= gate) await open.WaitAsync(ct);
            long end = _position < gate ? gate : size;
            int n = (int)Math.Min(buffer.Length, end - _position);
            buffer.Span[..n].Clear();
            _position += n;
            return n;
        }
    }

    [Fact] public async Task SendFile_FileShrinks_Fails()
    {
        var (sender, receiver) = await PairAsync();
        var drain = new NetworkStream(receiver).CopyToAsync(Stream.Null);
        var ex = await Assert.ThrowsAsync<DccException>(() => WithinAsync(
            DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[600]), 1000, _ => { }, TimeProvider.System, Ten, default)));
        Assert.Equal("el archivo cambió durante el envío", ex.Message);
    }

    [Fact] public async Task SendFile_FileGrew_SendsOnlyTheSize()
    {
        var (sender, receiver) = await PairAsync();
        var send = DccStreams.SendFileAsync(new NetworkStream(sender), new MemoryStream(new byte[1500]), 1000, _ => { }, TimeProvider.System, Ten, default);
        var got = new MemoryStream();
        var net = new NetworkStream(receiver);
        await net.ReadExactlyAsync(new byte[1000]);
        await net.WriteAsync(DccAck.Encode(1000));
        await WithinAsync(send);
        sender.Shutdown(SocketShutdown.Both);
        await WithinAsync(net.CopyToAsync(got));
        Assert.Equal(0, got.Length);
    }

    [Fact] public async Task Receive_Progress_IsRateLimited()
    {
        var (sender, receiver) = await PairAsync();
        var time = new ManualTimeProvider();
        var calls = new List<long>();
        var receive = DccStreams.ReceiveFileAsync(new NetworkStream(receiver), new MemoryStream(), 102_400, calls.Add, time, Ten, default);
        for (int i = 0; i < 10; i++)
        {
            await sender.SendAsync(new byte[10_240]);
            await Task.Delay(5);
        }
        Assert.Equal(102_400, await WithinAsync(receive));
        Assert.InRange(calls.Count, 1, 2);
        Assert.Equal(102_400, calls[^1]);
    }

    [Fact] public async Task Chat_LinesBothWays_AndCrLfCut()
    {
        var (mine, theirs) = await PairAsync();
        var lines = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var chat = new DccChatConnection(mine, l => lines.TrySetResult(l), _ => { });
        chat.Start();
        var other = new NetworkStream(theirs);

        await chat.SendLineAsync("hola\r\nQUIT x");
        Assert.Equal("hola\n", await ReadLineAsync(other));

        await other.WriteAsync("hola nova\r\n"u8.ToArray());
        Assert.Equal("hola nova", await WithinAsync(lines.Task));
    }

    [Fact] public async Task Chat_LongLine_IsCutAt4096Bytes()
    {
        var (mine, theirs) = await PairAsync();
        var lines = new List<string>();
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int truncated = 0;
        await using var chat = new DccChatConnection(mine, l => { lock (lines) { lines.Add(l); if (lines.Count == 2) second.TrySetResult(); } },
            _ => { }, () => Interlocked.Increment(ref truncated));
        chat.Start();
        await theirs.SendAsync(Encoding.ASCII.GetBytes(new string('a', 5000) + "\n" + "fin\n"));
        await WithinAsync(second.Task);
        Assert.Equal([new string('a', DccChatConnection.MaxLineBytes), "fin"], lines);
        Assert.Equal(1, truncated);
    }

    [Fact] public async Task Chat_LineOfExactly4096BytesWithCrLf_IsNotTruncated()
    {
        var (mine, theirs) = await PairAsync();
        var line = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int truncated = 0;
        await using var chat = new DccChatConnection(mine, l => line.TrySetResult(l), _ => { }, () => Interlocked.Increment(ref truncated));
        chat.Start();
        await theirs.SendAsync(Encoding.ASCII.GetBytes(new string('b', 4096) + "\r\n"));
        Assert.Equal(new string('b', 4096), await WithinAsync(line.Task));
        Assert.Equal(0, truncated);
    }

    [Fact] public async Task Chat_ConcurrentSends_DoNotInterleave()
    {
        var (mine, theirs) = await PairAsync();
        await using var chat = new DccChatConnection(mine, _ => { }, _ => { });
        chat.Start();
        string Text(int i) => $"línea {i} " + new string((char)('a' + i), 3000);
        var other = new NetworkStream(theirs);
        var read = Task.Run(async () =>
        {
            var got = new List<string>();
            for (int i = 0; i < 20; i++) got.Add(await ReadLineAsync(other));
            return got;
        });
        await WithinAsync(Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => chat.SendLineAsync(Text(i))))));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => Text(i) + "\n").Order(), (await WithinAsync(read)).Order());
    }

    [Fact] public async Task Chat_PeerClose_RaisesClosed()
    {
        var (mine, theirs) = await PairAsync();
        var closed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var chat = new DccChatConnection(mine, _ => { }, r => closed.TrySetResult(r));
        chat.Start();
        theirs.Shutdown(SocketShutdown.Both);
        theirs.Close();
        Assert.Null(await WithinAsync(closed.Task));
        await Assert.ThrowsAsync<DccException>(() => chat.SendLineAsync("hola"));
    }

    [Fact] public async Task Chat_Dispose_RaisesClosedOnce()
    {
        var (mine, _) = await PairAsync();
        int closed = 0;
        var chat = new DccChatConnection(mine, _ => { }, _ => Interlocked.Increment(ref closed));
        chat.Start();
        await chat.DisposeAsync();
        await chat.DisposeAsync();
        Assert.Equal(1, closed);
    }
}
