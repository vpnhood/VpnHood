# How a VpnHood App Starts

Your app's own code is its head: one small project for each platform and store, as in
[VpnHood.App.Template](https://github.com/vpnhood/VpnHood.App.Template/tree/main/src). A head writes two
things: who the app is, and the app's options with the providers its store needs. VpnHood's host for the
platform does the rest: it makes the device, starts the app's logic with those options, and shows the UI on
the app's API.

## What starts what

On Android your head's `App` and `MainActivity` derive from the host. `MainActivity` shows its window at once,
with the launch screen's own look, as Android calls an app frozen whose window takes no touch for five seconds.
Behind it the host starts the app, off the main thread: it calls back the two methods your head writes, then
builds the app and the UI's page:

```mermaid
---
config:
  sequence:
    mirrorActors: false
    width: 120
    actorMargin: 30
    actorFontSize: 15
    messageFontSize: 15
    noteFontSize: 14
---
sequenceDiagram
    autonumber
    box rgba(47, 211, 181, 0.16) What you write
        participant Head as Your head
    end
    box rgba(123, 92, 255, 0.12) What VpnHood does
        participant Host as The host
        participant App as The app
        participant UI as The UI
    end
    Note over Head,Host: Android opens your MainActivity,<br/>whose window shows at once
    Host->>Head: CreateInitParams()
    Head-->>Host: id, name, version,<br/>options factory
    Host->>Head: AppOptionsFactory(context)
    Note over Head: new providers:<br/>sign-in, billing,<br/>updates, reviews
    Head-->>Host: AppOptions,<br/>with the providers
    Host->>Host: AndroidDevice.Create()
    Host->>App: VpnHoodApp.Init(device, options)
    Host->>UI: InitAsync(app.Api),<br/>then its page
    UI->>App: app.Api: state,<br/>settings, Connect()
```

- **Who the app is** (steps 1-2, `CreateInitParams`): its id, name and version, the name of its storage
  folder, and the factory that makes its options. The template's are in
  [`App.cs`](https://github.com/vpnhood/VpnHood.App.Template/blob/main/src/VpnApp.Android.Google/App.cs).
- **The app's options** (steps 3-4, `AppOptionsFactory`): what every build of the app says the same way -
  its settings, its access keys, its premium tier, its UI's files - and, on top, what its store decides:
  the providers below. The template keeps the shared part in
  [`VpnAppOptions.cs`](https://github.com/vpnhood/VpnHood.App.Template/blob/main/src/VpnApp/VpnAppOptions.cs),
  and each build adds its store's lines.
- **The rest is the host's** (steps 5-8): `AndroidAvaloniaApplication`, which hands this part to
  `VpnHoodAndroidApp`. It fills what your head leaves out with the platform's own (the device's UI, the
  culture), makes the device, starts the app (`VpnHoodApp.Init`), then gives the UI (`ClassicAvaloniaApp`,
  VpnHood's own, or yours) the app's API, and the activity shows the UI's page once the page has drawn.
  Android starts the same `App` in the VPN service's process too, and in the app's own for a library's job with
  nobody looking; there the host builds nothing. The UI reads the app through its API alone, and the app
  reaches the VPN service through the device ([VpnHood Client Architecture](client-architecture.md)).
- **What can wait, waits.** The next ad's preload starts once the page is on the screen
  (`IUiContext.WaitForFullyDrawn`). On a slow phone everything you start in a provider's constructor, or as the
  app's window appears, takes time from the page.

## Giving the app its providers

What differs from store to store - sign-in, billing, updates, reviews, ads - the app's logic asks for
through interfaces of `VpnHood.AppLogic.Abstractions`, and nothing else. Your head makes a class for each
from its store's package and puts it in the options; the app only ever calls the interface:

```mermaid
flowchart TB
    HEAD["<b>Your head</b><br/>AppOptionsFactory"]
    CLS["<b>GooglePlayAppUpdaterProvider</b><br/>from your store's package"]
    APP["<b>VpnHoodApp</b><br/>the app's logic"]
    IF["<b>IAppUpdaterProvider</b><br/>AppLogic.Abstractions"]
    HEAD -->|new| CLS
    HEAD -->|"AppOptions, with it"| APP
    APP -->|calls only| IF
    CLS -.->|is an| IF

    classDef head fill:#e8fbf7,stroke:#2fd3b5,color:#1f1640
    classDef pkg fill:#f6f2ff,stroke:#7b5cff,color:#1f1640
    classDef iface fill:#ffffff,stroke:#7b5cff,stroke-dasharray:5 4,color:#1f1640
    class HEAD head
    class CLS,APP pkg
    class IF iface
```

A build for another store swaps the classes and keeps the rest:

| `AppOptions` · its interface | What each build gives it |
| --- | --- |
| `AccountProvider` · `IAccountProvider` | `PortalAccountProvider.Create`, with your portal's address and the build's own: Google Play: `GoogleAuthenticationProvider` and `GooglePlayBillingProvider`. Galaxy Store: `GoogleAuthenticationProvider` and `GalaxyStoreBillingProvider`. App Store: `AppleAuthenticationProvider` and `AppStoreBillingProvider`. Windows, Linux: the portal's own sign-in and its web checkout (`UseWebBilling`). |
| `UpdaterOptions.UpdaterProvider` · `IAppUpdaterProvider` | Google Play: `GooglePlayAppUpdaterProvider`. Galaxy Store: `GalaxyStoreAppUpdaterProvider`. App Store: `AppStoreAppUpdaterProvider`. Windows, Linux and OpenWrt, installed from your website: `WindowsAppUpdaterProvider`, `LinuxAppUpdaterFactory.TryCreate`. |
| `UserReviewProvider` · `IAppUserReviewProvider` | Google Play: `GooglePlayInAppUserReviewProvider`. Galaxy Store: `GalaxyStoreInAppUserReviewProvider`. App Store: `AppStoreInAppUserReviewProvider`. |
| `AdProviderItems` · `IAdProvider` | Google Play, Galaxy Store: AdMob's, from `VpnHood.AppLogic.Ads.AdMob.Android`. |
| `TrackerFactories` · `ITrackerFactory` | `Ga4TrackerFactory`. Google Play, Galaxy Store: `FirebaseAnalyticsTrackerFactory`, from `VpnHood.AppLogic.Tracking.Firebase.Android`, instead. App Store: none, as that build sends no analytics. |
| `DeviceUiProvider` · `IDeviceUiProvider`, `CultureProvider` · `IAppCultureProvider` | Left out: the host fills the platform's own. |

A provider your head leaves out is a feature the app goes without: no account means no sign-in and no
purchase, no updater means no update notice. The portal's account provider takes the store's sign-in and
billing, and your portal maps each store product to the plan it redeems. Without the portal's address it makes
no account, and a Google sign-in without its client ID is not offered.

The app owns the account provider and the ad providers its options carry once `VpnHoodApp.Init` has made it: it
disposes each once, where it is disposable, at its close, and an app made again after a close gets providers of its
own. A head that keeps them sets `AppOptions.DisposeProviders` to `false`, and disposes them itself. A failed `Init`
leaves them to the head either way, which may call `Init` again with the same options.

## On each platform

The same two methods, under each platform's host. The VPN service runs apart, from a head of its own:

| Platform | Your app's head | Your VPN service's head |
| --- | --- | --- |
| Android | `App`, derived from `AndroidAvaloniaApplication<TUi>`, and `MainActivity`, derived from `AndroidAvaloniaMainActivity<TUi>`, which shows the UI | none: the same APK carries `AndroidVpnService`, which Android starts from the manifest |
| iOS | `AppDelegate`, derived from `IosAvaloniaAppDelegate<TUi>`, which `Main` names | the Network Extension: `PacketTunnelProvider`, derived from `IosVpnService` |
| Windows | `Main`, which calls `WindowsDesktopHost.Run(args, initParams)` | the VPN host: `Main`, which calls `WindowsVpnHost.Run(args)` |
| Linux | `Main`, which calls `LinuxDesktopHost.Run(args, initParams)` | the VPN host: `Main`, which calls `LinuxVpnHost.Run(args)` |

The host makes the platform's device: `AndroidDevice`, `IosDevice` (from the App Group and the extension's
bundle id your `IosInitParams` name), `WindowsDevice` or `LinuxDevice`. On Windows and Linux one executable
is two programs: run as the service, it makes the app with your options and serves its API; run as the
window, it shows the UI, which reads that API from the service. The VPN host is a second executable, which
the service starts at each connect ([how the desktop fits together](linux/README.md#how-it-fits-together)).

## See also

- [Build your VPN app](build-your-app.md) — the template, and what you change in it
- [What Happens on Connect](connect.md) — what the app does next, from a tap on Connect to Connected
- [VpnHood Client Architecture](client-architecture.md) — the layers, their contracts, and where each half runs
- [source-layout.md](source-layout.md#what-a-head-is-made-of) — what a head is made of
