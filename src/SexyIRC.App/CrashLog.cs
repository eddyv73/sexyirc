namespace SexyIRC.App;

/// <summary>Best-effort crash/error logger. Writes to the user's config dir and stderr.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();

    public static string LogPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SexyIRC");
            return Path.Combine(dir, "crash.log");
        }
    }

    public static void Write(string context, object? error) => WriteTo(LogPath, context, error);

    /// <summary><see cref="Write"/> to <paramref name="logPath"/> instead of <see cref="LogPath"/> (tests).</summary>
    internal static void WriteTo(string logPath, string context, object? error)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {error}";
        try { Console.Error.WriteLine(line); } catch { }

        // Only the user's app folder: next to the executable is inside the signed SexyIRC.app (breaks its seal).
        lock (Gate) TryAppend(logPath, line);
    }

    private static void TryAppend(string path, string line)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null) Directory.CreateDirectory(dir);
            File.AppendAllText(path, line + Environment.NewLine + Environment.NewLine);
        }
        catch { /* logging must never throw */ }
    }
}
