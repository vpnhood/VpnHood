using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppUi.Avalonia.Classic.Starlink;

public partial class StarlinkRelayView : UserControl, IPage
{
    private readonly MainView _host;
    private readonly Guid _vpnProfileId;
    private readonly AsyncLock _updateLock = new();
    private StarlinkSettings _settings = new();
    private bool _isLoaded;
    private bool _isLocalNetworkNoteShown;
    private bool _isFinding;
    private bool _hasFound;
    private IReadOnlyList<MikroTikRouterInfo> _routers = [];
    private bool _isChecking;
    private bool? _isReachable;
    private int _checkVersion;
    private StarlinkMode _boxMode;

    // the relay belongs to one server profile, whose name the page shows
    public StarlinkRelayView(MainView host, Guid vpnProfileId)
    {
        _host = host;
        _vpnProfileId = vpnProfileId;
        InitializeComponent();
        var s = Strings.Current;
        var profile = VhApp.FindVpnProfileInfo(vpnProfileId);
        ScopeText.Text = profile != null ? s.StarlinkRelayProfileScope(profile.VpnProfileName) : null;
        ScopeText.IsVisible = profile != null;
        ServerAddressText.Text = s.StarlinkServerAddressSet;

        DisabledRow.Title = s.StarlinkModeDisabled;
        DisabledRow.Description = s.StarlinkModeDisabledDesc;
        RemoteRow.Title = s.StarlinkModeRemote;
        RemoteRow.Description = s.StarlinkModeRemoteDesc;
        LocalRow.Title = s.StarlinkModeLocal;
        LocalRow.Description = s.StarlinkModeLocalDesc;
        LocalAutoRow.Title = s.StarlinkModeLocalAuto;
        LocalAutoRow.Description = s.StarlinkModeLocalAutoDesc;
        LocalNetworkText.Text = s.StarlinkLocalNetworkNotAllowed(VhApp.Descriptor.AppName);
        Show();
    }

    // A server with its own custom server address keeps it: the relay waits, and the page offers only Off, until that
    // address is turned off.
    private bool IsServerAddressSet => VhApp.FindVpnProfileInfo(_vpnProfileId) is
        { IsCustomServerEndpointsEnabled: true, CustomServerEndpoints.Length: > 0 };

    private StarlinkMode Mode => IsServerAddressSet ? StarlinkMode.Disabled : _settings.Mode;

    private static bool IsLocal(StarlinkMode mode) => mode is StarlinkMode.Local or StarlinkMode.LocalAuto;

    // a relay on the LAN is searched for as the page opens and at its Refresh, once the network is the app's
    private bool CanFind => _isLoaded && IsLocal(Mode) && VhApp.State.IsLocalNetworkAllowed;

    // the local network follows the app's state while the page is open: allowed in the system's settings, the
    // relay's fields come back on the person's return
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        VhApp.StateReloaded += VhApp_StateReloaded;
        Show();
        if (!_isLoaded)
            _ = Load(CancellationToken.None);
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

