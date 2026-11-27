# VpnHood documentation

Everything here is written for a reader with no prior context. Start from the row that matches what
you are trying to do.

| I want to… | Go to |
| --- | --- |
| **Build my own VPN app**, from the template | [build-your-app.md](build-your-app.md) ← start here |
| Put my own screens over VpnHood's app logic, the whole app without its UI | [use-the-app-logic.md](use-the-app-logic.md) |
| Use the VPN engine alone in my own app, in my process or through the VPN service | [use-the-engine.md](use-the-engine.md) |
| Run a VPN server from my own code, with access keys kept in files | [run-a-server.md](run-a-server.md) |
| Know what my app's head writes at start - who the app is, its options, its store's providers - and what VpnHood builds from them | [app-startup.md](app-startup.md) |
| Know what happens from a tap on Connect to Connected, what the app shows meanwhile, and why a connect fails | [connect.md](connect.md) |
| Know how ads pay for free servers: who decides a session needs one, where it loads, what a rewarded ad earns, and which ad networks to add | [ads.md](ads.md) |
| Publish my own branded VPN app to the stores | [publish-your-app/](publish-your-app/README.md) |
| Know which component talks to which, and in which direction | [topology.md](topology.md) |
| Know how a client is built - a head over five layers: the UI, its host, the app's logic, the VPN engine, networking - and the two contracts that let you replace any of them; how the app and its VPN service fit together, and which project is which half | [client-architecture.md](client-architecture.md) |
| Know how the VPN engine takes its adapter, and how a packet travels between the adapter and the tunnel | [vpn-engine.md](vpn-engine.md) |
| Find where some code lives, or what a platform app is made of | [source-layout.md](source-layout.md) |
| Ship a set of files with the app — images, fonts, words, a database | [assets.md](assets.md) |
| Know exactly which credential goes where in CI | [cicd/deployment.md](cicd/deployment.md) |
| Understand what free / trial / ad / premium mean in the app | [Policies](https://www.vpnhood.com/vpnhood-manager/docs/policies/), in VpnHood MANAGER's docs |
| Understand accounts, subscriptions, refunds | [accounts/account-lifecycle.md](accounts/account-lifecycle.md) |
| Install, run or script the Linux client (desktop or headless) | [linux/](linux/README.md) |
| Work on the iOS app or its VPN extension | [ios/](ios/README.md) |
| Work on split tunnelling (by country, domain, or app) | [split-ip/](split-ip/README.md) |
| Know what the apps and the server report to analytics, and what turns it off | [tracking/](tracking/README.md) |
| Read the policies our users are shown | [legal/end-user/](legal/end-user/README.md) |

---

## Publishing your own app

For anyone standing up their own app — a fork, a white-label, or us shipping a new brand.

| Document | What it covers |
| --- | --- |
| [publish-your-app/README.md](publish-your-app/README.md) | **The map.** What to prepare, what order, what only a human can do. Non-technical. |
| [publish-your-app/apple-app-store.md](publish-your-app/apple-app-store.md) | Every hand step in Apple's two consoles. |
| [publish-your-app/google-play.md](publish-your-app/google-play.md) | Every hand step in the Play Console. |
| [cicd/deployment.md](cicd/deployment.md) | The credential-by-credential reference the pages above defer to. |

Store policy and legal checkpoints a publisher must clear:

| Document | What it covers |
| --- | --- |
| [legal/developer/APP_STORE_PRIVACY.md](legal/developer/APP_STORE_PRIVACY.md) | Apple's privacy questionnaire, answered and explained — plus the non-privacy rules that remove VPN apps (who may publish one, age rating, trademark, licence). |
| [legal/developer/APP_STORE_TERRITORIES.md](legal/developer/APP_STORE_TERRITORIES.md) | Which countries to switch off before the first release, and why. |
| [legal/developer/APP_STORE_EXPORT_COMPLIANCE.md](legal/developer/APP_STORE_EXPORT_COMPLIANCE.md) | The encryption declaration Apple requires, and the one setting that must never be flipped. |
| [legal/developer/EXPORT_COMPLIANCE.md](legal/developer/EXPORT_COMPLIANCE.md) | The underlying export classification, stated publicly. |

## How the product behaves

| Document | What it covers |
| --- | --- |
| [connection-options.md](connection-options.md) | Where an app shows premium, or never does; what a user is offered per location is on MANAGER's Policies page. |
| [ads.md](ads.md) | How ads work, for the business: the server's side decides when a session needs an ad and what it earns, the app which ads it shows; where an ad loads, before the VPN, beside it or through it, and why; what ads through the VPN risk; more time for a rewarded ad, and how the server checks one; adding an ad network, and the networks that do not accept VPN apps. |
| [accounts/account-lifecycle.md](accounts/account-lifecycle.md) | Sign-in, subscriptions, access codes, renewals, refunds — the business flow end to end. |

## Engineering notes

| Area | Document |
| --- | --- |
| Source layout | [source-layout.md](source-layout.md) — the library layers and the apps in `src/`, the tools and tests beside it, what a head is made of, what every Android app shares and how a head overrides it, how the browser page is built and placed |
| Assets and zips | [assets.md](assets.md) — why data ships as a placed zip and never as an embedded resource, the provider chain that reads one, and why the paired-phone page is WebAssembly |
| Component topology | [topology.md](topology.md) — who connects to whom, in which direction, and how many of each |
| App startup | [app-startup.md](app-startup.md) — what a head writes (who the app is, its options with its store's providers) and what the host builds from them: the device, the app, the UI; each platform's entry points |
| Connect | [connect.md](connect.md) — from a tap on Connect to Connected: the app gets ready, the VPN service starts, the engine finds a server and sends its hello, the server's session, redirect or refusal, the ad and the adapter; the states the app shows, the errors at each step, and the two checks the app makes before it shows one |
| Client architecture | [client-architecture.md](client-architecture.md) — the head, the app you publish, over five layers (AppUi, AppHosting, AppLogic, Core, Net) and their two contracts, the app API and the VPN service contract, with what each lets you build on your own; the app and its VPN service: where each runs on every platform, the channel between them, and the projects of each half |
| VPN engine | [vpn-engine.md](vpn-engine.md) — how the engine takes the adapter the platform makes and starts, and how a packet travels: the packet handler, the local TCP stack, the bypass, the tunnel and its channels, and the connections to the server |
| Protocol 15 | [protocol-15.md](protocol-15.md) — HTTP request proof, rollout order, compatibility and proxy limitations |
| iOS app + Network Extension | [ios/](ios/README.md) — architecture, build & provisioning, memory limits, runtime rules |
| Android | [android/google-signin-setup.md](android/google-signin-setup.md) — Google sign-in in debug builds |
| Split tunnelling | [split-ip/](split-ip/README.md) — by country, by domain, by app |
| Tracking | [tracking/](tracking/README.md) — what each component reports to Google Analytics, to which id, and the switch |

## Releases and CI

| Document | What it covers |
| --- | --- |
| [cicd/deployment.md](cicd/deployment.md) | Secrets, variables, and how a fork configures its own app. |
| [cicd/server-publishing.md](cicd/server-publishing.md) | How the VpnHood server is released. |

Release *engineering* runbooks live next to the scripts they describe, not here:
[`pub/RELEASE-STRATEGY.md`](../pub/RELEASE-STRATEGY.md) (versioning and release model),
[`pub/MODULE-REPOS.md`](../pub/MODULE-REPOS.md) and [`pub/TOOL-REPOS.md`](../pub/TOOL-REPOS.md)
(giving a library or tool its own repo and NuGet cadence).

## Legal texts shown to users

[legal/end-user/](legal/end-user/README.md) — binding, user-facing policies. These are published
documents: change them deliberately, and read that folder's README before editing.
