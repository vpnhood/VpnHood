using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class PromoteView : UserControl, IPage
{
    private readonly MainView _host;
    private readonly Guid _vpnProfileId;
    private readonly string _serverLocation;
    private readonly bool _isPremiumLocation;

    public PromoteView(MainView host, Guid vpnProfileId, string serverLocation, bool isPremiumLocation)
    {
        _host = host;
        _vpnProfileId = vpnProfileId;
        _serverLocation = serverLocation;
        _isPremiumLocation = isPremiumLocation;
        InitializeComponent();

        var s = Strings.Current;
        Header.SetLargeTitle(TitleText, isPremiumLocation ? s.SelectedLocationIsPremium : s.SelectedLocationIsFree);

        // the location's options, read again so the page is driven by current server data
        var info = VhApp.FindVpnProfileInfo(vpnProfileId);
        var options = info?.LocationInfos.FirstOrDefault(x => x.ServerLocation == serverLocation)?.Options;

        // the picture of the case, and over it the operator's own promotion when the app holds one
        AppImage.SetSource(PromoImage, AppAssets.ImagePath(isPremiumLocation ? "premium-servers.webp" : "free-to-premium-servers.webp"));
        if (VhApp.State.PromotionExists)
            _ = LoadPromotionImage(CancellationToken.None);

        var isFree = !isPremiumLocation && options?.Normal != null;
        var isFreeByAd = !isPremiumLocation && options?.NormalByRewardedAd != null;
        FreeRow.IsVisible = isFree;
        FreeDesc.Text = options?.Normal == 0 ? s.SelectedFreeServerDesc : s.SelectedFreeServerUnlimitedDesc(options?.Normal ?? 0);
        FreeAdRow.IsVisible = isFreeByAd;
        FreeAdDesc.Text = options?.NormalByRewardedAd == 0
            ? s.SelectedFreeServerByRewardedAdUnlimitedDesc
            : s.SelectedFreeServerByRewardedAdDesc(options?.NormalByRewardedAd ?? 0);
        // the "or" parts the free side from premium, whichever free rows there are
        OrRow.IsVisible = isFree || isFreeByAd;

        if (options?.PremiumByRewardedAd is { } adMinutes)
            PremiumRows.Children.Add(new PromoteRow(Mdi.PlayBoxLockOpenOutline, s.WatchRewardedAd, s.WatchRewardedAdDesc(adMinutes), s.Connect,
                () => Connect(ConnectPlanId.PremiumByRewardedAd, CancellationToken.None)));
        if (options?.PremiumByTrial is { } trialMinutes)
            PremiumRows.Children.Add(new PromoteRow(Mdi.TimerLockOpenOutline, s.TryPremium, s.TryPremiumDesc(trialMinutes), s.Connect,
                () => Connect(ConnectPlanId.PremiumByTrial, CancellationToken.None)));
        if (options?.PremiumByPurchase == true || options?.PremiumByCode == true)
            PremiumRows.Children.Add(new PromoteRow(Mdi.CrownCircleOutline, s.GoPremium, s.GoPremiumDesc, s.Upgrade, () => {
                _host.Navigate(new PurchaseSubscriptionView(_host, vpnProfileId));
                return Task.CompletedTask;
            }));
    }

    // The promotion comes through the API, as everything does; the picture of the case shows
    // until it arrives, and stays if it never does.
    private async Task LoadPromotionImage(CancellationToken cancellationToken)
    {
        try {
            var bytes = await VhApp.Api.App.PromotionImage(cancellationToken);
            // the case's picture, if still on its way, must not land over the promotion
            AppImage.SetSource(PromoImage, null);
            PromoImage.Source = new Bitmap(new MemoryStream(bytes));
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not load the promotion image.");
        }
    }

    public void FocusDefault()
    {
        if (FreeRow.IsVisible) FreeRow.LandFocus();
        else if (FreeAdRow.IsVisible) FreeAdRow.LandFocus();
        else if (PremiumRows.Children.FirstOrDefault() is PromoteRow row) row.LandFocus();
        else Header.FocusBack();
    }

    // The connect itself, never the asking: this page IS the asking, so going back through
    // ConnectWith would send the person to a fresh copy of this page instead of a server.
    private async Task Connect(ConnectPlanId planId, CancellationToken cancellationToken)
    {
        await _host.ViewModel.Connect(new ConnectRequest(_vpnProfileId, _serverLocation, _isPremiumLocation, planId),
            cancellationToken);
    }

    private async void OnFreeClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Connect(ConnectPlanId.Normal, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnFreeAdClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Connect(ConnectPlanId.NormalByRewardedAd, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
