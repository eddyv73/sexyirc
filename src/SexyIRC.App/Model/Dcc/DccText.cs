using System.Globalization;

namespace SexyIRC.App.Model.Dcc;

/// <summary>Texts shown for DCC transfers.</summary>
public static class DccText
{
    static readonly string[] Units = ["KB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>"5 B", "1000 B", "1.2 KB", "4.7 GB" (base 1024, invariant culture, one decimal).</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double v = bytes;
        int u = -1;
        do { v /= 1024; u++; } while (v >= 1024 && u < Units.Length - 1);
        return v.ToString("0.0", CultureInfo.InvariantCulture) + " " + Units[u];
    }
}
