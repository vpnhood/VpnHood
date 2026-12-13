using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Net.Toolkit.Utils;

/// <summary>
/// Provides the means to run what may fail without letting the failure out, as it is logged as
/// <c>Could not {actionName}.</c> at the level the caller gives; and to wait for a call that may ignore its token,
/// logging a failure of it that comes after the wait.
/// </summary>
/// <remarks>
/// Give Debug for best-effort work, Warning for what a failure leaves behind, and Error for a bug, such as a failed
/// handler. The Try methods catch every exception; a cancellation is logged at Debug with its own wording. WaitAsync
/// throws as the call or the token does. A failure of the log itself is not caught.
/// </remarks>
public static class VhInvoker
{
    /// <summary>Runs an action, and logs a failure instead of throwing it.</summary>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="action">The action.</param>
    public static void TryInvoke(string actionName, LogLevel failureLevel, Action action)
    {
        try {
            action();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
        }
    }

    /// <summary>Runs a function, and logs a failure instead of throwing it.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="func">The function.</param>
    /// <param name="defaultValue">The result after a failure.</param>
    /// <returns>The function's result, or <paramref name="defaultValue"/> after a failure.</returns>
    public static T? TryInvoke<T>(string actionName, LogLevel failureLevel, Func<T> func, T? defaultValue = default)
    {
        try {
            return func();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
            return defaultValue;
        }
    }

    /// <summary>Runs an asynchronous action, and logs a failure instead of throwing it.</summary>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="task">Starts the action.</param>
    /// <returns>A task that completes when the action does, failed or not.</returns>
    public static async Task TryInvokeAsync(string actionName, LogLevel failureLevel, Func<Task> task)
    {
        try {
            await task().Vhc();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
        }
    }

    /// <summary>Runs an asynchronous action, and logs a failure instead of throwing it.</summary>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="task">Starts the action.</param>
    /// <returns>A task that completes when the action does, failed or not.</returns>
    public static async Task TryInvokeAsync(string actionName, LogLevel failureLevel, Func<ValueTask> task)
    {
        try {
            await task().Vhc();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
        }
    }

    /// <summary>Runs an asynchronous function, and logs a failure instead of throwing it.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="task">Starts the function.</param>
    /// <param name="defaultValue">The result after a failure.</param>
    /// <returns>A task whose result is the function's, or <paramref name="defaultValue"/> after a failure.</returns>
    public static async Task<T?> TryInvokeAsync<T>(string actionName, LogLevel failureLevel, Func<Task<T>> task,
        T? defaultValue = default)
    {
        try {
            return await task().Vhc();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
            return defaultValue;
        }
    }

    /// <summary>Runs an asynchronous function, and logs a failure instead of throwing it.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="actionName">What is being done, for the log line <c>Could not {actionName}.</c></param>
    /// <param name="failureLevel">The level a failure is logged at; a cancellation is logged at Debug.</param>
    /// <param name="task">Starts the function.</param>
    /// <param name="defaultValue">The result after a failure.</param>
    /// <returns>A task whose result is the function's, or <paramref name="defaultValue"/> after a failure.</returns>
    public static async ValueTask<T?> TryInvokeAsync<T>(string actionName, LogLevel failureLevel,
        Func<ValueTask<T>> task, T? defaultValue = default)
    {
        try {
            return await task().Vhc();
        }
        catch (Exception ex) {
            LogFailure(ex, actionName, failureLevel);
            return defaultValue;
        }
    }

    /// <summary>
    /// Waits for a call that may ignore its token, as a platform's may never answer a canceled call, until the token
    /// ends; a failure of the call after that is logged at Warning, as nobody waits for it any more.
    /// </summary>
    /// <typeparam name="T">The type of the call's result.</typeparam>
    /// <param name="call">The call, started.</param>
    /// <param name="callName">The call's name, for the log line of a failure after the wait ended.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the call's.</returns>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled before the call ended, which unlike the Try methods this
    /// throws.
    /// </exception>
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

    /// <summary>
    /// Waits for a call that may ignore its token, as a platform's may never answer a canceled call, until the token
    /// ends; a failure of the call after that is logged at Warning, as nobody waits for it any more.
    /// </summary>
    /// <param name="call">The call, started.</param>
    /// <param name="callName">The call's name, for the log line of a failure after the wait ended.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the call does.</returns>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled before the call ended, which unlike the Try methods this
    /// throws.
    /// </exception>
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

    // a failure of a call nobody waits for any more, which would otherwise go unseen
    private static void LogLateFailure(Task call, string callName)
    {
        _ = call.ContinueWith(
            task => VhLogger.Instance.LogWarning(task.Exception,
                "A call failed after its caller stopped waiting. Call: {Call}", callName),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // the one wording of a swallowed failure, the dispose and cancel helpers' too
    internal static void LogFailure(Exception ex, string actionName, LogLevel failureLevel)
    {
        if (ex is OperationCanceledException)
            VhLogger.Instance.LogDebug(ex, "Could not {ActionName}, as it was cancelled.", actionName);
        else
            VhLogger.Instance.Log(failureLevel, ex, "Could not {ActionName}.", actionName);
    }
}
