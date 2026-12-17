using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Avalonia;

namespace SexyIRC.App;

internal static class Program
{
    // Avalonia desktop entry point.
    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("FATAL unhandled", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("Unobserved task", e.Exception);
            e.SetObserved();
        };

        if (OperatingSystem.IsMacOS()) AssemblyLoadContext.Default.ResolvingUnmanagedDll += FromFrameworks;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Startup", ex);
            throw;
        }
    }

    /// <summary>
    /// The Mac App Store bundle keeps the native libraries (Skia, HarfBuzz, Avalonia's) in Contents/Frameworks, where
    /// Apple wants them, instead of next to the executable in Contents/MacOS; .NET only looks next to the executable.
    /// </summary>
    private static IntPtr FromFrameworks(Assembly assembly, string name)
    {
        string? path = FrameworksPath(AppContext.BaseDirectory, name);
        return path is not null && File.Exists(path) && NativeLibrary.TryLoad(path, out var handle) ? handle : IntPtr.Zero;
    }

    /// <summary>Contents/Frameworks/lib&lt;name&gt;.dylib for an executable in Contents/MacOS; null elsewhere.</summary>
    internal static string? FrameworksPath(string baseDirectory, string name)
    {
        var dir = new DirectoryInfo(baseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        if (dir.Name != "MacOS" || dir.Parent is not { Name: "Contents" } contents) return null;
        string file = Path.GetFileName(name);
        if (file.Length == 0) return null;
        if (!file.EndsWith(".dylib", StringComparison.Ordinal)) file += ".dylib";
        if (!file.StartsWith("lib", StringComparison.Ordinal)) file = "lib" + file;
        return Path.Combine(contents.FullName, "Frameworks", file);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
