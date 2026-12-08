using Android.Content;
using Android.Views;
using Android.Webkit;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App.Android;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using Uri = System.Uri;

using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// In-app viewer for the on-device report/log — the loopback URL the page opens via window.open (e.g. the
// "open log" button). Mirrors the iOS report viewer: shows the report in a full-screen dialog WebView with a
// find-on-page bar (Search) and an export action (Share), instead of kicking the user out to an external
// browser that can't reach the loopback server. Every request carries the local token as its header, which
// the API asks for. Uses only framework APIs — no extra dependencies.
internal sealed class AndroidReportViewer
{
    private readonly IActivityEvent _activityEvent;
    private readonly Activity _activity;
    private readonly Uri _reportUri;
    private readonly Dictionary<string, string> _headers;
    private readonly NativeWebView _webView;
    private readonly Dialog _dialog;
    private readonly TextView _matchCountView;
    private readonly LinearLayout _findBar;
    private bool _isClosed;

    private AndroidReportViewer(IActivityEvent activityEvent, Uri reportUri, string? token)
    {
        var activity = activityEvent.Activity;
        _activityEvent = activityEvent;
        _activity = activity;
        _reportUri = reportUri;
        _headers = token != null ? new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" } : [];

        _webView = new NativeWebView(activity);
        _webView.Settings.JavaScriptEnabled = false; // the report is plain text; no JS needed
        _webView.SetFindListener(new FindListener(OnFindResult));

        _matchCountView = new TextView(activity);
        _findBar = BuildFindBar();

        var root = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        root.AddView(BuildTopBar(), MatchWrap());
        root.AddView(_findBar, MatchWrap());
        root.AddView(_webView,
            new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0) { Weight = 1 });

        _dialog = new Dialog(activity);
        _dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        _dialog.SetContentView(root);
        _dialog.Window?.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        _webView.SetWebViewClient(new AndroidReportViewerClient(Close));
        _dialog.DismissEvent += (_, _) => Close();

