using Avalonia.Controls;
using SexyIRC.App.Model;
using SexyIRC.App.Presentation;

namespace SexyIRC.App;

/// <summary>
/// The macOS menu bar (Red, Ver, Ayuda): outside the window, so the window keeps no top bar. The keyboard shortcuts stay
/// with <see cref="Shortcuts"/> (the items carry no gestures, so a shortcut never runs twice). Elsewhere the network
/// tree's ⋯ button and the Ctrl+K palette cover the same actions.
/// </summary>
public partial class MainWindow
{
    private void SetUpNativeMenu(CommandProcessor commands)
    {
        if (!OperatingSystem.IsMacOS()) return;

        NetworkSession? Current() => SessionOf(Sessions.Active);

        var networks = Item("Lista de redes…", OpenNetworkList);
        var add = Item("Agregar red…", () => _ = Guard("Agregar red", () => OpenNetworkDialogAsync(null)));
        var edit = Item("Editar red actual…", () =>
        {
            if (Current() is { } s) _ = Guard("Editar red", () => OpenNetworkDialogAsync(s));
        });
        var toggle = Item("Conectar", () =>
        {
            if (Current() is not { } s) return;
            _ = s.OffersDisconnect
                ? Guard("Desconectar", () => Sessions.DisconnectAsync(s))
                : Guard("Conectar", () => ConnectNetworkAsync(s));
        });
        var remove = Item("Eliminar red actual…", () =>
        {
            if (Current() is { } s) _ = Guard("Eliminar red", () => RemoveNetworkAsync(s));
        });
        var list = Item("Lista de canales", () => RunCommand(commands, "/list"));

        var network = new NativeMenu();
        foreach (var i in new NativeMenuItemBase[] { networks, new NativeMenuItemSeparator(), add, edit, toggle, remove, new NativeMenuItemSeparator(), list })
            network.Items.Add(i);
        // Refreshed every time the menu opens: the items act on the network of the active buffer.
        network.NeedsUpdate += (_, _) =>
        {
            var s = Current();
            edit.IsEnabled = toggle.IsEnabled = remove.IsEnabled = s is not null;
            toggle.Header = s is { OffersDisconnect: true } ? "Desconectar red actual" : "Conectar red actual";
            list.IsEnabled = s is { State: SessionState.Connected };
        };

        var view = new NativeMenu();
        view.Items.Add(Item("Paleta de comandos", () => RunShortcut(ShortcutAction.OpenPalette)));
        view.Items.Add(Item("Buscar en el buffer", () => RunShortcut(ShortcutAction.Search)));
        view.Items.Add(Item("Saltar a actividad", () => RunShortcut(ShortcutAction.JumpActivity)));
        view.Items.Add(Item("Mostrar u ocultar nicks", () => RunShortcut(ShortcutAction.ToggleNicks)));

        var help = new NativeMenu();
        help.Items.Add(Item("Comandos (/help)", () => RunCommand(commands, "/help")));
        help.Items.Add(new NativeMenuItemSeparator());
        help.Items.Add(Item(UiText.ReportAbuse, () => ReportAbuse(commands)));
        help.Items.Add(Item("soporte / contacto", OpenSupport));

        var bar = new NativeMenu();
        bar.Items.Add(new NativeMenuItem("Red") { Menu = network });
        bar.Items.Add(new NativeMenuItem("Ver") { Menu = view });
        bar.Items.Add(new NativeMenuItem("Ayuda") { Menu = help });
        NativeMenu.SetMenu(this, bar);
    }

    private Views.NetworkListWindow? _networkList;

    /// <summary>The open network list, if any (for the checks).</summary>
    public Views.NetworkListWindow? NetworkList => _networkList;

    /// <summary>
    /// Opens the network list (⌘S / Alt+S, menu Red, palette), or brings it to the front when it is open. Its
    /// add, edit and remove dialogs belong to the list, so they open over it.
    /// </summary>
    public void OpenNetworkList()
    {
        if (_networkList is { } open)
        {
            open.Activate();
            return;
        }
        var actions = new Views.NetworkListActions(
            Add: owner => Guard("Agregar red", () => OpenNetworkDialogAsync(null, owner)),
            Edit: (owner, s) => Guard("Editar red", () => OpenNetworkDialogAsync(s, owner)),
            Remove: (owner, s) => Guard("Eliminar red", () => RemoveNetworkAsync(s, owner)),
            Connect: s => Guard("Conectar", () => ConnectNetworkAsync(s)),
            Disconnect: s => Guard("Desconectar", () => Sessions.DisconnectAsync(s)));
        var window = new Views.NetworkListWindow(Sessions, _config, _save, actions);
        _networkList = window;
        window.Closed += (_, _) =>
        {
            _networkList = null;
            Prompt.FocusInput();
        };
        window.Show(this);
    }

    private static NativeMenuItem Item(string header, Action click)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Runs <paramref name="input"/> as if typed in the active buffer (nothing without one).</summary>
    private void RunCommand(CommandProcessor commands, string input)
    {
        if (Sessions.Active is not { } b) return;
        _ = Guard(input, () =>
        {
            commands.Execute(b, input);
            return Task.CompletedTask;
        });
    }
}
