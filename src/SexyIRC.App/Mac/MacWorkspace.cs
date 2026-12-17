using System.Runtime.Versioning;

namespace SexyIRC.App.Mac;

/// <summary>Opens URLs and folders with NSWorkspace (no <c>open</c> helper program, which the App Sandbox forbids).</summary>
[SupportedOSPlatform("macos")]
internal static class MacWorkspace
{
    // NSWorkspace lives in AppKit (already loaded by Avalonia in the app; not in a bare process).
    static MacWorkspace() => System.Runtime.InteropServices.NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");

    /// <summary>Opens <paramref name="url"/> in its default app; false when macOS refused.</summary>
    public static bool OpenUrl(string url) =>
        Open(() => ObjC.Send(ObjC.objc_getClass("NSURL"), ObjC.Sel("URLWithString:"), ObjC.String(url)));

    /// <summary>Shows the folder <paramref name="path"/> in Finder; false when macOS refused.</summary>
    public static bool OpenFolder(string path) =>
        Open(() => ObjC.Send(ObjC.objc_getClass("NSURL"), ObjC.Sel("fileURLWithPath:isDirectory:"), ObjC.String(path), (byte)1));

    private static bool Open(Func<IntPtr> makeUrl)
    {
        IntPtr pool = ObjC.objc_autoreleasePoolPush();      // the strings and the NSURL are autoreleased
        try
        {
            IntPtr url = makeUrl();
            if (url == IntPtr.Zero) return false;
            IntPtr workspace = ObjC.Send(ObjC.objc_getClass("NSWorkspace"), ObjC.Sel("sharedWorkspace"));
            return ObjC.SendBool(workspace, ObjC.Sel("openURL:"), url) != 0;
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }
}
