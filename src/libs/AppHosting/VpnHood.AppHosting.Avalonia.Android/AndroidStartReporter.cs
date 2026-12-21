using Android.OS;
using VpnHood.AppLogic.App;

namespace VpnHood.AppHosting.Avalonia.Android;

// How long the process's first opening took, told once to the app's usage data: as the page is on the screen, or, where the
// opening ends before, as it does, once the app has started. On the main thread alone
internal sealed class AndroidStartReporter
{
    // a process older than this was begun for something else, as a library's job, and not for this opening; a slow phone
    // needs seconds from the process to its activity
    private static readonly TimeSpan MaxProcessTime = TimeSpan.FromSeconds(20);

    private readonly TimeSpan _openTime;
    private readonly bool _isCold;
    private TimeSpan? _windowTime;
    private TimeSpan? _appTime;
    private TimeSpan? _leftTime;
    private bool _isReported;

    public AndroidStartReporter()
    {
        var now = GetClock();
        var processTime = TimeSpan.FromMilliseconds(Process.StartElapsedRealtime);
        _isCold = now - processTime < MaxProcessTime;
        _openTime = _isCold ? processTime : now;
    }

    private static TimeSpan GetClock() => TimeSpan.FromMilliseconds(SystemClock.ElapsedRealtime());

    private TimeSpan GetElapsed() => GetClock() - _openTime;

    public void WindowShown()
    {
        if (_leftTime == null)
            _windowTime ??= GetElapsed();
    }

    public void AppStarted()
    {
        _appTime = GetElapsed();
        if (_leftTime != null)
            Report(pageTime: null);
    }

    public void PageShown()
    {
        Report(GetElapsed());
    }

    // the person left, or Android stopped the opening, as with the screen off
    public void PersonLeft()
    {
        _leftTime ??= GetElapsed();
        Report(pageTime: null);
    }

    // not before the app has started, whose usage data it is
    private void Report(TimeSpan? pageTime)
    {
        if (_isReported || _appTime is not { } appTime)
            return;

        _isReported = true;
        VpnHoodApp.Instance.TrackStart(new AppStartTimes {
            Window = _windowTime,
            App = appTime,
            Page = pageTime,
            Left = _leftTime,
            IsCold = _isCold
        });
    }
}
