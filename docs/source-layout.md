# Source layout — where an app's code lives

How the repo's code is organised, what a platform app is made of, and what a fork copies. Written for
someone opening this repo for the first time.

## The layers

`src/` holds what ships: the five library layers in `src/libs/`, every project of them a NuGet package, and
the apps in `src/apps/`. What we run ourselves sits beside it at the root: `tools/`, `tests/` and the publish
scripts in `pub/`. Each folder only knows about the ones above it in this table.

| Folder | What it is | Ships as |
| --- | --- | --- |
| `src/libs/Net/` | networking with no VPN in it: packets, a user-space TCP stack, QUIC, the TUN and WinDivert adapters, IP locations, and the toolkit they share | NuGet |
| `src/libs/Core/` | the VPN engine: the tunnel, the client, the server, split tunneling and proxies | NuGet |
| `src/libs/AppLogic/` | the app around the engine: `VpnHoodApp`, its options, its HTTP API and web host, the app on each platform (`App.Android`, `App.Ios`, `App.Linux`, `App.WindowsTun`, `App.WindowsVpnPlugin`), and the store and ad providers | NuGet |
| `src/libs/AppHosting/` | the hosts that mount a UI on a platform: a window, a web view, a page in a browser, the desktop's daemon and its command line | NuGet |
| `src/libs/AppUi/` | the user interface: the app's state as a UI sees it, its words, the look and the look's assets | NuGet |
| `src/apps/` | the apps we ship | the stores, our site |
| `tools/` | the tools we run ourselves: the UI on a PC, the store listing and its screenshots | nothing |
| `tests/` | the tests, of the libraries, the apps and the dev head | nothing |

Nothing in `Net`, `Core`, `AppLogic`, `AppHosting` or `AppUi` knows that VpnHood Client or VpnHood Connect
exist. That is the rule that makes a fork possible: a fork replaces `src/apps/` and nothing else. `Net` goes
one step further and knows nothing of a VPN, so any .NET app can use it.

A person who changes the look works in `AppUi` alone: no host references a look, so a new look changes no
host. The hosts (`VpnHood.AppHosting.*`) know the app through its API alone, and an Avalonia look through the
contract it fulfils: `IAvaloniaUi`, whose start steps the host calls and in which the look sets up its
own model of the app (`VhApp`) and its words; and `VpnHoodAvaloniaAppBase`, on which the look states its
TV layout and the words a desktop host shows around it (`IDesktopStrings`). What the hosts share
whatever the look is sits in `VpnHood.AppHosting.Common`: the colours of the system's chrome around
the UI, read from the theme's manifest in the UI's files (`ThemeColors`). `VpnHood.AppUi.Common`, a
look and a look's assets are the looks' alone.

## How a folder is named

**In `Net`, `Core`, `AppLogic`, `AppHosting` and `AppUi`, every project sits directly under its layer, in a folder
named with its full project id**: `VpnHood.Core.Client.Devices.Android.csproj` lives in
`src/libs/Core/VpnHood.Core.Client.Devices.Android/`. A layer has no grouping folders: the ids sort a family
together on their own (`VpnHood.Net.Quic.*`, `VpnHood.AppLogic.Stores.*`), and the id alone says where a
project is. A layer's folder is the second word of its ids: `src/libs/Net/` holds `VpnHood.Net.*`,
`src/libs/Core/` holds `VpnHood.Core.*`.

The solution file keeps the grouping on screen: `VpnHood.slnx` has a solution folder per family
(`Devices`, `Quic`, `Stores`, `Hosting`, …), so the IDE shows a tree while the disk stays flat.

A project's namespace is its name. Inside a namespace that ends in `.Android`, C# resolves `Android`
to that namespace before the platform's, so the platform's own types are written
`global::Android.Net.Uri` where they are not imported with a `using`.

## `src/libs/Net/` — networking, no VPN

