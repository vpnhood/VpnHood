# Build your VPN app

Start from [VpnHood.App.Template](https://github.com/vpnhood/VpnHood.App.Template): a repository that holds only your
app, for Android, iOS, the Apple TV, Windows and Linux. Every part of VpnHood comes into it as a NuGet package, so you
neither fork nor build VpnHood itself, and taking a newer VpnHood means changing one version number.

## Three steps to a running app

1. **Use the template.** Choose *Use this template* on its GitHub page, then clone your copy.
2. **Make it yours.** Everything you change is in its `app/` folder:
   - `app.props`: your app's id base and name, your company and its version. Make the base your domain reversed, then
     the app's name, as VpnHood's own apps do (`com.vpnhood.connect`): `com.example.myvpn` is My VPN from example.com.
     Each build adds its platform and store to it, and the stores and every install know your app by these ids, so
     choose the base before your first release.
   - `appsettings.json`: its settings; a key you leave out is off. `DefaultAccessKey` is the access key of the server
     your app connects to; keep it out of a public repository.
   - `branding/` and `icons/`: your logo, the first-run privacy summary and your icons.
3. **Build it.** Build each platform's head with `dotnet build`, for example `dotnet build src/VpnApp.Windows.Web`. A
   Debug build without an access key connects to VpnHood's test server, so your first run needs no server of your
   own.

The template's [README](https://github.com/vpnhood/VpnHood.App.Template#readme) has every setting, what each
platform's build needs, and how to publish. If an AI coding agent works on your app, the template's
[AGENTS.md](https://github.com/vpnhood/VpnHood.App.Template/blob/main/AGENTS.md) tells it where each change goes and
which lines never to change.

## The samples

To see VpnHood at work in a smaller app first, or to use only part of it, such as the VPN engine in an app of your
own, read [the samples](https://github.com/vpnhood/VpnHood.App.Samples): each is a small app, connected to VpnHood's
test server.

## Heads: one for each platform and store

A **head** is the project that makes one build of your app, for one platform and one store: the app you publish.
It is small: it says who the app is and which of its store's services it uses - sign-in, billing, updates - and
VpnHood's packages do the rest. The template has a head for each build:

| Head | The build it makes |
| --- | --- |
| `src/VpnApp.Android.Google` | Android, for Google Play: Google's sign-in, and Play's billing, updates and reviews |
| `src/VpnApp.Android.Samsung` | Android, for Galaxy Store: Google's sign-in, and Samsung's billing, updates and reviews |
| `src/VpnApp.Android.Web` | Android, an APK from your website: your portal's sign-in, checkout in the browser, and updates from your website |
| `src/VpnApp.Ios.Apple` | iOS and the Apple TV, for the App Store: Sign in with Apple, and the App Store's billing, updates and reviews. Its VPN runs in a head of its own, `src/VpnApp.Ios.Extension` |
| `src/VpnApp.Windows.Web` | Windows, from your website: your portal's sign-in, checkout in the browser, and updates from your website. Its `_publish.ps1` makes the setup that your website hands out. Its VPN runs in `src/VpnApp.Windows.VpnHost` |
| `src/VpnApp.Linux.Web` | Linux, from your website, as on Windows. Its VPN runs in `src/VpnApp.Linux.VpnHost` |

Sign-in and purchases need your portal (`PortalBaseUri` in `appsettings.json`); without it the app has no account.
Your customers sign in in the app itself, with their email and password, on every platform. Where the portal has a sign-in
page of its own, as a VpnHood! SELLER shop has, every head offers it too, in the device's browser, with a place to make an
account; a TV shows the page's address to open on a phone. The app asks the portal for all of it, so there is nothing to set.
What every head says the same way - your settings, your premium tier, your files - is in `src/VpnApp`, which each of
them references. [How a VpnHood app starts](app-startup.md) shows what a head writes.

## Your own servers

Your app reaches your servers through the access key in `DefaultAccessKey`. To run them, see
[the self-hosted VPN docs](https://www.vpnhood.com/self-hosted-vpn/docs/). When VpnHood! MANAGER runs them, its
[API](https://developer.vpnhood.com/manager-api/) gives each of your customers an access key from your billing system.

## How it fits together

Each head stands on VpnHood's layers: the user interface, the host that runs it on each platform, the app's logic
and the VPN engine. Each layer can be replaced on its own, and the networking packages beneath them work in any .NET
application.
[VpnHood Client Architecture](client-architecture.md) shows the layers, the contracts between them, and which part
to use for what you are building.
