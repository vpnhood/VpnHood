using Ga4.Trackers;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Monitoring;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.App.Services.Ads;

// loadAdTimeout: each provider's, or Timeout.InfiniteTimeSpan for none of the app's. The app has checked the items'
// country lists at its start
internal class AppCompositeAdService(AppAdProviderItem[] adProviderItems, TimeSpan loadAdTimeout, ITracker? tracker)
{
    // Without a limit of the app's, the network's own ends a stuck load: AdMob gives each of its network
    // calls 60 seconds, which paces the loading bar.
    private static readonly TimeSpan NetworkLoadAdTimeout = TimeSpan.FromSeconds(60);

    // One preload, or one whole load-and-show, at a time, so the ad loaded is theirs alone: a network may hold only
    // one loaded ad, which another load replaces
    private readonly AsyncLock _loadAdLock = new();

    private AppAdProviderItem? _loadedAdProviderItem;
    private ProgressMonitor? _progressMonitor;
    public bool IsPreload { get; private set; }

    public readonly record struct ShowLoadedAdResult(string NetworkName, ShowAdResult ShowAdResult);

    public ProgressStatus? LoadAdProgress => _progressMonitor?.Progress;

    private bool ShouldLoadAd()
    {
        return _loadedAdProviderItem?.AdProvider.AdLoadedTime == null ||
               _loadedAdProviderItem.AdProvider.AdLoadedTime + _loadedAdProviderItem.AdProvider.AdLifeSpan <
               DateTime.UtcNow;
    }

    private static bool IsCountrySupported(AppAdProviderItem adProviderItem, string countryCode)
    {
        if (!VhUtils.IsNullOrEmpty(adProviderItem.IncludeCountryCodes))
            return adProviderItem.IncludeCountryCodes.Contains(countryCode, StringComparer.OrdinalIgnoreCase);

        if (!VhUtils.IsNullOrEmpty(adProviderItem.ExcludeCountryCodes))
            return !adProviderItem.ExcludeCountryCodes.Contains(countryCode, StringComparer.OrdinalIgnoreCase);

        return true;
    }

    // a route's providers: through the tunnel only those that can show over the VPN, the internal ad too
    private static bool CanFillRoute(AppAdProviderItem adProviderItem, AdRoute route)
    {
        return route != AdRoute.OverVpn || adProviderItem.CanShowOverVpn;
    }

    // the providers that may fill a route where the person is, in the head's order
    private IEnumerable<AppAdProviderItem> GetRouteItems(AdRoute route, string? countryCode)
    {
        return adProviderItems
            .Where(x => x.IsEnabled)
            .Where(x => countryCode is null || IsCountrySupported(x, countryCode))
            .Where(x => CanFillRoute(x, route));
    }

    // whether a provider may fill the route where the person is
    public bool CanFill(AdRoute route, string? countryCode)
    {
        return GetRouteItems(route, countryCode).Any();
    }

    // the next ad, ahead of its try; a loader busy with a show or another preload is left to it
    public async Task PreloadAd(IUiContext uiContext, string? countryCode, AdRoute route,
        CancellationToken cancellationToken)
    {
        using var loadAdLock = await _loadAdLock.LockAsync(TimeSpan.Zero, cancellationToken).Vhc();
        if (loadAdLock.Succeeded)
            await LoadAd(uiContext, isPreload: true, countryCode, route, failures: [], cancellationToken).Vhc();
    }

    // Loads the route's first provider that loads, but those that failed in the try (failures, which its own failures
    // join), whose errors the exception lists where none loads; a route with no provider throws the same. Under the
    // loader's lock
    private async Task LoadAd(IUiContext uiContext, bool isPreload, string? countryCode, AdRoute route,
        Dictionary<AppAdProviderItem, Exception> failures, CancellationToken cancellationToken)
    {
        var routeItems = GetRouteItems(route, countryCode)
            .Where(x => !failures.ContainsKey(x))
            .ToArray();

        // an ad loaded before, by a preload say, serves only a route its network may fill
        if (!ShouldLoadAd() && _loadedAdProviderItem != null && routeItems.Contains(_loadedAdProviderItem))
            return;

        IsPreload = isPreload;
        _loadedAdProviderItem = null;

        _progressMonitor = new ProgressMonitor(
            totalTaskCount: routeItems.Length,
            taskTimeout: loadAdTimeout == Timeout.InfiniteTimeSpan ? NetworkLoadAdTimeout : loadAdTimeout);

        try {
            foreach (var adProviderItem in routeItems) {
                cancellationToken.ThrowIfCancellationRequested();

                // find first successful ad network
                try {
                    VhLogger.Instance.LogInformation("Trying to load ad. ItemName: {ItemName}", adProviderItem.Name);
                    using var timeoutCts = new CancellationTokenSource(loadAdTimeout);
                    using var linkedCts =
                        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
                    await adProviderItem.AdProvider.LoadAd(uiContext, linkedCts.Token).Vhc();
                    _loadedAdProviderItem = adProviderItem;
                    return;
                }
                catch (UiContextNotAvailableException) {
                    throw new ShowAdNoUiException();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    throw; // do not report cancellation
                }
                catch (Exception ex) when (cancellationToken.IsCancellationRequested) {
                    // a network's own error as the caller gave up is still the caller's cancel: no load failure to
                    // track, log or count; a network's own timeout is one
                    throw new OperationCanceledException("The ad's load was canceled.", ex, cancellationToken);
                }
                catch (Exception ex) {
                    _progressMonitor?.IncrementCompleted();
                    var message = string.IsNullOrWhiteSpace(ex.Message)
                        ? $"Empty message. Provider: {adProviderItem.Name}, IsPreload: {isPreload}"
                        : ex.Message;

                    // track the error
                    if (tracker != null)
                        await tracker.TryTrack(AppTrackerBuilder.BuildLoadAdFailed(
                                adNetwork: adProviderItem.Name, errorMessage: message, countryCode: countryCode,
                                isPreload: isPreload),
                            cancellationToken).Vhc();

                    failures[adProviderItem] = ex;
                    VhLogger.Instance.LogWarning(ex, "Could not load any ad. ProviderName: {ProviderName}.",
                        adProviderItem.Name);
                }
            }
        }
        finally {
            _progressMonitor = null;
        }

        // a cancel the last network answered with an error of its own is still the caller's cancel
        cancellationToken.ThrowIfCancellationRequested();

        var providerMessages = failures.Count > 0
            ? string.Join(", ", failures.Select(x => $"{x.Key.Name}:{x.Value.Message}"))
            : "There is no provider for this route and country";

        // the route's providers exhausted: the one LoadAdException, which opens the internal ad's turn (AppAdService)
        throw new LoadAdException($"Could not load any Ad. Message: {providerMessages}.");
    }

