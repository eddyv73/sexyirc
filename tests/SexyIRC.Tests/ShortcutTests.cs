using Avalonia.Input;
using SexyIRC.App.Presentation;

namespace SexyIRC.Tests;

/// <summary>Linux/Windows use Alt; macOS uses ⌘ (Meta) and never takes Option, which types characters there.</summary>
public class ShortcutTests
{
    private const KeyModifiers Ctrl = KeyModifiers.Control, Alt = KeyModifiers.Alt, Cmd = KeyModifiers.Meta, Shift = KeyModifiers.Shift;

    private static ShortcutAction? Pc(Key k, KeyModifiers m) => Shortcuts.Map(k, m, isMac: false);
    private static ShortcutAction? Mac(Key k, KeyModifiers m) => Shortcuts.Map(k, m, isMac: true);

    [Fact]
    public void Map_CtrlK_OpensPalette()
    {
        Assert.Equal(ShortcutAction.OpenPalette, Pc(Key.K, Ctrl));
        Assert.Equal(ShortcutAction.OpenPalette, Mac(Key.K, Ctrl));
        Assert.Equal(ShortcutAction.OpenPalette, Mac(Key.K, Cmd));
        Assert.Null(Pc(Key.K, Cmd));
        Assert.Null(Pc(Key.K, Ctrl | Shift));
    }

    [Fact]
    public void Map_Alt1to9_GoToBuffer()
    {
        var digits = new[] { Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7, Key.D8, Key.D9 };
        for (int i = 0; i < digits.Length; i++)
        {
            Assert.Equal(ShortcutAction.GoToBuffer(i + 1), Pc(digits[i], Alt));
            Assert.Equal(i + 1, Pc(digits[i], Alt)!.Index);
            Assert.Equal(ShortcutAction.GoToBuffer(i + 1), Mac(digits[i], Cmd));
        }
        Assert.Equal(ShortcutAction.GoToBuffer(3), Pc(Key.NumPad3, Alt));
        Assert.Null(Pc(Key.D0, Alt));
        Assert.Null(Pc(Key.D3, Cmd));
    }

    [Fact]
    public void Map_Mac_OptionAlwaysTypes()
    {
        // Spanish Mac: ⌥1 | ⌥2 @ ⌥3 #; US: ⌥N is the ñ dead key.
        foreach (var key in new[] { Key.D1, Key.D2, Key.D3, Key.N, Key.M, Key.Up, Key.Down, Key.K, Key.F })
        {
            Assert.Null(Mac(key, Alt));
            Assert.Null(Mac(key, Alt | Shift));
        }
    }

    [Fact]
    public void Map_AltUpDown_PrevNext()
    {
        Assert.Equal(ShortcutAction.Prev, Pc(Key.Up, Alt));
        Assert.Equal(ShortcutAction.Next, Pc(Key.Down, Alt));
        Assert.Equal(ShortcutAction.Prev, Mac(Key.Up, Cmd));
        Assert.Equal(ShortcutAction.Next, Mac(Key.Down, Cmd));
        Assert.Null(Pc(Key.Up, Alt | Shift));
    }

    [Fact]
    public void Map_AltM_AltN_CtrlF()
    {
        Assert.Equal(ShortcutAction.ToggleNicks, Pc(Key.M, Alt));
        Assert.Equal(ShortcutAction.AddNetwork, Pc(Key.N, Alt));
        Assert.Equal(ShortcutAction.Search, Pc(Key.F, Ctrl));

        Assert.Equal(ShortcutAction.ToggleNicks, Mac(Key.M, Cmd | Shift));
        Assert.Null(Mac(Key.M, Cmd));                       // ⌘M minimises the window
        Assert.Equal(ShortcutAction.AddNetwork, Mac(Key.N, Cmd));
        Assert.Equal(ShortcutAction.NetworkList, Mac(Key.S, Cmd));
        Assert.Equal(ShortcutAction.NetworkList, Pc(Key.S, Alt));
        Assert.Null(Pc(Key.S, Ctrl));
        Assert.Equal(ShortcutAction.Search, Mac(Key.F, Ctrl));
        Assert.Equal(ShortcutAction.Search, Mac(Key.F, Cmd));
    }

    [Fact]
    public void Map_PlainKeys_ReturnNull()
    {
        foreach (var isMac in new[] { false, true })
            foreach (var key in new[] { Key.K, Key.F, Key.M, Key.N, Key.D1, Key.Up, Key.Down, Key.Enter, Key.A })
            {
                Assert.Null(Shortcuts.Map(key, KeyModifiers.None, isMac));
                Assert.Null(Shortcuts.Map(key, Shift, isMac));
            }
        Assert.Null(Pc(Key.A, Ctrl));
        Assert.Null(Pc(Key.K, Alt));
        Assert.Null(Pc(Key.M, Ctrl));
        Assert.Null(Pc(Key.D1, Ctrl));
        Assert.Null(Mac(Key.D1, Ctrl));
        Assert.Null(Mac(Key.A, Cmd));                       // ⌘A, ⌘V… stay with the text box
    }

    [Fact] public void Map_Copy()
    {
        Assert.Equal(ShortcutAction.Copy, Mac(Key.C, Cmd));
        Assert.Equal(ShortcutAction.Copy, Pc(Key.C, Ctrl));
        Assert.Null(Mac(Key.C, Ctrl));      // Ctrl+C en macOS nunca (primer bloque de Map devuelve null para Ctrl)
        Assert.Null(Pc(Key.C, Alt));
    }

    [Fact]
    public void Map_JumpActivity()
    {
        Assert.Equal(ShortcutAction.JumpActivity, Mac(Key.J, Cmd));
        Assert.Equal(ShortcutAction.JumpActivity, Pc(Key.A, Alt));
        Assert.Null(Mac(Key.A, Alt));      // ⌥ nunca
        Assert.Null(Mac(Key.J, Ctrl));
        Assert.Null(Pc(Key.J, Alt));
        Assert.Null(Pc(Key.A, Ctrl));
        Assert.Equal("⌘J", UiText.JumpKey(true));
        Assert.Equal("Alt+A", UiText.JumpKey(false));
    }
}
