using System.Runtime.InteropServices;
using SexyIRC.Bouncer;

// SIGTERM (systemd / launchd stop) and Ctrl+C start the graceful shutdown instead of killing the process;
// SIGHUP re-reads the config file and applies it in place (Linux/macOS only).
using var shutdown = new CancellationTokenSource();
var reload = new ReloadSignal();
void OnSignal(PosixSignalContext context)
{
    context.Cancel = true;
    shutdown.Cancel();
}
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
using var sighup = OperatingSystem.IsWindows()
    ? null
    : PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
    {
        context.Cancel = true; // the default action would terminate the process
        _ = reload.RequestAsync();
    });

return await BouncerCli.RunAsync(args, CliConsole.System, shutdown.Token, reload);
