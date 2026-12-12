using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using Windows.UI.Notifications;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Windowing;
using VpnHood.AppLogic.App.WindowsTun;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.WebView;
using VpnHood.Core.Client.Devices.Abstractions;

// ReSharper disable once CheckNamespace
namespace VpnHood.AppHosting.Maui;

internal class VpnHoodAppMauiWindows : Singleton<VpnHoodAppMauiWindows>, IVpnHoodAppMaui
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, IntPtr packageFullName);

    private const int AppModelErrorNoPackage = 15700;

    // The taskbar badge is a packaged app's: an unpackaged one (WindowsPackageType None) has no identity
    // to badge, and Windows refuses its updater ("Element not found").
    private static readonly bool HasPackageIdentity = GetHasPackageIdentity();

    // A host's registration, its choice of window and its handler on it, and its end, one at a time: a window MAUI maps
    // while the host is disposed finds no host, and a host gone leaves no handler on its window
    private static readonly Lock MappingLock = new();
    private static int _isMapped; // MAUI's mapping is the process's and cannot be taken back, so it is added once

    private readonly VpnHoodWindowsApp _windowsApp;
    private readonly VpnHoodApp _app;
    private AppWindow? _appWindow;
    private bool _disposed;

    // the app's window's close, which its owner (VpnHoodAppMaui) ends the app at
    internal event EventHandler? WindowClosing;

    // The platform's host this one started, which it disposes. Registered whole, so no other thread finds it half made,
    // and before it takes a window MAUI mapped already, so the mapping misses none; a start that fails leaves nothing
    // registered.
    private VpnHoodAppMauiWindows(VpnHoodWindowsApp windowsApp) : base(register: false)
    {
        _windowsApp = windowsApp;
        _app = VpnHoodApp.Instance;
        UpdateIcon();
        _app.ConnectionStateChanged += ConnectionStateChanged;

        // customize main window: the mapping asks the host registered when MAUI maps a window
        if (Interlocked.Exchange(ref _isMapped, 1) == 0)
            WindowHandler.Mapper.AppendToMapping(nameof(IWindow), MapWindow);

        lock (MappingLock)
            Register();

        try {
            TakeMappedWindow();
        }
        catch {
            Dispose();
            throw;
        }
    }

    // The platform starts the app, as under any other UI - in this process, under the person's storage folder, which
    // holds its single-instance lock too - and it disconnects on the way out. In this process on purpose, to keep a
    // MAUI app simple: the tunnel runs here too, in the head's device, so the app runs elevated. A shipped Windows app
    // keeps the app in the machine service instead (VpnHood.AppHosting.Desktop.WindowsTun), its window unelevated. It
    // keeps no tray, so the app ends with its window.
    public static VpnHoodAppMauiWindows Init(AppInitParams initParams, IDevice device)
    {
        var storagePath = initParams.ResolveStoragePath();
        var windowsApp = VpnHoodWindowsApp.Init(initParams,
            new VpnHoodWindowsAppPaths { StoragePath = storagePath, LockFolderPath = storagePath }, device);

        // a host that fails ends the app it would own
        try {
            return new VpnHoodAppMauiWindows(windowsApp);
        }
        catch {
            windowsApp.Dispose();
            throw;
        }
    }

    private static void MapWindow(IWindowHandler handler, IWindow window)
    {
        lock (MappingLock) {
            if (IsInit)
                Instance.TakeAppWindow(handler);
        }
    }

    // A window MAUI mapped before this host was registered, which the mapping missed, on the windows' own thread,
    // where its handler may be read
    private void TakeMappedWindow()
    {
        if (Application.Current is not { } application)
            return;

        if (!application.Dispatcher.IsDispatchRequired) {
            TakeFirstMappedWindow();
            return;
        }

        // on the windows' thread a failure is logged: a throw there would end the process
        var isPosted = application.Dispatcher.Dispatch(() => VhInvoker.TryInvoke(
            "take the window MAUI mapped before the host", LogLevel.Error, TakeFirstMappedWindow));

        if (!isPosted)
            VhLogger.Instance.LogError(
                "Could not look for a window MAUI mapped before the host: its dispatcher has stopped.");
    }

    private void TakeFirstMappedWindow()
    {
        var handler = Application.Current?.Windows
            .Select(x => x.Handler)
            .OfType<IWindowHandler>()
            .FirstOrDefault();

        if (handler != null)
            lock (MappingLock)
                TakeAppWindow(handler);
    }

    // Under the mapping lock: the app's own window, the first MAUI maps, before this host or after it. Another window
    // the app opens is not the app's, and its end ends nothing.
    private void TakeAppWindow(IWindowHandler handler)
    {
        if (_disposed || _appWindow != null)
            return;

        _appWindow = handler.PlatformView.GetAppWindow();

        if (_appWindow != null) {
            // the app goes with its window, through the host that owns this one: once the window is going, as a close
            // another handler cancels leaves it, and the app, up. Followed first, before the window's look
            _appWindow.Destroying += OnAppWindowDestroying;

            _appWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
            _ = SetTitleBarColor(_appWindow.TitleBar);
        }
    }

    private void OnAppWindowDestroying(AppWindow sender, object args)
    {
        WindowClosing?.Invoke(this, EventArgs.Empty);
    }

    // the title bar in the theme's window background, once it is read; the wait comes back to the
    // window's thread
    private static async Task SetTitleBarColor(AppWindowTitleBar titleBar)
    {
        if ((await WebViewTheme.Colors).WindowBackgroundColor is not { } color)
            return;

        var bgColor = Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);
        titleBar.ButtonBackgroundColor = bgColor;
        titleBar.BackgroundColor = bgColor;
        titleBar.ForegroundColor = bgColor;
    }

    private void ConnectionStateChanged(object? sender, EventArgs e)
    {
        UpdateIcon();
    }

    private void UpdateIcon()
    {
        if (!HasPackageIdentity)
            return;

        // update icon and text
        var badgeValue = _app.State.ConnectionState switch
        {
            AppConnectionState.Connected => "available",
            AppConnectionState.None => "none",
            _ => "activity"
        };

        // see https://learn.microsoft.com/en-us/windows/apps/design/shell/tiles-and-notifications/badges
        var badgeXml = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeGlyph);
        var badgeElement = badgeXml.SelectSingleNode("badge") as Windows.Data.Xml.Dom.XmlElement;
        if (badgeElement == null)
            return;

        badgeElement.SetAttribute("value", badgeValue);
        var badgeNotification = new BadgeNotification(badgeXml);
        var badgeUpdater = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
        badgeUpdater.Update(badgeNotification);
    }

    private static bool GetHasPackageIdentity()
    {
        var length = 0;
        return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
    }

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // the one Init started, not VpnHoodWindowsApp.Instance, which may be a newer start's
        if (disposing) {
            _app.ConnectionStateChanged -= ConnectionStateChanged;
            _windowsApp.Dispose();
        }

        // off its window and the mapping in one step, so a window MAUI maps meanwhile finds no host being disposed
        lock (MappingLock) {
            if (_appWindow is { } appWindow)
                VhInvoker.TryInvoke("let the app's window go", LogLevel.Warning,
                    () => appWindow.Destroying -= OnAppWindowDestroying);

            base.Dispose(disposing);
        }
    }
}
