using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Starlink;

public partial class StarlinkToolsView : UserControl, IPage
{
    private readonly MainView _host;
    private readonly Guid _vpnProfileId;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private StarlinkSettings _settings = new();
    private bool _isLoaded;
    private bool _isLocalNetworkNoteShown;
    private bool _isFinding;
    private bool _hasFound;

    // the relay belongs to one server profile, whose name the page shows
    public StarlinkToolsView(MainView host, Guid vpnProfileId)
    {
        _host = host;
        _vpnProfileId = vpnProfileId;
        InitializeComponent();
        var s = Strings.Current;
        var profile = VhApp.FindVpnProfileInfo(vpnProfileId);
        ScopeText.Text = profile != null ? s.StarlinkToolsProfileScope(profile.VpnProfileName) : null;
        ScopeText.IsVisible = profile != null;
        ServerAddressText.Text = s.StarlinkServerAddressSet;

        DisabledRow.Title = s.StarlinkModeDisabled;
        DisabledRow.Description = s.StarlinkModeDisabledDesc;
        RemoteRow.Title = s.StarlinkModeRemote;
        RemoteRow.Description = s.StarlinkModeRemoteDesc;
        LocalRow.Title = s.StarlinkModeLocal;
        LocalRow.Description = s.StarlinkModeLocalDesc;
        AutoFindRow.Title = s.StarlinkAutoFind;
        LocalNetworkText.Text = s.StarlinkLocalNetworkNotAllowed(VhApp.Descriptor.AppName);
        Show();
    }

    // A server with its own custom server address keeps it: the relay waits, and the page offers only Off, until that
    // address is turned off.
    private bool IsServerAddressSet => VhApp.FindVpnProfileInfo(_vpnProfileId) is
        { IsCustomServerEndpointsEnabled: true, CustomServerEndpoints.Length: > 0 };

    private StarlinkMode Mode => IsServerAddressSet ? StarlinkMode.Disabled : _settings.Mode;

    private bool CanAutoFind => _isLoaded && Mode == StarlinkMode.Local && _settings.IsAutoFindEnabled &&
                                VhApp.State.IsLocalNetworkAllowed;

