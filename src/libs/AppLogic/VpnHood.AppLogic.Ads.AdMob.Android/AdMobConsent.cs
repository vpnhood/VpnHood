using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using Xamarin.Google.UserMesssagingPlatform;

namespace VpnHood.AppLogic.Ads.AdMob.Android;

// Google's consent form (UMP), where a law wants a yes before ads use personal data: the EEA, the UK
// and Switzerland, as Google tells from where the request comes. It is asked before AdMob's first
// start in each run of the app, as Google requires, and a preload only asks Google whether a form is
// due, so the form comes with an ad the person waits for, before that ad's timed load
// (AdMobConsentProvider). AdMob reads the answer itself, and a no still gets ads, limited ones. The
// form and its words are set in AdMob (Privacy & messaging); while none is published there, nothing
// shows.
internal static class AdMobConsent
{
    // Google's answer to whether a form is due; past this the next ad asks again, which a VPN that
    // has come up since may let through
    private static readonly TimeSpan InfoUpdateTimeout = TimeSpan.FromSeconds(10);
    private static readonly Lock UpdateLock = new();
    private static readonly Lock GatherLock = new();
    private static Task? _updateTask;
    private static Task? _gatherTask;

    // the gathering's window, weakly: held for good by this static field, the last window outlived its end
    private static WeakReference<Activity>? _gatherActivity;

    // ends the wait of a gathering whose window went before the person answered, which no answer ever ends
    private static CancellationTokenSource _gatherLostCts = new();

    // Google's word on whether a form is due, asked once a run and shared like the gathering below
    public static Task Update(Activity activity, CancellationToken cancellationToken)
    {
        lock (UpdateLock) {
            if (_updateTask is null or { IsFaulted: true } or { IsCanceled: true })
                _updateTask = UpdateCore(activity);

            return _updateTask.WaitAsync(cancellationToken);
        }
    }

    // One gathering at a time, shared by every ad waiting for it, so a caller that gives up does not
    // take away a form the person is reading; one that failed is tried again by the next ad, and so is
    // one whose window was destroyed, as no answer may ever come to end it: its waiters hear of that,
    // where they waited on for good.
    public static Task Gather(Activity activity, CancellationToken cancellationToken)
    {
        CancellationTokenSource? lostCts = null;
        Task gatherTask;
        lock (GatherLock) {
            if (_gatherTask is null or { IsFaulted: true } or { IsCanceled: true } ||
                (!_gatherTask.IsCompleted && !IsAlive(_gatherActivity))) {
                lostCts = _gatherLostCts;
                _gatherLostCts = new CancellationTokenSource();
                _gatherActivity = new WeakReference<Activity>(activity);
                _gatherTask = GatherCore(activity, _gatherLostCts.Token);
            }

            gatherTask = _gatherTask;
        }

        // after the lock, as a cancel runs what waits on its token
        lostCts?.Cancel();
        return gatherTask.WaitAsync(cancellationToken);
    }

    private static bool IsAlive(WeakReference<Activity>? activity)
    {
        return activity != null && activity.TryGetTarget(out var target) && !target.IsDestroyed;
    }

