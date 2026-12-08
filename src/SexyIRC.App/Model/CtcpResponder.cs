using System.Globalization;

namespace SexyIRC.App.Model;

/// <summary>Decides the automatic CTCP replies, limited to <see cref="MaxReplies"/> per <see cref="Window"/>.</summary>
public sealed class CtcpResponder(TimeProvider time, string version)
{
    public const int MaxReplies = 3;
    public const int MaxPingLength = 100;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly Queue<long> _answered = new();

    /// <summary>(command, reply args), or null when not answered (unknown or limit reached). Only answered requests count.</summary>
    public (string Command, string Args)? Reply(string command, string args) => Reply(command, args, out _);

    /// <summary>As <see cref="Reply(string, string)"/>; <paramref name="limited"/> is true when only the limit stopped the reply.</summary>
    public (string Command, string Args)? Reply(string command, string args, out bool limited)
    {
        limited = false;
        string? text = command switch
        {
            "VERSION" => version,
            "PING" => SafePing(args),
            "TIME" => time.GetLocalNow().ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture),
            "CLIENTINFO" => "ACTION CLIENTINFO PING TIME VERSION",
            _ => null,
        };
        if (text is null) return null;

        // Monotonic clock: the window does not jump with wall-clock changes.
        long now = time.GetTimestamp();
        while (_answered.Count > 0 && time.GetElapsedTime(_answered.Peek(), now) >= Window) _answered.Dequeue();
        if (_answered.Count >= MaxReplies)
        {
            limited = true;
            return null;
        }
        _answered.Enqueue(now);
        return (command, text);
    }

    // The echoed payload must not carry framing characters (it would corrupt our NOTICE) and stays short.
    private static string? SafePing(string args)
    {
        if (args.IndexOfAny(['\x01', '\r', '\n', '\0']) >= 0) return null;
        return args.Length > MaxPingLength ? args[..MaxPingLength] : args;
    }

    public static string RequestLine(string sender, string command) => $"CTCP {command} de {sender}";

    public static string ReplyLine(string sender, string command, string args) => $"{command} de {sender}: {new string(args.Where(ch => !char.IsControl(ch)).ToArray())}";
}
