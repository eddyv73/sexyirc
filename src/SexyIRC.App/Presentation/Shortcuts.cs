using Avalonia.Input;

namespace SexyIRC.App.Presentation;

public enum ShortcutKind { OpenPalette, GoToBuffer, Prev, Next, ToggleNicks, AddNetwork, Search, JumpActivity, Copy, NetworkList }

/// <summary>What a keyboard shortcut does; <see cref="Index"/> is the 1-based buffer of <see cref="ShortcutKind.GoToBuffer"/>.</summary>
public sealed record ShortcutAction(ShortcutKind Kind, int? Index = null)
{
    public static readonly ShortcutAction OpenPalette = new(ShortcutKind.OpenPalette);
    public static readonly ShortcutAction Prev = new(ShortcutKind.Prev);
    public static readonly ShortcutAction Next = new(ShortcutKind.Next);
    public static readonly ShortcutAction ToggleNicks = new(ShortcutKind.ToggleNicks);
    public static readonly ShortcutAction AddNetwork = new(ShortcutKind.AddNetwork);
    public static readonly ShortcutAction Search = new(ShortcutKind.Search);
    public static readonly ShortcutAction JumpActivity = new(ShortcutKind.JumpActivity);
    public static readonly ShortcutAction Copy = new(ShortcutKind.Copy);
    public static readonly ShortcutAction NetworkList = new(ShortcutKind.NetworkList);

    public static ShortcutAction GoToBuffer(int oneBased) => new(ShortcutKind.GoToBuffer, oneBased);
}

/// <summary>
/// The main window's shortcuts. Everywhere: Ctrl+K palette, Ctrl+F search. Linux/Windows: Ctrl+C copy, Alt+1…9 buffer N
/// of the active network, Alt+↑/↓ previous/next buffer, Alt+M nicks, Alt+N add network, Alt+A jump to activity. macOS: the
/// same with ⌘ (⌘C copy, ⌘1…9, ⌘↑/↓, ⌘N, ⌘J jump to activity, and ⌘⇧M because ⌘M minimises), plus ⌘K and ⌘F; Ctrl+C is
/// left alone there, and Option is never taken, since it types characters (⌥3 is "#" on a Spanish Mac). Modifiers must
/// match exactly.
/// </summary>
public static class Shortcuts
{
    public static ShortcutAction? Map(Key key, KeyModifiers mods) => Map(key, mods, OperatingSystem.IsMacOS());

    public static ShortcutAction? Map(Key key, KeyModifiers mods, bool isMac)
    {
        if (mods == KeyModifiers.Control || (isMac && mods == KeyModifiers.Meta))
        {
            var common = key switch
            {
                Key.K => ShortcutAction.OpenPalette,
                Key.F => ShortcutAction.Search,
                Key.C when !isMac && mods == KeyModifiers.Control => ShortcutAction.Copy,
                _ => null,
            };
            if (common is not null || mods == KeyModifiers.Control) return common;
        }

        var app = isMac ? KeyModifiers.Meta : KeyModifiers.Alt;
        if (isMac && key == Key.M) return mods == (app | KeyModifiers.Shift) ? ShortcutAction.ToggleNicks : null;
        if (mods != app) return null;
        if (key == (isMac ? Key.J : Key.A)) return ShortcutAction.JumpActivity;

        if (key is >= Key.D1 and <= Key.D9) return ShortcutAction.GoToBuffer(key - Key.D0);
        if (key is >= Key.NumPad1 and <= Key.NumPad9) return ShortcutAction.GoToBuffer(key - Key.NumPad0);
        return key switch
        {
            Key.Up => ShortcutAction.Prev,
            Key.Down => ShortcutAction.Next,
            Key.M => ShortcutAction.ToggleNicks,
            Key.N => ShortcutAction.AddNetwork,
            Key.S => ShortcutAction.NetworkList,
            Key.C when isMac => ShortcutAction.Copy,
            _ => null,
        };
    }
}
