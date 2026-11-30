using System.Runtime.InteropServices;
using VpnHood.AppLogic.Api.App;
using Windows.UI.Notifications;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Microsoft.UI.Windowing;
using VpnHood.AppLogic.App.WindowsTun;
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
    private static int _isMapped; // MAUI's mapping is the process's and cannot be taken back, so it is added once

    private readonly VpnHoodWindowsApp _windowsApp;
    private readonly VpnHoodApp _app;
    private AppWindow? _appWindow;
    private bool _disposed;

    // the app's window's close, which its owner (VpnHoodAppMaui) ends the app at
    internal event EventHandler? WindowClosing;

    // The platform's host this one started, which it disposes. Registered last, once nothing of its start can fail, so
    // no other thread finds it half made, and a start that failed leaves nothing registered.
    private VpnHoodAppMauiWindows(VpnHoodWindowsApp windowsApp) : base(register: false)
    {
        _windowsApp = windowsApp;
        _app = VpnHoodApp.Instance;
        UpdateIcon();
        _app.ConnectionStateChanged += ConnectionStateChanged;

        // customize main window: the mapping asks the host registered when MAUI maps a window
        if (Interlocked.Exchange(ref _isMapped, 1) == 0)
            WindowHandler.Mapper.AppendToMapping(nameof(IWindow), MapWindow);

        Register();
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
        if (IsInit)
            Instance.OnWindowMapped(handler);
    }

    // The app's own window, the first MAUI maps: another window the app opens is not the app's, and its end ends
    // nothing.
    private void OnWindowMapped(IWindowHandler handler)
    {
        if (_disposed || _appWindow != null)
            return;

        _appWindow = handler.PlatformView.GetAppWindow();

        //customize WinUI main window
        if (_appWindow != null) {
            _appWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;

            // the app goes with its window, through the host that owns this one: once the window is going, as a close
            // another handler cancels leaves it, and the app, up
            _appWindow.Destroying += OnAppWindowDestroying;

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

    protected virtual void ConnectionStateChanged(object? sender, EventArgs e)
    {
        UpdateIcon();
    }

    protected virtual void UpdateIcon()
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
            if (_appWindow != null)
                _appWindow.Destroying -= OnAppWindowDestroying;

            _windowsApp.Dispose();
        }

        base.Dispose(disposing);
    }
}
