using Android.Runtime;
using Java.Util.Concurrent;
using Java.Util.Functions;

namespace VpnHood.Core.Client.Devices.Android.Utils;

internal class CompletableFutureTask
{
    // completed on a thread of Java's: what awaits it must not run there
    private readonly TaskCompletionSource<Java.Lang.Object?> _taskCompletionSource =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Java.Lang.Object?> Task => _taskCompletionSource.Task;

    // The Java error itself, its type and message kept, where its text alone came as a plain Exception; a dependent
    // stage's error comes in a CompletionException, whose cause it is. A canceled future is a cancel, not a failure
    private class BiConsumer(CompletableFutureTask completableFutureTask) : Java.Lang.Object, IBiConsumer
    {
        public void Accept(Java.Lang.Object? result, Java.Lang.Object? ex)
        {
            var taskCompletionSource = completableFutureTask._taskCompletionSource;
            if (ex == null) {
                taskCompletionSource.TrySetResult(result);
                return;
            }

            // Java's whenComplete hands a Throwable, which .NET binds as an Exception of its own, not a Java.Lang.Object;
            // told apart by its Java class's name, as the managed peer a cast makes may be of the base type alone
            var error = ex.JavaCast<Java.Lang.Throwable>();
            if (error.Class?.Name == "java.util.concurrent.CompletionException" && error.Cause is { } cause)
                error = cause;

            if (error.Class?.Name == "java.util.concurrent.CancellationException")
                taskCompletionSource.TrySetCanceled();
            else
                taskCompletionSource.TrySetException(error);
        }
    }

    public CompletableFutureTask(CompletableFuture completableFuture)
    {
        completableFuture.WhenComplete(new BiConsumer(this));
    }
}