```text
src/libs/Net/
├── VpnHood.Net.IpLocations/                    the country of an IP address
├── VpnHood.Net.IpLocations.Providers.SqliteProvider/
├── VpnHood.Net.PacketTransports/
├── VpnHood.Net.Packets/                        IPv4/IPv6, TCP, UDP and ICMP packets
├── VpnHood.Net.Quic.Abstractions/              QUIC on every platform, MsQuic or native
├── VpnHood.Net.Quic.Android/
├── VpnHood.Net.Quic.Ios/
├── VpnHood.Net.Quic.MsQuic/
├── VpnHood.Net.TcpStack/                       a user-space TCP stack over raw packets
├── VpnHood.Net.TcpStack.Abstractions/
├── VpnHood.Net.Toolkit/                        the logging, IP ranges and helpers the rest share
├── VpnHood.Net.VpnAdapters.Abstractions/       one IVpnAdapter per OS or driver
├── VpnHood.Net.VpnAdapters.AndroidTun/
├── VpnHood.Net.VpnAdapters.IosTun/
├── VpnHood.Net.VpnAdapters.LinuxTun/
├── VpnHood.Net.VpnAdapters.WinDivert/
├── VpnHood.Net.VpnAdapters.WindowsVpnPlugin/  Windows' own VPN interface, through a VPN plug-in
└── VpnHood.Net.VpnAdapters.WinTun/
```

## `src/libs/Core/` — the engine

```text
src/libs/Core/
├── VpnHood.Core.Client/
├── VpnHood.Core.Client.Abstractions/
├── VpnHood.Core.Client.Devices.Abstractions/       one IDevice per OS: the app's side of the OS
├── VpnHood.Core.Client.Devices.Android/
├── VpnHood.Core.Client.Devices.Ios/
├── VpnHood.Core.Client.Devices.Linux/
├── VpnHood.Core.Client.Devices.WindowsTun/
├── VpnHood.Core.Client.Devices.WindowsVpnPlugin/   the device of an MSIX package
├── VpnHood.Core.Client.VpnServices.Abstractions/   the VPN service host and the manager that talks to it
├── VpnHood.Core.Client.VpnServices.Host/
├── VpnHood.Core.Client.VpnServices.Host.Android/   one OS's VPN service, which runs the engine
├── VpnHood.Core.Client.VpnServices.Host.Ios/
├── VpnHood.Core.Client.VpnServices.Host.Linux/
├── VpnHood.Core.Client.VpnServices.Host.WindowsTun/
├── VpnHood.Core.Client.VpnServices.Host.WindowsVpnPlugin/  the component Windows activates in an MSIX package's VPN host
├── VpnHood.Core.Client.VpnServices.Manager/
├── VpnHood.Core.Common/
├── VpnHood.Core.Filtering.Abstractions/
├── VpnHood.Core.Filtering.DomainFiltering/
├── VpnHood.Core.Filtering.Sqlite/
├── VpnHood.Core.Proxies.Management/
├── VpnHood.Core.Proxies.Management.Abstractions/
├── VpnHood.Core.Proxies.Management.Sqlite/
├── VpnHood.Core.Server/
├── VpnHood.Core.Server.Access/
├── VpnHood.Core.Server.Access.Managers.FileAccessManagers/
└── VpnHood.Core.Tunneling/
```

## `src/libs/AppLogic/` — the app

