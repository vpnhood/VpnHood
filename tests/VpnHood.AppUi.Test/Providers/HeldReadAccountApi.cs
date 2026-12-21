using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.Accounts;

namespace VpnHood.AppUi.Test.Providers;

// The account's API, whose reads wait until the test lets them through, as a portal slow to answer; its other calls are
// the given API's.
public class HeldReadAccountApi : DispatchProxy
{
    private IAccountApi? _target;
    private Task _release = Task.CompletedTask;

    public static IAccountApi Create(IAccountApi target, Task release)
    {
        var proxy = (HeldReadAccountApi)(object)Create<IAccountApi, HeldReadAccountApi>();
        proxy._target = target;
        proxy._release = release;
        return (IAccountApi)proxy;
    }

    private IAccountApi Target => _target ?? throw new InvalidOperationException("The proxy has no API.");

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IAccountApi.Get) && args is [CancellationToken cancellationToken])
            return Get(cancellationToken);

        try {
            return targetMethod.Invoke(Target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }

    private async Task<Account?> Get(CancellationToken cancellationToken)
    {
        await _release.WaitAsync(cancellationToken);
        return await Target.Get(cancellationToken);
    }
}
