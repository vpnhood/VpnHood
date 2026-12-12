using System.Reflection;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.Premium;

namespace VpnHood.AppUi.Test.Providers;

// The VPN profiles' API as a slow or broken network shows it to a page: the next purchase options answer late, with
// what the app answered when it was asked, or fail. Its other calls are the given API's.
public class HeldPurchaseOptionsApi : DispatchProxy
{
    private IVpnProfilesApi? _target;

    // the next answer comes only when this completes; AnswerHeld says the app has answered
    public Task? HoldNextAnswer { get; set; }
    public TaskCompletionSource AnswerHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int FailingAnswers { get; set; }
    public int CallCount { get; private set; }
    // ReSharper disable once SuspiciousTypeConversion.Global - DispatchProxy makes the proxy the interface at run time
    public IVpnProfilesApi Api => (IVpnProfilesApi)this;

    public static HeldPurchaseOptionsApi Create(IVpnProfilesApi target)
    {
        // ReSharper disable once SuspiciousTypeConversion.Global - DispatchProxy makes the interface's proxy this type
        var proxy = (HeldPurchaseOptionsApi)Create<IVpnProfilesApi, HeldPurchaseOptionsApi>();
        proxy._target = target;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var target = _target ?? throw new InvalidOperationException("The proxy has no target.");
        if (targetMethod.Name == nameof(IVpnProfilesApi.GetPurchaseOptions) &&
            args is [Guid vpnProfileId, CancellationToken cancellationToken])
            return GetPurchaseOptions(target, vpnProfileId, cancellationToken);

        try {
            return targetMethod.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null) {
            throw ex.InnerException;
        }
    }

    private async Task<AppPurchaseOptions> GetPurchaseOptions(IVpnProfilesApi target, Guid vpnProfileId,
        CancellationToken cancellationToken)
    {
        CallCount++;
        if (FailingAnswers > 0) {
            FailingAnswers--;
            throw new HttpRequestException("The test's network is down.");
        }

        var options = await target.GetPurchaseOptions(vpnProfileId, cancellationToken);
        var hold = HoldNextAnswer;
        HoldNextAnswer = null;
        if (hold != null) {
            AnswerHeld.TrySetResult();
            await hold.WaitAsync(cancellationToken);
        }

        return options;
    }
}
