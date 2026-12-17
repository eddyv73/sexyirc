using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SexyIRC.App.Mac;

/// <summary>
/// Notification Center banners through UNUserNotificationCenter, the API sandboxed apps use: permission is asked the
/// first time a notification is shown, and banners also appear while SexyIRC is the active app (a delegate says so).
/// Needs an app bundle with an identifier (<see cref="ObjC.InAppBundle"/>); the framework aborts the process without one.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacUserNotifications
{
    // UNAuthorizationOptionSound | UNAuthorizationOptionAlert
    private const nuint AuthorizationOptions = (1 << 1) | (1 << 2);
    // UNNotificationPresentationOptionList | UNNotificationPresentationOptionBanner
    private const nuint PresentationOptions = (1 << 3) | (1 << 4);

    private static readonly object Gate = new();
    private static IntPtr _center;
    private static IntPtr _delegate;
    private static TaskCompletionSource<bool>? _authorized;

    /// <summary>Shows a banner, asking for permission first if it was never asked; false when not allowed.</summary>
    public static async Task<bool> ShowAsync(string title, string body)
    {
        if (!await Authorization().ConfigureAwait(false)) return false;
        IntPtr pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            IntPtr content = ObjC.Send(ObjC.Send(ObjC.objc_getClass("UNMutableNotificationContent"), ObjC.Sel("alloc")), ObjC.Sel("init"));
            ObjC.Send(content, ObjC.Sel("setTitle:"), ObjC.String(title));
            ObjC.Send(content, ObjC.Sel("setBody:"), ObjC.String(body));
            IntPtr request = ObjC.Send(ObjC.objc_getClass("UNNotificationRequest"), ObjC.Sel("requestWithIdentifier:content:trigger:"),
                ObjC.String(Guid.NewGuid().ToString("N")), content, IntPtr.Zero);
            ObjC.Send(_center, ObjC.Sel("addNotificationRequest:withCompletionHandler:"), request, IntPtr.Zero);
            ObjC.Send(content, ObjC.Sel("release"));
            return true;
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }

    // Asked once per run: macOS remembers the answer and only shows its dialog the first time.
    private static unsafe Task<bool> Authorization()
    {
        lock (Gate)
        {
            if (_authorized is not null) return _authorized.Task;
            _authorized = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NativeLibrary.Load("/System/Library/Frameworks/UserNotifications.framework/UserNotifications");
            _center = ObjC.Send(ObjC.objc_getClass("UNUserNotificationCenter"), ObjC.Sel("currentNotificationCenter"));
            _delegate = CreateDelegate();
            ObjC.Send(_center, ObjC.Sel("setDelegate:"), _delegate);
            IntPtr block = ObjC.GlobalBlock((IntPtr)(delegate* unmanaged<IntPtr, byte, IntPtr, void>)&OnAuthorization);
            ObjC.Send(_center, ObjC.Sel("requestAuthorizationWithOptions:completionHandler:"), AuthorizationOptions, block);
            return _authorized.Task;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnAuthorization(IntPtr block, byte granted, IntPtr error) => _authorized?.TrySetResult(granted != 0);

    // An NSObject subclass that answers userNotificationCenter:willPresentNotification:withCompletionHandler: with
    // "banner and list", so a notification shows even while SexyIRC is the frontmost app. Kept for the whole run
    // (the center holds its delegate weakly).
    private static unsafe IntPtr CreateDelegate()
    {
        IntPtr cls = ObjC.objc_allocateClassPair(ObjC.objc_getClass("NSObject"), "SexyIRCNotificationDelegate", 0);
        if (cls == IntPtr.Zero) cls = ObjC.objc_getClass("SexyIRCNotificationDelegate");
        else
        {
            ObjC.class_addMethod(cls, ObjC.Sel("userNotificationCenter:willPresentNotification:withCompletionHandler:"),
                (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&WillPresent, "v@:@@@?");
            if (ObjC.objc_getProtocol("UNUserNotificationCenterDelegate") is var protocol && protocol != IntPtr.Zero)
                ObjC.class_addProtocol(cls, protocol);
            ObjC.objc_registerClassPair(cls);
        }
        return ObjC.Send(ObjC.Send(cls, ObjC.Sel("alloc")), ObjC.Sel("init"));
    }

    [UnmanagedCallersOnly]
    private static unsafe void WillPresent(IntPtr self, IntPtr selector, IntPtr center, IntPtr notification, IntPtr completion)
    {
        if (completion == IntPtr.Zero) return;
        var invoke = (delegate* unmanaged<IntPtr, nuint, void>)ObjC.BlockInvoke(completion);
        invoke(completion, PresentationOptions);
    }
}