    // Loads and shows the route's first provider that does both: one whose ad loaded but did not show gives its turn to
    // the next. loadAdPostDelay: the wait between a load and its show, in which a preload would replace the ad loaded
    public async Task<ShowLoadedAdResult> LoadAndShowAd(IUiContext uiContext, string customData, string? countryCode,
        AdRoute route, TimeSpan loadAdPostDelay, CancellationToken cancellationToken)
    {
        using var loadAdLock = await _loadAdLock.LockAsync(cancellationToken).Vhc();
        var failures = new Dictionary<AppAdProviderItem, Exception>();
        while (true) {
            await LoadAd(uiContext, isPreload: false, countryCode, route, failures, cancellationToken).Vhc();

            // apply delay to prevent showing ads immediately after loading
            await Task.Delay(loadAdPostDelay, cancellationToken).Vhc();

            var result = await TryShowLoadedAd(uiContext, customData, countryCode, failures, cancellationToken).Vhc();
            if (result != null)
                return result.Value;
        }
    }

    // The loaded ad shown, or null where its network failed to show it, which joins the try's failures; no window, or
    // the caller's cancel, ends the try
    private async Task<ShowLoadedAdResult?> TryShowLoadedAd(IUiContext uiContext, string customData,
        string? countryCode, Dictionary<AppAdProviderItem, Exception> failures,
        CancellationToken cancellationToken)
    {
        // the load just made, under the same lock, leaves its item
        var adProviderItem = _loadedAdProviderItem ?? throw new AdException("There is no loaded ad.");
        try {
            return await ShowLoadedAd(adProviderItem, uiContext, customData, cancellationToken).Vhc();
        }
        catch (ShowAdException ex) when (!cancellationToken.IsCancellationRequested) {
            if (tracker != null)
                await tracker.TryTrack(AppTrackerBuilder.BuildShowAdFailed(adNetwork: adProviderItem.Name,
                        errorMessage: ex.Message, countryCode: countryCode, isPreload: IsPreload),
                    cancellationToken).Vhc();

            if (ex is ShowAdNoUiException)
                throw;

            VhLogger.Instance.LogWarning(ex,
                "The ad did not show, so the next network is tried. ProviderName: {ProviderName}.", adProviderItem.Name);

            failures[adProviderItem] = ex;
            return null;
        }
    }

    // the loaded item's show, which uses its ad up
    private async Task<ShowLoadedAdResult> ShowLoadedAd(AppAdProviderItem adProviderItem, IUiContext uiContext,
        string? customData, CancellationToken cancellationToken)
    {
        try {
            VhLogger.Instance.LogInformation("Trying to show ad. ItemName: {ItemName}", adProviderItem.Name);
            var showAdResult = await adProviderItem.AdProvider.ShowAd(uiContext, customData, cancellationToken).Vhc();
            VhLogger.Instance.LogDebug("Showing ad has been completed. {ItemName}", adProviderItem.Name);
            return new ShowLoadedAdResult(adProviderItem.Name, showAdResult);
        }
        catch (UiContextNotAvailableException) {
            throw new ShowAdNoUiException {
                AdNetworkName = adProviderItem.Name
            };
        }
        catch (ShowAdNoUiException ex) {
            ex.AdNetworkName = adProviderItem.Name;
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw; // the caller's cancel, as a disconnect's: no failure of the network's
        }
        catch (RewardNotEarnedException) {
            // the ad showed, and the person closed it before its reward: no failure of the network's, and no next ad
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested) {
            // a network's own error as the caller gave up is still the caller's cancel, as at the load
            throw new OperationCanceledException("The ad's show was canceled.", ex, cancellationToken);
        }
        catch (Exception ex) {
            throw new ShowAdException("Could not show any ad.", ex) { AdNetworkName = adProviderItem.Name };
        }
        finally {
            _loadedAdProviderItem = null;
        }
    }
}