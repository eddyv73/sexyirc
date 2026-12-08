namespace SexyIRC.Core.Bouncer;

/// <summary>
/// Owner-only permissions for bouncer data (config, certificate, state, history): directories 700 and
/// files 600 on Unix. On Windows the default ACLs apply.
/// </summary>
public static class OwnerOnly
{
    public const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// Like <see cref="Directory.CreateDirectory(string)"/>, but every directory it has to create (not only the
    /// last one, which is all the mode overload covers) gets mode 700. Existing directories are left as they are.
    /// </summary>
    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }
        var missing = new Stack<string>();
        for (string? dir = Path.GetFullPath(path); !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
            missing.Push(dir);
        while (missing.TryPop(out string? dir))
            Directory.CreateDirectory(dir, DirectoryMode);
    }
}
