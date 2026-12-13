using VpnHood.Core.Client.Abstractions;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App;

// One show of an ad: the session it began on, its own end, which a disconnect or its session's end sets off, and its
// completion, which a connect's ad waiting for its turn awaits
internal sealed class AppAdShow(SessionInfo sessionInfo, CancellationTokenSource cancellationTokenSource) : IDisposable
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // the server's ID, which the ad's data names for its reward
    public string SessionId => sessionInfo.SessionId;

    // the ID the service gave the session, which the show's requests name, so the service refuses them for another
    public string? LocalSessionId => sessionInfo.LocalSessionId;

    public CancellationToken Token => cancellationTokenSource.Token;
    public Task Completion => _completion.Task;

    public bool IsOf(SessionInfo? other) => IsSameSession(sessionInfo, other);

    // A session is told by the ID its VPN service gave it, which no other on the device has, and the server's: the
    // server's alone is not unique, as two access managers both number their sessions from 1
    public static bool IsSameSession(SessionInfo session, SessionInfo? other)
    {
        return other != null && other.LocalSessionId == session.LocalSessionId && other.SessionId == session.SessionId;
    }

    // ends the show as a disconnect would: its session is gone
    public void Cancel()
    {
        cancellationTokenSource.TryCancel();
    }

    public void Dispose()
    {
        _completion.TrySetResult();
        cancellationTokenSource.Dispose();
    }
}
