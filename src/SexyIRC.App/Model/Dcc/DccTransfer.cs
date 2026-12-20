using System.Net;

namespace SexyIRC.App.Model.Dcc;

public enum DccKind { Receive, Send, Chat }

/// <summary>PendingConfirm: an outgoing send or chat waiting for the one-time IP confirmation.</summary>
public enum DccState { Offered, PendingConfirm, Waiting, Connecting, Running, Done, Failed, Cancelled }

/// <summary>A DCC offer, transfer or chat of one network. <see cref="State"/> belongs to the UI thread; <see cref="Bytes"/> is written by the socket thread.</summary>
public sealed class DccTransfer
{
    private long _bytes;

    public int Id { get; init; }
    public DccKind Kind { get; init; }

    /// <summary>The other person offered it.</summary>
    public bool Incoming { get; init; }
    public required string Nick { get; init; }

    /// <summary>"" for chat.</summary>
    public string FileName { get; init; } = "";

    /// <summary>The file being sent or saved.</summary>
    public string? LocalPath { get; set; }
    public long Size { get; init; }
    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>From the socket thread.</summary>
    internal void Report(long bytes) => Interlocked.Exchange(ref _bytes, bytes);

    /// <summary>UI thread only.</summary>
    public DccState State { get; set; }
    public bool Passive { get; set; }
    public string? Token { get; set; }
    public IPEndPoint? Peer { get; set; }
    public DateTimeOffset Expires { get; set; }
    internal CancellationTokenSource Cancel { get; } = new();

    /// <summary>The "[continuar] [cancelar]" line was shown for it (only once).</summary>
    internal bool ConfirmShown { get; set; }

    /// <summary>Its socket work is running (UI thread): <see cref="Cancel"/> is disposed only after it ends.</summary>
    internal bool Working { get; set; }

    /// <summary>Outgoing: the offer's 5-minute expiry, armed when it is created (UI thread).</summary>
    internal ITimer? Expiry { get; set; }

    /// <summary>Our listener while we wait for the other side to connect (active send/chat, or a passive chat we accepted).</summary>
    internal DccListener? Listener { get; set; }

    /// <summary>The live connection of a chat (UI thread); null before it connects and after it closes.</summary>
    internal DccChatConnection? Chat { get; set; }

    /// <summary>Over: nothing more happens to it.</summary>
    public bool IsFinished => State is DccState.Done or DccState.Failed or DccState.Cancelled;
}

/// <summary>Where DCC saves, how long it waits and what it accepts; tests inject temp folders and loopback.</summary>
public sealed record DccOptions
{
    public required string DownloadFolder { get; init; }

    public static string DefaultDownloadFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SexyIRC");

    public static DccOptions Default => new() { DownloadFolder = DefaultDownloadFolder, CanListen = !AppSandbox.IsActive };

    /// <summary>
    /// Whether DCC may open a listening port (active send, passive receive, passive chat). False in the Mac App Store
    /// build, which has no incoming-connection entitlement: sending still works passively (the other side listens and
    /// we connect), and receiving works when the other side listens.
    /// </summary>
    public bool CanListen { get; init; } = true;

    public TimeSpan ListenTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan OfferLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Only unexpired <see cref="DccState.Offered"/> offers count.</summary>
    public int MaxPendingOffers { get; init; } = 5;
    public int MaxPendingPerNick { get; init; } = 2;

    /// <summary>100 GiB: a bigger offer is not valid.</summary>
    public long MaxOfferBytes { get; init; } = 100L * 1024 * 1024 * 1024;

    /// <summary>Tests only.</summary>
    public bool AllowLoopbackPeers { get; init; }

    /// <summary>null: the announced IP, or Any when it came from <see cref="NetworkConfig.DccIp"/>.</summary>
    public IPAddress? BindAddress { get; init; }
    public Func<IPAddress?> GatewayAddress { get; init; } = DccAddress.DefaultGatewayAddress;

    /// <summary>DriveInfo of the path's root; null = unknown.</summary>
    public Func<string, long?> FreeSpace { get; init; } = DccFileName.FreeSpace;

    /// <summary>An offer pointing at one of our own addresses is refused (it would reach our local services).</summary>
    public Func<IPAddress, bool> IsOwnAddress { get; init; } = DccAddress.IsOwnAddress;

    /// <summary>What "~/" means in /dcc send.</summary>
    public string HomeFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
