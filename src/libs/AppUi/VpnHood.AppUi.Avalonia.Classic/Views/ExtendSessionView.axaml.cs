using Avalonia.Controls;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class ExtendSessionView : UserControl, IPage
{
    private readonly MainView _host;

    public ExtendSessionView(MainView host)
    {
        _host = host;
        InitializeComponent();

        // what the ad gives, as the server tells it: time of the session's own kind, which never changes. A server that
        // does not tell gets the words of before, premium by the key's policy
        var s = Strings.Current;
        var state = VhApp.State;
        var options = state.VpnProfile?.SelectedLocationInfo?.Options;
        var minutes = state.SessionStatus?.ExtendByRewardedAdMinutes;
        var isFree = minutes != null && state.SessionInfo?.IsPremiumSession != true;
        Header.SetLargeTitle(TitleText, isFree ? s.ExtendFreeSession : s.ExtendPremiumSession);

        if (state.SessionStatus?.CanExtendByRewardedAd == true)
            Rows.Children.Add(new PromoteRow(Mdi.PlayBoxLockOpenOutline, s.WatchRewardedAd,
                minutes switch {
                    null => s.ExtendByRewardedAdDesc(options?.PremiumByRewardedAd ?? 0),
                    0 => s.ExtendByRewardedAdNoLimitDesc,
                    { } value when isFree => s.ExtendFreeByRewardedAdDesc(value),
                    { } value => s.ExtendByRewardedAdDesc(value)
                }, s.ShowAd, () => ShowRewardedAd(CancellationToken.None)));
        if (options?.PremiumByPurchase == true || options?.PremiumByCode == true)
            Rows.Children.Add(new PromoteRow(Mdi.CrownCircleOutline, s.GoPremium, s.GoPremiumDesc, s.Upgrade, () => {
                _host.Navigate(new PurchaseSubscriptionView(_host, null));
                return Task.CompletedTask;
            }));
    }

    public void FocusDefault()
    {
        if (Rows.Children.FirstOrDefault() is PromoteRow row) row.LandFocus();
        else Header.FocusBack();
    }

    // the ad, then the word that the session grew, back on the home
    private async Task ShowRewardedAd(CancellationToken cancellationToken)
    {
        using (_host.LoadingOnDevice(Strings.Current.ExtendByRewardedAdNote))
            await VhApp.Api.App.ExtendByRewardedAd(cancellationToken);
        _host.ShowSnackbar(Strings.Current.ExtendByRewardedAdConfirmMsg, SnackbarKind.Active);
        _host.GoHome();
    }
}
