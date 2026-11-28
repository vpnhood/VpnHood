using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class StarlinkToolsView : UserControl, IPage
{
    private readonly MainView _host;

    // Which relay to point at - none, one out on the internet, or one on this LAN.
    private enum RelayMode
    {
        Disabled,
        Remote,
        Local
    }

    private RelayMode _mode = RelayMode.Disabled;
    private bool _isLocalNetworkNoteShown;

    // the relay belongs to one server profile, whose name the page shows
    public StarlinkToolsView(MainView host, Guid vpnProfileId)
    {
        _host = host;
        InitializeComponent();
        var s = Strings.Current;
        var profile = VhApp.FindVpnProfileInfo(vpnProfileId);
        ScopeText.Text = profile != null ? s.StarlinkToolsProfileScope(profile.VpnProfileName) : null;
        ScopeText.IsVisible = profile != null;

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

    // the local network follows the app's state while the page is open: allowed in the system's settings, the
    // relay's fields come back on the person's return
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        VhApp.StateReloaded += VhApp_StateReloaded;
        Show();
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

    private void Show()
    {
        DisabledRow.IsChecked = _mode == RelayMode.Disabled;
        RemoteRow.IsChecked = _mode == RelayMode.Remote;
        LocalRow.IsChecked = _mode == RelayMode.Local;
        RemoteBox.IsVisible = _mode == RelayMode.Remote;
        LocalPanel.IsVisible = _mode == RelayMode.Local;

        // the note takes the relay's place, and the focus lands on its Allow as it shows, as a remote reaches
        // nothing else there; once the network is allowed, the focus goes back to the row
        var isNoteShown = _mode == RelayMode.Local && !VhApp.State.IsLocalNetworkAllowed;
        LocalNetworkPanel.IsVisible = isNoteShown;
        RelayPanel.IsVisible = !isNoteShown;
        if (isNoteShown != _isLocalNetworkNoteShown) {
            if (isNoteShown)
                AllowLocalNetworkButton.LandFocus();
            else if (_mode == RelayMode.Local)
                LocalRow.LandFocus();
        }

        _isLocalNetworkNoteShown = isNoteShown;
    }

    public void FocusDefault()
    {
        DisabledRow.LandFocus();
    }

    private void OnDisabledClick(object? sender, EventArgs e)
    {
        _mode = RelayMode.Disabled;
        Show();
    }

    private void OnRemoteClick(object? sender, EventArgs e)
    {
        _mode = RelayMode.Remote;
        Show();
    }

    // a relay on this LAN is the one choice that needs the local network: the system asks as it is picked
    private async void OnLocalClick(object? sender, EventArgs e)
    {
        _mode = RelayMode.Local;
        Show();
        await RequestLocalNetwork(openSettings: false);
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

    private void OnAutoFindClick(object? sender, EventArgs e)
    {
        AutoFindRow.IsChecked = !AutoFindRow.IsChecked;
    }

    private void OnFindClick(object? sender, RoutedEventArgs e)
    {
        _host.ShowSnackbar(Strings.Current.NotImplementedYet);
    }
}
