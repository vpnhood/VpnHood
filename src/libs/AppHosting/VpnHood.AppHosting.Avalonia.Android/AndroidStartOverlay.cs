using Android.Views;
using Avalonia;
using Avalonia.Android;

namespace VpnHood.AppHosting.Avalonia.Android;

// One activity's start overlay: the launch screen's look, laid over the window at once in plain Android views, while
// the page is made under it; off once the page's first Avalonia frame has drawn, and the activity fully drawn one post
// later, as the window has drawn without it. The activity keeps its fully drawn source, which its events read from the
// start (IActivityEvent.FullyDrawn)
internal sealed class AndroidStartOverlay
{
    private readonly Activity _activity;
    private readonly AndroidStartReporter _reporter;
    private readonly TaskCompletionSource _fullyDrawn;
    private AndroidStartView? _view; // over the window until the page has drawn

    // On the window itself, over the content, which Avalonia sets anew as the page comes, and before the window's first
    // layout. Android 12's launch screen goes at once, as the overlay looks the same: by itself it fades the icon away
    // first
    public AndroidStartOverlay(Activity activity, AndroidStartReporter reporter, TaskCompletionSource fullyDrawn)
    {
        _activity = activity;
        _reporter = reporter;
        _fullyDrawn = fullyDrawn;
        var decorView = activity.Window?.DecorView as ViewGroup ??
                        throw new InvalidOperationException("The activity has no window.");

        _view = new AndroidStartView(activity);
        decorView.AddView(_view, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        if (OperatingSystem.IsAndroidVersionAtLeast(31))
            activity.SplashScreen.SetOnExitAnimationListener(new LaunchScreenRemover());
    }

    // while it lies over the window: until its removal, a post before the activity is fully drawn
    public bool IsShowing => _view != null;

    // the page Avalonia has just set as the activity's content, which the overlay leaves once its first frame has drawn
    public void WatchPage(Visual page)
    {
        var avaloniaView =
            _activity.FindViewById<ViewGroup>(global::Android.Resource.Id.Content)?.GetChildAt(0) as AvaloniaView ??
            throw new InvalidOperationException("The activity does not show Avalonia's view.");

        AvaloniaFrameWatcher.Watch(avaloniaView, page, Remove);
    }

    private void Remove()
    {
        (_view?.Parent as ViewGroup)?.RemoveView(_view);
        _view = null;

        // once the window has drawn without it, which a post waits for as it did for the first frame
        _activity.Window?.DecorView.Post(() => {
            if (!_fullyDrawn.TrySetResult())
                return; // the activity went before

            _reporter.PageShown();
            _activity.ReportFullyDrawn(); // Android's own measure of the start
        });
    }
}
