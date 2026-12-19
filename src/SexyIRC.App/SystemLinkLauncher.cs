using System.Diagnostics;
using SexyIRC.App.Model;

namespace SexyIRC.App;

/// <summary>
/// Opens links with the operating system: NSWorkspace on macOS (no helper program, so it also works in the App
/// Sandbox), otherwise the system's opener without a shell.
/// </summary>
public sealed class SystemLinkLauncher : ILinkLauncher
{
    public bool Open(Uri uri)
    {
        try
        {
            // Buffer links pass LinkPolicy; mailto: only comes from the app itself (abuse reports, support).
            if (uri.Scheme != Uri.UriSchemeMailto && LinkPolicy.ToUri(uri.OriginalString) is null) return false;
            if (OperatingSystem.IsMacOS()) return Mac.MacWorkspace.OpenUrl(Argument(uri, windows: false));
            string program = OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open";
            var psi = new ProcessStartInfo(program) { UseShellExecute = false };
            psi.ArgumentList.Add(Argument(uri, OperatingSystem.IsWindows()));   // no shell: the URL is a single argument
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex)
        {
            CrashLog.Write("Abrir enlace", ex);
            return false;
        }
    }

    /// <summary>The URL as the opener's single argument; explorer.exe splits its argument on commas, so they go escaped there.</summary>
    internal static string Argument(Uri uri, bool windows) =>
        windows ? uri.AbsoluteUri.Replace(",", "%2C", StringComparison.Ordinal) : uri.AbsoluteUri;
}
