using System.Globalization;
using System.Text;

namespace SexyIRC.App.Model.Dcc;

/// <summary>File names offered over DCC (remote and hostile) and local paths typed for /dcc send.</summary>
public static class DccFileName
{
    public const int MaxBytes = 200;     // bytes UTF-8 del nombre (el límite habitual es 255; queda margen para " (999)")
    const int MaxExtensionBytes = 16;
    const int MaxCopies = 999;

    /// The name to save, or null when the offer must be refused.
    public static string? Sanitize(string offered)
    {
        if (offered is null || offered.Length > 4096 || !IsSafe(offered)) return null;
        // The cap can expose a new last character or stem ("con" + spaces + ".png" → "con.png"): check the result again.
        string capped = Cap(offered);
        return IsSafe(capped) ? capped : null;
    }

    static bool IsSafe(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains("..") || name.IndexOfAny(['/', '\\', ':', '<', '>', '"', '|', '?', '*']) >= 0) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (char.IsControl(c) || cat is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            if (char.IsSurrogate(c))
            {
                if (!char.IsSurrogatePair(name, i)) return false;   // unpaired half
                i++;
            }
        }
        if (name[0] is '.' or ' ' || name[^1] is '.' or ' ') return false;
        // Windows ignores trailing spaces and dots of the stem: "con .txt" is CON.
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ', '.');
        return !ChatLog.Reserved.Contains(stem.ToLowerInvariant());
    }

    /// folder/name, or "name (1).ext", "name (2).ext"… up to 999 (then IOException). Does not create anything.
    /// ArgumentException when name is not a bare file name that stays inside folder.
    public static string FreePath(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        string inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        if (name.Length == 0 || Path.GetFileName(name) != name || !Path.GetFullPath(path).StartsWith(inside, StringComparison.Ordinal))
            throw new ArgumentException($"nombre de archivo no válido: {name}", nameof(name));
        if (!Exists(path)) return path;
        string ext = Path.GetExtension(name);
        string root = name[..^ext.Length];
        for (int i = 1; i <= MaxCopies; i++)
        {
            path = Path.Combine(folder, $"{root} ({i.ToString(CultureInfo.InvariantCulture)}){ext}");
            if (!Exists(path)) return path;
        }
        throw new IOException($"no hay nombre libre para {name}");
    }

    /// Name announced when sending: Path.GetFileName with '"' and control/format characters replaced by '_'.
    public static string ForOffer(string localPath)
    {
        var sb = new StringBuilder();
        foreach (char c in Path.GetFileName(localPath))
            sb.Append(c == '"' || char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format ? '_' : c);
        return sb.ToString();
    }

    /// "~/x" or an absolute path → full path; null for anything relative.
    public static string? ResolveLocalPath(string typed, string home)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        try
        {
            if (typed.StartsWith("~/", StringComparison.Ordinal)) return Path.GetFullPath(Path.Combine(home, typed[2..]));
            return Path.IsPathFullyQualified(typed) ? Path.GetFullPath(typed) : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// Free bytes on the drive of folder (DriveInfo of its root); null when unknown. Not unit-tested (reads the disk).
    public static long? FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    // Over MaxBytes: trim the root by whole characters (never half a surrogate pair) and keep a short extension.
    static string Cap(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) <= MaxBytes) return name;
        string ext = Path.GetExtension(name);
        if (Encoding.UTF8.GetByteCount(ext) > MaxExtensionBytes) ext = "";
        string root = name[..^ext.Length];
        return TrimToBytes(root, MaxBytes - Encoding.UTF8.GetByteCount(ext)).TrimEnd(' ', '.') + ext;
    }

    static string TrimToBytes(string s, int max)
    {
        int bytes = 0, i = 0;
        while (i < s.Length)
        {
            int len = char.IsSurrogatePair(s, i) ? 2 : 1;
            int n = Encoding.UTF8.GetByteCount(s.AsSpan(i, len));
            if (bytes + n > max) break;
            bytes += n;
            i += len;
        }
        return s[..i];
    }
}
