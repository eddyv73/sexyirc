using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SexyIRC.App.Presentation;

namespace SexyIRC.App;

/// <summary>
/// Add or edit one network, terminal-styled: tabs directa / bouncer local / bouncer remoto, the fields of the chosen
/// one, the commands run on connecting, the shared identity (nick, user, real name), the network's own optional identity
/// with its alternative nick and server password (direct only), and [cancelar] / [guardar y conectar]. Saving validates
/// (<see cref="NetworkDialogModel"/>), confirms a remote bouncer's certificate on first use, writes the identity into
/// the config and closes with the edited copy of the network; the caller adds or updates it and connects.
/// </summary>
public partial class NetworkDialog : Window
{
    private readonly NetworkConfig _config;
    private readonly NetworkEntry? _existing;
    private readonly LocalBouncerControl _local;

    /// <summary>For the XAML loader and previewer only.</summary>
    public NetworkDialog() : this(new NetworkConfig(), null) { }

    /// <param name="config">The app config: identity is read from it and written back on save; it is not saved here.</param>
    /// <param name="existing">The network to edit (only read: a copy is returned), or null to add one.</param>
    /// <param name="local">Local bouncer state and stop (default: the real one); null where it is not supported.</param>
    public NetworkDialog(NetworkConfig config, NetworkEntry? existing, LocalBouncerControl? local = null,
        IEnumerable<string>? extraNames = null)
    {
        InitializeComponent();
        _config = config;
        _existing = existing;
        _local = local ?? LocalBouncerControl.Default;
        Model = new NetworkDialogModel(config, existing, LocalBouncerManager.IsSupported, extraNames);

        HeaderText.Text = existing is null ? "agregar red" : $"editar red {existing.Name}";
        Title = existing is null ? "SexyIRC — agregar red" : $"SexyIRC — {existing.Name}";
        LocalTab.IsVisible = Model.LocalBouncerSupported;
        PresetRow.IsVisible = Model.OffersPresets;
        PresetBox.ItemsSource = NetworkPresets.All.Select(p => p.Name).ToList();
        PresetBox.SelectionChanged += OnPresetChosen;
        DirectTab.Click += (_, _) => ShowTab(NetworkDialogTab.Direct);
        LocalTab.Click += (_, _) => ShowTab(NetworkDialogTab.LocalBouncer);
        RemoteTab.Click += (_, _) => ShowTab(NetworkDialogTab.RemoteBouncer);
        SaslCheck.IsCheckedChanged += (_, _) => SaslPanel.IsEnabled = SaslCheck.IsChecked == true;
        ProxyCheck.IsCheckedChanged += (_, _) => ShowProxyEnabled();
        CancelButton.Click += (_, _) => Close(null);
        SaveButton.Click += OnSaveClick;
        StopLocalButton.Click += OnStopLocalClick;
        BouncerHostBox.TextChanged += (_, _) => ShowFingerprint();
        BouncerPortBox.TextChanged += (_, _) => ShowFingerprint();
        NickBox.TextChanged += (_, _) => ShowSharedIdentity();
        UserBox.TextChanged += (_, _) => ShowSharedIdentity();
        RealNameBox.TextChanged += (_, _) => ShowSharedIdentity();
        NetworkNickBox.TextChanged += (_, _) => ShowSharedIdentity();
        ForgetFingerprintButton.Click += (_, _) =>
        {
            Model.ForgetFingerprint();
            ShowFingerprint();
        };

        Load();
        ShowTab(Model.Tab);
        Opened += async (_, _) =>
        {
            NameBox.Focus();
            if (Model.LocalBouncerSupported) await RefreshLocalStatusAsync();
        };
    }

    /// <summary>The fields as last committed from the controls.</summary>
    public NetworkDialogModel Model { get; }

    /// <summary>
    /// Shows the dialog modally over <paramref name="owner"/>; the edited copy of the network when saved, null when
    /// cancelled. On save the identity fields are written into <paramref name="config"/> (the caller saves it).
    /// </summary>
    public static Task<NetworkEntry?> ShowAsync(Window owner, NetworkConfig config, NetworkEntry? existing,
        IEnumerable<string>? extraNames = null) =>
        new NetworkDialog(config, existing, extraNames: extraNames).ShowDialog<NetworkEntry?>(owner);

