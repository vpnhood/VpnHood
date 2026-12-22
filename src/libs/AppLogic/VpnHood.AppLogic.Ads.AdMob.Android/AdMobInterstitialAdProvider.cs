using Google.Android.Gms.Ads;
using Google.Android.Gms.Ads.Interstitial;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.Ads.AdMob.Android;

/// <summary>Provides AdMob's interstitial ads.</summary>
/// <param name="adUnitId">The AdMob ad unit's ID; <see cref="AdMobTestAdUnitIds"/> has Google's test units.</param>
/// <param name="personalizationRequiresConsent">
/// Whether an ad may be personalized only with the person's yes, as Galaxy Store's distribution guide wants (3.1.7): the
/// ad is then non-personalized unless the person has answered Google's consent form, which asks only where the law
/// wants it. Off by default.
/// </param>
public class AdMobInterstitialAdProvider(string adUnitId, bool personalizationRequiresConsent = false) : IAdProvider
{
    private InterstitialAd? _loadedAd;
    /// <inheritdoc/>
    /// <remarks>It is <c>AdMob</c>.</remarks>
    public string NetworkName => "AdMob";
    /// <inheritdoc/>
    public AdType AdType => AdType.InterstitialAd;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/> on a TV: AdMob has no ads for a TV, where even Google's own test units answer No fill.</remarks>
    public bool IsSupported => !AndroidUtils.IsTv();
    /// <inheritdoc/>
    public DateTime? AdLoadedTime { get; private set; }
    /// <inheritdoc/>
    /// <remarks>It is 20 minutes.</remarks>
    public TimeSpan AdLifeSpan => AdMobUtil.DefaultAdTimeSpan;

    /// <summary>Creates a provider of AdMob's interstitial ads.</summary>
    /// <param name="adUnitId">
    /// The AdMob ad unit's ID, or <see langword="null"/> where the build has none, for Google's test unit
    /// (<see cref="AdMobTestAdUnitIds"/>), with a warning in the log.
    /// </param>
    /// <param name="personalizationRequiresConsent">Whether an ad may be personalized only with the person's yes.</param>
    /// <returns>The provider.</returns>
    public static AdMobInterstitialAdProvider Create(string? adUnitId, bool personalizationRequiresConsent = false)
    {
        adUnitId ??= AdMobUtil.UseTestAdUnit(AdMobTestAdUnitIds.Interstitial, AdType.InterstitialAd);
        return new AdMobInterstitialAdProvider(adUnitId, personalizationRequiresConsent);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It gathers the person's consent where one is due and starts AdMob's SDK, then loads the ad on the UI thread. A
    /// load that gets that far drops the ad loaded before; one that fails earlier, as for a destroyed activity or a
    /// cancel before it asks AdMob, keeps it.
    /// </remarks>
    /// <exception cref="LoadAdException">
    /// The activity is destroyed, the consent AdMob needs is missing, or AdMob could not load an ad.
    /// </exception>
    public async Task LoadAd(IUiContext uiContext, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)uiContext;
        var activity = appUiContext.Activity;
        if (activity.IsDestroyed)
            throw new LoadAdException("MainActivity has been destroyed before loading the ad.");

        // initialize (AdMob do it for first time, so its will throw better exception)
        await AdMobUtil.Initialize(activity, cancellationToken).ConfigureAwait(false);

        // not once the caller has given up: the ad loaded before stays, and no request goes out
        cancellationToken.ThrowIfCancellationRequested();

        // reset the last loaded ad
        AdLoadedTime = null;
        _loadedAd = null;

        var adLoadCallback = new MyInterstitialAdLoadCallback();
        var adRequest = AdMobUtil.CreateAdRequest(personalizationRequiresConsent);

        // AdMob load ad must call from main thread
        await AndroidUtils.RunOnUiThread(activity,
                () => {
                    if (!cancellationToken.IsCancellationRequested)
                        InterstitialAd.Load(activity, adUnitId, adRequest, adLoadCallback);
                })
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);


        _loadedAd = await adLoadCallback.Task
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        AdLoadedTime = DateTime.UtcNow;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It shows the ad over the activity, and completes once the person has closed it; <paramref name="customData"/> is
    /// not used.
    /// A show that starts drops the loaded ad however it ends; one that fails its checks keeps it. A cancel ends the
    /// wait, not an ad already shown.
    /// </remarks>
    /// <exception cref="ShowAdException">The activity is destroyed, no ad is loaded, or AdMob could not show it.</exception>
    public async Task<ShowAdResult> ShowAd(IUiContext uiContext, string? customData,
        CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)uiContext;
        var activity = appUiContext.Activity;
        if (activity.IsDestroyed)
            throw new ShowAdException("MainActivity has been destroyed before showing the ad.");

        var loadedAd = _loadedAd ?? throw new ShowAdException($"The {AdType} has not been loaded.");

        try {
            var fullScreenContentCallback = new AdMobFullScreenContentCallback();
            // The ad this show took, not the field, which a cancel's cleanup may have cleared by the time the UI thread
            // runs this; and not once the caller has given up, as the ad would then show with no one waiting for it
            await AndroidUtils
                .RunOnUiThread(activity, () => {
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    loadedAd.FullScreenContentCallback = fullScreenContentCallback;
                    loadedAd.Show(activity);
                })
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            // check task errors
            var result = await fullScreenContentCallback.DismissedTask
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            return result;
        }
        finally {
            // this show's ad alone: one loaded since is that load's
            if (ReferenceEquals(_loadedAd, loadedAd)) {
                _loadedAd = null;
                AdLoadedTime = null;
            }
        }
    }

    private class MyInterstitialAdLoadCallback : InterstitialAdLoadCallback
    {
        private readonly TaskCompletionSource<InterstitialAd> _loadedCompletionSource = new();
        public Task<InterstitialAd> Task => _loadedCompletionSource.Task;

        public override void OnAdLoaded(InterstitialAd interstitialAd)
        {
            _loadedCompletionSource.TrySetResult(interstitialAd);
        }

        public override void OnAdFailedToLoad(LoadAdError adError)
        {
            _loadedCompletionSource.TrySetException(AdMobUtil.CreateLoadAdException(adError));
        }
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: a loaded ad stays.</remarks>
    public void Dispose()
    {
    }
}