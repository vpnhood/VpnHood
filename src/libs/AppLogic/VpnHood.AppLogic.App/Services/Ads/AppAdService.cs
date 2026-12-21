using Ga4.Trackers;
using VpnHood.AppLogic.Abstractions;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Monitoring;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;
using InternalAdVideo = VpnHood.AppLogic.Api.Ads.InternalAdVideo;

namespace VpnHood.AppLogic.App.Services.Ads;

internal class AppAdService
{
    private readonly TimeSpan _loadAdPostDelay;
    private readonly ITracker _tracker;
    private AppCompositeAdService? _currentCompositeAdService;

    // One copy of the list, which the loaders and every lookup go by: a page finds the internal ad a loader shows,
    // whatever the head's list holds since
    private readonly AppAdProviderItem[] _adProviderItems;

    // Each kind's networks, and apart from them the app's own ad (IAdProvider.IsInternal), which the ad's last try, on
    // the session's last route, gives only the turn after every network: it always shows, so a paid ad after it would
    // get none
    private readonly AppCompositeAdService _networkInterstitialAdService;
    private readonly AppCompositeAdService _internalInterstitialAdService;
    private readonly AppCompositeAdService _networkRewardedAdService;
    private readonly AppCompositeAdService _internalRewardedAdService;

    public AppAdService(IReadOnlyList<AppAdProviderItem> adProviderItems, TimeSpan loadAdTimeout,
        TimeSpan loadAdPostDelay, ITracker tracker)
    {
        _loadAdPostDelay = loadAdPostDelay;
        _tracker = tracker;
        _adProviderItems = [.. adProviderItems];
        _networkInterstitialAdService = new AppCompositeAdService(
            GetItems(AdType.InterstitialAd, isInternal: false), loadAdTimeout, tracker);
        _internalInterstitialAdService = new AppCompositeAdService(
            GetItems(AdType.InterstitialAd, isInternal: true), loadAdTimeout, tracker);

        // the person asked to watch it, so the app never cuts its load (AppAdOptions.LoadAdTimeout)
        _networkRewardedAdService = new AppCompositeAdService(
            GetItems(AdType.RewardedAd, isInternal: false), Timeout.InfiniteTimeSpan, tracker);
        _internalRewardedAdService = new AppCompositeAdService(
            GetItems(AdType.RewardedAd, isInternal: true), Timeout.InfiniteTimeSpan, tracker);
    }

    // a kind's networks, or its internal ads, in the head's order
    private AppAdProviderItem[] GetItems(AdType adType, bool isInternal)
    {
        return _adProviderItems
            .Where(x => x.AdProvider.AdType == adType && x.AdProvider.IsInternal == isInternal)
            .ToArray();
    }

    private InternalInAdProvider? ActiveInternalAdProvider => (InternalInAdProvider?)_adProviderItems
        .FirstOrDefault(x => x.AdProvider is InternalInAdProvider { IsWaitingForAd: true })?
        .AdProvider;

    public ProgressStatus? LoadAdProgress => _currentCompositeAdService?.LoadAdProgress;

    public bool IsWaitingForInternalAd => ActiveInternalAdProvider != null;
    public void InternalAdDismiss(ShowAdResult showAdResult) => ActiveInternalAdProvider?.Dismiss(showAdResult);
    public void InternalAdError(Exception exception) => ActiveInternalAdProvider?.SetException(exception);

    // the waiting ad's video, which a UI whose host plays one shows before the ad's page
    public InternalAdVideo? InternalAdVideo => ActiveInternalAdProvider is { VideoAssetPath: { } assetPath } provider
        ? new InternalAdVideo { AssetPath = assetPath, BackgroundColor = provider.VideoBackgroundColor.ToArgb() }
        : null;

    public bool CanShowInterstitial => _adProviderItems.Any(x => x.AdProvider.AdType == AdType.InterstitialAd);
    public bool CanShowRewarded => _adProviderItems.Any(x => x.AdProvider.AdType == AdType.RewardedAd);

