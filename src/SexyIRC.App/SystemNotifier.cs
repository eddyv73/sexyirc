using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using SexyIRC.App.Model;

namespace SexyIRC.App;

/// <summary>
/// Desktop notifications through the operating system's own tools, on a background task; never throws. The title and
/// text are never parsed by a shell or spliced into a script: macOS gets them as <c>osascript</c> arguments (read
/// with <c>on run argv</c>), Linux as <c>notify-send</c> arguments after <c>--</c>, Windows as environment variables
/// that a fixed PowerShell script puts into the toast XML as text nodes. A missing tool turns notifications off quietly.
/// In the App Sandbox (Mac App Store build) no helper program may be started, so macOS uses Notification Center's own
/// API there (<see cref="Mac.MacUserNotifications"/>, which asks for permission the first time).
/// </summary>
public sealed class SystemNotifier : IDesktopNotifier
{
    private const string MacScript = "on run argv\ndisplay notification (item 2 of argv) with title (item 1 of argv)\nend run";

    // Builds the toast from $env:SEXYIRC_TITLE / $env:SEXYIRC_BODY as XML text nodes (escaped by the DOM).
    private const string WindowsScript = """
        $ErrorActionPreference = 'Stop'
        [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
        [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
        $xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02)
        $texts = $xml.GetElementsByTagName('text')
        $texts.Item(0).AppendChild($xml.CreateTextNode($env:SEXYIRC_TITLE)) | Out-Null
        $texts.Item(1).AppendChild($xml.CreateTextNode($env:SEXYIRC_BODY)) | Out-Null
        $toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('SexyIRC').Show($toast)
        """;

    private volatile bool _unavailable;

    /// <summary>How notifications are shown on this system.</summary>
    public enum Backend { MacUserNotifications, OsaScript, WindowsToast, NotifySend }

    /// <summary>The backend for an OS; macOS uses Notification Center's API when sandboxed and in an app bundle.</summary>
    internal static Backend Choose(bool macOS, bool windows, bool sandboxed, bool inAppBundle) =>
        macOS ? (sandboxed && inAppBundle ? Backend.MacUserNotifications : Backend.OsaScript)
        : windows ? Backend.WindowsToast
        : Backend.NotifySend;

    private readonly Lazy<Backend> _backend = new(() => Choose(OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(),
        AppSandbox.IsActive, OperatingSystem.IsMacOS() && AppSandbox.IsActive && Mac.ObjC.InAppBundle()));

    public void Notify(string title, string body)
    {
        if (_unavailable) return;
        title = Clean(title);
        body = Clean(body);
        Task.Run(() => ShowAsync(title, body));
    }

    // No control characters (a NUL cannot go in an argument; newlines are already spaces).
    private static string Clean(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(char.IsControl(c) ? ' ' : c);
        return sb.ToString();
    }

    private async Task ShowAsync(string title, string body)
    {
        try
        {
            var backend = _backend.Value;
            if (backend == Backend.MacUserNotifications && OperatingSystem.IsMacOS())
            {
                await Mac.MacUserNotifications.ShowAsync(title, body).ConfigureAwait(false);
                return;
            }
            ProcessStartInfo psi;
            if (backend == Backend.OsaScript)
            {
                // The title ("SexyIRC · …") comes first, so osascript's option parsing stops before the body.
                psi = Start("osascript");
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add(MacScript);
                psi.ArgumentList.Add(title);
                psi.ArgumentList.Add(body);
            }
            else if (backend == Backend.WindowsToast)
            {
                psi = Start("powershell.exe");
                foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand" })
                    psi.ArgumentList.Add(a);
                psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsScript)));
                psi.Environment["SEXYIRC_TITLE"] = title;
                psi.Environment["SEXYIRC_BODY"] = body;
            }
            else
            {
                psi = Start("notify-send");
                psi.ArgumentList.Add("--app-name=SexyIRC");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(title);
                psi.ArgumentList.Add(body);
            }
            using var p = Process.Start(psi);
            p?.WaitForExit(10_000);
        }
        catch (Win32Exception)
        {
            _unavailable = true;                       // the tool is not installed
        }
        catch (Exception ex)
        {
            CrashLog.Write("Notificación", ex);
        }
    }

    private static ProcessStartInfo Start(string program) => new(program)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
    };
}
