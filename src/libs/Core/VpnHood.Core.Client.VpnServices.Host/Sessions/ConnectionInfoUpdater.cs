using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Client.VpnServices.Host.Sessions;

// Writes the state of the host's client for the app to read, at each change and for each answer. A stop's reason, a
// revoke's say, replaces the client's own error in every state built here, as this write and the stop's own may land in
// either order. The live states and the end are made under the write's lock, so the reason is the one that stands as
// the state is written, and a state made earlier is never written after a newer one. Nothing is written for a client
// the host no longer follows, nor for an end that the service's own reconnect follows.
internal class ConnectionInfoUpdater(
    VpnServiceContext context,
    VpnServiceConnectState connectState,
    VpnServiceKillSwitch killSwitch)
{
    // well within the app's 5 s for an answer (VpnServiceManager.StatusAnswerTimeout)
    private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(2);
    private readonly Lock _answerLock = new();
    private Task _answerUpdate = Task.CompletedTask; // the answers' update under way
    private int _answerUpdateSessionId; // the session it is for: a newer one's answers make their own

    // for tests: the answers' last update, which goes on after an answer that stopped waiting for it
    internal Task AnswerUpdate {
        get {
            lock (_answerLock)
                return _answerUpdate;
        }
    }

    // the client's state as it is now
    public Task Update(VpnHoodClient client, CancellationToken cancellationToken)
    {
        return Update(client, isAnswer: false, cancellationToken);
    }

    // The state an answer to the app carries: the client's, where there is one, or else the session's end again, where
    // its write failed. Waited for AnswerWait at most, then the current state in memory: the proxies' save, the status
    // file's lock or the proxies' status may stall, and the app takes a service whose answers do not come for ended.
    // The update runs off the answer's thread, as some of its waits are not async, and goes on, so no write is cut
    // short; answers of its session that come while it lasts wait for it too, not for one more each
    public async Task<ConnectionInfo> UpdateForAnswer(CancellationToken cancellationToken)
    {
        Task update;
        lock (_answerLock) {
            var sessionId = context.SessionId;
            if (_answerUpdate.IsCompleted || _answerUpdateSessionId != sessionId) {
                _answerUpdate = Task.Run(() => UpdateForAnswerCore(cancellationToken), cancellationToken);
                _answerUpdateSessionId = sessionId;
            }

            update = _answerUpdate;
        }

        try {
            await update.WaitAsync(AnswerWait, cancellationToken).Vhc();
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogWarning(
                "The state for an answer took too long to make; the answer carries the last one.");
        }

        return context.ConnectionInfo;
    }

    private Task UpdateForAnswerCore(CancellationToken cancellationToken)
    {
        return connectState.Client is { } client
            ? Update(client, isAnswer: true, cancellationToken)
            : context.TryRewriteEnd(context.SessionId, cancellationToken);
    }

    // writes the client's end, with a stop's reason where there is one, as it stands when the end is written, whatever
    // the proxies' save did
    public async Task WriteClientEnd(VpnHoodClient client, int sessionId)
    {
        await TryFlushProxyStatuses(client, CancellationToken.None).Vhc();
        await context.TryWriteConnectionInfo(sessionId,
            () => ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId)),
            CancellationToken.None).Vhc();
    }

    private async Task Update(VpnHoodClient client, bool isAnswer, CancellationToken cancellationToken)
    {
        await TryFlushProxyStatuses(client, cancellationToken).Vhc();

        // the session before the client check: one begun in between has detached this client already
        var sessionId = context.SessionId;
        if (client != connectState.Client)
            return;

        // judged by what would be written, as the end may be noticed meanwhile
        var connectionInfo = ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId));
        if (connectState.IsReconnectEnd(connectionInfo))
            return;

        // The live state, made again under the write's lock: each state change writes from a task of its own, and a
        // state made before a newer one's write could land after it. None where the client has gone on to its end
        // meanwhile, which comes in its own update, after the kill switch's changes
        if (connectionInfo.ClientState is not (ClientState.Disconnecting or ClientState.Disposed)) {
            await context.TryWriteConnectionInfo(sessionId, () => {
                var liveInfo = ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId));
                return liveInfo.ClientState is ClientState.Disconnecting or ClientState.Disposed ||
                       connectState.IsReconnectEnd(liveInfo)
                    ? null
                    : liveInfo;
            }, cancellationToken).Vhc();
            return;
        }

        // The session is on its way down. The app may lift the block as soon as it reads Disconnecting, so the
        // kill-switch changes end first; an answer does not wait for that, and returns the last state published. The
        // end itself is VpnServiceSession's to write, once the session has let go: here it is only rewritten if its
        // write failed
        if (!isAnswer)
            await killSwitch.EndChanges(sessionId).Vhc();

        if (context.IsEnding(sessionId))
            await context.TryRewriteEnd(sessionId, cancellationToken).Vhc();
        else if (!isAnswer)
            await context.TryWriteConnectionInfo(sessionId,
                () => ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId),
                    ClientState.Disconnecting),
                cancellationToken).Vhc();
    }

    // Saves the proxy statuses first, so the app's process reads them fresh from the store it shares. A failure is
    // logged, not thrown, unless the caller canceled: the state goes to the app either way
    private static async Task TryFlushProxyStatuses(VpnHoodClient client, CancellationToken cancellationToken)
    {
        if (client.ProxyConnector is not { } proxyConnector)
            return;

        try {
            await proxyConnector.Flush(cancellationToken).Vhc();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogError(ex, "Could not save the statuses of the proxies.");
        }
    }
}
