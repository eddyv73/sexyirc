using System.Diagnostics;
using SexyIRC.Core.IO;

namespace SexyIRC.App;

/// <summary>Opens things with the operating system (NSWorkspace on macOS: no helper program, sandbox-safe).</summary>
public static class SystemOpen
{
    /// <summary>Opens <paramref name="path"/> in the file manager (creating it first); false when it could not.</summary>
    public static bool Folder(string path)
    {
        try
        {
            OwnerOnly.CreateDirectory(path);
            if (OperatingSystem.IsMacOS()) return Mac.MacWorkspace.OpenFolder(path);
            string program = OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open";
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