```text
src/libs/AppLogic/
├── VpnHood.AppLogic.Abstractions/                the contracts the providers implement
├── VpnHood.AppLogic.Accounts.Apple.Ios/          Sign in with Apple
├── VpnHood.AppLogic.Accounts.Google.Android/     Google sign-in, for a build on any Android store
├── VpnHood.AppLogic.Accounts.Web.Android/        sign-in on the account backend's own page, in the device's browser
├── VpnHood.AppLogic.Accounts.Web.Ios/            the same in the system's browser sheet
├── VpnHood.AppLogic.Ads.AdMob.Android/
├── VpnHood.AppLogic.Api/                         the app's API: its interfaces and DTOs
├── VpnHood.AppLogic.Api.HttpClients/             the API over HTTP, for a UI outside the app's process
├── VpnHood.AppLogic.Api.WebHost/                 the web host that serves it
├── VpnHood.AppLogic.App/                         VpnHoodApp and AppOptions
├── VpnHood.AppLogic.App.Android/                 the app on each platform: VpnHoodAndroidApp, VpnHoodIosApp, …
├── VpnHood.AppLogic.App.Ios/
├── VpnHood.AppLogic.App.Linux/
├── VpnHood.AppLogic.App.WindowsTun/
├── VpnHood.AppLogic.App.WindowsVpnPlugin/
├── VpnHood.AppLogic.Portal/                      accounts and purchases through the VpnHood Portal API
├── VpnHood.AppLogic.Stores.AndroidWeb/           self-updates for an APK handed out outside the stores
├── VpnHood.AppLogic.Stores.AppStore/             App Store updates and reviews
├── VpnHood.AppLogic.Stores.AppStore.Billing/     App Store billing
├── VpnHood.AppLogic.Stores.GalaxyStore/          Galaxy Store updates and reviews
├── VpnHood.AppLogic.Stores.GalaxyStore.Billing/  Samsung In-App Purchase billing
├── VpnHood.AppLogic.Stores.GooglePlay/           Play in-app updates and reviews
├── VpnHood.AppLogic.Stores.GooglePlay.Billing/   Play Billing
├── VpnHood.AppLogic.Stores.MicrosoftStore/       Microsoft Store updates and reviews
├── VpnHood.AppLogic.Stores.MicrosoftStore.Billing/ Microsoft Store subscriptions
└── VpnHood.AppLogic.Tracking.Firebase.Android/   Firebase Analytics and Crashlytics
```

Each store has a package by its name for its updates and reviews, which any app on that store can use, and one
for its billing, `.Billing`, which a build that sells takes beside it; a build never carries another store's
billing. Sign-in is apart from billing too, named after the `Accounts` contracts it implements, as the Galaxy
Store build signs in with Google and must not carry Play Billing. A project's namespace is its id:
`VpnHood.AppLogic.App.Android`, `VpnHood.AppLogic.Stores.GooglePlay.Billing`, `VpnHood.AppLogic.Ads.AdMob.Android`.

## `src/apps/` — one folder per product

```text
src/apps/
├── Client/
│   ├── Client/                     VpnHood.App.Client.csproj          the product
│   ├── Client.Android.Google/      the Play distribution
│   ├── Client.Android.Samsung/     the Galaxy Store distribution
│   ├── Client.Android.Web/         the APK from our site
│   ├── Client.Ios.Apple/           the App Store distribution
│   ├── Client.Ios.Extension/       the Network Extension it bundles
│   ├── Client.Linux.VpnHost/       the VPN host the Linux heads' daemon starts at each connect
│   ├── Client.Linux.Web/
│   ├── Client.Windows.Microsoft/   the Microsoft Store distribution, an MSIX package
│   ├── Client.Windows.VpnHost/     the VPN host the WinTun heads' daemon starts at each connect
│   ├── Client.Windows.VpnPlugin/   the VPN host that package carries
│   └── Client.Windows.Web/
├── Connect/                        the same set, with Connect's own product project
└── Server/                         VpnHood.App.Server.Net.csproj + its Docker and Linux packaging
```

`src/apps/` is not a library layer, so the full-id rule above does not apply to it: a product is a
folder, and a head's folder is `<Product>.<Platform>.<Channel>` without the `VpnHood.App.` prefix.

**A head is `<Product>.<Platform>.<Channel>`.** The channel is who hands the app to the user:
`Google` is Play, `Samsung` is the Galaxy Store, `Apple` is the App Store, `Microsoft` is the Microsoft
Store, `Web` is our own site. Every head names its channel, so
a second one on the same platform is a sibling rather than a rename. The Apple TV app is no head of
its own but the second target (`net11.0-tvos`) of the iOS head and its extension: tvOS counts as iOS
in these names, so they stay `*.Ios.Apple` and `*.Ios.Extension`.

