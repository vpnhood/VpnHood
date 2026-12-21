using Android.Runtime;
using Avalonia.Android;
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
    private AndroidAppStartup<TUi>? _startup; // once Avalonia has been started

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
        if (_startup != null)
            return;

        // the start's clock runs from Avalonia's start, which Avalonia's own OnCreate is; Android's, under it, does nothing
        _startup = new AndroidAppStartup<TUi>();
        base.OnCreate();
    }

    private AndroidAppStartup<TUi> Startup =>
        _startup ?? throw new InvalidOperationException("Avalonia has not been started.");

    AndroidStartReporter IAndroidAvaloniaApplication.StartReporter => Startup.Reporter;

    void IAndroidAvaloniaApplication.StartUi() => Startup.Start();

    void IAndroidAvaloniaApplication.WhenUiReady(Action action) => Startup.WhenReady(action);

    /// <inheritdoc/>
    /// <remarks>It disposes the app first. Android calls it only on an emulator; a device ends the process without it.</remarks>
    public override void OnTerminate()
    {
        if (VpnHoodAndroidApp.IsInit)
            VpnHoodAndroidApp.Instance.Dispose();

        base.OnTerminate();
    }
}