    // the saved relay, and for a relay on the LAN, a search as the page opens
    private async Task Load(CancellationToken cancellationToken)
    {
        try {
            _settings = await VhApp.Api.Starlink.GetSettings(_vpnProfileId, cancellationToken);
            _isLoaded = true;
            ShowAddress();
            Show();
            if (CanFind)
                await Find(isManual: false, cancellationToken);
            else
                await CheckReachable(cancellationToken);
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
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
        LocalAutoRow.IsEnabled = _isLoaded && !isServerAddressSet;
        DisabledRow.IsChecked = mode == StarlinkMode.Disabled;
        RemoteRow.IsChecked = mode == StarlinkMode.Remote;
        LocalRow.IsChecked = mode == StarlinkMode.Local;
        LocalAutoRow.IsChecked = mode == StarlinkMode.LocalAuto;

        var row = CheckedRow(mode);
        RelayPanel.IsVisible = row != null;
        if (row != null)
            PlaceRelayPanel(row);

        RefreshButton.IsVisible = IsLocal(mode);
        RefreshButton.IsEnabled = !_isFinding;
        FindProgress.IsIndeterminate = _isFinding;
        FindProgress.Opacity = _isFinding ? 1 : 0;
        ShowRelay(mode);

        // the note takes the relay's place, and the focus lands on its Allow as it shows, as a remote reaches
        // nothing else there; once the network is allowed, the focus goes back to the row
        var isNoteShown = IsLocal(mode) && !VhApp.State.IsLocalNetworkAllowed;
        LocalNetworkPanel.IsVisible = isNoteShown;
        AddressPanel.IsVisible = !isNoteShown;
        if (isNoteShown != _isLocalNetworkNoteShown) {
            if (isNoteShown)
                AllowLocalNetworkButton.LandFocus();
            else
                row?.LandFocus();
        }

        _isLocalNetworkNoteShown = isNoteShown;
    }

    private OptionRow? CheckedRow(StarlinkMode mode)
    {
        return mode switch {
            StarlinkMode.Remote => RemoteRow,
            StarlinkMode.Local => LocalRow,
            StarlinkMode.LocalAuto => LocalAutoRow,
            _ => null
        };
    }

    // the relay's fields sit right under the row picked, as one set for the three modes
    private void PlaceRelayPanel(Control row)
    {
        var children = ModesPanel.Children;
        if (children.IndexOf(RelayPanel) == children.IndexOf(row) + 1)
            return;

        children.Remove(RelayPanel);
        children.Insert(children.IndexOf(row) + 1, RelayPanel);
    }

    // Under the address: the router the search names - Local (Auto)'s, by its MAC, or Local's, at the address typed -
    // whether the page's last search heard the relay, and whether this device reaches it. A remote relay need not be a
    // MikroTik, nor answer a connection from here, so it has no flags.
    private void ShowRelay(StarlinkMode mode)
    {
        var s = Strings.Current;
        var isSearched = IsLocal(mode) && _hasFound && !_isFinding;
        var routers = _routers.Where(x => x.IpAddress != null).ToArray();
        var router = mode switch {
            StarlinkMode.LocalAuto => _settings.Router,
            StarlinkMode.Local when isSearched => RouterAt(_settings.LocalAddress),
            _ => null
        };

        RouterTitleText.Text = router != null ? MikroTikRouterText.Title(router) : null;
        RouterTitleText.IsVisible = router != null;
        RouterDescriptionText.Text = router != null ? MikroTikRouterText.Description(router) : null;
        RouterDescriptionText.IsVisible = router != null;
        NoRouterText.IsVisible = isSearched && routers.Length == 0;

        var hasAddress = IsLocal(mode) && RelayAddress(_settings) != null && mode == _settings.Mode;
        var isFound = mode == StarlinkMode.LocalAuto
            ? routers.Any(x => MikroTikRouterText.IsSame(x, router))
            : router != null;
        FoundChip.IsVisible = isSearched && hasAddress;
        ShowFlag(FoundChip, FoundText, isFound, isFound ? s.StarlinkRouterFound : s.StarlinkRouterNotFound);

        ReachableChip.IsVisible = hasAddress && (_isChecking || _isReachable != null);
        ShowFlag(ReachableChip, ReachableText, _isChecking ? null : _isReachable,
            _isChecking ? s.StarlinkRouterChecking
            : _isReachable == true ? s.StarlinkRouterReachable
            : s.StarlinkRouterNotReachable);

        RouterPanel.IsVisible = router != null || FoundChip.IsVisible || ReachableChip.IsVisible;
    }

    // the router that answered from the address typed, with or without a port
    private MikroTikRouterInfo? RouterAt(string? address)
    {
        return IPEndPoint.TryParse(address ?? "", out var endPoint)
            ? _routers.FirstOrDefault(x => endPoint.Address.Equals(x.IpAddress))
            : null;
    }

    // the address the connect reaches: the one typed, or the found router's
    private static string? RelayAddress(StarlinkSettings settings)
    {
        return settings.Mode switch {
            StarlinkMode.Remote => settings.RemoteAddress,
            StarlinkMode.Local => settings.LocalAddress,
            StarlinkMode.LocalAuto => settings.Router?.IpAddress?.ToString(),
            _ => null
        };
    }

    // green where it is fine, red where it is not, grey while it is not known yet
    private static void ShowFlag(Border chip, TextBlock text, bool? isFine, string? word)
    {
        text.Text = word;
        chip.Classes.Set("status-on", isFine == true);
        chip.Classes.Set("error", isFine == false);
        chip.Classes.Set("status-off", isFine == null);
    }

    // The relay's reachability, asked of the app, as the connect would reach it; a later check makes an earlier one's
    // answer moot. A check that fails says nothing either way.
    private async Task CheckReachable(CancellationToken cancellationToken)
    {
        var version = ++_checkVersion;
        if (!IsLocal(Mode) || RelayAddress(_settings) == null) {
            _isChecking = false;
            _isReachable = null;
            Show();
            return;
        }

        _isChecking = true;
        _isReachable = null;
        Show();
        bool? isReachable = null;
        try {
            isReachable = await VhApp.Api.Starlink.IsRelayReachable(_vpnProfileId, cancellationToken);
        }
        catch (Exception) {
            // nothing to tell: the flag stays away
        }

        if (version != _checkVersion)
            return;

        _isChecking = false;
        _isReachable = isReachable;
        Show();
    }

    // The box from the saved relay, apart from Show, which a state reload calls while the box is typed in: the mode's
    // address, which the person types for Remote and Local, and reads or copies for Local (Auto).
    private void ShowAddress()
    {
        var mode = Mode;
        _boxMode = mode;
        AddressErrorText.IsVisible = false;
        AddressBox.Text = RelayAddress(new StarlinkSettings {
            Mode = mode,
            RemoteAddress = _settings.RemoteAddress,
            LocalAddress = _settings.LocalAddress,
            Router = _settings.Router
        });
        AddressBox.IsReadOnly = mode == StarlinkMode.LocalAuto;
        AddressBox.Classes.Set("read-only", mode == StarlinkMode.LocalAuto);
        AddressBox.PlaceholderText = mode == StarlinkMode.LocalAuto ? null : "192.0.2.1";
        AutomationProperties.SetName(AddressBox, CheckedRow(mode)?.Title);
    }

    public void FocusDefault()
    {
        DisabledRow.LandFocus();
    }

    private async void OnDisabledClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.Disabled, CancellationToken.None);
    }

    private async void OnRemoteClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.Remote, CancellationToken.None);
    }

    // A relay on this LAN needs the local network: the system asks as it is picked. Local starts from the router the app
    // found, where nothing was typed yet, and names the router at its address.
    private async void OnLocalClick(object? sender, EventArgs e)
    {
        await Update(x => {
            x.Mode = StarlinkMode.Local;
            x.LocalAddress ??= x.Router?.IpAddress?.ToString();
        }, CancellationToken.None);
        await RequestLocalNetwork(openSettings: false, CancellationToken.None);
        if (CanFind)
            await Find(isManual: false, CancellationToken.None);
    }

    private async void OnLocalAutoClick(object? sender, EventArgs e)
    {
        await Update(x => x.Mode = StarlinkMode.LocalAuto, CancellationToken.None);
        await RequestLocalNetwork(openSettings: false, CancellationToken.None);
        if (CanFind)
            await Find(isManual: false, CancellationToken.None);
    }

    // the system's question again, or the app's settings page where it no longer asks
    private async void OnAllowLocalNetworkClick(object? sender, RoutedEventArgs e)
    {
        await RequestLocalNetwork(openSettings: true, CancellationToken.None);
    }

    // Asked only where the system keeps the network from the app, as Android 17 does until Nearby devices is allowed
    private async Task RequestLocalNetwork(bool openSettings, CancellationToken cancellationToken)
    {
        if (VhApp.State.IsLocalNetworkAllowed || !VhApp.Intents.IsRequestLocalNetworkSupported)
            return;

        try {
            await VhApp.Api.Intents.RequestLocalNetwork(openSettings, cancellationToken);
            await _host.ViewModel.Reload(cancellationToken);
            Show();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private async void OnAddressBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        await SaveAddress(CancellationToken.None);
    }

    private async void OnAddressBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await SaveAddress(CancellationToken.None);
    }

    // The address typed, saved to the mode the box shows it for; a new local address is searched for at once, so its
    // router is named as the box is left.
    private async Task<bool> SaveAddress(CancellationToken cancellationToken)
    {
        var mode = _boxMode;
        if (mode is not (StarlinkMode.Remote or StarlinkMode.Local))
            return false;

        // An address that is not one is said under the box, not in a dialog: a dialog would take the focus from the
        // box, and so save it again.
        var address = TrimAddress(AddressBox.Text);
        AddressErrorText.IsVisible = address != null && !IPEndPoint.TryParse(address, out _);
        if (AddressErrorText.IsVisible)
            return false;

        var isSaved = await UpdateIf(x => {
            if (mode == StarlinkMode.Remote) {
                if (address == x.RemoteAddress)
                    return false;

                x.RemoteAddress = address;
                return true;
            }

            if (address == x.LocalAddress)
                return false;

            x.LocalAddress = address;
            return true;
        }, cancellationToken);

        if (isSaved && mode == StarlinkMode.Local && CanFind)
            await Find(isManual: false, cancellationToken);

        return isSaved;
    }

    private Task<bool> Update(Action<StarlinkSettings> change, CancellationToken cancellationToken)
    {
        return UpdateIf(x => {
            change(x);
            return true;
        }, cancellationToken);
    }

    // One save at a time, each from the relay as the last one left it; the change says whether there is anything to
    // save. A refused address stays in its box, with the reason.
    private async Task<bool> UpdateIf(Func<StarlinkSettings, bool> change, CancellationToken cancellationToken)
    {
        using var lockResult = await _updateLock.LockAsync(cancellationToken);
        try {
            var settings = new StarlinkSettings {
                Mode = _settings.Mode,
                RemoteAddress = _settings.RemoteAddress,
                LocalAddress = _settings.LocalAddress,
                Router = _settings.Router
            };

            if (!change(settings))
                return false;

            var isRelayChanged = settings.Mode != _settings.Mode || RelayAddress(settings) != RelayAddress(_settings);
            _settings = await VhApp.Api.Starlink.UpdateSettings(_vpnProfileId, settings, cancellationToken);
            ShowAddress();
            if (isRelayChanged)
                _ = CheckReachable(cancellationToken);

            return true;
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
            return false;
        }
        finally {
            Show();
        }
    }

    // Local: the address typed is kept, saved first, and its router named again; Local (Auto): the router searched for
    // again, which may move the relay to its new address, or to another router
    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (!await SaveAddress(CancellationToken.None))
            await Find(isManual: true, CancellationToken.None);
    }

    // the routers that answer on this LAN within a few seconds (MNDP), asked afresh at each search
    private async Task Find(bool isManual, CancellationToken cancellationToken)
    {
        if (_isFinding)
            return;

        _isFinding = true;
        Show();
        try {
            var result = await VhApp.Api.Starlink.FindRouters(_vpnProfileId, cancellationToken);
            _settings = result.Settings;
            _routers = result.Routers;
            _hasFound = true;
            ShowAddress();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
        finally {
            _isFinding = false;
            Show();
        }

        if (Mode == StarlinkMode.LocalAuto)
            await ChooseRouter(isManual, cancellationToken);

        await CheckReachable(cancellationToken);
    }

    // Local (Auto): the app took the router picked before, or the only one. A Refresh takes the only router too; several
    // are the person's choice, in a dialog: at a Refresh, or where the router picked before is not among them. Two
    // routers on one network are rare, so the dialog is too.
    private async Task ChooseRouter(bool isManual, CancellationToken cancellationToken)
    {
        var routers = _routers.Where(x => x.IpAddress != null).ToArray();
        var pickedRouter = _settings.Router;
        var isPickedFound = routers.Any(x => MikroTikRouterText.IsSame(x, pickedRouter));
        if (routers.Length == 1 && isManual && !isPickedFound) {
            await Update(x => x.Router = routers[0], cancellationToken);
            return;
        }

        if (routers.Length < 2 || (!isManual && isPickedFound))
            return;

        var dialog = new StarlinkRouterDialog(routers, pickedRouter);
        if (await _host.ShowDialog(dialog, cancellationToken) && dialog.SelectedRouter is { } router)
            await Update(x => x.Router = router, cancellationToken);
    }

    private static string? TrimAddress(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
