using System.Diagnostics.CodeAnalysis;
using Android.Content;
using Android.Content.PM;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using AndroidUri = Android.Net.Uri;

namespace VpnHood.AppLogic.Stores.GalaxyStore;

/// <summary>
/// Provides Galaxy Store's in-app review: Samsung's review broadcast, or its review link where Galaxy Store is too old
/// for the broadcast.
/// </summary>
/// <remarks>
/// The broadcast asks Galaxy Store whether the person may review the app - signed in to a Samsung account, with no review
/// of theirs in the last year - and gives the link to its review screen, which the app then opens; Galaxy Store has it
/// from 4.5.22.7. Only an install from Galaxy Store can be reviewed there.
/// </remarks>
public class GalaxyStoreInAppUserReviewProvider : IAppUserReviewProvider
{
    private const string GalaxyStorePackageName = "com.sec.android.app.samsungapps";
    private const string GalaxyStoreScheme = "samsungapps";
    private const string ReviewMetaDataName = "com.sec.android.app.samsungapps.review.inappReview";
    private const string RequestAuthorityAction = "com.sec.android.app.samsungapps.REQUEST_INAPP_REVIEW_AUTHORITY";
    private const string ResponseAuthorityAction = "com.sec.android.app.samsungapps.RESPONSE_INAPP_REVIEW_AUTHORITY";
    private const string RatingLink = GalaxyStoreScheme + "://AppRating/";
    private static readonly TimeSpan AuthorityTimeout = TimeSpan.FromSeconds(10);

    // Galaxy Store's answer names no request, so one request at a time, whose answer is then its own: two at once
    // could both take one answer and both open the screen
    private static readonly AsyncLock RequestLock = new();

    /// <inheritdoc/>
    /// <remarks>
    /// It completes once Galaxy Store's review screen is open, or with nothing shown where Galaxy Store gives the person
    /// no review: they reviewed the app in the last year, are not signed in, the store does not offer the app to them,
    /// or the app asked again within ten seconds.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Galaxy Store is not installed, did not answer in time, failed to answer (a parameter missing, its server's error,
    /// or a code Samsung does not document), answered with a link that is not its own, or could not open its review
    /// screen.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task RequestReview(IUiContext uiContext, CancellationToken cancellationToken)
    {
        var activity = ((AndroidUiContext)uiContext).Activity;
        var packageName = activity.PackageName ?? throw new InvalidOperationException("The app has no package name.");
        using var requestLock = await RequestLock.LockAsync(cancellationToken).Vhc();

        // a Galaxy Store too old for the broadcast takes the review link
        if (!IsReviewBroadcastSupported(activity)) {
            VhLogger.Instance.LogDebug("Galaxy Store has no review broadcast; opening its review link.");
            await OpenReviewScreen(activity, RatingLink + packageName, cancellationToken).Vhc();
            return;
        }

        var answer = await RequestAuthority(activity, packageName, cancellationToken).Vhc();
        if (!answer.HasAuthority) {
            if (!IsNoReviewCode(answer.ErrorCode))
                throw new InvalidOperationException(
                    $"Galaxy Store could not answer the review request. ErrorCode: {answer.ErrorCode}");

            VhLogger.Instance.LogDebug("Galaxy Store gives no review. ErrorCode: {ErrorCode}", answer.ErrorCode);
            return;
        }

        // only the store's own screen: the answer comes to an exported receiver, which any app could send to
        if (!IsGalaxyStoreLink(answer.DeeplinkUri))
            throw new InvalidOperationException("Galaxy Store's answer has no review link of its own.");

        await OpenReviewScreen(activity, answer.DeeplinkUri, cancellationToken).Vhc();
    }

    // Galaxy Store's codes for no review, the person's or the store's own reason; its other codes are failures: 1000, a
    // parameter missing, 2000, its server's error, and any code Samsung does not document
    private static bool IsNoReviewCode(int errorCode) => errorCode is
        0 or // the person may not review now, as with a review of theirs in the last year
        4002 or // the store does not offer the app to the person
        5000 or // the person is not signed in to a Samsung account
        100015; // the app asked within ten seconds of its last request, which had its answer

