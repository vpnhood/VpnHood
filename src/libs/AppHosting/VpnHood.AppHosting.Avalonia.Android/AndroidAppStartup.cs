using System.Runtime.ExceptionServices;
using Android.OS;
// this file sits in a namespace called Avalonia, so the framework type needs an explicit name
using AvaloniaApplication = Avalonia.Application;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Android;

namespace VpnHood.AppHosting.Avalonia.Android;

// The app's and the UI's start, once per process: the part that takes a slow phone seconds runs on the pool, set going by
// the first activity whose window has drawn, or that stopped before; then, on the main thread, the UI's look, and what
// waited for it. Made with Avalonia's start, so its reporter's clock runs from there (AndroidAvaloniaApplication)
internal sealed class AndroidAppStartup<TUi>
    where TUi : IAvaloniaUi
{
    private readonly Handler _mainHandler =
        new(Looper.MainLooper ?? throw new InvalidOperationException("Android gave no main looper."));

    private readonly List<Action> _readyActions = []; // until the UI is ready
    private bool _isStarted;
    private bool _isReady;

    public AndroidStartReporter Reporter { get; } = new();

    public void Start()
    {
        if (_isStarted)
            return;

        _isStarted = true;
        _ = Task.Run(() => StartApp(CancellationToken.None));
    }

    public void WhenReady(Action action)
    {
        if (_isReady)
            _mainHandler.Post(action);
        else
            _readyActions.Add(action);
    }

    // On the pool, the part that takes a slow phone seconds. A failure is thrown on the main thread, where it ends the
    // process and is reported
    private async Task StartApp(CancellationToken cancellationToken)
    {
        try {
            await VpnHoodAndroidApp.StartAsync(cancellationToken).ConfigureAwait(false);
            AvaloniaUiHosting.VideoPlayer = new AndroidAssetVideoPlayer();
            await AvaloniaUiHosting.StartAsync<TUi>(VpnHoodApp.Instance.Api, VpnHoodApp.Instance.UiAssetProvider,
                cancellationToken).ConfigureAwait(false);

            _mainHandler.Post(LoadLook);
        }
        catch (Exception ex) {
            _mainHandler.Post(() => ExceptionDispatchInfo.Throw(ex));
        }
    }

    private void LoadLook()
    {
        var ui = AvaloniaApplication.Current as VpnHoodAvaloniaAppBase ??
                 throw new InvalidOperationException("Avalonia has not been started for the app's UI.");

        ui.LoadLook();
        _isReady = true;
        Reporter.AppStarted();

        foreach (var action in _readyActions)
            _mainHandler.Post(action);

        _readyActions.Clear();
    }
}
