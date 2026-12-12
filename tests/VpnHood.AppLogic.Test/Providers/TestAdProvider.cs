using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Core.Tunneling;
using VpnHood.Test.AccessManagers;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.Test.Providers;

public class TestAdProvider(TestAccessManager accessManager, AdType adType = AdType.RewardedAd)
    : IAdProvider
{
    public bool FailShow { get; set; }
    public Exception? ShowAdError { get; set; } // the error the show ends with, as a network's own
    public bool FailLoad { get; set; }
    public string NetworkName => "UnitTestNetwork";
    public AdType AdType => adType;
    public bool IsInternal { get; init; }
    public DateTime? AdLoadedTime { get; private set; }
    public TimeSpan AdLifeSpan { get; init; } = TimeSpan.FromMinutes(60);
    public TaskCompletionSource<ShowAdResult>? ShowAdCompletionSource { get; set; }
    public TaskCompletionSource? LoadAdCompletionSource { get; set; }
    public int LoadAdCount { get; private set; }
    public int ShowAdCount { get; private set; }
    public Func<Task> LoadAdCallback { get; set; } = () => Task.CompletedTask;

    public async Task LoadAd(IUiContext uiContext, CancellationToken cancellationToken)
    {
        LoadAdCount++;
        VhLogger.Instance.LogInformation(GeneralEventId.Test,
            "TestAdProvider: LoadAd called. Count: {LoadAdCount}", LoadAdCount);

        AdLoadedTime = null;
        if (FailLoad)
            throw new LoadAdException("Load Ad failed by test.");

        // as a real network's, the load ends when the app stops waiting for it
        await LoadAdCallback.Invoke().WaitAsync(cancellationToken);
        if (LoadAdCompletionSource != null)
            await LoadAdCompletionSource.Task.WaitAsync(cancellationToken);

        // once loaded, and in UTC as the contract says: the app ages the ad by it
        AdLoadedTime = DateTime.UtcNow;
    }

    public Task<ShowAdResult> ShowAd(IUiContext uiContext,
        string? customData,
        CancellationToken cancellationToken)
    {
        ShowAdCount++;
        if (AdLoadedTime == null)
            throw new ShowAdException("Not Ad has been loaded.");

        try {
            if (FailShow)
                throw new ShowAdException("Show Ad failed by test.");

            if (ShowAdError != null)
                throw ShowAdError;

            if (!string.IsNullOrEmpty(customData))
                accessManager.AddAdData(customData);

            return ShowAdCompletionSource?.Task.WaitAsync(cancellationToken) ?? Task.FromResult(ShowAdResult.Closed);
        }
        finally {
            AdLoadedTime = null;
        }
    }

    public void Dispose()
    {
    }
}