using Avalonia.Controls;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

using VpnHood.AppLogic.Api.SplitTunneling;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class SplitIpv6View : UserControl, IPage
{
    public SplitIpv6View(MainView host)
    {
        _ = host;
        InitializeComponent();
        var s = Strings.Current;
        RichText.Apply(DescriptionText, s.SplitIpv6Desc);
        BlockRow.Title = s.SplitIpv6Block;
        BlockRow.Description = s.SplitIpv6BlockDesc;
        BlockRow.ChipLabel = s.Recommended;
        ExcludeRow.Title = s.SplitIpv6Exclude;
        ExcludeRow.Description = s.SplitIpv6ExcludeDesc;
        Show();
    }

    private void Show()
    {
        var split = VhApp.UserSettings.SplitTunneling;
        BlockRow.IsChecked = split.UnsupportedIpV6Mode == SplitUnsupportedIpMode.Block;
        ExcludeRow.IsChecked = split.UnsupportedIpV6Mode == SplitUnsupportedIpMode.Exclude;
        BlockRow.IsDisabled = !split.Enabled;
        ExcludeRow.IsDisabled = !split.Enabled;
        Card.Opacity = split.Enabled ? 1 : 0.5;
        LeakAlert.IsVisible = split is { Enabled: true, UnsupportedIpV6Mode: SplitUnsupportedIpMode.Exclude };
    }

    public void FocusDefault()
    {
        if (VhApp.UserSettings.SplitTunneling.Enabled) (BlockRow.IsChecked ? BlockRow : ExcludeRow).LandFocus();
        else Header.FocusBack();
    }

    private async Task Choose(SplitUnsupportedIpMode mode, CancellationToken cancellationToken)
    {
        try {
            var settings = VhApp.UserSettings;
            settings.SplitTunneling.UnsupportedIpV6Mode = mode;
            await VhApp.SaveUserSettings(settings, cancellationToken);
            Show();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private void OnBlockClick(object? sender, EventArgs e) =>
        Choose(SplitUnsupportedIpMode.Block, CancellationToken.None).Forget("Could not choose the IPv6 split.");

    private void OnExcludeClick(object? sender, EventArgs e) =>
        Choose(SplitUnsupportedIpMode.Exclude, CancellationToken.None).Forget("Could not choose the IPv6 split.");

    private void OnTurnedOn(object? sender, EventArgs e)
    {
        Show();
    }
}
