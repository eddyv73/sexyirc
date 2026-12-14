namespace SexyIRC.App.Model;

/// <summary>Shows a desktop notification; implementations never throw and never block the caller.</summary>
public interface IDesktopNotifier
{
    void Notify(string title, string body);
}

/// <summary>The title and text of a desktop notification for a line. UI-free.</summary>
public static class DesktopNotice
{
    /// <summary>Longest body; longer texts end in "…".</summary>
    public const int MaxBody = 160;

    /// <summary>"SexyIRC · #canal" / "SexyIRC · nick".</summary>
    public static string Title(Buffer b) => $"SexyIRC · {b.Name}";

    /// <summary>"bob: hola" in a channel, "hola" in a private; actions as "* bob saluda". Truncated to <see cref="MaxBody"/>.</summary>
    public static string Body(Buffer b, BufferLine l)
    {
        string text = l.Kind == LineKind.Action ? $"* {l.Nick} {l.Text}"
            : b.Kind == BufferKind.Query ? l.Text
            : $"{l.Nick}: {l.Text}";
        text = text.ReplaceLineEndings(" ");
        return text.Length <= MaxBody ? text : text[..(MaxBody - 1)].TrimEnd() + "…";
    }
}
