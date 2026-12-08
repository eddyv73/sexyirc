using System.Diagnostics;
using SexyIRC.Core.Bouncer;

namespace SexyIRC.App;

/// <summary>Opens things with the operating system's own program.</summary>
public static class SystemOpen
{
    /// <summary>Opens <paramref name="path"/> in the file manager (creating it first); false when it could not.</summary>
    public static bool Folder(string path)
    {
        try
        {
            OwnerOnly.CreateDirectory(path);
            string program = OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open";
            var psi = new ProcessStartInfo(program) { UseShellExecute = false };
            psi.ArgumentList.Add(path);                      // no shell: the path is never parsed
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex)
        {
            CrashLog.Write("Abrir carpeta de logs", ex);
            return false;
        }
    }
}
