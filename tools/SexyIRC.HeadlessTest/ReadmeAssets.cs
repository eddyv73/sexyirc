using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using SexyIRC.App;

/// <summary>
/// Renders the README screenshots (main, main-amber, palette, search, dialog) and the frames of its animations
/// (palette/, history/, accent/ under the frames folder; tools/SexyIRC.GifMaker turns them into GIFs).
/// Everything comes from <see cref="Demo"/>: nothing is read from the user's configuration.
/// </summary>
internal static class ReadmeAssets
{
    private const string Green = "#7EE08A", Amber = "#FFB547", Blue = "#6CCFF6", Pink = "#E7A0E0";

    public static void Render(string screenshots, string frames)
    {
        Directory.CreateDirectory(screenshots);
        Screenshots(screenshots);
        PaletteFrames(Path.Combine(frames, "palette"));
        HistoryFrames(Path.Combine(frames, "history"));
        AccentFrames(Path.Combine(frames, "accent"));
        Console.WriteLine("OK: README screenshots and animation frames rendered");
    }

    private static void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Save(Window window, string path)
    {
        Pump();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        (window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame rendered")).Save(path);
        Console.WriteLine($"OK: {path}");
    }

    private static (MainWindow Window, Demo Demo) Open(bool lobbyLines = true)
    {
        var demo = Demo.Build(lobbyLines);
        var window = new MainWindow(demo.Sessions, demo.Config, save: _ => { });
        window.Show();
        window.ApplyAccent(Green);
        window.Prompt.Input.Focus();
        Pump();
        return (window, demo);
    }

    private static void Screenshots(string dir)
    {
        var (window, _) = Open();
        Save(window, Path.Combine(dir, "main.png"));

        window.ApplyAccent(Amber);
        Save(window, Path.Combine(dir, "main-amber.png"));
        window.ApplyAccent(Green);

        window.TogglePalette();
        Save(window, Path.Combine(dir, "palette.png"));
        window.TogglePalette();

        window.RunShortcut(SexyIRC.App.Presentation.ShortcutAction.Search);
        window.View.Search.SetTerm("bouncer");
        Save(window, Path.Combine(dir, "search.png"));
        window.Close();

        var config = Demo.DialogConfig();
        var dialog = new NetworkDialog(config, config.Networks[1], new LocalBouncerControl(() => true, () => { }));
        dialog.Show();
        for (int i = 0; i < 200 && dialog.LocalStatusText.Text == "detenido"; i++)
        {
            Pump();
            Thread.Sleep(5);
        }
        Save(dialog, Path.Combine(dir, "dialog.png"));
        dialog.Close();
    }

    // Ctrl+K → "dev" → Enter switches to #dev.
    private static void PaletteFrames(string dir)
    {
        var (window, demo) = Open();
        int n = 0;
        void Frame() => Save(window, Path.Combine(dir, $"{++n:00}.png"));

        Frame();
        window.TogglePalette();
        Frame();
        foreach (var query in new[] { "d", "de", "dev" })
        {
            window.Palette.SetQuery(query);
            Frame();
        }
        if (window.Palette.Items[0].Label != "#dev · homelab")
            throw new InvalidOperationException($"unexpected first palette entry {window.Palette.Items[0].Label}");
        window.Palette.RunSelected();
        if (demo.Sessions.Active?.Name != "#dev") throw new InvalidOperationException("Enter did not switch to #dev");
        Frame();
        window.Close();
    }

    // Reconnection: the bouncer's batch arrives as "mientras no estabas", live lines follow, [marcar leído] folds it.
    private static void HistoryFrames(string dir)
    {
        var (window, demo) = Open(lobbyLines: false);
        int n = 0;
        void Frame() => Save(window, Path.Combine(dir, $"{++n:00}.png"));

        Frame();
        foreach (var _ in demo.FeedLobby()) Frame();
        demo.Sessions.Active!.MarkHistoryRead();
        Frame();
        window.Close();
    }

    // verde → ámbar → azul → rosa, picked from the palette.
    private static void AccentFrames(string dir)
    {
        var (window, _) = Open();
        int n = 0;
        void Frame() => Save(window, Path.Combine(dir, $"{++n:00}.png"));

        Frame();
        window.TogglePalette();
        window.Palette.SetQuery("acento");
        Frame();
        window.TogglePalette();
        foreach (var accent in new[] { Amber, Blue, Pink })
        {
            window.ApplyAccent(accent);
            Frame();
        }
        window.ApplyAccent(Green);
        window.Close();
    }
}
