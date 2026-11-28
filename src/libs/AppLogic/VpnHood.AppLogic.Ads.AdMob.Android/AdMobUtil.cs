using Google.Android.Gms.Ads;
using Google.Android.Gms.Ads.Initialization;
using Google.Ads.Mediation.Admob;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.Ads.AdMob.Android;

internal static class AdMobUtil
{
    private static readonly AsyncLock InitLock = new();
    public static bool IsInitialized { get; private set; }
    public static TimeSpan DefaultAdTimeSpan { get; } = TimeSpan.FromMinutes(20);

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

    // Every ad comes through here, so none is asked for before the person's consent where one is due;
    // the app has usually gathered it before the ad's timed load, which finds it done.
    public static async Task Initialize(Activity activity, CancellationToken cancellationToken)
    {
        await AdMobConsent.TryGather(activity, cancellationToken).Vhc();
        if (!AdMobConsent.CanRequestAds)
            throw new LoadAdException("AdMob may not ask for an ad before the person answers its consent form.");

        using var lockAsync = await InitLock.LockAsync(cancellationToken).Vhc();
        if (IsInitialized)
            return;

        var initializeListener = new MyOnInitializationCompleteListener();
        MobileAds.Initialize(activity, initializeListener);
        await initializeListener.Task.Vhc();
        IsInitialized = true;
    }

    private class MyOnInitializationCompleteListener : Java.Lang.Object, IOnInitializationCompleteListener
    {
        private readonly TaskCompletionSource _loadedCompletionSource = new();
        public Task Task => _loadedCompletionSource.Task;

        public void OnInitializationComplete(IInitializationStatus initializationStatus)
        {
            // no adapter
            if (initializationStatus.AdapterStatusMap.Keys.Count == 0)
                _loadedCompletionSource.TrySetException(new AdException("Could not find any ad adapter."));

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