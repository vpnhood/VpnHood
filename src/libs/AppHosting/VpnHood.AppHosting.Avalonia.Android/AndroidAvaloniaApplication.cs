using System.Runtime.ExceptionServices;
using Android.OS;
using Android.Runtime;
using Avalonia.Android;
// this file sits in a namespace called Avalonia, so the framework type needs an explicit name
using AvaloniaApplication = Avalonia.Application;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Android;

namespace VpnHood.AppHosting.Avalonia.Android;

/// <summary>
/// Represents the Avalonia UI's application on Android: a head's application derives from it, says how its app starts
/// (<see cref="CreateInitParams"/>), and carries only what the system reads, its <c>[Application]</c> attribute.
/// </summary>
/// <remarks>
/// Android makes it in every process of the package, the VPN service's and the Quick Settings tile's too, and in the app's
/// own also for a library's job, with nobody looking: so it starts neither the app nor Avalonia, which start with the
/// first activity (<see cref="AndroidAvaloniaMainActivity{TUi}"/>). A head that must do something before all this
/// overrides <see cref="OnCreate"/> and calls this one after; a tracker needs nothing there, only its factory in the
/// app's options.
/// </remarks>
/// <typeparam name="TUi">The UI's application.</typeparam>
/// <param name="javaReference">The handle of the Java object.</param>
/// <param name="transfer">How the handle is owned.</param>
public abstract class AndroidAvaloniaApplication<TUi>(IntPtr javaReference, JniHandleOwnership transfer)
    : AvaloniaAndroidApplication<TUi>(javaReference, transfer), IAndroidAvaloniaApplication
    where TUi : VpnHoodAvaloniaAppBase, IAvaloniaUi, new()
{
    private readonly Handler _mainHandler =
        new(Looper.MainLooper ?? throw new InvalidOperationException("Android gave no main looper."));

    private AndroidStartReporter? _startReporter; // once Avalonia has been started
    private bool _isUiStarted;
    private bool _isUiReady;
    private readonly List<Action> _uiReadyActions = []; // until the UI is ready

    /// <summary>Creates the head's init params, asked for only in the app's own process.</summary>
    /// <returns>The init params.</returns>
    protected abstract AppInitParams CreateInitParams();

    /// <inheritdoc/>
    /// <remarks>It sets the process up, its log and the report of an error nobody catches, and starts nothing.</remarks>
    /// <exception cref="InvalidOperationException">The process's identity cannot be read.</exception>
    public override void OnCreate()
    {
        VpnHoodAndroidApp.SetUp(CreateInitParams);
    }

    void IAndroidAvaloniaApplication.StartAvalonia()
    {
        if (_startReporter != null)
            return;

        // Avalonia's own OnCreate is its start; Android's, under it, does nothing
        _startReporter = new AndroidStartReporter();
        base.OnCreate();
    }

    private AndroidStartReporter StartReporter => _startReporter ??
                                                  throw new InvalidOperationException("Avalonia has not been started.");

    AndroidStartReporter IAndroidAvaloniaApplication.StartReporter => StartReporter;

    void IAndroidAvaloniaApplication.StartUi()
    {
        if (_isUiStarted)
            return;

        _isUiStarted = true;
        _ = Task.Run(() => StartApp(CancellationToken.None));
    }

    void IAndroidAvaloniaApplication.WhenUiReady(Action action)
    {
        if (_isUiReady)
            _mainHandler.Post(action);
        else
            _uiReadyActions.Add(action);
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
        _isUiReady = true;
        StartReporter.AppStarted();

        foreach (var action in _uiReadyActions)
            _mainHandler.Post(action);

        _uiReadyActions.Clear();
    }

    /// <inheritdoc/>
    /// <remarks>It disposes the app first. Android calls it only on an emulator; a device ends the process without it.</remarks>
    public override void OnTerminate()
    {
        if (VpnHoodAndroidApp.IsInit)
            VpnHoodAndroidApp.Instance.Dispose();

        base.OnTerminate();
    }
}