    // The gathering, its failure logged: Google's rule is that an answer from an earlier run still
    // counts when this one cannot get one, so the caller goes on to CanRequestAds.
    public static async Task TryGather(Activity activity, CancellationToken cancellationToken)
    {
        try {
            await Gather(activity, cancellationToken).Vhc();
        }
        catch (OperationCanceledException) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not gather the ad consent.");
        }
    }

    // the person has answered, or no answer is due where they are; an earlier run's answer counts
    // while this run cannot reach Google
    public static bool CanRequestAds =>
        UserMessagingPlatform.GetConsentInformation(Application.Context).CanRequestAds();

    // the person has answered Google's consent form, which asks only where the law wants it
    public static bool IsObtained =>
        UserMessagingPlatform.GetConsentInformation(Application.Context).ConsentStatus ==
        ConsentInformationConsentStatus.Obtained;

    // Google's status alone says whether the way back to its form is due, as its guide reads it; the person's
    // answer is not part of it
    public static bool IsPrivacyOptionsRequired =>
        UserMessagingPlatform.GetConsentInformation(Application.Context).PrivacyOptionsRequirementStatus
            .Equals(ConsentInformationPrivacyOptionsRequirementStatus.Required);

    public static async Task ShowPrivacyOptions(Activity activity, CancellationToken cancellationToken)
    {
        // not once the caller has given up, as the form would then open with no one waiting for it
        var dismissedListener = new FormDismissedListener();
        await AndroidUtils
            .RunOnUiThread(activity, () => {
                if (cancellationToken.IsCancellationRequested)
                    return;

                UserMessagingPlatform.ShowPrivacyOptionsForm(activity, dismissedListener);
            })
            .WaitAsync(cancellationToken)
            .Vhc();

        await dismissedListener.Task.WaitAsync(cancellationToken).Vhc();
    }

    private static async Task UpdateCore(Activity activity)
    {
        var consentInformation = UserMessagingPlatform.GetConsentInformation(activity);
        var updateListener = new InfoUpdateListener();
        var requestParameters = new ConsentRequestParameters.Builder().Build();

        // the limit from the request's dispatch on: a UI thread that never ran it held every waiter for good
        using var timeoutCancellationTokenSource = new CancellationTokenSource(InfoUpdateTimeout);
        var timeoutToken = timeoutCancellationTokenSource.Token;
        try {
            await AndroidUtils
                .RunOnUiThread(activity, () => {
                    // not past the limit, as the next ad's update then runs beside it
                    if (!timeoutToken.IsCancellationRequested)
                        consentInformation.RequestConsentInfoUpdate(
                            activity, requestParameters, updateListener, updateListener);
                })
                .WaitAsync(timeoutToken)
                .Vhc();

            await updateListener.Task.WaitAsync(timeoutToken).Vhc();
        }
        catch (OperationCanceledException ex) when (timeoutToken.IsCancellationRequested) {
            throw new TimeoutException("Google did not tell in time whether an ad consent is due.", ex);
        }
    }

    // A gathering whose window went, which the next one ends (lostToken), stops at whatever it waits for, and never
    // shows the form on the window that went, where it ended only its wait for the answer
    private static async Task GatherCore(Activity activity, CancellationToken lostToken)
    {
        try {
            await Update(activity, lostToken).Vhc();

            // the SDK shows the form only where one is due and not answered yet
            var dismissedListener = new FormDismissedListener();
            await AndroidUtils
                .RunOnUiThread(activity, () => {
                    if (!lostToken.IsCancellationRequested)
                        UserMessagingPlatform.LoadAndShowConsentFormIfRequired(activity, dismissedListener);
                })
                .WaitAsync(lostToken)
                .Vhc();

            await dismissedListener.Task.WaitAsync(lostToken).Vhc();
        }
        catch (OperationCanceledException) when (lostToken.IsCancellationRequested) {
            throw new AdException("The ad consent form's window went before the person answered it.");
        }
    }

    private class InfoUpdateListener : Java.Lang.Object,
        IConsentInformationOnConsentInfoUpdateSuccessListener, IConsentInformationOnConsentInfoUpdateFailureListener
    {
        private readonly TaskCompletionSource _completionSource = new();
        public Task Task => _completionSource.Task;

        public void OnConsentInfoUpdateSuccess()
        {
            _completionSource.TrySetResult();
        }

        public void OnConsentInfoUpdateFailure(FormError formError)
        {
            _completionSource.TrySetException(
                new AdException($"Could not learn whether an ad consent is due. {formError.Message}"));
        }
    }

    private class FormDismissedListener : Java.Lang.Object, IConsentFormOnConsentFormDismissedListener
    {
        private readonly TaskCompletionSource _completionSource = new();
        public Task Task => _completionSource.Task;

        public void OnConsentFormDismissed(FormError? formError)
        {
            if (formError == null)
                _completionSource.TrySetResult();
            else
                _completionSource.TrySetException(new AdException($"The ad consent form failed. {formError.Message}"));
        }
    }
}
