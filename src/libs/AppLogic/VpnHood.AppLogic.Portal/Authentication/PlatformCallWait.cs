using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Portal.Authentication;

// A platform provider's call, waited for until its token ends whatever the provider does with the token: Android's
// Credential Manager may never answer a canceled call, and its caller waits under a lock the credentials' other calls
// take. A late answer is dropped, a late failure logged
internal static class PlatformCallWait
{
    public static async Task<T> WaitAsync<T>(Task<T> call, string callName, CancellationToken cancellationToken)
    {
        try {
            return await call.WaitAsync(cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            LogLateFailure(call, callName);
            throw;
        }
    }

    public static async Task WaitAsync(Task call, string callName, CancellationToken cancellationToken)
    {
        try {
            await call.WaitAsync(cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            LogLateFailure(call, callName);
            throw;
        }
    }

    private static void LogLateFailure(Task call, string callName)
    {
        _ = call.ContinueWith(
            task => VhLogger.Instance.LogWarning(task.Exception,
                "A platform call failed after its caller stopped waiting. Call: {Call}", callName),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
