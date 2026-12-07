using Avalonia.Controls;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

using VpnHood.AppLogic.Api.SplitTunneling;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class SplitDnsView : UserControl, IPage
{
    public SplitDnsView(MainView host)
    {
        _ = host;
        InitializeComponent();
        var s = Strings.Current;
        IncludeAllRow.Title = s.SplitDnsIncludeAll;
        IncludeAllRow.Description = s.SplitDnsIncludeAllDesc;
        IncludeAllRow.ChipLabel = s.Recommended;
        DefaultRouteRow.Title = s.SplitDnsDefaultRoute;
        DefaultRouteRow.Description = s.SplitDnsDefaultRouteDesc;
        Show();
    }

    private void Show()
    {
        var split = VhApp.UserSettings.SplitTunneling;
        IncludeAllRow.IsChecked = split.DnsMode == SplitDnsMode.IncludeAll;
        DefaultRouteRow.IsChecked = split.DnsMode == SplitDnsMode.DefaultRoute;
        IncludeAllRow.IsDisabled = !split.Enabled;
        DefaultRouteRow.IsDisabled = !split.Enabled;
        Card.Opacity = split.Enabled ? 1 : 0.5;
        LeakAlert.IsVisible = split is { Enabled: true, DnsMode: SplitDnsMode.DefaultRoute };
    }

    public void FocusDefault()
    {
        if (VhApp.UserSettings.SplitTunneling.Enabled) (IncludeAllRow.IsChecked ? IncludeAllRow : DefaultRouteRow).LandFocus();
        else Header.FocusBack();
    }

    private async Task Choose(SplitDnsMode mode, CancellationToken cancellationToken)
    {
        try {
            var settings = VhApp.UserSettings;
            settings.SplitTunneling.DnsMode = mode;
            await VhApp.SaveUserSettings(settings, cancellationToken);
            Show();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private void OnIncludeAllClick(object? sender, EventArgs e) =>
        Choose(SplitDnsMode.IncludeAll, CancellationToken.None).Forget("Could not choose the DNS split.");

    private void OnDefaultRouteClick(object? sender, EventArgs e) =>
        Choose(SplitDnsMode.DefaultRoute, CancellationToken.None).Forget("Could not choose the DNS split.");

    private void OnTurnedOn(object? sender, EventArgs e)
    {
        Show();
    }
}
