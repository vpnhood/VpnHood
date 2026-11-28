using System.Reflection;
using VpnHood.AppLogic.Api;

namespace VpnHood.AppUi.Test.Providers;

// The app's API, but for the internal ad's close, which fails while asked to, as a request a paired browser lost does.
public class FailingAppApi : DispatchProxy
{
    private IAppApi? _target;

    public bool IsInternalAdDismissFailing { get; set; }

    public static FailingAppApi Create(IAppApi target)
    {
        var proxy = (FailingAppApi)(object)Create<IAppApi, FailingAppApi>();
        proxy._target = target;
        return proxy;
    }

    // the API whose app part is this one, its other parts the given API's
    public static VpnHoodApi CreateApi(VpnHoodApi api, FailingAppApi appApi)
    {
        return new VpnHoodApi((IAppApi)appApi, api.VpnProfiles, api.Account, api.Billing, api.Intents,
            api.ProxyEndPoints, api.Starlink);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (IsInternalAdDismissFailing && targetMethod.Name == nameof(IAppApi.InternalAdDismiss))
            return Task.FromException(new HttpRequestException("The close did not reach the app."));

        try {
            return targetMethod.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }
}
