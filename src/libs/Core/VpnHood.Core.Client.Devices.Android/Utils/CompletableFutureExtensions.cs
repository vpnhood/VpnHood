using Java.Util.Concurrent;

namespace VpnHood.Core.Client.Devices.Android.Utils;

/// <summary>
/// Provides a Java <c>CompletableFuture</c> as a task.
/// </summary>
public static class CompletableFutureExtensions
{
    /// <summary>Gets a task that completes when the future does.</summary>
    /// <param name="completableFuture">The future.</param>
    /// <returns>
    /// A task whose result is the future's result, as Java gave it, or <see langword="null"/>; or that fails with the
    /// Java error itself, its message Java's, unwrapped from a dependent stage's <c>CompletionException</c>; or that is
    /// canceled where the future was.
    /// </returns>
    /// <exception cref="Java.Lang.Throwable">The future completed with an error.</exception>
    public static Task<Java.Lang.Object?> AsTask(this CompletableFuture completableFuture)
    {
        return new CompletableFutureTask(completableFuture).Task;
    }
}