        // a viewer still up at its activity's end is closed with it: Android would take its window away without a
        // dismissal, and its web view would live on
        activityEvent.DestroyEvent += ActivityEvent_Destroy;
    }

    // A failed show is logged, not thrown: the page's callback that shows the viewer would end the app with it
    public static void Show(IActivityEvent activityEvent, Uri reportUri, string? token)
    {
        var viewer = new AndroidReportViewer(activityEvent, reportUri, token);
        try {
            viewer._webView.LoadUrl(reportUri.ToString(), viewer._headers);
            viewer._dialog.Show();
        }
        catch (Exception ex) {
            viewer.Close(); // a viewer that never showed gets no dismissal
            VhLogger.Instance.LogError(ex, "Could not show the report viewer.");
        }
    }

    private void ActivityEvent_Destroy(object? sender, EventArgs e)
    {
        Close();
    }

    // The viewer's one end, run once, by whichever comes first: its dismissal, its render process's end, its activity's
    // end or a show that failed. A web view lives on with its page until Destroy, which comes after it has left its view
    // tree. On the UI thread alone
    private void Close()
    {
        if (_isClosed)
            return;

        _isClosed = true;
        _activityEvent.DestroyEvent -= ActivityEvent_Destroy;

        // a dismissal throws for a window Android took away, and nothing may throw out of these callbacks
        VhInvoker.TryInvoke("close the report viewer", LogLevel.Error, _dialog.Dismiss);
        (_webView.Parent as ViewGroup)?.RemoveView(_webView);
        _webView.Destroy();
    }

    private LinearLayout BuildTopBar()
    {
        var bar = new LinearLayout(_activity) { Orientation = Orientation.Horizontal };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(4), Dp(4), Dp(4), Dp(4));

        var closeBtn = IconButton(global::Android.Resource.Drawable.IcMenuCloseClearCancel);
        closeBtn.Click += (_, _) => _dialog.Dismiss();

        var title = new TextView(_activity) { Text = ReportFileName() };
        title.SetPadding(Dp(8), 0, Dp(8), 0);

        var searchBtn = IconButton(global::Android.Resource.Drawable.IcMenuSearch);
        searchBtn.Click += (_, _) => ToggleFindBar();

        // Jump to the end of the report: a log's newest lines are its last ones, and dragging through a long
        // log to reach them is tedious. PageDown(bottom: true) is the WebView's own jump-to-end, so it needs
        // no JavaScript (which stays disabled here). The framework has no "go to end" drawable, so the
        // skip-to-next media icon (a triangle resting on a bar) is turned a quarter turn into a downward
        // jump-to-the-end arrow — keeping the bar on stock icons of one style instead of a stray legacy one.
        var jumpToEndBtn = IconButton(global::Android.Resource.Drawable.IcMediaNext);
        jumpToEndBtn.Rotation = 90f;
        jumpToEndBtn.Click += (_, _) => _webView.PageDown(bottom: true);

        // Re-fetch the report from its (loopback) source and reload, so the user can pull the latest log
        // without closing and reopening the viewer. The WebView loads straight from the URL, so a fresh
        // LoadUrl re-requests it — no separate download step is needed (unlike the iOS viewer).
        var refreshBtn = IconButton(global::Android.Resource.Drawable.IcPopupSync);
        refreshBtn.Click += (_, _) => _webView.LoadUrl(_reportUri.ToString(), _headers);

        var shareBtn = IconButton(global::Android.Resource.Drawable.IcMenuShare);
        shareBtn.Click += (_, _) => _ = ShareAsync(CancellationToken.None);

        bar.AddView(closeBtn);
        bar.AddView(title);
        bar.AddView(new Space(_activity),
            new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent) { Weight = 1 });
        bar.AddView(searchBtn);
        bar.AddView(jumpToEndBtn);
        bar.AddView(refreshBtn);
        bar.AddView(shareBtn);
        return bar;
    }

    private LinearLayout BuildFindBar()
    {
        var bar = new LinearLayout(_activity) {
            Orientation = Orientation.Horizontal,
            Visibility = ViewStates.Gone
        };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(8), Dp(4), Dp(8), Dp(4));

        var input = new EditText(_activity) { Hint = "Find in page" };
        input.SetSingleLine(true);
        input.TextChanged += (_, _) => {
            var query = input.Text ?? "";
            if (string.IsNullOrEmpty(query))
                _webView.ClearMatches();
            else
                _webView.FindAllAsync(query);
        };

        var prev = new Button(_activity) { Text = "‹" };
        prev.Click += (_, _) => _webView.FindNext(false);

        var next = new Button(_activity) { Text = "›" };
        next.Click += (_, _) => _webView.FindNext(true);

        bar.AddView(input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent) { Weight = 1 });
        bar.AddView(_matchCountView);
        bar.AddView(prev);
        bar.AddView(next);
        return bar;
    }

    private void ToggleFindBar()
    {
        if (_findBar.Visibility == ViewStates.Visible) {
            _findBar.Visibility = ViewStates.Gone;
            _webView.ClearMatches();
        }
        else {
            _findBar.Visibility = ViewStates.Visible;
        }
    }

    private void OnFindResult(int activeMatchOrdinal, int numberOfMatches)
    {
        _matchCountView.Text = numberOfMatches > 0 ? $"{activeMatchOrdinal + 1}/{numberOfMatches}" : "0/0";
    }

    // Export the report as an actual file (content:// via ReportFileProvider), never as raw text: handing over
    // the whole log as Intent.ExtraText makes text-first apps (e.g. Telegram) paste the entire huge log and can
    // exceed the intent transaction limit. The loopback address is shared with nobody, a browser included: it
    // asks for the token, which no browser can send.
    private async Task ShareAsync(CancellationToken cancellationToken)
    {
        try {
            // ReSharper disable once ShortLivedHttpClient
            // we rarely use it and don't want to keep a static instance around;
            using var httpClient = new HttpClient();
            foreach (var header in _headers)
                httpClient.DefaultRequestHeaders.Add(header.Key, header.Value);
            var content = await httpClient.GetByteArrayAsync(_reportUri, cancellationToken);
            var contentUri = await ReportFileProvider.SaveAndGetUri(_activity, ReportFileName(), content,
                cancellationToken);

            var intent = new Intent(Intent.ActionSend);
            intent.SetType("text/plain");
            intent.PutExtra(Intent.ExtraSubject, ReportFileName());
            intent.PutExtra(Intent.ExtraStream, contentUri);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            _activity.StartActivity(Intent.CreateChooser(intent, "Share log"));
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Failed to share the report.");
        }
    }

    private string ReportFileName()
    {
        var name = Path.GetFileName(_reportUri.LocalPath);
        return string.IsNullOrEmpty(name) ? "report.txt" : name;
    }

    private ImageButton IconButton(int drawableRes)
    {
        var button = new ImageButton(_activity);
        button.SetImageResource(drawableRes);
        button.SetBackgroundColor(global::Android.Graphics.Color.Transparent);
        var size = Dp(40);
        button.LayoutParameters = new LinearLayout.LayoutParams(size, size);
        return button;
    }

    private int Dp(int dp) => (int)(dp * _activity.Resources!.DisplayMetrics!.Density);

    private static LinearLayout.LayoutParams MatchWrap() =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

    // Bridges the WebView's native find callback to the match-count label.
    private sealed class FindListener(Action<int, int> onResult) : Java.Lang.Object, NativeWebView.IFindListener
    {
        public void OnFindResultReceived(int activeMatchOrdinal, int numberOfMatches, bool isDoneCounting)
        {
            if (isDoneCounting)
                onResult(activeMatchOrdinal, numberOfMatches);
        }
    }
}
