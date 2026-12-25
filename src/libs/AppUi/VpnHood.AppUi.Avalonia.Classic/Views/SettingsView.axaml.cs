using Avalonia.Controls;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppLogic.Api.Settings;
using Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Avalonia.Classic.Controls;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class SettingsView : UserControl, IPage
{
    private readonly MainView _host;

    public SettingsView(MainView host)
    {
        _host = host;
        InitializeComponent();
        Fill();
    }

    // read again on arrival and on every return: the rows say what the pages behind them changed
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Fill();
        if (AutomaticUpdatesItem.IsVisible)
            _ = LoadAutomaticUpdates(CancellationToken.None);
    }

    private void Fill()
    {
        var s = Strings.Current;
        var state = VhApp.State;
        var settings = VhApp.UserSettings;
        var intents = VhApp.Intents;
        var split = state.SplitTunnelingState;

        AppSection.Title = s.AppSettings;
        LanguageItem.Title = s.Language;
        LanguageItem.Subtitle = s.AppLanguageDesc;
        LanguageItem.SetStatus(settings.CultureCode != null, state.CurrentUiCultureInfo.NativeName, s.SystemDefaultLanguage);

        NotificationsItem.Title = s.Notifications;
        NotificationsItem.Subtitle = s.NotificationsDesc;
        NotificationsItem.SetStatus(VhApp.IsNotificationEnabled(state), s.On, s.Off);
        NotificationsItem.IsVisible = intents.IsAppNotificationSettingsSupported;

        QuickLaunchItem.Title = s.QuickLaunch;
        QuickLaunchItem.Subtitle = s.QuickLaunchDesc;
        QuickLaunchItem.IsPremium = VhApp.IsPremiumFeature(AppFeature.QuickLaunch);
        QuickLaunchItem.IsVisible = intents.IsQuickLaunchSupported;

        AutomaticUpdatesItem.Title = s.AutomaticUpdates;
        AutomaticUpdatesItem.Description = VhApp.Descriptor.AutomaticUpdateTime is { } updateTime
            ? s.AutomaticUpdatesRouterDesc(Format.TimeOfDay(updateTime))
            : s.AutomaticUpdatesDesc;

        AutomaticUpdatesItem.IsVisible = VhApp.Descriptor.IsAutomaticUpdateSupported;
        AppSection.IsVisible = true;

        ConnectivitySection.Title = s.Connectivity;
        ProxiesItem.Title = s.Proxies;
        ProxiesItem.Subtitle = s.ProxiesDesc;
        ProxiesItem.SetStatus(settings.ProxySettings.Mode == AppProxyMode.Manual, s.Manual, s.NoProxy);

        SplitTunnelingItem.Title = s.SplitTunneling;
        SplitTunnelingItem.Subtitle = s.SplitTunnelingDesc;
        SplitTunnelingItem.SetStatus(split.IsEnabled || split.IsLocalNetworkSplit, split.IsEnabled ? s.On : s.LocalNetwork, s.Off);
        SplitTunnelingItem.SetWarning(split.IsSplittingTraffic ? s.LeakIp : null);

        DnsItem.Title = s.Dns;
        DnsItem.Subtitle = s.DnsDesc;
        DnsItem.SetStatus(VhApp.IsDnsCustomized(state), VhApp.IsPrivateDnsCustomized(state) ? s.PrivateDns : s.Custom, s.Default);
        DnsItem.IsPremium = VhApp.IsPremiumFeature(AppFeature.CustomDns);

        PrivacySection.Title = s.PrivacyAndSecurity;
        PrivacyItem.Title = s.Privacy;
        // The description promises control over anonymous data, so it is only true where there is
        // any to control: a build that collects nothing has one link behind this row, and claiming
        // otherwise sends people looking for a switch that was never built.
        PrivacyItem.Subtitle = VhApp.IsAnonymousTrackerSupported ? s.PrivacyDesc : "";
        // a box with no screen's page, which anyone on its network opens until a password is set
        PasswordItem.Title = s.Password;
        PasswordItem.Subtitle = s.RemoteAccessPasswordDesc;
        PasswordItem.IsVisible = VhApp.Descriptor.IsRemoteAccessKept;
        PasswordItem.SetStatus(state.IsRemoteAccessPasswordSet, s.PasswordIsSet, s.PasswordNotSet);
        KillSwitchItem.Title = s.KillSwitch;
        KillSwitchItem.Subtitle = s.KillSwitchDesc;
        // the app's own switch (a desktop's), or the device's setting (Android's), whose state the app cannot read
        var isKillSwitchSupported = VhApp.Descriptor.IsKillSwitchSupported;
        KillSwitchItem.IsVisible = isKillSwitchSupported || intents.IsKillSwitchSettingsSupported;
        if (isKillSwitchSupported) {
            KillSwitchItem.IsPremium = VhApp.IsPremiumFeature(AppFeature.KillSwitch);
            KillSwitchItem.SetStatus(settings.KillSwitch != KillSwitchMode.Off, s.On, s.Off);
        }
        AlwaysOnItem.Title = s.AlwaysOn;
        AlwaysOnItem.Subtitle = s.AlwaysOnDesc;
        AlwaysOnItem.IsPremium = VhApp.IsPremiumFeature(AppFeature.AlwaysOn);
        // the app's own switch (a desktop's service), or the device's setting (Android's), whose state
        // the app cannot read
        var alwaysOnSupport = VhApp.Descriptor.AlwaysOnSupport;
        AlwaysOnItem.IsVisible = alwaysOnSupport != AlwaysOnSupport.None;
        if (alwaysOnSupport == AlwaysOnSupport.App && state.AlwaysOnState?.Status == AlwaysOnStatus.Stopped)
            AlwaysOnItem.SetStatus(true, s.AlwaysOnPaused, s.Off, StatusColor.Warning);
        else if (alwaysOnSupport == AlwaysOnSupport.App)
            AlwaysOnItem.SetStatus(settings.AlwaysOn, s.On, s.Off);
    }

    public void FocusDefault()
    {
        LanguageItem.Focus();
        Header.FocusBack();
        LanguageItem.FindFirstButton()?.LandFocus();
    }

    private void OnLanguageClick(object? sender, EventArgs e) => _host.Navigate(new LanguageView(_host));
    private void OnNotificationsClick(object? sender, EventArgs e) => _host.Navigate(FeaturePages.Notifications(_host));
    private void OnQuickLaunchClick(object? sender, EventArgs e) => _host.Navigate(FeaturePages.QuickLaunch(_host));
    private void OnProxiesClick(object? sender, EventArgs e) => _host.Navigate(new ProxiesView(_host));
    private void OnSplitTunnelingClick(object? sender, EventArgs e) => _host.Navigate(new SplitTunnelingView(_host));
    private void OnDnsClick(object? sender, EventArgs e) => _host.Navigate(DnsView.Create(_host));
    private void OnPrivacyClick(object? sender, EventArgs e) => _host.Navigate(new PrivacyView(_host));
    private void OnKillSwitchClick(object? sender, EventArgs e) => _host.Navigate(FeaturePages.KillSwitch(_host));

    // a browser page that set it has loaded itself again by now; the device's own reads the state again for the row
    private async void OnPasswordClick(object? sender, EventArgs e)
    {
        try {
            if (!await _host.ShowDialog(new RemoteAccessPasswordDialog(VhApp.State.IsRemoteAccessPasswordSet), CancellationToken.None))
                return;

            await _host.ViewModel.ReloadInfo(CancellationToken.None);
            Fill();
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
    private void OnAlwaysOnClick(object? sender, EventArgs e) => _host.Navigate(FeaturePages.AlwaysOn(_host));

    // The platform's switch, a desktop's timer or task, read at every arrival: its installer and its own tools
    // turn it too. Held until read, so a press never answers a state the row did not show.
    private async Task LoadAutomaticUpdates(CancellationToken cancellationToken)
    {
        AutomaticUpdatesItem.IsDisabled = true;
        try {
            AutomaticUpdatesItem.IsOn = await VhApp.Api.App.GetAutomaticUpdate(cancellationToken);
            AutomaticUpdatesItem.IsDisabled = false;
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private async void OnAutomaticUpdatesToggled(object? sender, EventArgs e)
    {
        try {
            AutomaticUpdatesItem.IsDisabled = true;
            await VhApp.Api.App.SetAutomaticUpdate(AutomaticUpdatesItem.IsOn, CancellationToken.None);
        }
        catch (Exception ex) {
            AutomaticUpdatesItem.IsOn = !AutomaticUpdatesItem.IsOn;
            await this.ReportError(ex, CancellationToken.None);
        }
        finally {
            AutomaticUpdatesItem.IsDisabled = false;
        }
    }
}
