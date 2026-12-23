using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.AppLogic.Api.VpnProfiles;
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

        // the location and its options, read again so the page is driven by current server data
        var location = VhApp.FindVpnProfileInfo(vpnProfileId)?.LocationInfos
            .FirstOrDefault(x => x.ServerLocation == serverLocation);
        ShowLocation(location);

        // the picture of the case, and over it the operator's own promotion when the app holds one
        AppImage.SetSource(PromoImage, AppAssets.ImagePath(isPremiumLocation ? "premium-servers.webp" : "free-to-premium-servers.webp"));
        if (VhApp.State.PromotionExists)
            _ = LoadPromotionImage(CancellationToken.None);

        if (!isPremiumLocation)
            AddFreeRows(location?.Options);
        AddPremiumRows(location?.Options);

        FreeSide.IsVisible = FreeRows.Children.Count > 0;
        PremiumSide.IsVisible = PremiumRows.Children.Count > 0;
        OrPart.IsVisible = FreeSide.IsVisible && PremiumSide.IsVisible;
        Sides.Classes.Set("single", !OrPart.IsVisible);
    }

    // the location's flag and its name, as the list the person chose it from names it; the automatic one has neither
    private void ShowLocation(ServerLocationItem? location)
    {
        if (location is not { IsAuto: false })
            return;

        LocationLine.IsVisible = true;
        AppImage.SetSource(LocationFlag, AppAssets.FlagPath(location.CountryCode));
        LocationText.Text = location.IsNestedCountry
            ? location.RegionName
            : CountryNames.Get(location.CountryCode, location.CountryName);
    }

    private void AddFreeRows(ServerLocationOptions? options)
    {
        var s = Strings.Current;
        if (options?.Normal is { } minutes)
            FreeRows.Children.Add(new PromoteRow(TimeText(minutes), description: null, s.Connect,
                () => Connect(ConnectPlanId.Normal, CancellationToken.None), isFree: true));
        if (options?.NormalByRewardedAd is { } adMinutes)
            FreeRows.Children.Add(new PromoteRow(TimeText(adMinutes), s.WatchAnAd, s.Connect,
                () => Connect(ConnectPlanId.NormalByRewardedAd, CancellationToken.None), isFree: true));
    }

    private void AddPremiumRows(ServerLocationOptions? options)
    {
        var s = Strings.Current;
        if (options?.PremiumByRewardedAd is { } adMinutes)
            PremiumRows.Children.Add(new PromoteRow(TimeText(adMinutes), s.WatchAnAd, s.Connect,
                () => Connect(ConnectPlanId.PremiumByRewardedAd, CancellationToken.None)));
        if (options?.PremiumByTrial is { } trialMinutes)
            PremiumRows.Children.Add(new PromoteRow(TimeText(trialMinutes), s.TryPremium, s.Connect,
                () => Connect(ConnectPlanId.PremiumByTrial, CancellationToken.None)));
        if (options?.PremiumByPurchase == true || options?.PremiumByCode == true)
            PremiumRows.Children.Add(new PromoteRow(s.NoTimeLimit, s.GoPremium, s.Upgrade, () => {
                _host.Navigate(new PurchaseSubscriptionView(_host, _vpnProfileId));
                return Task.CompletedTask;
            }));
    }

    // a plan's minutes, 0 for no limit
    private static string TimeText(int minutes)
    {
        return minutes == 0 ? Strings.Current.NoTimeLimit : Strings.Current.PlanMinutes(minutes);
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
            PromoImage.Classes.Remove("case");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not load the promotion image.");
        }
    }

    public void FocusDefault()
    {
        var row = FreeRows.Children.Concat(PremiumRows.Children).OfType<PromoteRow>().FirstOrDefault();
        if (row != null) row.LandFocus();
        else Header.FocusBack();
    }

    // The connect itself, never the asking: this page IS the asking, so going back through
    // ConnectWith would send the person to a fresh copy of this page instead of a server.
    private async Task Connect(ConnectPlanId planId, CancellationToken cancellationToken)
    {
        await _host.ViewModel.Connect(new ConnectRequest(_vpnProfileId, _serverLocation, _isPremiumLocation, planId),
            cancellationToken);
    }
}
