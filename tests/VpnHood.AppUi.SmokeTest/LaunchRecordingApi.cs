using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.Starlink;

namespace VpnHood.AppUi.SmokeTest;

// The app's API as a run's launches use it (WebViewLaunches): the first call of each launch, an import's AddByAccessKey
// and a Quick Launch's GetState, is recorded as it starts and held until the test ends it, then fails, which the launch
// logs, and the next one goes on. Any other call fails at once.
public class LaunchRecordingApi : DispatchProxy
{
    public const string QuickLaunchName = "quick-launch";
    private LaunchRecorder? _recorder;

    public static VpnHoodApi Create(LaunchRecorder recorder)
    {
        return new VpnHoodApi(Create<IAppApi>(recorder), Create<IVpnProfilesApi>(recorder),
            Create<IAccountApi>(recorder), Create<IBillingApi>(recorder), Create<IIntentsApi>(recorder),
            Create<IProxyEndPointsApi>(recorder), Create<IStarlinkApi>(recorder));
    }

    private static T Create<T>(LaunchRecorder recorder) where T : class
    {
        var proxy = Create<T, LaunchRecordingApi>();
        ((LaunchRecordingApi)(object)proxy)._recorder = recorder;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var recorder = _recorder ?? throw new InvalidOperationException("The API has no recorder.");
        var launch = targetMethod.Name switch {
            nameof(IVpnProfilesApi.AddByAccessKey) => $"import {args?[0]}",
            nameof(IAppApi.GetState) => QuickLaunchName,
            _ => throw new NotSupportedException($"The test's API takes no {targetMethod.Name}.")
        };

        var resultType = targetMethod.ReturnType.GetGenericArguments().Single();
        return typeof(LaunchRecordingApi)
            .GetMethod(nameof(FailAfterEnd), BindingFlags.NonPublic | BindingFlags.Static)?
            .MakeGenericMethod(resultType)
            .Invoke(null, [recorder.Start(launch)]);
    }

    private static async Task<T> FailAfterEnd<T>(Task end)
    {
        await end;
        throw new InvalidOperationException("The test's stand-in fails, as a launch's call may.");
    }
}
