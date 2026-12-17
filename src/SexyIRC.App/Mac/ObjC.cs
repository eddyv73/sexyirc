using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SexyIRC.App.Mac;

/// <summary>
/// The few Objective-C runtime calls SexyIRC makes itself (notifications, opening links and folders), so nothing on
/// macOS needs a helper program: the App Sandbox does not allow starting one. Every <c>objc_msgSend</c> overload
/// matches the exact C signature of the method it calls (required on arm64).
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] public static extern IntPtr objc_getClass(string name);
    [DllImport(Lib)] public static extern IntPtr objc_getProtocol(string name);
    [DllImport(Lib)] public static extern IntPtr sel_registerName(string name);
    [DllImport(Lib)] public static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, nint extraBytes);
    [DllImport(Lib)] public static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(Lib)] public static extern bool class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);
    [DllImport(Lib)] public static extern bool class_addProtocol(IntPtr cls, IntPtr protocol);
    [DllImport(Lib)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, nuint a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, byte b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector, byte* utf8);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte SendBool(IntPtr receiver, IntPtr selector, IntPtr a);

    public static IntPtr Sel(string name) => sel_registerName(name);

    /// <summary>An autoreleased NSString with <paramref name="text"/> (which must hold no NUL).</summary>
    public static IntPtr String(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = bytes) return Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), p);
    }

    /// <summary>[[NSBundle mainBundle] bundleIdentifier] is set: the process runs from an app bundle.</summary>
    public static bool InAppBundle()
    {
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr bundle = Send(objc_getClass("NSBundle"), Sel("mainBundle"));
            return bundle != IntPtr.Zero && Send(bundle, Sel("bundleIdentifier")) != IntPtr.Zero;
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    // ---- blocks -------------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockDescriptor { public nuint Reserved; public nuint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public BlockDescriptor* Descriptor;
    }

    private const int BlockIsGlobal = 1 << 28;

    /// <summary>
    /// A global block (never freed, nothing captured) that calls <paramref name="invoke"/>, an unmanaged function
    /// whose first argument is the block itself. Copying a global block returns it unchanged.
    /// </summary>
    public static IntPtr GlobalBlock(IntPtr invoke)
    {
        IntPtr system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
        var descriptor = (BlockDescriptor*)NativeMemory.AllocZeroed((nuint)sizeof(BlockDescriptor));
        descriptor->Size = (nuint)sizeof(BlockLiteral);
        var block = (BlockLiteral*)NativeMemory.AllocZeroed((nuint)sizeof(BlockLiteral));
        block->Isa = NativeLibrary.GetExport(system, "_NSConcreteGlobalBlock");
        block->Flags = BlockIsGlobal;
        block->Invoke = invoke;
        block->Descriptor = descriptor;
        return (IntPtr)block;
    }

    /// <summary>The function a block runs (its invoke pointer), to call it with the block as first argument.</summary>
    public static IntPtr BlockInvoke(IntPtr block) => ((BlockLiteral*)block)->Invoke;
}
