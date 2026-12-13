using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App;

// Which ad show may run: one at a time, reserved before anything changes the session's wait for the ad, and only for
// the session of the moment; another session's automatic show has its turn at the end of the one under way; a
// disconnect ends every show begun before it, an extension's as a connect's; and a post delay is its show's session's
internal sealed class AppAdShowAdmission(VpnServiceManager vpnServiceManager)
{
    private readonly Lock _lock = new();
    private AppAdShow? _show; // the show under way
    private AppAdShow? _postDelayShow; // the show in its post delay

    // a disconnect's end of every show begun before it, an extension's as a connect's
    private CancellationTokenSource _showsCts = new();

    // The post delay of a show of the session of the moment: another session's, as one the service made during it,
    // leaves that session's own wait for an ad to read as one
    public bool IsWaitingForPostDelay {
        get {
            lock (_lock)
                return _postDelayShow is { } show && IsShowSession(show);
        }
    }

    // An automatic show's turn, decided under the lock before the show is reserved: only for the session of the
    // moment, as an obsolete one that took the turn would leave the current one's wait with no show; none where a show
    // of the same session has its wait already; and at the end of another session's show, where nothing would ask for
    // this one again, the session's repeated state no new notice. A disconnect meanwhile ends the wait, its session
    // going too, and one between the earlier show's end and this turn ends it here: the service may still tell that
    // session until the disconnect's stop. Null where it shows nothing
    public async Task<AppAdShow?> AdmitAutomatic(SessionInfo sessionInfo, CancellationToken cancellationToken)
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

    // an extension's turn: the person's ask, refused at once where a show is under way
    public AppAdShow BeginExtension(SessionInfo sessionInfo, CancellationToken cancellationToken)
    {
        lock (_lock) {
            if (_show != null)
                throw new InvalidOperationException("An ad is already being shown.");

            _show = new AppAdShow(sessionInfo,
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _showsCts.Token));

            return _show;
        }
    }

    // the show's post delay, during which the app shows its session's connection as made
    public void BeginPostDelay(AppAdShow show)
    {
        lock (_lock)
            _postDelayShow = show;
    }

    // the show's end, which frees the turn and gives a waiting session's show its own
    public void End(AppAdShow show)
    {
        lock (_lock) {
            if (_postDelayShow == show)
                _postDelayShow = null;

            _show = null;
        }

        show.Dispose();
    }

    // A disconnect's end of the show under way, an extension's as a connect's, and of a connect's ad waiting for its
    // turn: none of them is the next session's
    public async Task EndAll()
    {
        var endedCts = ReplaceShowsCts();
        await endedCts.TryCancelAsync().Vhc();
        endedCts.Dispose();
    }

    // A show's word reaches only the session it began on: after a disconnect and another connect, or a session the
    // service made again, an old show's result, failure or cleanup would end or reward the new session's wait
    public bool IsShowSession(AppAdShow show)
    {
        return show.IsOf(vpnServiceManager.ConnectionInfo.SessionInfo);
    }

    // whether the session is still the service's, as an ad's failure ends only its own session's connection
    public bool IsCurrentSession(SessionInfo sessionInfo)
    {
        return AppAdShow.IsSameSession(sessionInfo, vpnServiceManager.ConnectionInfo.SessionInfo);
    }

    // the token of the disconnects' turn of the moment, which the next disconnect ends
    private CancellationToken ShowsToken {
        get {
            lock (_lock)
                return _showsCts.Token;
        }
    }

    // Under the lock: the show reserved for the session, or another session's show under way, whose end gives it its
    // turn; null where it shows nothing. Throws OperationCanceledException where a disconnect has come since the
    // disconnects' turn it was first admitted in
    private AppAdShow? TakeAutomaticTurn(SessionInfo sessionInfo, CancellationToken admittedShowsToken,
        CancellationToken cancellationToken)
    {
        lock (_lock) {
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

    private CancellationTokenSource ReplaceShowsCts()
    {
        lock (_lock) {
            var endedCts = _showsCts;
            _showsCts = new CancellationTokenSource();
            return endedCts;
        }
    }
}