`Client.Android.Web` also builds the APK IzzyOnDroid takes, `VpnHoodClient-android-fdroid-arm64.apk`:
the same app with no updater (`-p:VhAppNoUpdate=true`), as that repository's rules refuse an app that
updates itself. It keeps the website APK's id and key, so it is a build of that head, not a head of its own.
It still reads a feed, its own (`VpnHoodClient-android-fdroid-arm64.json`), as the builds before the
updater did: if the repository's client has not updated it 10 days after a release, the notice opens its
download in the browser.

Some folders are not heads and do not follow that rule. `*.Ios.Extension` is the Network Extension
the iOS app bundles, `*.Windows.VpnPlugin` the VPN host a Windows package carries, and
`*.Windows.VpnHost` and `*.Linux.VpnHost` the VPN host beside a desktop head, which its daemon starts:
each belongs to the platform rather than to a channel, so every channel of a product on that platform
would reuse the same one. The Windows setup is not a folder of the product's: one NSIS
script for every app, `pub/lib/vh-installer/win/install-client.nsi`, takes the app's names from its
identity (`New-ClientSetup.ps1`, beside it).

## `tools/` — what we run ourselves

```text
tools/
├── AvaloniaUI.Dev/             the Avalonia UI on a PC, for a developer
├── MacShim/                    an Xcode stub that installs iOS dev profiles on a Mac
├── StoreListing/               the store listing's tools: texts, release notes, the publish gate
└── StoreScreenshots/           renders the store screenshots
```

Nothing in `tools/` ships. The store repos' CI runs `StoreListing` and `StoreScreenshots` from a checkout of
this repo, and the UI smoke test (`tests/`) starts `AvaloniaUI.Dev`.

## What a head is made of

