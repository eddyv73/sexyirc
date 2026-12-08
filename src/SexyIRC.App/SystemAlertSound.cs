using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SexyIRC.App.Model;

namespace SexyIRC.App;

/// <summary>The operating system's alert sound; never throws.</summary>
public sealed class SystemAlertSound : IAlertSound
{
    [DllImport("/System/Library/Frameworks/AppKit.framework/AppKit")]
    private static extern void NSBeep();

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    // Set once canberra-gtk-play turned out not to be installed: from then on only the terminal bell.
    private volatile bool _noCanberra;

    public void Play()
    {
        try
        {
            if (OperatingSystem.IsMacOS()) NSBeep();
            else if (OperatingSystem.IsWindows()) MessageBeep(0);
            else Task.Run(PlayLinux);
        }
        catch { }
    }

    private void PlayLinux()
    {
        try
        {
            if (!_noCanberra)
            {
                try
                {
                    var psi = new ProcessStartInfo("canberra-gtk-play") { UseShellExecute = false, CreateNoWindow = true };
                    psi.ArgumentList.Add("-i");
                    psi.ArgumentList.Add("message-new-instant");
                    using var p = Process.Start(psi);
                    return;
                }
                catch (Win32Exception) { _noCanberra = true; }
            }
            if (!Console.IsOutputRedirected) Console.Write('\a');
        }
        catch { }
    }
}
