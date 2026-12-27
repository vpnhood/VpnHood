using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppUi.Test.Providers;

// The app's API as the browser of another device has it, as a paired phone's, which the app's web host tells so.
public class RemoteAppApi : DispatchProxy
{
    private IAppApi? _target;

    public static VpnHoodApi CreateApi(VpnHoodApi api)
    {
        var appApi = Create<IAppApi, RemoteAppApi>();
        ((RemoteAppApi)(object)appApi)._target = api.App;
        return new VpnHoodApi(appApi, api.VpnProfiles, api.Account, api.Billing, api.Intents, api.ProxyEndPoints, api.Starlink);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        try {
            var result = targetMethod.Invoke(_target, args);
            return result is Task<AppInfo> info ? MarkRemote(info) : result;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }

    private static async Task<AppInfo> MarkRemote(Task<AppInfo> info)
    {
        var appInfo = await info;
        appInfo.IsRemote = true;
        return appInfo;
    }
}
