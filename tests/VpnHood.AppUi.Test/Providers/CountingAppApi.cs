using System.Reflection;
using VpnHood.AppLogic.Api;

namespace VpnHood.AppUi.Test.Providers;

// The app's API, which counts the reads of the app's state.
public class CountingAppApi : DispatchProxy
{
    private IAppApi? _target;
    private int _getStateCount;

    public int GetStateCount => Volatile.Read(ref _getStateCount);

    public static CountingAppApi Create(IAppApi target)
    {
        var proxy = (CountingAppApi)Create(typeof(IAppApi), typeof(CountingAppApi));
        proxy._target = target;
        return proxy;
    }

    // the API whose app part is this one, its other parts the given API's
    public static VpnHoodApi CreateApi(VpnHoodApi api, CountingAppApi appApi)
    {
        object proxy = appApi; // the type DispatchProxy made, which implements IAppApi
        return new VpnHoodApi((IAppApi)proxy, api.VpnProfiles, api.Account, api.Billing, api.Intents,
            api.ProxyEndPoints, api.Starlink);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IAppApi.GetState))
            Interlocked.Increment(ref _getStateCount);

        try {
            return targetMethod.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }
}