A head is a thin shell — an activity, a view controller, a window — and only a few files. Its
ids and names are not among them: they come from the app's identity (below), and an Android head's
manifest and resources come from the library ([What every Android app shares](#what-every-android-app-shares)).

| File | What it does |
| --- | --- |
| `App.cs` (or `AppDelegate.cs`) | states the head's init params (`AppInitParams`): the app id and name, the storage folder, and a factory that builds `AppOptions` — it loads the product's settings (`ClientAppConfigs.Load`, or `ConnectAppConfigs.Load`, which adds the head's built-in key), then the product's options (`ClientAppOptions.Create`), which name the logo, the theme and the two zips below, and its channel's lines on top: its update feed and updater, its store's review and billing. On Android and iOS the class derives from its host (`AndroidAvaloniaApplication<TUi>`, `IosAvaloniaAppDelegate<TUi>`), which starts the app and then the UI; on a desktop `Main` hands the params, its UI and the VPN service `dev` runs in its own process (`WindowsVpnServiceFactory`, `LinuxVpnServiceFactory`) to the platform's host (`WindowsDesktopHost.Run`, `LinuxDesktopHost.Run`), whose daemon starts the app, or the params and its UI to `WindowsVpnPluginDesktopHost.Run`, which starts it in the window's own process. Either way the platform builds its own device and starts `VpnHoodApp` |
| `MainActivity.cs` (Android) | the one activity, Avalonia's: the launcher's, the Quick Settings tile's preferences', and in CLIENT the access keys' links and files (below). Its Java name is pinned to the one the app shipped under, as launchers keep the home-screen icon by it |
| `_publish.ps1` | the one entry point that builds and packages this head; CI calls exactly this |

The head references its product project, the platform glue it needs from `AppLogic`, the UI
host it mounts from `AppHosting` and the look from `AppUi`; where it runs the VPN service too, the VPN service's side - an Android
head `VpnHood.Core.Client.VpnServices.Host.Android`, which its APK carries beside the app, and a desktop
head its VPN host's head - see [client-architecture.md](client-architecture.md). A desktop head mounts
one more host than a mobile one: its platform's
`VpnHood.AppHosting.Desktop.Linux` or `.Desktop.WindowsTun`, over the shared
`VpnHood.AppHosting.Desktop.Daemon`, the daemon that holds the app and the command line, and
`VpnHood.AppHosting.Desktop`, the window that shows it, all in one binary — see [linux/](linux/README.md#how-it-fits-together). The Microsoft Store head mounts
`.Desktop.WindowsVpnPlugin` instead, over the window's project alone, with no daemon: the app runs in its window's process, and
Windows' VPN host holds the tunnel. It has two files more, `Package.appxmanifest`, its package's
manifest, which `_publish.ps1` stamps, and `_install.ps1`, which installs that package on this
machine; both scripts hand over to `pub/lib`'s `Publish-WinStoreApp.ps1` and `Install-WinStoreApp.ps1`,
which serve every product's Store head.

## What every Android app shares

An Android head needs no manifest and no resource file of its own: `VpnHood.AppLogic.App.Android` gives
every Android app the same ones, placed by its build targets
(`buildTransitive/VpnHood.AppLogic.App.Android.targets`, which a package reference imports and
`src/apps/Directory.Build.targets` imports for our heads). A head, ours or a fork's, overrides any of
them in its own folder:

| What | Where it comes from | How a head overrides it |
| --- | --- | --- |
| the manifest: the target SDK, and the language list and backup rules the `<application>` element names | `buildTransitive/AndroidManifest.xml`, copied into the head's `obj` (the SDK takes a manifest only under the head's folder) | its own `Properties/AndroidManifest.xml`, or a MAUI head's `Platforms/Android/AndroidManifest.xml`, which the build then takes instead, whole |
| the backup rules: `backup_rules.xml` for Android 11 and older, `data_extraction_rules.xml` for 12 and newer | the library's `Resources/xml/` | a file of the same name in its own `Resources/xml/` |
| the network security config: Let's Encrypt's root for Android 7.0, plain http to localhost | the library's `Resources/xml/network_security_config.xml` | the same |
| the `<application>` switches: label, icon, banner, backup on or off, right-to-left, the network security config | `AndroidAppConstants`, which the head's `App.cs` names in its `[Application]` | its own values in that attribute |
| the VPN's permissions, Android 17's local network permission (Nearby devices) for the pairing screen and a server or proxy on the person's network, and the TV and the touchscreen as optional features | the library's `[assembly: UsesPermission]` and `[assembly: UsesFeature]` | none: every VPN app needs them; a head that declares them too gets each once |
| the languages Android's per-app language setting offers | the product's `android/locales_config.xml`, which its `Directory.Build.props` names (`VhAppLocaleConfig`) and the build places as `Resources/xml/locales_config.xml`; a head on the shared manifest without it fails to build | the file the product names |

A head's own resource replaces the library's file of that name whole, with nothing of the library's
kept: a fork that writes its own backup rules leaves out the SDK files the library's leave out, or
they travel to a new phone. Android 14 and later replace the language list at run time with the UI's
own languages (`AndroidAppCultureProvider`): the file is the list before the app's first start, and
Android 13's.

The language chosen lives in the OS, on Android and on iOS, so it can be changed from the app or from
the OS's settings for the app: `VpnHoodApp` reads the OS's at start and on every return to the front,
and writes it when the app's own setting changes (`IAppCultureProvider.SelectedCultures`). An iOS head
states nothing for this: the build reads the languages from the UI's store (`locales/index.json` in
`ui.zip`) and declares them in `CFBundleLocalizations` (`VhWriteLanguages`), and iOS Settings then shows
the app a Language row on a device with more than one language. An Apple TV's Settings has no page for
an app, so there the language is chosen in the app alone.

What only one product registers stays in its heads. CLIENT opens access keys from links and files,
so its Android heads' `MainActivity` declares the intent filters, in the forms its product project
names (`ClientAccessKeys`: the `vh` and `vhkey` schemes and three MIME types, `.cdy` among them); its
Windows web head registers the same schemes. CONNECT registers none, and a fork registers its own or
none.

The build settings stay in each head's project: the oldest Android (`SupportedOSPlatformVersion`),
the runtime ids and the trimming. The SDK reads them before any package's targets, and a props file
comes before the head says it is an Android one.

## The product project

`Client/Client/` and `Connect/Connect/` hold what every distribution of that product agrees on:
the options every head shares (`ClientAppOptions`, `ConnectAppOptions`), the product's settings —
what its private appsettings can say (`ClientAppConfigs`, `ConnectAppConfigs`, over `AppConfigs` in
`VpnHood.AppLogic.App`), with the files from `.user/<product>` embedded here once for every head —
the packages the product pins (today the IP-location database), the app framework and web host its
heads build on, and any product-wide constant — Connect's premium feature list lives there, and
CLIENT's access-key forms (`ClientAccessKeys`). Its `android/locales_config.xml` is the languages its
Android heads offer ([What every Android app shares](#what-every-android-app-shares)). A
setting the appsettings do not name takes its default: a switch and the look have one in code
(`ShowPoweredBy` on, `UiTheme` blue), the web host's port is 9090, or 9091 in a Debug build, and an
address, an id or a key stays null, so what needs it is off or fails where it is used.

It is deliberately small. Everything that varies per platform stays in the head, and everything
that a fork would want different stays out of the libraries underneath.

CONNECT's Android heads that carry Google's services, Google Play's and Galaxy Store's, take Firebase from
`VpnHood.AppLogic.Tracking.Firebase.Android`: the tracker, the crash reports, native ones too, Firebase's
manifest flags and Crashlytics' build id. A head names its factory (`FirebaseAnalyticsTrackerFactory`) in
`AppOptions.TrackerFactories` and starts nothing itself. The package's Firebase packages pass their build
steps on to the app (`PrivateAssets="none"`), and each head brings its own
`Properties/google-services.json`, as Firebase knows each package as an app of its own.

## The app's identity

Each product folder has a `Directory.Build.props` that states the app once, for every head in it:

| Property | Client | What it is |
| --- | --- | --- |
| `VhAppIdBase` | `com.vpnhood.client` | every id of the app starts with it |
| `VhAppName` | `VpnHood! CLIENT` | the name the app shows |
| `VhAppPackageTitle` | `VpnHoodClient` | the name without spaces: the start of every release file's name, the update feeds' included (`AppConstants.PackageTitle`); an install's desktop executable, its service or unit, their folders (a Debug build's executable has `Debug` after it, below). Taken from the name's letters and digits when not stated; an app that has shipped states it, since installs keep these names |
| `VhAppUpdaterName`, `VhAppUninstallerName` | `vhupdate`, `vhuninstall` | the install's updater and uninstaller, the scripts the Windows and Linux installers place in the app's own folder (Windows' updater with `.ps1` after it); the app finds its updater by it (`DesktopAppUpdaterProvider.UpdaterName`). `update` and `uninstall` when not stated, brand-neutral, so a fork's users see no VpnHood name; an app that has shipped keeps its names, as an install keeps the files it was given |
| `Company` | `OmegaHood LLC` | the app's maker, as the UI (`AppConstants.CompanyName`) and the executable's details name it, with a copyright made from it where none is stated. The repo's own `Directory.Build.props` states it for every project, so the products do not |
| `VhAdMobApplicationId` | — | the AdMob application id a head that shows AdMob ads names in its manifest (`AppConstants.AdMobApplicationId`); Connect states it, and its Galaxy Store head its own, as each store has an AdMob app of its own. Google's sample app id when not stated |
| `VhAppLocaleConfig` | `Client/android/locales_config.xml` | the languages the app's words come in, as Android's per-app language setting takes them: an Android locale-config file, which every Android head on the shared manifest needs ([What every Android app shares](#what-every-android-app-shares)) |
| `VhAppSetupImage` | `setup.bmp` | the picture the Windows setup's Welcome and Finish pages show: a 24-bit BMP, 328 by 628 (twice the pages' 164 by 314, sharp on a high-DPI screen), stretched to them as it is; a path beside the Windows head when not a full one. NSIS's own picture when not stated |

`VpnHood.AppLogic.App`'s build files (`buildTransitive/VpnHood.AppLogic.App.props` and `.targets`, the files a
package reference of it imports) make the rest, so a head names no id and no name:

- **the app id** (`ApplicationId`): the base, the platform, then the channel the head states
  (`VhAppIdChannel`): `.web` for a build our website hands out, `.samsung` for a Galaxy Store build
  apart from Play's app (CONNECT's; CLIENT's is Play's app, under Play's id); then
  `.debug` in Debug, except on iOS, where every bundle id needs a provisioning profile of its own.
  Connect's Windows installer is `com.vpnhood.connect.windows.web`, its Galaxy Store build
  `com.vpnhood.connect.android.samsung`;
- **the name a build shows**: the app's name, with `(DEBUG)` after it in Debug;
- **the desktop executable's name** (`VhAppExecutableName`), which a Windows or Linux head makes its
  `AssemblyName`: the package title, with `Debug` after it in Debug (`VpnHoodClientDebug`), so a Debug build has
  its own service or unit, log source and VPN host (`VhAppVpnHostName`, the executable's name and `VpnHost`) beside
  an installed release, rather than take the release's service for its own;
- **on iOS**, the bundle's display name, the network extension's id (`<base>.ios.networkextension`)
  and the App Group (`group.<base>.ios`), which the build adds to both targets' entitlements;
- **`AppConstants`**, a class the build writes for the code: `AppId` and `AdMobApplicationId`,
  `AppIdBase`, `AppName`, `CompanyName`, `PackageTitle` and `IsDebugMode`, and
  on iOS `AppGroupId` and `ProviderBundleId`. At run time Android and iOS read the id their package or
  bundle has; the desktops read `AppConstants.AppId`. Every head states `AppConstants.AppName` beside
  the id, since a desktop host names its service and its message with it where no options are
  built. The product library gets one too, without the ids, which are each head's own: its options
  builder reads the id base, the company and the package title there. The servers get the app's id
  and its base with every connect, so they can tell one app, and one build of it, from another.

What a head states itself is kept. A store build's id never changes - the store keys its listing on
it. On Windows and Linux the id is also part of every install's client id, so changing a website
build's counts each install once more against its key's device limit until its old entry expires:
the website builds took that cost to say `web` in their ids. A head whose id the rule does not give
states it: Connect's Play and Galaxy Store heads keep their store ids in Debug, as their Firebase
configurations, and Samsung IAP, know no other package.

## The two zips a head places beside itself

An app needs two blobs at runtime. Neither is embedded in an assembly, because Android keeps the
assembly store once per CPU architecture and anything inside a `.dll` would ship once per ABI. Both
arrive as **files placed by MSBuild targets**, and the head names each one in `AppOptions`.

| File | Comes from | Named by | Holds |
| --- | --- | --- | --- |
| `assets/ui.zip` | `VpnHood.AppUi.Assets.Classic` | `AppOptions.UiZipAssets` | images, country flags, fonts, content documents, the words of every language, country names, and each theme's colours for the OS chrome and the launch screen |
| `assets/web-root.zip` | `VpnHood.AppUi.Avalonia.Classic` | `AppOptions.WebRootZipAsset` | the page the app's web host serves to a paired device |

Each of those packages owns a `buildTransitive/*.targets` that places its file the way the platform
reads files — `AndroidAsset` on Android, `BundleResource` on Apple, copy-to-output elsewhere — which a
`PackageReference` brings at any depth; in this repo a head imports both directly. The page ships in
the UI's own package rather than one of its own, since the page is that UI's code and calls the app's
API; the store is the head's own choice.

## The browser page, end to end

The app's web host serves a page to a phone paired with a TV. That page is the Avalonia UI compiled
to WebAssembly - the same UI the head itself runs in process, drawn by a browser instead.

```text
VpnHood.AppUi.Avalonia.Classic/          the UI itself: pages, controls, themes
VpnHood.AppHosting.Avalonia.Browser/               mounts ANY Avalonia UI as a page: AvaloniaBrowserHost.RunAsync<TUi>
VpnHood.AppUi.Avalonia.Classic.Browser/  names which UI: a csproj, a three-line Main
        │  _publish.ps1, with the wasm-tools workload
        ▼
VpnHood.AppUi.Avalonia.Classic/buildTransitive/web-root.zip   in the UI's own package
        │  buildTransitive/*.targets
        ▼
     <head>/assets/web-root.zip
```

The host library is an Avalonia host like `Avalonia.Desktop`, `Avalonia.Android` and
`Avalonia.Ios`, and like them it runs the one start `VpnHood.AppHosting.Avalonia` writes
(`AvaloniaUiHosting`) and names no UI: it takes one as a type argument on the `IAvaloniaUi` contract, so the UI a build
does not name is not in the bundle. A second presentation gets its own page by adding its own
`.Browser` project of the same ten lines.

Nothing of the app runs in the page. It dials the app's HTTP API at the origin it was served from,
the browser's own cookie carrying the pairing, and fetches the UI's store by name from `/assets/` on
that same server.

**It needs the `wasm-tools` workload** to publish. Its Skia is not the heads': Avalonia's
`net11.0-browser` build takes SkiaSharp 4, built for .NET 11's Emscripten, where every other platform
stays on SkiaSharp 3.

**It runs over plain http.** A phone opens it at the app's LAN address, which a browser does not count
as a secure context, so the page gets no `crypto.subtle`, and .NET 11's runtime will not start without
one (dotnet/runtime#133695). `wwwroot/subtle-digest.js`, which `main.js` imports first, gives the
runtime the one call it makes, SHA-256; a page of your own needs both files. `BrowserPageTest` in
`tests/VpnHood.AppUi.SmokeTest` opens the page at a LAN address and fails unless it starts.

In CI the page is built **once**: the `build-browser` job in `publish_app.yml` publishes it and
uploads it as the `browser-page` artifact, which all four platform build jobs
download before they build. They wait for `test-app-api-types` too, which calls every method of the
app's API against a fake server: a type missing from `AppApiJsonContext` gives no warning when the
page is published, and throws only when the page makes that call. `publish_nugets.yml` runs the same
test before the pack. Locally, a head build that finds no zip warns and names the script to run; the
app then has a web host with no page to serve.

## Your own app

Don't fork this repository to build your own app: start from
[VpnHood.App.Template](https://github.com/vpnhood/VpnHood.App.Template), which holds only your app and takes
everything VpnHood from NuGet - see [build-your-app.md](build-your-app.md). `Client/` and `Connect/` are VpnHood's own
two products.

Nothing beneath `src/apps/` may be edited for your app, and nothing beneath it may depend on anything inside it. If
you find yourself wanting to change a library to brand your app, that is a bug in the library's shape.

## See also

- [`IAccessManager`](../src/libs/Core/VpnHood.Core.Server.Access/Managers/IAccessManager.cs) — which component calls which at runtime
- [publish-your-app/](publish-your-app/README.md) — standing up your own branded app in the stores
- [ios/](ios/README.md) — the iOS host and its Network Extension
- [`pub/RELEASE-STRATEGY.md`](../pub/RELEASE-STRATEGY.md) — versioning, and which packages are pinned
