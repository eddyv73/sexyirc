using System.Reflection;

namespace SexyIRC.App;

public static class AppInfo
{
    /// <summary>The app's informational version without the "+commit" build metadata.</summary>
    public static string Version { get; } = ReadVersion();

    public static string CtcpVersion => $"SexyIRC {Version} · github.com/eddyv73/sexyirc";

    private static string ReadVersion()
    {
        var asm = typeof(AppInfo).Assembly;
        string v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? asm.GetName().Version?.ToString(3) ?? "0.0.0";
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }
}
