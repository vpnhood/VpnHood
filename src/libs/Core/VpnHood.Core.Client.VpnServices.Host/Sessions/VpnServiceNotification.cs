using VpnHood.Core.Client.VpnServices.Abstractions;

namespace VpnHood.Core.Client.VpnServices.Host.Sessions;

// The service's notification, one platform call at a time. A session's state is shown only while the session is
// current and has not asked for the notification's stop: a late one would put the notification back up, or show a
// newer connect the old session's state. The state is made under the lock, so of two shows the one made later is
// shown last.
internal class VpnServiceNotification(
    IVpnServiceHandler vpnServiceHandler,
    VpnServiceContext context,
    VpnServiceConnectState connectState)
{
    private readonly Lock _lock = new();
    private int _stoppedSessionId; // the last session that asked for the stop, whether or not the platform's worked

    // The client's state as it is when the lock is taken; nothing where the client is no longer the host's, or ended
    // for the service's own reconnect, an end the app does not see
    public void ShowClientState(VpnHoodClient client, int sessionId, CancellationToken cancellationToken)
    {
        lock (_lock) {
            if (!CanShow(sessionId) || connectState.Client != client || connectState.IsReconnectEnd(client))
                return;

            vpnServiceHandler.ShowNotification(
                ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId)),
                cancellationToken);
        }
    }

    // the session's last word, before it has a client
    public void ShowSessionState(int sessionId, CancellationToken cancellationToken)
    {
        lock (_lock) {
            if (!CanShow(sessionId))
                return;

            vpnServiceHandler.ShowNotification(context.ConnectionInfo, cancellationToken);
        }
    }

    // stops the notification for a session's end, unless a newer connect has begun, whose notification it now is
    public void Stop(int sessionId)
    {
        lock (_lock) {
            if (sessionId != context.SessionId)
                return;

            _stoppedSessionId = Math.Max(_stoppedSessionId, sessionId);
            vpnServiceHandler.StopNotification();
        }
    }

    // under the lock
    private bool CanShow(int sessionId)
    {
        return sessionId == context.SessionId && sessionId > _stoppedSessionId;
    }
}
