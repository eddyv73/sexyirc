namespace SexyIRC.App;

/// <summary>
/// Whether the app runs in the macOS App Sandbox (the Mac App Store build). The sandbox sets
/// <c>APP_SANDBOX_CONTAINER_ID</c> in every sandboxed process; there the home folder is the app's container, other
/// apps' files are out of reach unless the user picks them, and no helper program may be started.
/// </summary>
public static class AppSandbox
{
    /// <summary>The environment variable the sandbox sets.</summary>
    public const string ContainerVariable = "APP_SANDBOX_CONTAINER_ID";

    /// <summary>True in the App Sandbox (macOS only).</summary>
    public static bool IsActive { get; } =
        OperatingSystem.IsMacOS() && Detect(Environment.GetEnvironmentVariable(ContainerVariable));

    /// <summary>Whether a value of <see cref="ContainerVariable"/> means the sandbox is on.</summary>
    internal static bool Detect(string? containerId) => !string.IsNullOrWhiteSpace(containerId);
}
