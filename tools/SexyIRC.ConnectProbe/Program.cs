using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using SexyIRC.App;
using SexyIRC.Core.Irc;

// Reproduces the "Connect" code path headlessly on the real machine: builds MainWindow,
// calls ConnectWith() against Libera, and pumps the UI dispatcher so all the posted
// event handlers (Joined, ChatMessage, UserListChanged, ...) actually run. Any exception
// on the UI thread or a background thread is captured and printed.

AppBuilder.Configure<App>()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions())
    .SetupWithoutStarting();

Exception? crash = null;
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    Console.WriteLine("UNHANDLED (domain): " + e.ExceptionObject);
TaskScheduler.UnobservedTaskException += (_, e) =>
    Console.WriteLine("UNOBSERVED TASK: " + e.Exception);

var window = new MainWindow();
Console.WriteLine("MainWindow constructed.");

var options = new IrcConnectionOptions
{
    Host = "irc.libera.chat",
    Port = 6697,
    UseTls = true,
    Nick = "xcv2_probe" + Random.Shared.Next(100, 999),
    User = "sexyirc",
    RealName = "probe",
    AutoJoinChannels = new[] { "#sexyirc-test" },
    DisplayName = "Libera.Chat",
};

Dispatcher.UIThread.Post(async () =>
{
    try
    {
        await window.ConnectWith(options);
        Console.WriteLine("ConnectWith() returned without throwing.");
    }
    catch (Exception ex)
    {
        crash = ex;
        Console.WriteLine("ConnectWith THREW: " + ex);
    }
});

var sw = Stopwatch.StartNew();
while (sw.Elapsed < TimeSpan.FromSeconds(15))
{
    try { Dispatcher.UIThread.RunJobs(); }
    catch (Exception ex) { crash ??= ex; Console.WriteLine("DISPATCHER JOB THREW: " + ex); }
    Thread.Sleep(40);
}

Console.WriteLine(crash is null
    ? "RESULT: no crash — connect path + event handlers ran cleanly."
    : "RESULT: crash captured above.");