    // Galaxy Store's own metadata says whether it takes the broadcast
    private static bool IsReviewBroadcastSupported(Context context)
    {
        var packageManager = context.PackageManager ??
                             throw new InvalidOperationException("The app has no package manager.");
        try {
            var appInfo = packageManager.GetApplicationInfo(GalaxyStorePackageName, PackageInfoFlags.MetaData);
            return appInfo.MetaData?.GetInt(ReviewMetaDataName) > 0;
        }
        catch (PackageManager.NameNotFoundException ex) {
            throw new InvalidOperationException("Galaxy Store is not installed.", ex);
        }
    }

    // asks Galaxy Store whether the person may review the app, and waits for its answer
    private static async Task<AuthorityAnswer> RequestAuthority(Context context, string packageName,
        CancellationToken cancellationToken)
    {
        // a request already canceled sends nothing, as the store would count it against the next within ten seconds
        cancellationToken.ThrowIfCancellationRequested();

        // the app's own context, which outlives a window closed meanwhile: that window's end would unregister the
        // receiver itself, and the unregistering below would then throw
        var appContext = context.ApplicationContext ?? context;
        var receiver = new AuthorityReceiver();
        using var filter = new IntentFilter(ResponseAuthorityAction);
        // Galaxy Store, another app, sends the answer
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            appContext.RegisterReceiver(receiver, filter, ReceiverFlags.Exported);
        else
            appContext.RegisterReceiver(receiver, filter);

        try {
            // to Galaxy Store alone, and even where it has been stopped, as Android sends a broadcast to no stopped
            // app otherwise
            using var intent = new Intent(RequestAuthorityAction);
            intent.SetPackage(GalaxyStorePackageName);
            intent.AddFlags(ActivityFlags.IncludeStoppedPackages);
            intent.PutExtra("callerPackage", packageName);
            appContext.SendBroadcast(intent);

            return await receiver.Task
                .WaitAsync(AuthorityTimeout, cancellationToken)
                .Vhc();
        }
        catch (TimeoutException ex) {
            throw new InvalidOperationException("Galaxy Store did not answer the review request.", ex);
        }
        finally {
            appContext.UnregisterReceiver(receiver);
        }
    }

    // the store's scheme, or a page of Samsung's own
    private static bool IsGalaxyStoreLink([NotNullWhen(true)] string? link)
    {
        if (string.IsNullOrEmpty(link) || !Uri.TryCreate(link, UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme == GalaxyStoreScheme ||
               (uri.Scheme == Uri.UriSchemeHttps &&
                (uri.Host == "samsung.com" || uri.Host.EndsWith(".samsung.com", StringComparison.OrdinalIgnoreCase)));
    }

    // Samsung's own way to open the screen: the link, a fresh one on top, Galaxy Store even when stopped. A link of the
    // store's scheme goes to Galaxy Store alone, so no other app that claims the scheme takes it; a canceled request
    // opens nothing, even once queued for the UI thread.
    private static async Task OpenReviewScreen(Activity activity, string link, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try {
            await AndroidUtils.RunOnUiThread(activity, () => {
                cancellationToken.ThrowIfCancellationRequested();
                var uri = AndroidUri.Parse(link);
                using var intent = new Intent();
                intent.SetData(uri);
                if (string.Equals(uri?.Scheme, GalaxyStoreScheme, StringComparison.OrdinalIgnoreCase))
                    intent.SetPackage(GalaxyStorePackageName);

                intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.IncludeStoppedPackages);
                activity.StartActivity(intent);
            }).Vhc();
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException) {
            throw new InvalidOperationException("Galaxy Store could not open its review screen.", ex);
        }
    }

    private sealed class AuthorityAnswer
    {
        public required bool HasAuthority { get; init; }
        public string? DeeplinkUri { get; init; }
        public int ErrorCode { get; init; }
    }

    // Galaxy Store's answer: whether the person may review, and the link to its review screen
    private sealed class AuthorityReceiver : BroadcastReceiver
    {
        private readonly TaskCompletionSource<AuthorityAnswer> _taskCompletionSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AuthorityAnswer> Task => _taskCompletionSource.Task;

        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action != ResponseAuthorityAction)
                return;

            // an answer whose extras cannot be read, as another app's crafted one, is passed over: thrown here, it
            // would end the app
            try {
                _taskCompletionSource.TrySetResult(new AuthorityAnswer {
                    HasAuthority = intent.GetBooleanExtra("hasAuthority", false),
                    DeeplinkUri = intent.GetStringExtra("deeplinkUri"),
                    ErrorCode = intent.GetIntExtra("errorCode", 0)
                });
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not read Galaxy Store's review answer.");
            }
        }
    }
}
