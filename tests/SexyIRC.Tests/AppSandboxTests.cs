using SexyIRC.App;

namespace SexyIRC.Tests;

/// <summary>App Sandbox detection and the choices the Mac App Store build makes because of it.</summary>
public class AppSandboxTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("dev.sexyirc.app", true)]
    public void Detect_ByContainerVariable(string? value, bool sandboxed) => Assert.Equal(sandboxed, AppSandbox.Detect(value));

    [Fact]
    public void TestRun_IsNotSandboxed() => Assert.False(AppSandbox.IsActive);

    [Theory]
    [InlineData(true, false, true, true, SystemNotifier.Backend.MacUserNotifications)]
    [InlineData(true, false, true, false, SystemNotifier.Backend.OsaScript)]          // no bundle: the framework would abort
    [InlineData(true, false, false, true, SystemNotifier.Backend.OsaScript)]          // GitHub release build: unchanged
    [InlineData(false, true, false, false, SystemNotifier.Backend.WindowsToast)]
    [InlineData(false, false, false, false, SystemNotifier.Backend.NotifySend)]
    public void Notifier_Backend(bool mac, bool windows, bool sandboxed, bool bundle, SystemNotifier.Backend expected) =>
        Assert.Equal(expected, SystemNotifier.Choose(mac, windows, sandboxed, bundle));

    [Theory]
    [InlineData("/Applications/SexyIRC.app/Contents/MacOS/", "libSkiaSharp", "/Applications/SexyIRC.app/Contents/Frameworks/libSkiaSharp.dylib")]
    [InlineData("/Applications/SexyIRC.app/Contents/MacOS", "libHarfBuzzSharp.dylib", "/Applications/SexyIRC.app/Contents/Frameworks/libHarfBuzzSharp.dylib")]
    [InlineData("/Applications/SexyIRC.app/Contents/MacOS/", "AvaloniaNative", "/Applications/SexyIRC.app/Contents/Frameworks/libAvaloniaNative.dylib")]
    [InlineData("/opt/sexyirc/", "libSkiaSharp", null)]                       // not in a bundle
    [InlineData("/x/MacOS/", "libSkiaSharp", null)]                           // MacOS not inside Contents
    public void FrameworksPath(string baseDirectory, string name, string? expected) =>
        Assert.Equal(expected, Program.FrameworksPath(baseDirectory, name));
}
