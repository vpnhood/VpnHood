# VpnHood.AppHosting.WebView

Shared, platform-neutral hosting for a UI drawn as a web page (the page served by
`VpnHoodAppWebHost` and shown in a native web view). One controller holds **all** the
hosting business logic; each OS supplies only a thin adapter for the native web-view mechanics.

## Why

Every platform used to re-implement the same logic — start the web server, compute the launch
URL, show a spinner, show an error page, reload when the server self-heals, run the recovery
state machine, forward resume. Only the *native web-view calls* actually differed. This project
extracts the common part so a new platform (MAUI, Mac Catalyst, WinRT, …) is just one adapter.

## Pattern: composition (Bridge), not a base class

Each OS host already inherits a platform type it can't give up (`UIViewController`, an Android
activity handler), and C# has no multiple inheritance. So
the shared logic is a **controller** (`WebViewHost`) that talks to a per-OS **adapter**
(`IWebView`). The host creates the adapter + controller and forwards native lifecycle calls.

```
 OS host (UIViewController / Activity handler / Window / ContentPage)
   ├─ owns → WebViewHost        (SHARED business logic — this project)
   │            └─ drives → IWebView   (the ONLY per-OS code)
   └─ forwards native lifecycle (create / resume / destroy) to the host
```

## Types

- **`IWebView`** — the per-OS surface: `Initialize`, `Load(Uri)`, `SetLoading(bool)`,
  `ShowError(string)`, `Post(Action)` (marshal to the UI thread), and events `PageLoaded`,
  `LoadFailed`, `ContentProcessGone`. Threading contract: the host calls these on the UI thread and
  expects the events on the UI thread. Adapters only report; they never decide.
- **`WebViewHost`** — owns server `Init`, the launch URL (the web host's address, which carries the web root's hash, plus an
  optional `LaunchUrlBuilder` hook), resume→`AppUiContext.NotifyResumed()`, and reload after a
  failure or server restart.
- **`IWebViewPageHost`** — what the controller needs of the page's server: `EnsureStarted` (the
  address to load) and `Restarted` (bound again: load the page again). `AppWebViewPageHost` is the
  app's own web host as one, where the app runs in the host's process.
- **`WebViewHostOptions`** — `LaunchUrlBuilder`.

## Keeping the server up (in `VpnHoodAppWebHost`)

Three small mechanisms, each tied to a concrete signal. There is deliberately no periodic connect
probe: one that times out on a busy or dozing device restarts a healthy server, and every restart
kills whatever the web view is loading at that moment (blank page, or the old "user interface is
not responding" screen).

1. **Watchdog** — a 5 s timer restarts the listener when `IsListening` is false. CavemanTcp clears
   the flag when its accept loop exits, so this only ever restarts a listener that is actually gone.
   After a successful restart, `Restarted` makes the native host reload the page, including assets
   whose loading was interrupted after the main document finished.
2. **Resume probe** — the server subscribes to `AppUiContext.OnResumed` itself. iOS suspends the
   process and can close the loopback socket meanwhile while the accept loop still believes it is
   listening, so one real connect per resume, restart if it fails. The host then reloads as in 1.
3. **Load again after a failure** (in `WebViewHost`) — `LoadFailed` (main-document connection
   failure) or `ContentProcessGone` makes the host give the server one real connect check (a failed
   load is a concrete "unreachable" signal, and the flag can lie after an iOS suspension), then load
   the page again after 1 s (Android rebuilds its WebView before reporting). The delay is the only bound: a listener that keeps failing is retried
   every second instead of dead-ending on an error screen, and the watchdog has brought it back by
   then. The fatal error screen is reserved for `Start()` throwing (the server cannot bind at all).

Recovery lives in the native host; `index.html` has no bundle-error reload handler. A successful
server restart reloads the whole document after 1 s, coalescing with any pending failure reload.
This covers assets interrupted by a server outage; it does not detect arbitrary bundle failures
while the server remains healthy. A full reload resets the current route and unsaved UI state.

## Adding / owning a platform

1. Implement `IWebView` wrapping the native web view; raise the events from its navigation
   callbacks (drop cancelled/superseded loads, e.g. iOS `NSURLErrorCancelled -999`).
2. In the OS host: construct the adapter, `new WebViewHost(adapter, pageHost)` - the page's server:
   the app's own `LocalWebHost` in an `AppWebViewPageHost` when the app runs in this process, or on
   a desktop the address its service hands the window (`DesktopWebViewPageHost`, WebView.Windows) -
   call `Start()` on create, `OnResume()` from the platform's foreground/resume hook, `Dispose()` on
   teardown.
3. Keep OS-only chrome (safe area, status bar, tray icon, hardware back, window state) in the host.

## Current adapters

| Platform | Adapter | Host | Web view |
|---|---|---|---|
| iOS | `IosWebView` (WebView.Ios) | `IosWebViewController` | `WKWebView` |
| Android | `AndroidWebView` (WebView.Android) | `AndroidWebViewMainActivityHandler` | `Android.Webkit.WebView` |
| Windows | `WindowsWebView` (WebView.Windows) | `WebViewMainWindow`, run by `WindowsWebViewUi` - the `IDesktopUi` a Windows head names - over the service's address | WebView2 in a Win32 window, no WPF |

## A mobile head's classes

A head constructs none of the above. The OS creates its classes, so they derive from the web view
UI's own: on Android its `Application` from `AndroidWebViewApplication` and its launcher activity
from `AndroidWebViewMainActivity`; on iOS its `AppDelegate` from `IosWebViewAppDelegate`, which gives
every window scene an `IosWebViewSceneDelegate` with an `IosWebViewController` as its root. Each
starts the app from the head's init params (`CreateInitParams`), and the head carries only what
the OS reads - its attributes, its `[Register]` name, its access keys.

## Build / verification status

- **iOS** — built Release and device-verified (launches, server starts, background→foreground
  recovers).
- **Windows** — WebView2 in a Win32 window, no WPF (2026-10-06): `WindowsWebViewUi` run in `dev` on
  the dev machine and the Windows VM shows the page with its focus on each activation, opens the
  log link in a window of its own, comes back when asked, ends on the host's cancel, shows the one message, and fits 1366x768 in landscape. The WPF window it
  replaced ran over a service (2026-09-23). WebView2's browser process ended under an open log window (2026-12-07,
  the Windows 10 VM): the page and the log window come back, also where the first two tries to make the web view
  again fail; a log window whose load fails, as on an HTTP error, closes, but not one whose slow first load a reload
  replaces. Still to try: the runtime-missing fallback, a display change, the taskbar badge seen.
- **Android** — build-verified (adapter + full `Client.Android.Web` app). Still smoke-test on a
  device (content-view swap, hardware back, background→foreground recovery).

### Per-platform things to verify

- **Android** — content-view swap (loader → WebView on first `PageLoaded`); WebView-version
  "update WebView" redirect (`ResolveUrl`); hardware back (API<33 `OnKeyDown` + API33+ back
  callback). The old debug OnPause/OnResume hook that killed the server was dropped (the watchdog
  supersedes it). `LoadFailed` is raised for main-frame connection errors; a dead render process
  rebuilds the WebView, then raises `ContentProcessGone`.
- **Windows** — the WebView2 "runtime missing" fallback is `OnWebView2Unavailable`: the page opens in
  the system browser and the run ends, or, where the app runs in the window's process, the window
  stays on the taskbar, minimized, for its close to end the app; it keeps no tray, so closing the window ends it and a
  start in the tray (`ui --tray`) ends at once; its web view's profile is under the person's own
  folder, not the service's.