    /// <summary>Switches to <paramref name="tab"/> (the local bouncer one only where it is supported).</summary>
    public void ShowTab(NetworkDialogTab tab)
    {
        Model.Tab = tab;
        tab = Model.Tab;
        DirectTab.Classes.Set("on", tab == NetworkDialogTab.Direct);
        LocalTab.Classes.Set("on", tab == NetworkDialogTab.LocalBouncer);
        RemoteTab.Classes.Set("on", tab == NetworkDialogTab.RemoteBouncer);
        ServerPanel.IsVisible = tab != NetworkDialogTab.RemoteBouncer;
        LocalPanel.IsVisible = tab == NetworkDialogTab.LocalBouncer;
        RemotePanel.IsVisible = tab == NetworkDialogTab.RemoteBouncer;
        PresetRow.IsVisible = Model.OffersPresets && tab != NetworkDialogTab.RemoteBouncer;   // presets fill the server
        // Server password and the network's own identity only apply to direct connections.
        ServerPasswordRow.IsVisible = tab == NetworkDialogTab.Direct;
        NetworkIdentityPanel.IsVisible = tab == NetworkDialogTab.Direct;
        ProxyPanel.IsVisible = tab == NetworkDialogTab.Direct;
        ErrorText.Text = "";
    }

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
        BouncerHostBox.Text = Model.BouncerHost;
        BouncerPortBox.Text = Model.BouncerPort;
        BouncerUserBox.Text = Model.BouncerUser;
        BouncerPasswordBox.Text = Model.BouncerPassword;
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
        ShowFingerprint();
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
        Model.BouncerHost = BouncerHostBox.Text ?? "";
        Model.BouncerPort = BouncerPortBox.Text ?? "";
        Model.BouncerUser = BouncerUserBox.Text ?? "";
        Model.BouncerPassword = BouncerPasswordBox.Text ?? "";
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

    /// <summary>The pinned fingerprint (with [olvidar huella] enabled), or what happens without one.</summary>
    private void ShowFingerprint()
    {
        Model.BouncerHost = BouncerHostBox.Text ?? "";
        Model.BouncerPort = BouncerPortBox.Text ?? "";
        FingerprintText.Text = Model.BouncerFingerprint is { Length: > 0 } fp
            ? fp
            : "sin confirmar: se te mostrará para compararla al conectar";
        ForgetFingerprintButton.IsEnabled = Model.CanForgetFingerprint;
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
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
            if (Model.NeedsFingerprint)
            {
                SaveButton.IsEnabled = false;
                bool confirmed;
                try
                {
                    confirmed = await FingerprintDialog.ConfirmBouncerAsync(this, entry, text => ErrorText.Text = text);
                }
                finally
                {
                    SaveButton.IsEnabled = true;
                }
                if (!confirmed) return;                // stay in the dialog, nothing saved
            }

            Model.ApplyIdentity(_config);
            Close(entry);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Guardar red", ex);
            ErrorText.Text = ex.Message;
        }
    }

    private async void OnStopLocalClick(object? sender, RoutedEventArgs e)
    {
        StopLocalButton.IsEnabled = false;
        try
        {
            await Task.Run(_local.Stop);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Detener bouncer local", ex);
            ErrorText.Text = $"No se pudo detener el bouncer local: {ex.Message}";
        }
        finally
        {
            StopLocalButton.IsEnabled = true;
            await RefreshLocalStatusAsync();
        }
    }

    private async Task RefreshLocalStatusAsync()
    {
        bool running;
        try { running = await Task.Run(_local.IsRunning); }
        catch (Exception ex)
        {
            CrashLog.Write("Estado del bouncer local", ex);
            running = false;
        }
        ShowLocalStatus(running);
    }

    /// <summary>"corriendo en 127.0.0.1:6698" with an accent dot, or "detenido".</summary>
    public void ShowLocalStatus(bool running)
    {
        LocalStatusText.Text = running ? $"corriendo en 127.0.0.1:{_config.LocalBouncer.Port}" : "detenido";
        LocalDot.Fill = this.FindResource(running ? "AccentBrush" : "DecorBrush") as IBrush;
        StopLocalButton.IsEnabled = running;
    }
}

/// <summary>What the network dialog needs of the local bouncer: whether it runs, and stopping it.</summary>
public sealed record LocalBouncerControl(Func<bool> IsRunning, Action Stop)
{
    /// <summary>The bouncer in <see cref="LocalBouncerManager.DefaultConfigDir"/> (stopping only needs its pid file).</summary>
    public static LocalBouncerControl Default { get; } = new(
        () => new LocalBouncerManager(LocalBouncerManager.DefaultConfigDir, "").IsRunning(),
        () => new LocalBouncerManager(LocalBouncerManager.DefaultConfigDir, "").Stop());
}
