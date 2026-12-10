using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppUi.Test.Providers;

// The app's API, whose Configure waits for the test's word, as a slow request does.
public class HeldConfigureAppApi : DispatchProxy
{
    private IAppApi? _target;
    private readonly TaskCompletionSource _configureHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task ConfigureHeld => _configureHeld.Task;
    public TaskCompletionSource ConfigureGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static HeldConfigureAppApi Create(IAppApi target)
    {
        var proxy = (HeldConfigureAppApi)(object)Create<IAppApi, HeldConfigureAppApi>();
        proxy._target = target;
        return proxy;
    }

    // the API whose app part is this one, its other parts the given API's
    public static VpnHoodApi CreateApi(VpnHoodApi api, HeldConfigureAppApi appApi)
    {
        return new VpnHoodApi((IAppApi)appApi, api.VpnProfiles, api.Account, api.Billing, api.Intents,
            api.ProxyEndPoints, api.Starlink);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IAppApi.Configure))
            return HoldConfigure(targetMethod, args);

        try {
            return targetMethod.Invoke(_target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }

    private async Task<AppInfo> HoldConfigure(MethodInfo method, object?[]? args)
    {
        _configureHeld.TrySetResult();
        await ConfigureGate.Task;
        return await (Task<AppInfo>)(method.Invoke(_target, args) ??
                                     throw new InvalidOperationException("Configure returned no task."));
    }
}
