using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

// An ad network's consent form that the person reads for ReadingTime; GatherCallback runs at each ask.
public class TestAdConsentProvider : IAdConsentProvider
{
    public TimeSpan ReadingTime { get; set; }
    public bool IsGathered { get; private set; }
    public Action? GatherCallback { get; set; }
    public bool IsSupported { get; init; } = true;

    public async Task GatherConsent(IUiContext uiContext, CancellationToken cancellationToken)
    {
        GatherCallback?.Invoke();
        await Task.Delay(ReadingTime, cancellationToken);
        IsGathered = true;
    }

    public Task<bool> CanRequestAds(IUiContext uiContext, CancellationToken cancellationToken)
    {
        return Task.FromResult(IsGathered);
    }

    public bool IsPrivacyOptionsRequired => IsGathered;

    public Task ShowPrivacyOptions(IUiContext uiContext, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
