using System.Reflection;
using VpnHood.AppLogic.Api;

namespace VpnHood.AppUi.Test.Providers;

// The account's API, whose delete is done at once and then cancels its caller's token, as a caller that gives up just
// after the delete; its other calls are the given API's.
public class DeleteCancelingAccountApi : DispatchProxy
{
    private IAccountApi? _target;
    private CancellationTokenSource? _callerCts;

    public static IAccountApi Create(IAccountApi target, CancellationTokenSource callerCts)
    {
        var proxy = (DeleteCancelingAccountApi)(object)Create<IAccountApi, DeleteCancelingAccountApi>();
        proxy._target = target;
        proxy._callerCts = callerCts;
        return (IAccountApi)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IAccountApi.Delete)) {
            _callerCts?.Cancel();
            return Task.CompletedTask;
        }

        try {
            return targetMethod.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }
}
