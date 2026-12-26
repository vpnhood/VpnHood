using Android.Content;
using Android.Content.PM;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.Devices.Android.Utils;

namespace VpnHood.AppLogic.Accounts.Web.Android;

/// <summary>
/// Stands between the app and the page in the browser, with nothing to see of its own: it opens the page, and is what
/// Android comes back to as the page closes. So it knows a page that brought an answer, as the tab's own result or by
/// <see cref="WebCallbackActivity"/>, from one that its person left.
/// </summary>
[Activity(
    Exported = false,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@android:style/Theme.Translucent.NoTitleBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize |
                           ConfigChanges.ScreenLayout | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden |
                           ConfigChanges.UiMode)]
internal sealed class WebPageActivity : Activity
{
    private const string PageExtra = "page";
    private const string CallbackSchemeExtra = "callback-scheme";
    private const string IsPageOpenState = "is-page-open";
    private const int PageRequestCode = 1;

    // A browser with Auth Tabs, as Chrome from 137 on, shows the page in one for these two: a tab that nobody can put aside,
    // as a Custom Tab goes into a small window or into the browser, where this activity takes it for closed. The address
    // of the scheme comes back as the tab's result, and no other app gets it.
    private const string AuthTabExtra = "androidx.browser.auth.extra.LAUNCH_AUTH_TAB";
    private const string AuthTabSchemeExtra = "androidx.browser.auth.extra.REDIRECT_SCHEME";

    // Any other browser with Custom Tabs shows it in one where this extra is there, whatever its value, and one without
    // them opens it as it does a link.
    private const string CustomTabExtra = "android.support.customtabs.extra.SESSION";

    // the one sign-in that waits; none in a process that Android started anew while the page was open, whose answer is kept
    // until it is asked for
    private static WebPageWait? _wait;
    private static Uri? _lateAnswer;
    private bool _isPageOpen;

    public static async Task<Uri> Show(Activity activity, Uri pageUri, string callbackScheme, Func<Uri, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        var wait = new WebPageWait(isAnswer);
        Interlocked.Exchange(ref _wait, wait)?.SetException(CreateClosed());
        try {
            await AndroidUtils.RunOnUiThread(activity, () => {
                cancellationToken.ThrowIfCancellationRequested();
                using var intent = new Intent(activity, typeof(WebPageActivity));
                intent.PutExtra(PageExtra, pageUri.AbsoluteUri);
                intent.PutExtra(CallbackSchemeExtra, callbackScheme);
                activity.StartActivity(intent);
            }).ConfigureAwait(false);

            // the caller waits no more: the page stays with its person, and what it brings then is nobody's
            await using var cancellation = cancellationToken.Register(() => wait.Cancel(cancellationToken));
            return await wait.Answer.ConfigureAwait(false);
        }
        finally {
            Interlocked.CompareExchange(ref _wait, null, wait);
        }
    }

    /// <summary>The answer that no sign-in of this process waits for, which is given once, or <see langword="null"/>.</summary>
    public static Uri? TakeLateAnswer()
    {
        return Interlocked.Exchange(ref _lateAnswer, null);
    }

    /// <summary>
    /// Whether an address that opened the app may be the page's answer: the one that waits says so, and where none waits, as in
    /// a process that began with it, whoever takes it does (<see cref="TakeLateAnswer"/>).
    /// </summary>
    public static bool IsExpected(global::Android.Net.Uri callbackUri)
    {
        return Volatile.Read(ref _wait) is not { } wait ||
               (Uri.TryCreate(callbackUri.ToString(), UriKind.Absolute, out var uri) && wait.IsAnswer(uri));
    }

    /// <summary>The intent that brings the page's answer here, and closes the page over this activity.</summary>
    public static Intent CreateAnswerIntent(Context context, global::Android.Net.Uri callbackUri)
    {
        var intent = new Intent(context, typeof(WebPageActivity));
        intent.SetData(callbackUri);
        intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        return intent;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _isPageOpen = savedInstanceState?.GetBoolean(IsPageOpenState) == true;
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(IsPageOpenState, _isPageOpen);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Intent = intent;

        // another sign-in began while the page of the one before was open
        if (intent?.HasExtra(PageExtra) == true)
            _isPageOpen = false;
    }

    // The tab's own result, which comes just before OnResume. Any other tab has none, whatever its person did.
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PageRequestCode && resultCode == Result.Ok && data?.Data is { } callbackUri)
            Answer(callbackUri);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (Intent?.Data is { } callbackUri)
            Answer(callbackUri);
        else if (!_isPageOpen && TryOpenPage())
            return;

        // no page is left that could answer: whoever waits still hears that it was closed
        Interlocked.Exchange(ref _wait, null)?.SetException(CreateClosed());
        Finish();
    }

    // It came from outside the app: what the sign-in that waits doesn't know as its answer is none, as one of a page before.
    private static void Answer(global::Android.Net.Uri callbackUri)
    {
        if (!Uri.TryCreate(callbackUri.ToString(), UriKind.Absolute, out var uri))
            return;

        var wait = Volatile.Read(ref _wait);
        if (wait == null)
            Volatile.Write(ref _lateAnswer, uri);
        else if (wait.IsAnswer(uri) && Interlocked.CompareExchange(ref _wait, null, wait) == wait)
            wait.SetAnswer(uri);
    }

    // False where the page can't be opened, or nobody waits for it any more.
    private bool TryOpenPage()
    {
        if (_wait == null || Intent?.GetStringExtra(PageExtra) is not { } page)
            return false;

        try {
            using var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(page));
            using var customTab = new Bundle();
            customTab.PutBinder(CustomTabExtra, null);
            intent.PutExtras(customTab);
            intent.PutExtra(AuthTabExtra, true);
            intent.PutExtra(AuthTabSchemeExtra, Intent.GetStringExtra(CallbackSchemeExtra));

            // chosen by an address of no site: the person's browser, never an app that opens this site's links
            using var browser = new Intent(Intent.ActionView, global::Android.Net.Uri.FromParts("https", "", null));
            browser.AddCategory(Intent.CategoryBrowsable);
            intent.Selector = browser;
            StartActivityForResult(intent, PageRequestCode);
            _isPageOpen = true;
            return true;
        }
        catch (ActivityNotFoundException ex) {
            Interlocked.Exchange(ref _wait, null)?.SetException(
                new NotSupportedException("The device has no browser to show the page in.", ex));

            return false;
        }
    }

    private static UserCanceledException CreateClosed()
    {
        return new UserCanceledException("The sign-in's page was closed.");
    }
}