    // the local network follows the app's state while the page is open: allowed in the system's settings, the
    // relay's fields come back on the person's return
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        VhApp.StateReloaded += VhApp_StateReloaded;
        Show();
        if (!_isLoaded)
            _ = Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        VhApp.StateReloaded -= VhApp_StateReloaded;
        base.OnDetachedFromVisualTree(e);
    }

    private void VhApp_StateReloaded(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            Show();
        else
            Dispatcher.UIThread.Post(Show);
    }

    // the saved relay, and with Auto Find on, a search for it as the page opens
    private async Task Load()
    {
        try {
            _settings = await VhApp.Api.Starlink.GetSettings(_vpnProfileId, CancellationToken.None);
            _isLoaded = true;
            ShowAddresses();
            Show();
            if (CanAutoFind)
                await Find();
        }
        catch (Exception ex) {
            await this.ReportError(ex);
        }
    }

    private void Show()
    {
        var mode = Mode;
        var isServerAddressSet = IsServerAddressSet;
        ServerAddressText.IsVisible = isServerAddressSet;
        DisabledRow.IsEnabled = _isLoaded;
        RemoteRow.IsEnabled = _isLoaded && !isServerAddressSet;
        LocalRow.IsEnabled = _isLoaded && !isServerAddressSet;
        DisabledRow.IsChecked = mode == StarlinkMode.Disabled;
        RemoteRow.IsChecked = mode == StarlinkMode.Remote;
        LocalRow.IsChecked = mode == StarlinkMode.Local;
        RemoteBox.IsVisible = mode == StarlinkMode.Remote;
        LocalPanel.IsVisible = mode == StarlinkMode.Local;
        AutoFindRow.IsChecked = _settings.IsAutoFindEnabled;
        NoRouterText.IsVisible = _hasFound && !_isFinding && RoutersPanel.Children.Count == 0;
        foreach (var row in RoutersPanel.Children.OfType<OptionRow>())
            row.IsChecked = row.Tag is MikroTikRouterInfo router && string.Equals(router.MacAddress,
                _settings.RouterMacAddress, StringComparison.OrdinalIgnoreCase);

        // the note takes the relay's place, and the focus lands on its Allow as it shows, as a remote reaches
        // nothing else there; once the network is allowed, the focus goes back to the row
        var isNoteShown = mode == StarlinkMode.Local && !VhApp.State.IsLocalNetworkAllowed;
        LocalNetworkPanel.IsVisible = isNoteShown;
        RelayPanel.IsVisible = !isNoteShown;
        if (isNoteShown != _isLocalNetworkNoteShown) {
            if (isNoteShown)
                AllowLocalNetworkButton.LandFocus();
            else if (mode == StarlinkMode.Local)
                LocalRow.LandFocus();
        }

        _isLocalNetworkNoteShown = isNoteShown;
    }

    // the boxes from the saved relay, apart from Show, which a state reload calls while a box is typed in
    private void ShowAddresses()
    {
        RemoteBox.Text = _settings.RemoteAddress;
        LocalBox.Text = _settings.LocalAddress;
    }

    public void FocusDefault()
    {
        DisabledRow.LandFocus();
    }

    private async void OnDisabledClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.Disabled);
    }

    private async void OnRemoteClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.Remote);
    }

    // a relay on this LAN is the one choice that needs the local network: the system asks as it is picked
    private async void OnLocalClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.Local);
        await RequestLocalNetwork(openSettings: false);
        if (CanAutoFind)
            await Find();
    }

    // the system's question again, or the app's settings page where it no longer asks
    private async void OnAllowLocalNetworkClick(object? sender, RoutedEventArgs e)
    {
        await RequestLocalNetwork(openSettings: true);
    }

    // Asked only where the system keeps the network from the app, as Android 17 does until Nearby devices is allowed
    private async Task RequestLocalNetwork(bool openSettings)
    {
        if (VhApp.State.IsLocalNetworkAllowed || !VhApp.Intents.IsRequestLocalNetworkSupported)
            return;

        try {
            await VhApp.Api.Intents.RequestLocalNetwork(openSettings, CancellationToken.None);
            await _host.ViewModel.Reload(CancellationToken.None);
            Show();
        }
        catch (Exception ex) {
            await this.ReportError(ex);
        }
    }

    private async void OnAutoFindClick(object? sender, EventArgs e)
    {
        await Update(x => x.IsAutoFindEnabled = !x.IsAutoFindEnabled);
        if (CanAutoFind)
            await Find();
    }

    private async void OnRemoteBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        await SaveRemoteAddress();
    }

    private async void OnRemoteBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await SaveRemoteAddress();
    }

    private async void OnLocalBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        await SaveLocalAddress();
    }

    private async void OnLocalBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await SaveLocalAddress();
    }

    private async Task SaveRemoteAddress()
    {
        var address = TrimAddress(RemoteBox.Text);
        await UpdateIf(x => {
            if (address == x.RemoteAddress)
                return false;

            x.RemoteAddress = address;
            return true;
        });
    }

    // a typed address is the person's own: Auto Find, which would replace it, goes off
    private async Task SaveLocalAddress()
    {
        var address = TrimAddress(LocalBox.Text);
        await UpdateIf(x => {
            if (address == x.LocalAddress)
                return false;

            x.LocalAddress = address;
            x.RouterMacAddress = null;
            x.IsAutoFindEnabled = false;
            return true;
        });
    }

    private Task Update(Action<StarlinkSettings> change)
    {
        return UpdateIf(x => {
            change(x);
            return true;
        });
    }

    // One save at a time, each from the relay as the last one left it; the change says whether there is anything to
    // save. A refused address stays in its box, with the reason.
    private async Task UpdateIf(Func<StarlinkSettings, bool> change)
    {
        await _updateLock.WaitAsync();
        try {
            var settings = new StarlinkSettings {
                Mode = _settings.Mode,
                RemoteAddress = _settings.RemoteAddress,
                LocalAddress = _settings.LocalAddress,
                IsAutoFindEnabled = _settings.IsAutoFindEnabled,
                RouterMacAddress = _settings.RouterMacAddress
            };

            if (!change(settings))
                return;

            _settings = await VhApp.Api.Starlink.UpdateSettings(_vpnProfileId, settings, CancellationToken.None);
            ShowAddresses();
        }
        catch (Exception ex) {
            await this.ReportError(ex);
        }
        finally {
            _updateLock.Release();
            Show();
        }
    }

    // the routers that answer on this LAN within a few seconds (MNDP), listed afresh at each search; with Auto Find
    // on, the app picks one as a connect would
    private async void OnFindClick(object? sender, RoutedEventArgs e)
    {
        await Find();
    }

    private async Task Find()
    {
        if (_isFinding)
            return;

        _isFinding = true;
        FindButton.IsEnabled = false;
        FindProgress.IsVisible = true;
        RoutersPanel.Children.Clear();
        Show();
        try {
            var result = await VhApp.Api.Starlink.FindRouters(_vpnProfileId, CancellationToken.None);
            _settings = result.Settings;
            _hasFound = true;
            ShowRouters(result.Routers);
            ShowAddresses();
        }
        catch (Exception ex) {
            await this.ReportError(ex);
        }
        finally {
            _isFinding = false;
            FindButton.IsEnabled = true;
            FindProgress.IsVisible = false;
            Show();
        }
    }

    // each router as "Identity · Board", with its address - its MAC where it has none - its interface and its version
    // under it, which wrap where the title, on one line, would be cut
    private void ShowRouters(IReadOnlyList<MikroTikRouterInfo> routers)
    {
        foreach (var router in routers) {
            var title = JoinParts(router.Identity, router.Board);
            var row = new OptionRow {
                Tag = router,
                Title = title.Length > 0 ? title : router.MacAddress,
                Description = JoinParts(router.IpAddress?.ToString() ?? router.MacAddress, router.InterfaceName,
                    router.Version)
            };
            row.Clicked += async (_, _) => await PickRouter(router);
            RoutersPanel.Children.Add(row);
        }
    }

    // the router as the relay, found again by its MAC where its address changes; one with no address has none to give
    private async Task PickRouter(MikroTikRouterInfo router)
    {
        if (router.IpAddress is not { } ipAddress)
            return;

        await Update(x => {
            x.LocalAddress = ipAddress.ToString();
            x.RouterMacAddress = router.MacAddress;
        });
    }

    private static string? TrimAddress(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static string JoinParts(params string?[] parts)
    {
        return string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
    }
}
