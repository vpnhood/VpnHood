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
// comes in time, as from a service that died in its teardown; a revoke the end brings after that still stands
// (revokedAfterEnd). The app calls it under its state's lock, and so does the look it asks for once that wait is over
// (lookAgain).
internal sealed class SessionEndWatcher(
    Action connectionEnded,
    Action tunnelTaken,
    Action<ApiError?> sessionEnded,
    Action<ConnectionInfo> revokedAfterEnd,
    Action lookAgain)
{
    private PendingEnd? _pendingEnd;
    private PendingEnd? _lateEnd; // told by its Disconnecting once the wait was over, its end still to come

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
            _lateEnd = null;
            _ = LookAfterTimeout(pendingEnd, CancellationToken.None);
            return;
        }

        sessionEnded(error);
    }

    // A connect has begun, a person's, which ends a revoke, or always on's own, which then goes on: the ends of sessions
    // before it, one still to come or a late one, are no longer this app's to tell, the kill switch's handover among
    // them. Called as the connect is let in, under the app's state lock
    public void ConnectBegun()
    {
        _pendingEnd = null;
        _lateEnd = null;
    }

    // At each look at the state, the app's error as it stands: the end it waits for, once the service has left its
    // Disconnecting or the wait is over. The end's own word where it is that session's end, a revoke in it first,
    // which also hands the block over where the Disconnecting did not; a new session's word meanwhile, the end
    // unseen, or no end in time, leaves the Disconnecting's. The manager's own end, as for a service it could not
    // reach, has no time and is no session's word.
    public void CheckPendingEnd(ConnectionInfo connectionInfo, ApiError? appError)
    {
        CheckLateEnd(connectionInfo);
        if (_pendingEnd is not { } pendingEnd)
            return;

        if (connectionInfo.ClientState is ClientState.Disconnecting && !pendingEnd.IsTimedOut)
            return;

        _pendingEnd = null;
        var isEnd = IsEndOf(pendingEnd, connectionInfo);
        if (!isEnd && !IsOtherSessionsWord(pendingEnd, connectionInfo))
            _lateEnd = pendingEnd;

        var endError = isEnd ? connectionInfo.Error : null;
        if (endError?.Is<VpnServiceRevokedException>() == true) {
            if (!pendingEnd.IsTunnelHandedOver)
                tunnelTaken();

            sessionEnded(endError);
            return;
        }

        sessionEnded(appError ?? endError ?? pendingEnd.Error);
    }

    // The end of a session told with no end of its own, its wait over or the manager's own word in its place, as one
    // held long in its teardown: a revoke in it still hands the block over and stands for always on, whose next try
    // would take the tunnel back. Until the session's end, a newer session's word, or a connect. The manager's own
    // words, which carry no time, tell nothing of the session
    private void CheckLateEnd(ConnectionInfo connectionInfo)
    {
        if (_lateEnd is not { } lateEnd || connectionInfo.CreatedTime is null ||
            connectionInfo.ClientState is ClientState.Disconnecting &&
            connectionInfo.SessionInfo?.SessionId == lateEnd.SessionId)
            return;

        _lateEnd = null;
        if (!IsEndOf(lateEnd, connectionInfo) || connectionInfo.Error?.Is<VpnServiceRevokedException>() != true)
            return;

        if (!lateEnd.IsTunnelHandedOver)
            tunnelTaken();

        revokedAfterEnd(connectionInfo);
    }

    // the service's own word of that session's end
    private static bool IsEndOf(PendingEnd pendingEnd, ConnectionInfo connectionInfo)
    {
        return connectionInfo is { ClientState: ClientState.None or ClientState.Disposed, CreatedTime: not null } &&
               connectionInfo.SessionInfo?.SessionId == pendingEnd.SessionId;
    }

    // the service's own word of another session, a newer connect's
    private static bool IsOtherSessionsWord(PendingEnd pendingEnd, ConnectionInfo connectionInfo)
    {
        return connectionInfo.CreatedTime != null && connectionInfo.SessionInfo?.SessionId != pendingEnd.SessionId;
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
