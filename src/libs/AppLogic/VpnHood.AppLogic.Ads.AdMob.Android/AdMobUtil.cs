using Google.Android.Gms.Ads;
using Google.Android.Gms.Ads.Initialization;
using Google.Ads.Mediation.Admob;
using VpnHood.Net.Toolkit.Extensions;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Ads.AdMob.Android;

internal static class AdMobUtil
{
    // AdMob's start answers within seconds; past this, one it never answers is started again by the next ad
    private static readonly TimeSpan InitTimeout = TimeSpan.FromMinutes(1);
    private static readonly Lock InitLock = new();
    private static Task? _initTask;
    public static TimeSpan DefaultAdTimeSpan { get; } = TimeSpan.FromMinutes(20);

    // the test unit of an ad the build has no unit for
    public static string UseTestAdUnit(string testAdUnitId, AdType adType)
    {
        VhLogger.Instance.LogWarning("The build has no AdMob ad unit for this ad; AdMob shows Google's test ads. " +
                                     "AdType: {AdType}", adType);
        return testAdUnitId;
    }

    // An ad's request. Where ads may be personalized only with the person's yes (Galaxy Store's distribution
    // guide 3.1.7), it asks for a non-personalized ad (AdMob's npa) unless the person has answered Google's
    // consent form, whose answer then decides; that form asks only where the law wants it.
    public static AdRequest CreateAdRequest(bool personalizationRequiresConsent)
    {
        var builder = new AdRequest.Builder();
        if (personalizationRequiresConsent && !AdMobConsent.IsObtained) {
            using var extras = new Bundle();
            extras.PutString("npa", "1");
            builder.AddNetworkExtrasBundle(Java.Lang.Class.FromType(typeof(AdMobAdapter)), extras);
        }

        return builder.Build();
    }

    // Every ad comes through here, so none is asked for before the person's consent where one is due; the app has
    // usually gathered it before the ad's timed load, which finds it done. AdMob's start is shared, and each ad waits
    // for it with its own token: one that gives up neither ends the start nor holds the others, as the wait under the
    // lock did, which no cancel ended. One that failed, or that AdMob never answered, the next ad starts anew
    public static async Task Initialize(Activity activity, CancellationToken cancellationToken)
    {
        await AdMobConsent.TryGather(activity, cancellationToken).Vhc();
        if (!AdMobConsent.CanRequestAds)
            throw new LoadAdException("AdMob may not ask for an ad before the person answers its consent form.");

        Task initTask;
        lock (InitLock) {
            if (_initTask is null or { IsFaulted: true } or { IsCanceled: true })
                _initTask = InitializeCore(activity);

            initTask = _initTask;
        }

        await initTask.WaitAsync(cancellationToken).Vhc();
    }

    private static async Task InitializeCore(Activity activity)
    {
        var initializeListener = new MyOnInitializationCompleteListener();
        MobileAds.Initialize(activity, initializeListener);
        await initializeListener.Task.WaitAsync(InitTimeout).Vhc();
    }

    // A load's failure: a no-fill by the SDK's code, as its message's words may change with its version, the code kept
    // in the message of any other
    public static Exception CreateLoadAdException(LoadAdError adError)
    {
        var message = string.IsNullOrWhiteSpace(adError.Message) ? "AdMob load empty message." : adError.Message;
        return adError.Code is AdRequest.ErrorCodeNoFill or AdRequest.ErrorCodeMediationNoFill
            ? new NoFillAdException(message)
            : new LoadAdException($"{message} Code: {adError.Code}");
    }

    private class MyOnInitializationCompleteListener : Java.Lang.Object, IOnInitializationCompleteListener
    {
        private readonly TaskCompletionSource _loadedCompletionSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task => _loadedCompletionSource.Task;

        public void OnInitializationComplete(IInitializationStatus initializationStatus)
        {
            // no adapter
            if (initializationStatus.AdapterStatusMap.Keys.Count == 0) {
                _loadedCompletionSource.TrySetException(new AdException("Could not find any ad adapter."));
                return;
            }

            // at-least one ok
            if (initializationStatus.AdapterStatusMap.Values.Any(value =>
                    value.InitializationState.Equals(AdapterStatusState.Ready))) {
                _loadedCompletionSource.TrySetResult();
                return;
            }

            // create an aggregation error from each adapter status
            var errors = initializationStatus.AdapterStatusMap
                .Where(pair => !pair.Value.InitializationState.Equals(AdapterStatusState.Ready))
                .Select(pair => $"{pair.Key}: {pair.Value.Description}");

            // not success
            var errorMessage = string.Join(",", errors);
            _loadedCompletionSource.TrySetException(
                new AdException($"Could not initialize any ad adapter. {errorMessage}"));
        }
    }
}