    // Whether a network, not the internal ad, can show that kind of ad on the route where the person is. A route before
    // the last tries the networks alone; and where one can show it over the VPN (AdRoute.OverVpn), the session's last try
    // goes through the tunnel, where only such networks load. Asked of the loaders, with their own copies of the list, so
    // the session is told what they load
    public bool CanNetworkShowInterstitial(AdRoute route) =>
        _networkInterstitialAdService.CanFill(route, CountryCode);

    public bool CanNetworkShowRewarded(AdRoute route) =>
        _networkRewardedAdService.CanFill(route, CountryCode);

    // a rewarded ad where the person is: a network that serves their country, the internal ad too
    public bool CanShowRewardedInRegion =>
        CanNetworkShowRewarded(AdRoute.Passthrough) ||
        _internalRewardedAdService.CanFill(AdRoute.Passthrough, CountryCode);

    private static string CountryCode => AppRegionInfo.CurrentRegion.Name;

    // the next connect's ad, ahead of its first try, which comes before the VPN; none where no network fills that try,
    // as on a TV, whose networks are left out
    public async Task LoadInterstitialAd(IUiContext uiContext, CancellationToken cancellationToken)
    {
        if (!CanNetworkShowInterstitial(AdRoute.BeforeVpn))
            return;

        _currentCompositeAdService = _networkInterstitialAdService;
        await _networkInterstitialAdService.PreloadAd(uiContext, CountryCode, AdRoute.BeforeVpn, cancellationToken)
            .Vhc();

        // apply delay to prevent showing ads immediately after loading
        await Task.Delay(_loadAdPostDelay, cancellationToken).Vhc();
    }

    // an interstitial from the route's networks
    public Task<AdResult> ShowInterstitial(IUiContext uiContext, string sessionId,
        AdRoute route, CancellationToken cancellationToken)
    {
        return ShowAd(_networkInterstitialAdService, internalAdService: null,
            uiContext, sessionId, route, cancellationToken);
    }

    // a last route's interstitial: from its networks, or else the app's own
    public Task<AdResult> ShowInterstitialOrInternal(IUiContext uiContext, string sessionId,
        AdRoute route, CancellationToken cancellationToken)
    {
        return ShowAd(_networkInterstitialAdService, _internalInterstitialAdService,
            uiContext, sessionId, route, cancellationToken);
    }

    // a rewarded ad from the route's networks
    public Task<AdResult> ShowRewarded(IUiContext uiContext, string sessionId,
        AdRoute route, CancellationToken cancellationToken)
    {
        if (!CanShowRewarded)
            throw new InvalidOperationException("Rewarded ad is not supported in this app.");

        return ShowAd(_networkRewardedAdService, internalAdService: null,
            uiContext, sessionId, route, cancellationToken);
    }

    // a last route's rewarded ad: from its networks, or else the app's own
    public Task<AdResult> ShowRewardedOrInternal(IUiContext uiContext, string sessionId,
        AdRoute route, CancellationToken cancellationToken)
    {
        if (!CanShowRewarded)
            throw new InvalidOperationException("Rewarded ad is not supported in this app.");

        return ShowAd(_networkRewardedAdService, _internalRewardedAdService,
            uiContext, sessionId, route, cancellationToken);
    }

