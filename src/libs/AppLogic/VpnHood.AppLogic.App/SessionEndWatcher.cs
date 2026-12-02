using VpnHood.AppLogic.Api.App;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App;

// Tells when a session ended and why: the kill switch as soon as the app shows no connection, and always on once the
// reason is known. The VPN service's Disconnecting shows no connection, but its end is still to come, with what only
// the end may carry: a reason, a revoke. Always on hears of the session then, or by the Disconnecting where no end
// comes in time, as from a service that died in its teardown. The app calls it under its state's lock, and so does
// the look it asks for once that wait is over (lookAgain).
internal sealed class SessionEndWatcher(
    Action connectionEnded,
    Action tunnelTaken,
    Action<ApiError?> sessionEnded,
    Action lookAgain)
{
    private PendingEnd? _pendingEnd;

    // how long it waits for the service's end after its Disconnecting; a test shortens it
    public TimeSpan EndTimeout { get; set; } = TimeSpan.FromSeconds(10);

    // The app's state changed (lastState null: its first). At None, the kill switch hears of it, and always on of the
    // session it ended, if one showed. A revoke the service's word carries comes first, an error of the app's own
    // only after it; not one older than a person's connect, which ended that revoke, as a connect that failed before
    // the service left it.
    public void StateChanged(AppConnectionState state, AppConnectionState? lastState, ConnectionInfo connectionInfo,
        ApiError? appError, DateTime? revokeClearedTime)
    {
        if (state != AppConnectionState.None)
            return;

        var isSessionEnd = lastState is not null;
        var isServiceRevoke = connectionInfo.Error?.Is<VpnServiceRevokedException>() == true &&
                              !(connectionInfo.CreatedTime < revokeClearedTime);
        var error = isServiceRevoke ? connectionInfo.Error : appError ?? connectionInfo.Error;
        var isRevoke = isSessionEnd && error?.Is<VpnServiceRevokedException>() == true;

        // the kill switch's block: handed over where another app took the tunnel, else as the OS has it
        if (isRevoke)
            tunnelTaken();
        else
            connectionEnded();

        if (!isSessionEnd)
            return;

        if (connectionInfo.ClientState is ClientState.Disconnecting) {
            var pendingEnd = new PendingEnd {
                Error = error,
                IsTunnelHandedOver = isRevoke,
                SessionId = connectionInfo.SessionInfo?.SessionId
            };
            _pendingEnd = pendingEnd;
            _ = LookAfterTimeout(pendingEnd, CancellationToken.None);
            return;
        }

        sessionEnded(error);
    }

    // At each look at the state, the app's error as it stands: the end it waits for, once the service has left its
    // Disconnecting or the wait is over. The end's own word where it is that session's end, a revoke in it first,
    // which also hands the block over where the Disconnecting did not; a new session's word meanwhile, the end
    // unseen, or no end in time, leaves the Disconnecting's.
    public void CheckPendingEnd(ConnectionInfo connectionInfo, ApiError? appError)
    {
        if (_pendingEnd is not { } pendingEnd)
            return;

        if (connectionInfo.ClientState is ClientState.Disconnecting && !pendingEnd.IsTimedOut)
            return;

        _pendingEnd = null;
        var isEnd = connectionInfo.ClientState is ClientState.None or ClientState.Disposed &&
                    (connectionInfo.SessionInfo?.SessionId is not { } sessionId || sessionId == pendingEnd.SessionId);
        var endError = isEnd ? connectionInfo.Error : null;
        if (endError?.Is<VpnServiceRevokedException>() == true) {
            if (!pendingEnd.IsTunnelHandedOver)
                tunnelTaken();

            sessionEnded(endError);
            return;
        }

        sessionEnded(appError ?? endError ?? pendingEnd.Error);
    }

    // No change of the state comes where the service died in its teardown, so the app looks again once the wait is
    // over; under its lock, which that look takes, an end settled meanwhile is gone
    private async Task LookAfterTimeout(PendingEnd pendingEnd, CancellationToken cancellationToken)
    {
        await Task.Delay(EndTimeout, cancellationToken).Vhc();
        pendingEnd.IsTimedOut = true;
        lookAgain();
    }

    // a session the app took for ended at the service's Disconnecting, whose end is still to come
    private sealed class PendingEnd
    {
        public required ApiError? Error { get; init; } // the Disconnecting's
        public required bool IsTunnelHandedOver { get; init; }
        public required string? SessionId { get; init; }
        public bool IsTimedOut { get; set; } // read under the app's lock
    }
}
