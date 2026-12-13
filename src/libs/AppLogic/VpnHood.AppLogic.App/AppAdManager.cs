using System.Net;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.App;

internal class AppAdManager(
    AppAdService adService,
    VpnServiceManager vpnServiceManager,
    IDeviceUiProvider uiProvider,
    TimeSpan extendByRewardedAdThreshold,
    TimeSpan showAdPostDelay,
    bool isPreloadAdEnabled,
    bool rejectAdBlocker,
    string[]? allowedPrivateDnsProviders,
    IAdConsentProvider? consentProvider)
{
    private readonly Lock _showLock = new();
    private AppAdShow? _show; // one show at a time, reserved before anything changes the session's wait for the ad
    private AppAdShow? _postDelayShow; // the show in its post delay, under the show lock

    // A disconnect's end of every show begun before it, an extension's as a connect's: under the show lock
    private CancellationTokenSource _showsCts = new();

    public AppAdService AdService => adService;

    // The post delay of a show of the session of the moment: another session's, as one the service made during it,
    // leaves that session's own wait for an ad to read as one
    public bool IsWaitingForPostDelay {
        get {
            lock (_showLock)
                return _postDelayShow is { } show && IsShowSession(show);
        }
    }

    public bool IsAdSupported => adService.CanShowInterstitial || adService.CanShowRewarded;
    public bool IsAdPrivacyOptionsRequired => consentProvider?.IsPrivacyOptionsRequired == true;

    // The next connect's interstitial, where the head preloads. A preload never brings the ad network's
    // consent form, which would open over the page the app starts on - at a first start, the first-run
    // page: where a form is due, the first ad the person waits for asks.
    public async Task PreloadAd(IUiContext uiContext, CancellationToken cancellationToken)
    {
        // The ad network's word on its consent, at each window, preload or not: the way back to the person's answer,
        // which the settings offer only where the network requires it, reads unknown until the run's first word, which
        // came only with the first ad
        var canRequestAds = consentProvider == null ||
                            await consentProvider.CanRequestAds(uiContext, cancellationToken).Vhc();
        if (!isPreloadAdEnabled)
            return;

        if (!canRequestAds) {
            VhLogger.Instance.LogInformation("No ad is preloaded before the person answers the ad consent form.");
            return;
        }

        await adService.LoadInterstitialAd(uiContext, cancellationToken).Vhc();
    }

    // the ad network's consent form again, for the person to change their answer
    public Task ShowAdPrivacyOptions(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (consentProvider == null)
            throw new InvalidOperationException("This app has no ad consent to change.");

        if (uiContext == null)
            throw new UiContextNotAvailableException();

        return consentProvider.ShowPrivacyOptions(uiContext, cancellationToken);
    }

    // Shows the ad the session waits for, on its route, and again on each route the session moves to after a failed try
    // (AdRoute): the session owns their order and decides what a failure means, a stop ending a connect at once.
    // Returns the failure, which the session has been told, or null where an ad showed, or where a show under way for
    // the session, as an extension's, has its wait, or where the session is no longer the service's or its wait ended
    // before its turn came. A show under way for another session, an earlier one or one the service replaced, gives
    // this one its turn at its end. Throws what the session was not told: no window (uiContext null, where none is
    // open), so the session keeps waiting for one, or a result that never reached it, which the app's caller ends the
    // connection for; and OperationCanceledException where a disconnect, or its session's end, ended the show
    public async Task<Exception?> ShowAd(IUiContext? uiContext, SessionInfo sessionInfo,
        CancellationToken cancellationToken)
    {
        if (sessionInfo.AdRequirement == AdRequirement.None)
            return null;

        if (await AdmitAutomaticShow(sessionInfo, cancellationToken).Vhc() is not { } show)
            return null;

        return await RunShow(uiContext, show, sessionInfo.AdRequirement, isExtension: false).Vhc();
    }

    // An automatic show's turn, decided under the reservation lock before the show is reserved: only for the session of
    // the moment, as an obsolete one that took the turn would leave the current one's wait with no show; none where a
    // show of the same session has its wait already; and at the end of another session's show, where nothing would ask
    // for this one again, the session's repeated state no new notice. A disconnect meanwhile ends the wait, its session
    // going too, and one between the earlier show's end and this turn ends it here: the service may still tell that
    // session until the disconnect's stop. Null where it shows nothing
    private async Task<AppAdShow?> AdmitAutomaticShow(SessionInfo sessionInfo, CancellationToken cancellationToken)
    {
        var admittedShowsToken = ShowsToken;
        while (true) {
            var show = TakeAutomaticTurn(sessionInfo, admittedShowsToken, cancellationToken);
            if (show == null || show.IsOf(sessionInfo))
                return show;

            // another session's show under way, at whose end this one has its turn
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, admittedShowsToken);
            await show.Completion.WaitAsync(waitCts.Token).Vhc();
        }
    }

    // the token of the disconnects' turn of the moment, which the next disconnect ends
    private CancellationToken ShowsToken {
        get {
            lock (_showLock)
                return _showsCts.Token;
        }
    }

    // Under the reservation lock: the show reserved for the session, or another session's show under way, whose end
    // gives it its turn; null where it shows nothing. Throws OperationCanceledException where a disconnect has come
    // since the disconnects' turn it was first admitted in
    private AppAdShow? TakeAutomaticTurn(SessionInfo sessionInfo, CancellationToken admittedShowsToken,
        CancellationToken cancellationToken)
    {
        lock (_showLock) {
            if (_showsCts.Token != admittedShowsToken)
                throw new OperationCanceledException("A disconnect ended the ad's wait for its turn.",
                    admittedShowsToken);

            if (!IsCurrentSession(sessionInfo)) {
                VhLogger.Instance.LogDebug("The ad's session is no longer the service's, so no ad is shown.");
                return null;
            }

            if (_show == null) {
                _show = new AppAdShow(sessionInfo,
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _showsCts.Token));

                return _show;
            }

            return _show.IsOf(sessionInfo) ? null : _show;
        }
    }

    // One show at a time, reserved before anything changes the session's wait: two that both passed a look would show
    // two ads, and the second's end would stop the first's wait. isExtension: an ad that extends the session, whose
    // wait nothing else ends
    private async Task<Exception?> RunShow(IUiContext? uiContext, AppAdShow show, AdRequirement adRequirement,
        bool isExtension)
    {
        try {
            return await ShowReserved(uiContext, show, adRequirement, isExtension, show.Token).Vhc();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && show.Token.IsCancellationRequested) {
            // what failed as a disconnect or its session's end ended the show is no failure of the ad's to act on
            throw new OperationCanceledException("The ad's show ended with its session.", ex, show.Token);
        }
        finally {
            EndShow(show);
        }
    }

    // an extension's turn: the person's ask, refused at once where a show is under way
    private AppAdShow BeginExtensionShow(SessionInfo sessionInfo, CancellationToken cancellationToken)
    {
        lock (_showLock) {
            if (_show != null)
                throw new InvalidOperationException("An ad is already being shown.");

            _show = new AppAdShow(sessionInfo,
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _showsCts.Token));

            return _show;
        }
    }

    private void EndShow(AppAdShow show)
    {
        lock (_showLock) {
            if (_postDelayShow == show)
                _postDelayShow = null;

            _show = null;
        }

        show.Dispose();
    }

    // A disconnect's end of the show under way, an extension's as a connect's, and of a connect's ad waiting for its
    // turn: none of them is the next session's
    public async Task EndShows()
    {
        var endedCts = ReplaceShowsCts();
        await endedCts.TryCancelAsync().Vhc();
        endedCts.Dispose();
    }

    private CancellationTokenSource ReplaceShowsCts()
    {
        lock (_showLock) {
            var endedCts = _showsCts;
            _showsCts = new CancellationTokenSource();
            return endedCts;
        }
    }

    // A show's word reaches only the session it began on: after a disconnect and another connect, or a session the
    // service made again, an old show's result, failure or cleanup would end or reward the new session's wait
    private bool IsShowSession(AppAdShow show)
    {
        return show.IsOf(vpnServiceManager.ConnectionInfo.SessionInfo);
    }

    // whether the session is still the service's, as an ad's failure ends only its own session's connection
    public bool IsCurrentSession(SessionInfo sessionInfo)
    {
        return AppAdShow.IsSameSession(sessionInfo, vpnServiceManager.ConnectionInfo.SessionInfo);
    }

    // a show that finds its session gone ends as at a disconnect, telling nothing
    private void VerifyShowSession(AppAdShow show)
    {
        VerifyShowSession(show, vpnServiceManager.ConnectionInfo);
    }

    // the same, by a word the show has read already, so what it goes on with is its own session's
    private static void VerifyShowSession(AppAdShow show, ConnectionInfo connectionInfo)
    {
        if (show.IsOf(connectionInfo.SessionInfo))
            return;

        show.Cancel();
        show.Token.ThrowIfCancellationRequested();
    }

    private async Task<Exception?> ShowReserved(IUiContext? uiContext, AppAdShow show, AdRequirement adRequirement,
        bool isExtension, CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogDebug("Showing ad. Session: {SessionId}, AdRequirement: {AdRequirement}", show.SessionId,
            adRequirement);

        // An automatic show answers its session's wait, which may have ended while the show waited for its turn: it
        // then shows nothing, as a wait of its own would put the session's traffic around the tunnel for no one's ad
        VerifyShowSession(show);
        if (!isExtension && vpnServiceManager.ConnectionInfo.ClientState is not ClientState.WaitingForAd) {
            VhLogger.Instance.LogDebug("The session's wait for the ad has ended, so no ad is shown.");
            return null;
        }

        // A build that shows no ads says so before it asks for a window: the desktop service never has
        // one, and "the window was not open" would send the person after the wrong cause. Only an extension starts a
        // wait; an automatic show answers the wait that is there
        if (!IsAdSupported) {
            var notSupportedException = new AdException("This app does not support servers that require ads.");
            if (isExtension)
                await SetWaitForAd(show, cancellationToken).Vhc();

            VerifyShowSession(show);
            await vpnServiceManager.SetAdFailed(show.LocalSessionId, notSupportedException, tryNextRoute: false,
                cancellationToken).Vhc();

            return notSupportedException;
        }

        // let's throw an exception if context is not set
        if (uiContext == null)
            throw new ShowAdNoUiException();

        try {
            if (isExtension)
                await SetWaitForAd(show, cancellationToken).Vhc();

            return await ShowOnRoutes(uiContext, show, adRequirement, cancellationToken).Vhc();
        }
        catch (Exception ex) when (isExtension) {
            // No window comes back for it, and its wait would keep the session's new traffic around the tunnel. Its
            // request among them: the service starts the wait whether or not its answer comes back
            await TryStopWait(show, ex).Vhc();
            throw;
        }
    }

    // The session moves to its next route as it takes a failure, so the answer to the failure shows the route to try
    // next; one it has not reached, as the routes after the VPN starts, comes with a state change of its own. A session
    // still on the route the try failed on never got the result, as one lost between the two processes
    // Each word it reads must be its own session's: a session the service made since, waiting on another route, would
    // otherwise get another ad shown with this one's session, and wait behind it
    private async Task<Exception?> ShowOnRoutes(IUiContext uiContext, AppAdShow show, AdRequirement adRequirement,
        CancellationToken cancellationToken)
    {
        var connectionInfo = vpnServiceManager.ConnectionInfo;
        VerifyShowSession(show, connectionInfo);
        if (connectionInfo.SessionStatus is not { AdRoute: { } route } sessionStatus)
            throw new InvalidOperationException("The session waits for no ad.");

        var isLastRoute = IsLastRoute(route, sessionStatus.IsLastAdRoute, adRequirement);
        Exception? failure = null;
        while (true) {
            failure = await TryShowOnRoute(uiContext, show, adRequirement, route, isLastRoute, failure,
                cancellationToken).Vhc();

            if (failure == null)
                return null;

            var nextInfo = vpnServiceManager.ConnectionInfo;
            VerifyShowSession(show, nextInfo);
            if (nextInfo is not {
                    ClientState: ClientState.WaitingForAd, SessionStatus: { AdRoute: { } nextRoute } nextStatus
                })
                return failure;

            if (nextRoute == route)
                ExceptionDispatchInfo.Throw(failure);

            route = nextRoute;
            isLastRoute = IsLastRoute(route, nextStatus.IsLastAdRoute, adRequirement);
        }
    }

    // The app's own rule decides each try, beside the session's routes: a session made from options an older build
    // saved, as an always-on start's, may offer a route through the tunnel the app no longer fills, and it then shows
    // its ad as a fresh session would. A Passthrough try that only such a route follows is the last, so the internal
    // ad has its turn there
    private bool IsLastRoute(AdRoute route, bool isLastAdRoute, AdRequirement adRequirement)
    {
        return isLastAdRoute || route == AdRoute.Passthrough && !CanFillOverVpn(adRequirement);
    }

    private bool CanFillOverVpn(AdRequirement adRequirement)
    {
        return adRequirement == AdRequirement.Rewarded
            ? adService.CanShowRewardedOverVpn
            : adService.CanShowInterstitialOverVpn;
    }

    // One try: null where the ad showed and the session took it; else the ad's failure, which the session has been
    // told, or the session's refusal of an ad that showed, as a rewarded ad's server refused, which it knows already
    // priorFailure: the failure of the route tried before it, in the same show, or null
    private async Task<Exception?> TryShowOnRoute(IUiContext uiContext, AppAdShow show,
        AdRequirement adRequirement, AdRoute route, bool isLastRoute, Exception? priorFailure,
        CancellationToken cancellationToken)
    {
        // A route through the tunnel the app does not fill fails at once, before a consent form or a load: the session
        // takes it as any route that showed nothing, so a flexible connect goes on and a rewarded one fails. With the
        // failure of the route tried before it, which is the ad's own, as a network's that does not load
        if (route == AdRoute.OverVpn && !CanFillOverVpn(adRequirement)) {
            var unfilledException = priorFailure ??
                                    new AdException("This app has no ad network that shows this ad through the VPN.");

            VerifyShowSession(show);
            await vpnServiceManager.SetAdFailed(show.LocalSessionId, unfilledException, tryNextRoute: true,
                cancellationToken).Vhc();

            return unfilledException;
        }

        try {
            var adResult = await ShowOnRoute(uiContext, show, adRequirement, route, isLastRoute, cancellationToken)
                .Vhc();

            return await TryReportShown(show, adResult, adRequirement, cancellationToken).Vhc();
        }
        catch (ShowAdNoUiException) {
            // the session keeps waiting, for a window to show it in
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the caller's cancel, as a disconnect's: no failure of the ad's to tell the session
            throw;
        }
        catch (Exception ex) {
            // An ad blocker the app refuses fails every route: a stop, which ends a connect too. Not for an ad the
            // person watched and closed before its reward, which no blocker kept away
            var adBlockerException = ex is RewardNotEarnedException ? null : GetAdBlockerException();
            VerifyShowSession(show);
            if (adBlockerException != null) {
                await vpnServiceManager.SetAdFailed(show.LocalSessionId, adBlockerException, tryNextRoute: false,
                    cancellationToken).Vhc();

                return adBlockerException;
            }

            // a rewarded ad the person closed before its reward ends the wait: another route would show them another
            VhLogger.Instance.LogDebug(ex, "Could not show an ad on its route. Route: {Route}", route);
            await vpnServiceManager.SetAdFailed(show.LocalSessionId, ex,
                tryNextRoute: ex is not RewardNotEarnedException, cancellationToken).Vhc();

            return ex;
        }
    }

    // The ad from the networks the route takes, or on the session's last route the app's own where none showed, and its
    // post delay, during which the app shows the connection as made while the session still routes for the ad
    // (IsWaitingForPostDelay), the show's own session's alone
    private async Task<AdResult> ShowOnRoute(IUiContext uiContext, AppAdShow show, AdRequirement adRequirement,
        AdRoute route, bool isLastRoute, CancellationToken cancellationToken)
    {
        var sessionId = show.SessionId;
        // the ad network's consent form first, where one is due: the person reads it for as long as
        // they need, as the ad's timed load starts only after it
        if (consentProvider != null)
            await consentProvider.GatherConsent(uiContext, cancellationToken).Vhc();

        var adResult = adRequirement switch {
            AdRequirement.Flexible when adService.CanShowInterstitial => isLastRoute
                ? await adService.ShowInterstitialOrInternal(uiContext, sessionId, route, cancellationToken).Vhc()
                : await adService.ShowInterstitial(uiContext, sessionId, route, cancellationToken).Vhc(),
            AdRequirement.Rewarded when adService.CanShowRewarded => isLastRoute
                ? await adService.ShowRewardedOrInternal(uiContext, sessionId, route, cancellationToken).Vhc()
                : await adService.ShowRewarded(uiContext, sessionId, route, cancellationToken).Vhc(),
            _ => throw new AdException("The requested ad is not supported in this app.")
        };

        VhLogger.Instance.LogDebug("Successfully loaded ad. AdResult: {NetworkName}, Route: {Route}",
            adResult.NetworkName, route);

        // wait for ad post delay
        var ignoreTimeSpan = TimeSpan.FromSeconds(3);
        var delay1 = showAdPostDelay.Subtract(ignoreTimeSpan);
        if (delay1 < TimeSpan.Zero) delay1 = TimeSpan.Zero;
        await Task.Delay(delay1, cancellationToken).Vhc();

        lock (_showLock)
            _postDelayShow = show;

        await Task.Delay(showAdPostDelay - delay1, cancellationToken).Vhc();
        return adResult;
    }

    // The session's answer to an ad that showed. A refusal ended its wait already, so it is returned and never told
    // again: a failure told later could end the session's next wait
    private async Task<Exception?> TryReportShown(AppAdShow show, AdResult adResult, AdRequirement adRequirement,
        CancellationToken cancellationToken)
    {
        try {
            VerifyShowSession(show);
            await vpnServiceManager.SetAdOk(show.LocalSessionId, adResult,
                isRewarded: adRequirement == AdRequirement.Rewarded,
                cancellationToken).Vhc();

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw; // the caller's cancel, no refusal of the session's
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "The session refused an ad that showed.");
            return ex;
        }
    }

    public bool CanExtendByRewardedAd {
        get {
            var connectionInfo = vpnServiceManager.ConnectionInfo;

            return
                connectionInfo.SessionStatus is { CanExtendByRewardedAd: true } &&
                connectionInfo.SessionStatus.SessionExpirationTime >
                FastDateTime.UtcNow + extendByRewardedAdThreshold &&
                AdService.CanShowRewardedInRegion;
        }
    }

    public async Task ExtendByRewardedAd(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // save variable to prevent null reference exception
        var connectionInfo = vpnServiceManager.ConnectionInfo;

        if (!AdService.CanShowRewarded)
            throw new InvalidOperationException("Rewarded ad is not supported in this app.");

        if (connectionInfo.SessionInfo == null || connectionInfo is not { ClientState: ClientState.Connected })
            throw new InvalidOperationException("Could not show ad. The VPN is not connected.");

        if (!CanExtendByRewardedAd)
            throw new InvalidOperationException("Could not extend this session by a rewarded ad at this time.");

        var show = BeginExtensionShow(connectionInfo.SessionInfo, cancellationToken);
        var failure = await RunShow(uiContext, show, AdRequirement.Rewarded, isExtension: true).Vhc();

        if (failure != null)
            ExceptionDispatchInfo.Throw(failure);
    }

    // the core takes an ad's failure only while it waits for one; sent outside that, it is lost
    private async Task SetWaitForAd(AppAdShow show, CancellationToken cancellationToken)
    {
        VerifyShowSession(show);
        if (vpnServiceManager.ConnectionInfo.ClientState is not ClientState.WaitingForAd)
            await vpnServiceManager.SetWaitForAd(show.LocalSessionId, cancellationToken).Vhc();
    }

    // A stop for the session's wait, its own failure told; a failed request, as the one before it may have, leaves only
    // a log. A deadline of its own, as the caller's token may be canceled already: 30 seconds ends only a request the
    // service never answers, which has no limit of its own. Only the show's own session's: a newer one's wait is not
    // this show's to end
    private async Task TryStopWait(AppAdShow show, Exception ex)
    {
        if (!IsShowSession(show)) {
            VhLogger.Instance.LogDebug("The ad's session has ended, and its wait with it.");
            return;
        }

        try {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await vpnServiceManager.SetAdFailed(show.LocalSessionId, ex, tryNextRoute: false, timeoutCts.Token).Vhc();
        }
        catch (Exception stopException) {
            VhLogger.Instance.LogWarning(stopException, "Could not end the session's wait for the ad.");
        }
    }

    // the failed ad's cause where the app refuses it: a private DNS that may block ads, or null
    private AdBlockerException? GetAdBlockerException()
    {
        if (!rejectAdBlocker || !IsUnallowedPrivateDns())
            return null;

        return new AdBlockerException("Private DNS is not supported in free version.") {
            IsPrivateDns = true
        };
    }

    private bool IsUnallowedPrivateDns()
    {
        // check if private DNS is active and is in allowed list.
        // A null provider means the opportunistic mode, which is the platform default and just upgrades the
        // network's own resolver to DoT; it can not be an ad blocker, so only a chosen provider is checked.
        var privateDns = uiProvider.GetPrivateDns();
        return privateDns is { IsActive: true, Provider: not null } &&
               allowedPrivateDnsProviders != null &&
               !allowedPrivateDnsProviders.Contains(privateDns.Provider, StringComparer.OrdinalIgnoreCase);
    }

    // ReSharper disable once UnusedMember.Local
    private async Task<bool> IsAdBlockerByCheckDnsRequest(Exception ex, CancellationToken cancellationToken)
    {
        // make sure we have the latest state
        await vpnServiceManager.RefreshState(cancellationToken).Vhc();
        var connectionInfo = vpnServiceManager.ConnectionInfo;

        // ignore ad blocker if secure DNS (DoT/DoQ) is not detected or if the adapter is not started yet.
        // We don't count network and default dns as ad blocker because they can be set by network admin
        // WaitingForAdEx means adapter is started and network DNS is set to VPN DNS servers.
        if (connectionInfo.SessionStatus is null ||
            !connectionInfo.SessionStatus.IsAdapterStarted ||
            !connectionInfo.SessionStatus.IsSecureDnsDetected)
            return false;

        // we just check if the exception is LoadAdException
        if (ex is not LoadAdException)
            return false;

        // NoFill usually means the network simply had no inventory.
        // Because secure DNS is detected, we double-check via DNS to rule out blocking.
        if (ex is NoFillAdException)
            return await CheckAdBlockerByDnsQuery(cancellationToken).Vhc();

        // secure DNS is detected and exception is LoadAdException so we can assume that ad blocker exists
        return true;
    }

    private static async Task<bool> CheckAdBlockerByDnsQuery(CancellationToken cancellationToken)
    {
        const string adDomain = "googleads.g.doubleclick.net";

        // check google dns
        try {
            var hostEntry =
                await DnsUtils.GetHostEntry(
                    adDomain,
                    new IPEndPoint(IPAddressUtil.GoogleDnsServers.First(), 53),
                    TimeSpan.FromSeconds(4), cancellationToken).Vhc();

            // it shouldn't occured usually, as we expect it pass through VPN
            if (hostEntry.AddressList.Any(x => x.Equals(IPAddress.Any) || x.Equals(IPAddress.IPv6Any)))
                return true; // definitely ad blocker
        }
        catch (Exception) {
            return false; // unknown state
        }

        // check default dns
        try {
            var hostEntry = await Dns.GetHostEntryAsync(adDomain, cancellationToken).Vhc();
            return hostEntry.AddressList
                .Any(x => x.Equals(IPAddress.Any) || x.Equals(IPAddress.IPv6Any)); // definitely ad blocker
        }
        catch {
            return true; // perhaps ad blocker, because we couldn't resolve the domain with UDP
        }
    }
}