    // One try of a route, whose failure and success are tracked once. internalAdService: the app's own ad, where the
    // route is the session's last, or null
    private async Task<AdResult> ShowAd(AppCompositeAdService networkAdService,
        AppCompositeAdService? internalAdService, IUiContext uiContext, string sessionId, AdRoute route,
        CancellationToken cancellationToken)
    {
        string? countryCode = null;
        try {
            countryCode = AppRegionInfo.CurrentRegion.Name;

            var result = await LoadAndShowAd(networkAdService, internalAdService, uiContext, sessionId,
                countryCode, route, cancellationToken).Vhc();

            // track ad show success
            await _tracker.TryTrack(
                AppTrackerBuilder.BuildShowAdOk(adNetwork: result.NetworkName,
                    countryCode: countryCode,
                    isPreload: networkAdService.IsPreload,
                    showAdResult: result.IsClicked ? ShowAdResult.Clicked : ShowAdResult.Closed),
                cancellationToken).Vhc();

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw; // the caller's cancel, as a disconnect's: no failed ad to report
        }
        catch (Exception ex) {
            var adNetwork = ex is ShowAdException showAdException ? showAdException.AdNetworkName : null;
            await _tracker.TryTrack(AppTrackerBuilder.BuildAdFailed(
                adNetwork: adNetwork, errorMessage: ex.Message, countryCode: countryCode,
                isPreload: networkAdService.IsPreload), cancellationToken).Vhc();

            // Convert it to ShowAdNoUiException; not a rewarded ad the person closed before its reward, which the window
            // showed: the session would wait for a window to show another
            if (ex is not (ShowAdNoUiException or RewardNotEarnedException) &&
                !await AppAdUtils.IsActiveUi(uiContext, cancellationToken: cancellationToken).Vhc()) {
                var noUiException = new ShowAdNoUiException();
                await _tracker.TryTrack(AppTrackerBuilder.BuildShowAdFailed(
                    errorMessage: noUiException.Message, countryCode: countryCode,
                    isPreload: networkAdService.IsPreload, adNetwork: adNetwork), cancellationToken).Vhc();
                throw noUiException;
            }

            throw;
        }
    }

    // The networks' ad, or where none of them loaded or showed and an internal ad may fill the route, the app's own.
    // The networks' errors stay the try's where there is none, and join its own where it fails too. The loaders track
    // each show that failed; only the networks' load shows its progress
    private async Task<AdResult> LoadAndShowAd(AppCompositeAdService networkAdService,
        AppCompositeAdService? internalAdService, IUiContext uiContext, string sessionId, string countryCode,
        AdRoute route, CancellationToken cancellationToken)
    {
        _currentCompositeAdService = networkAdService;
        var adData = $"sid:{sessionId};ad:{Guid.NewGuid()}";
        try {
            var result = await networkAdService.LoadAndShowAd(uiContext, adData, countryCode, route,
                _loadAdPostDelay, cancellationToken).Vhc();

            // A network's ad counts only with the app still in front after it. Not asked of the app's own, which the
            // person ends in the app once it has run: one who left right after has watched it
            await AppAdUtils.VerifyActiveUi(uiContext, immediately: false, cancellationToken).Vhc();
            return ToAdResult(adData, result);
        }
        catch (LoadAdException ex) when (internalAdService?.CanFill(route, countryCode) == true) {
            return ToAdResult(adData, await LoadAndShowInternalAd(internalAdService, uiContext, adData, countryCode,
                route, ex, cancellationToken).Vhc());
        }
    }

    private static AdResult ToAdResult(string adData, AppCompositeAdService.ShowLoadedAdResult result)
    {
        return new AdResult {
            AdData = adData,
            IsClicked = result.ShowAdResult == ShowAdResult.Clicked,
            NetworkName = result.NetworkName
        };
    }

    // networksException: why the route's networks failed, which the internal ad's own failure carries along
    private async Task<AppCompositeAdService.ShowLoadedAdResult> LoadAndShowInternalAd(
        AppCompositeAdService internalAdService, IUiContext uiContext, string adData, string countryCode,
        AdRoute route, LoadAdException networksException, CancellationToken cancellationToken)
    {
        try {
            return await internalAdService.LoadAndShowAd(uiContext, adData, countryCode, route, _loadAdPostDelay,
                cancellationToken).Vhc();
        }
        catch (LoadAdException ex) {
            throw new LoadAdException($"{networksException.Message} {ex.Message}", ex);
        }
    }
}