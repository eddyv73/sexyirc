using Avalonia.Controls;
using Avalonia.Interactivity;
using SexyIRC.App.Presentation;

namespace SexyIRC.App;

/// <summary>
/// Add or edit one network, terminal-styled: the server fields, server password and SOCKS5 proxy, the commands run on
/// connecting, the shared identity (nick, user, real name), the network's own optional identity with its alternative
/// nick, and [cancelar] / [guardar y conectar]. Saving validates (<see cref="NetworkDialogModel"/>), writes the
/// identity into the config and closes with the edited copy of the network; the caller adds or updates it and connects.
/// </summary>
public partial class NetworkDialog : Window
{
    private readonly NetworkConfig _config;
    private readonly NetworkEntry? _existing;

    /// <summary>For the XAML loader and previewer only.</summary>
    public NetworkDialog() : this(new NetworkConfig(), null) { }

    /// <param name="config">The app config: identity is read from it and written back on save; it is not saved here.</param>
    /// <param name="existing">The network to edit (only read: a copy is returned), or null to add one.</param>
    public NetworkDialog(NetworkConfig config, NetworkEntry? existing, IEnumerable<string>? extraNames = null)
    {
        InitializeComponent();
        _config = config;
        _existing = existing;
        Model = new NetworkDialogModel(config, existing, extraNames);

        HeaderText.Text = existing is null ? "agregar red" : $"editar red {existing.Name}";
        Title = existing is null ? "SexyIRC — agregar red" : $"SexyIRC — {existing.Name}";
        PresetRow.IsVisible = Model.OffersPresets;
        PresetBox.ItemsSource = NetworkPresets.All.Select(p => p.Name).ToList();
        PresetBox.SelectionChanged += OnPresetChosen;
        SaslCheck.IsCheckedChanged += (_, _) => SaslPanel.IsEnabled = SaslCheck.IsChecked == true;
        ProxyCheck.IsCheckedChanged += (_, _) => ShowProxyEnabled();
        CancelButton.Click += (_, _) => Close(null);
        SaveButton.Click += OnSaveClick;
        NickBox.TextChanged += (_, _) => ShowSharedIdentity();
        UserBox.TextChanged += (_, _) => ShowSharedIdentity();
        RealNameBox.TextChanged += (_, _) => ShowSharedIdentity();
        NetworkNickBox.TextChanged += (_, _) => ShowSharedIdentity();

        Load();
        Opened += (_, _) => NameBox.Focus();
    }

    /// <summary>The fields as last committed from the controls.</summary>
    public NetworkDialogModel Model { get; }

    /// <summary>
    /// Shows the dialog modally over <paramref name="owner"/>; the edited copy of the network when saved, null when
    /// cancelled. On save the identity fields are written into <paramref name="config"/> (the caller saves it).
    /// </summary>
    public static Task<NetworkEntry?> ShowAsync(Window owner, NetworkConfig config, NetworkEntry? existing,
        IEnumerable<string>? extraNames = null) =>
        new NetworkDialog(config, existing, extraNames).ShowDialog<NetworkEntry?>(owner);

    private void OnPresetChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedIndex is not (>= 0 and var i) || i >= NetworkPresets.All.Count) return;
        Commit();
        Model.ApplyPreset(NetworkPresets.All[i]);
        Load();
        PresetBox.SelectedIndex = -1;                  // back to "elegir…", so the same one can be chosen again
        NickBox.Focus();
    }

    private void Load()
    {
        NameBox.Text = Model.Name;
        HostBox.Text = Model.Host;
        PortBox.Text = Model.Port;
        TlsCheck.IsChecked = Model.UseTls;
        AllowInvalidCertCheck.IsChecked = Model.AllowInvalidCertificate;
        SaslCheck.IsChecked = Model.UseSasl;
        SaslPanel.IsEnabled = Model.UseSasl;
        SaslAccountBox.Text = Model.SaslAccount;
        SaslPasswordBox.Text = Model.SaslPassword;
        AutojoinBox.Text = Model.Autojoin;
        NickBox.Text = Model.Nick;
        UserBox.Text = Model.Username;
        RealNameBox.Text = Model.RealName;
        ServerPasswordBox.Text = Model.ServerPassword;
        ProxyCheck.IsChecked = Model.UseProxy;
        ProxyHostBox.Text = Model.ProxyHost;
        ProxyPortBox.Text = Model.ProxyPort;
        ProxyUserBox.Text = Model.ProxyUser;
        ProxyPasswordBox.Text = Model.ProxyPassword;
        ShowProxyEnabled();
        NetworkNickBox.Text = Model.NetworkNick;
        NetworkUserBox.Text = Model.NetworkUser;
        NetworkRealNameBox.Text = Model.NetworkRealName;
        AltNickBox.Text = Model.AltNick;
        ConnectCommandsBox.Text = Model.ConnectCommands;
        ShowSharedIdentity();
    }

    private void Commit()
    {
        Model.Name = NameBox.Text ?? "";
        Model.Host = HostBox.Text ?? "";
        Model.Port = PortBox.Text ?? "";
        Model.UseTls = TlsCheck.IsChecked == true;
        Model.AllowInvalidCertificate = AllowInvalidCertCheck.IsChecked == true;
        Model.UseSasl = SaslCheck.IsChecked == true;
        Model.SaslAccount = SaslAccountBox.Text ?? "";
        Model.SaslPassword = SaslPasswordBox.Text ?? "";
        Model.Autojoin = AutojoinBox.Text ?? "";
        Model.Nick = NickBox.Text ?? "";
        Model.Username = UserBox.Text ?? "";
        Model.RealName = RealNameBox.Text ?? "";
        Model.ServerPassword = ServerPasswordBox.Text ?? "";
        Model.UseProxy = ProxyCheck.IsChecked == true;
        Model.ProxyHost = ProxyHostBox.Text ?? "";
        Model.ProxyPort = ProxyPortBox.Text ?? "";
        Model.ProxyUser = ProxyUserBox.Text ?? "";
        Model.ProxyPassword = ProxyPasswordBox.Text ?? "";
        Model.NetworkNick = NetworkNickBox.Text ?? "";
        Model.NetworkUser = NetworkUserBox.Text ?? "";
        Model.NetworkRealName = NetworkRealNameBox.Text ?? "";
        Model.AltNick = AltNickBox.Text ?? "";
        Model.ConnectCommands = ConnectCommandsBox.Text ?? "";
    }

    /// <summary>The proxy fields only apply with the box checked.</summary>
    private void ShowProxyEnabled()
    {
        bool on = ProxyCheck.IsChecked == true;
        ProxyHostRow.IsEnabled = on;
        ProxyLoginRow.IsEnabled = on;
    }

    /// <summary>The network's own identity fields show the shared identity, which they fall back to, as placeholders.</summary>
    private void ShowSharedIdentity()
    {
        NetworkNickBox.Watermark = NickBox.Text;
        NetworkUserBox.Watermark = UserBox.Text;
        NetworkRealNameBox.Watermark = RealNameBox.Text;
        AltNickBox.Watermark = NetworkDialogModel.AltNickPlaceholderFor(NetworkNickBox.Text, NickBox.Text);
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Commit();
            if (Model.Validate() is { Count: > 0 } errors)
            {
                ErrorText.Text = errors[0];
                return;
            }

            var entry = Model.Apply(_existing?.Clone() ?? new NetworkEntry());
            Model.ApplyIdentity(_config);
            Close(entry);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Guardar red", ex);
            ErrorText.Text = ex.Message;
        }
    }
}
