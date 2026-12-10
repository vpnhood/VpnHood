using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppUi.Test.Providers;

// The app's API, whose read of the app's information ends at a canceled token, as over HTTP: the app's own answers at
// once. Its other calls are the given API's.
public class TokenHonouringAppApi : DispatchProxy
{
    private IAppApi? _target;

    public static IAppApi Create(IAppApi target)
    {
        var proxy = (TokenHonouringAppApi)(object)Create<IAppApi, TokenHonouringAppApi>();
        proxy._target = target;
        return (IAppApi)proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IAppApi.GetInfo) &&
            args?[0] is CancellationToken { IsCancellationRequested: true } cancellationToken)
            return Task.FromCanceled<AppInfo>(cancellationToken);

        try {
            return targetMethod.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }
}
