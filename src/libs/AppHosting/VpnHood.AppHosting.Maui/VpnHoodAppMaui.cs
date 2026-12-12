using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.App;
using VpnHood.Core.Client.Devices.Abstractions;

namespace VpnHood.AppHosting.Maui;

/// <summary>Provides the app under a MAUI UI.</summary>
/// <remarks>
/// The platform's own start runs the app, from the same init params as every head; a UI package never starts it. On
/// Windows, closing the app's window disposes it.
/// </remarks>
public class VpnHoodAppMaui : Singleton<VpnHoodAppMaui>, IVpnHoodAppMaui
{
    private readonly IVpnHoodAppMaui _appMaui;
    private bool _disposed;

    // the platform's host, which it disposes; registered once it holds it, so no other thread finds it half made
    private VpnHoodAppMaui(IVpnHoodAppMaui appMaui) : base(register: false)
    {
        _appMaui = appMaui;
#if WINDOWS
        if (appMaui is VpnHoodAppMauiWindows appMauiWindows)
            appMauiWindows.WindowClosing += (_, _) => Dispose();
#endif
        Register();
    }

    /// <summary>Gets the app's API, the contract every UI uses, in this process.</summary>
    /// <exception cref="InvalidOperationException">
    /// The app has not started or was disposed, as in an Android process other than the app's own.
    /// </exception>
    public VpnHoodApi Api => _disposed
        ? throw new InvalidOperationException("The app under the MAUI UI has been disposed.")
        : VpnHoodApp.Instance.Api;

    /// <summary>Starts the app under a MAUI UI, once: a disposed host lets another start.</summary>
    /// <param name="initParams">The head's init params.</param>
    /// <param name="device">
    /// On Windows, the head's device, which runs the VPN service in the app's one process, as a MAUI app there has no
    /// service; on Android, <see langword="null"/>, as Android starts the VPN service itself.
    /// </param>
    /// <returns>The app.</returns>
    /// <exception cref="OverflowException">A duration in a built-in access key is out of range.</exception>
    /// <exception cref="System.IO.InvalidDataException">A built-in access key decodes to JSON <c>null</c>.</exception>
    /// <exception cref="System.Text.Json.JsonException">A built-in access key holds no valid access key.</exception>
    /// <exception cref="NotSupportedException">A built-in access key's version is not one the app reads.</exception>
    /// <exception cref="FormatException">
    /// A built-in access key is no valid Base64, or an endpoint or a duration in it is not valid.
    /// </exception>
    /// <exception cref="VpnHood.Core.Common.Exceptions.AnotherInstanceIsRunningException">
    /// Another instance of the app holds the lock.
    /// </exception>
    /// <exception cref="ArgumentException">On Android, a device is given.</exception>
    /// <exception cref="ArgumentNullException">On Windows, no device is given.</exception>
    /// <exception cref="PlatformNotSupportedException">The platform is neither Android nor Windows.</exception>
    /// <exception cref="InvalidOperationException">
    /// The app has started already; the init params name no storage folder, or the platform has no local app data folder;
    /// or, on Android, the process's or the package's name cannot be read, Android names no cache folder or no folder kept
    /// out of backups, or, with the debug mode on, Android names no files folder or the storage folder is not directly in
    /// it.
    /// </exception>
    /// <remarks>
    /// On Android the app starts only in the app's own process. An ad provider that names countries both to include and to
    /// exclude fails the start. A start that fails leaves nothing registered, so the head may call it again.
    /// </remarks>
    public static VpnHoodAppMaui Init(AppInitParams initParams, IDevice? device = null)
    {
        if (IsInit)
            throw new InvalidOperationException("The app has started already under a MAUI UI.");

        var appMaui = CreateMauiApp(initParams, device);

        // a host that fails, as one whose registration loses to another's, ends the platform's host it would own
        try {
            return new VpnHoodAppMaui(appMaui);
        }
        catch {
            appMaui.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// With <paramref name="disposing"/>, it disposes the app it started, and no other: on Android the VPN goes on, as
    /// Android runs the VPN service itself; on Windows the head's device stops it. A second call does nothing.
    /// </remarks>
    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        if (disposing)
            _appMaui.Dispose();

        base.Dispose(disposing);
    }

    internal static IVpnHoodAppMaui CreateMauiApp(AppInitParams initParams, IDevice? device = null)
    {
#if ANDROID
        return device is null
            ? VpnHoodAppMauiAndroid.Init(initParams)
            : throw new ArgumentException("Android starts the VPN service itself: a MAUI app there hands no device.",
                nameof(device));
#elif WINDOWS
        return VpnHoodAppMauiWindows.Init(initParams, device ??
            throw new ArgumentNullException(nameof(device),
                "A MAUI app on Windows runs the VPN service in its own process: hand its device (WindowsInProcessDevice)."));
#else
        throw new PlatformNotSupportedException();
#endif
    }
}
