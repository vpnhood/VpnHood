using System.Runtime.CompilerServices;

namespace VpnHood.AppLogic.App.ApiImpl;

// An API call's synchronous work, its failure in the task it returns, as the calls that await give theirs: thrown at
// the call, it reached a caller that keeps the task, as one running several calls together does, before any await. A
// cancel comes as a canceled task, as an async method gives it.
internal static class ApiTask
{
    public static Task Run(Action action)
    {
        try {
            action();
            return Task.CompletedTask;
        }
        catch (Exception ex) {
            return FromException(ex);
        }
    }

    public static Task<T> Run<T>(Func<T> func)
    {
        try {
            return Task.FromResult(func());
        }
        catch (Exception ex) {
            return FromException<T>(ex);
        }
    }

    // a task the work makes passes as it is: taken for a result, as a Task<Task>, its own failure was lost
    public static Task Run(Func<Task> func)
    {
        try {
            return func();
        }
        catch (Exception ex) {
            return FromException(ex);
        }
    }

    public static Task<T> Run<T>(Func<Task<T>> func)
    {
        try {
            return func();
        }
        catch (Exception ex) {
            return FromException<T>(ex);
        }
    }

    // Through the builder an async method has, so the task ends as that method's would: a cancel as canceled, with its
    // exception kept, also one with no token or one not signaled, which faulted the task.
    private static Task FromException(Exception ex)
    {
        var builder = AsyncTaskMethodBuilder.Create();
        builder.SetException(ex);
        return builder.Task;
    }

    private static Task<T> FromException<T>(Exception ex)
    {
        var builder = AsyncTaskMethodBuilder<T>.Create();
        builder.SetException(ex);
        return builder.Task;
    }
}
