# Deployment & Required Secrets (for forks)

This repo publishes the VpnHood **client** apps through GitHub Actions. If you fork
the repo and want the publishing workflows to run, you must provide your own
credentials as **repository secrets** — the originals are never committed (they live
outside the repo, in a sibling `../.user/` folder, on the maintainer's machine).

> This document is the source of truth for *what* secrets each workflow needs.
> Keep it in sync whenever a workflow gains or drops a `secrets.*` reference.

## Activating the workflows (fresh fork / import)

If you fork with the **GitHub "Fork" button**, the workflows are copied for you — just enable
Actions on your fork (the **Actions** tab → "I understand my workflows, go ahead and enable them")
and they appear.

If instead you populate a repo by **pushing existing history into a new, empty repo** (a mirror or
`git push` of the whole history), GitHub may show the workflow files in the code tree but **not list
them under Actions**, so they can't be run. This is because GitHub indexes a workflow on the push
whose **diff changes that file** — and an initial bulk-history push whose tip commit doesn't touch
the workflow files leaves them unindexed.

To activate them, make **one push whose diff touches each workflow file** (a comment line is enough),
then they register and become dispatchable:

```bash
# minimal: bump a comment in each workflow you want to activate, then push to the default branch
git commit -am "ci: activate workflows" && git push
# verify GitHub now lists them (expect the full count):
gh api repos/<owner>/<repo>/actions/workflows -q .total_count
```

`pub/Client/PublishByGithub.ps1` also pre-checks this and fails with the same instruction if a
workflow it needs is not yet indexed.

## How to set a secret

```bash
# from inside your fork's working copy
gh secret set SECRET_NAME --body "value"
gh secret set SECRET_NAME < path/to/file        # for file-based values
```
Or in the GitHub UI: **Settings → Secrets and variables → Actions → New repository secret**.

## Secrets at a glance

| Secret | Used by | Required? | What it is |
|---|---|---|---|
| `GITHUB_TOKEN` | all release/publish workflows | Automatic | Provided by GitHub; no action needed. |
| `PUBLISHER_APP_PRIVATE_KEY` (+ `PUBLISHER_APP_CLIENT_ID` **Variable**) | `publish_app.yml` (release job) | Required only for a **cross-repo release** | Private key + Client ID (the `Iv23…` id on the App's settings page, not the numeric App ID) of a GitHub App installed on the release repo with `Contents: Read and write`. Needed only when `VH_PUBLISH_REPO` points somewhere other than the repo running the workflow — `github.token` is scoped to the caller and cannot write a release elsewhere. Set on the **publishing** repo (e.g. `Vpnhood.App.Client`), not on the release repo. Absent while a cross-repo release is requested → the run fails loudly rather than 404-ing inside `gh`. |
| `GOOGLE_PLAY_API_KEY` | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`), `_publish_listing_play.yml` | Optional (Play) | Google Play service-account JSON (whole file contents). Present → the AAB is published to Play, the Play-signed APK is attached to the release, and the store LISTING can be pushed. Absent → the Play publish is skipped with a warning (the job stays green); nothing is pushed to Google Play. |
| `AZURE_SIGNING_CREDENTIAL` | `publish_client.yml` (in `Vpnhood.App.Client`) | Optional (Windows signing) | The single Azure service-principal JSON you download from Azure (contains `AZURE_TENANT_ID`/`AZURE_CLIENT_ID`/`AZURE_CLIENT_SECRET`; other fields ignored). Paste the whole file. Absent **together with** `AZURE_SIGNING_TARGET` → the setup builds unsigned with a warning; present without it → the build **fails** (see the pair rule below). |
| `AZURE_SIGNING_TARGET` | `publish_client.yml` (in `Vpnhood.App.Client`) | Optional (Windows signing) | Single JSON in Azure Trusted Signing's `metadata.json` schema: `Endpoint`, `CodeSigningAccountName`, `CertificateProfileName`. Not secret and not part of the Azure credential file; required alongside it for signing to run. Store it as an org/repository **Variable**. These two are an all-or-nothing **pair**: both set → signed, neither set → unsigned + warning, exactly one set → the build **fails**, because a half-configured signer ships an unsigned installer from a green run. |
| `MSSTORE_TENANT_ID` / `MSSTORE_CLIENT_ID` / `MSSTORE_CLIENT_SECRET` (+ `MSSTORE_PRODUCT_ID`, `MSSTORE_PUBLISH_MODE` **Variables**) | `publish_app.yml` (`build-winstore`, `publish-msstore`) | Optional (Microsoft Store) | An Entra app with the Manager role in your Partner Center account: its tenant, client ID and client secret. The variable, the app's Store ID, turns the Store edition's build on; with it and the secrets, a stable release submits the package, and the listing the repository holds, to certification; `MSSTORE_PUBLISH_MODE` (`Immediate` or `Manual`) sets whether a certified update goes live by itself. Without the secrets the package is built and not submitted, with a warning. See [Microsoft Store](#microsoft-store--publish_appyml-via-the-apps-repo). |
| `GALAXYSTORE_SERVICE_ACCOUNT_ID` / `GALAXYSTORE_PRIVATE_KEY` (+ `GALAXYSTORE_CONTENT_ID`, `GALAXYSTORE_GMS` **Variables**) | `publish_app.yml` (`publish-galaxystore`) | Optional (Galaxy Store) | A Seller Portal service account with the *Publishing* scope (*Assistance* → *API Service*): its ID and private key (the whole PEM). The variables are the app's Content ID, which turns the job on, and `Y`/`N` for Google services in the binary. Without the key the job warns and sends nothing. |
| `ANDROID_KEYSTORE_GOOGLE_BASE64` / `_PASSWORD` (+ optional `_ALIAS`) | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (Android signing) | Base64 of the keystore that signs the Google AAB, plus its store password. Same secret NAME on either app's repo — the workflow routes it per app. The key alias is auto-detected; set `_ALIAS` only for a multi-entry keystore. |
| `ANDROID_KEYSTORE_WEB_BASE64` / `_PASSWORD` (+ optional `_ALIAS`) | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (Android signing) | Base64 of the keystore that signs the Web + Web-arm64 APKs, plus its store password. Alias auto-detected; set `_ALIAS` only for a multi-entry keystore. |
| `APPLE_DISTRIBUTION_CERT_BASE64` / `_PASSWORD` | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (iOS signing) | Base64 of the Apple **Distribution** certificate `.p12` (with private key) that signs the iOS `.ipa`, plus its export password. ONE cert signs every app of the team — set it as an **organization** secret visible to both app repos (or repeat it per repo). Absent → the iOS build is UNSIGNED (no `.ipa`, a warning); there is no ephemeral fallback (App Store builds can't self-sign). |
| `IOS_PROVISION_APP_BASE64` | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (iOS signing) | Base64 of the **App Store** provisioning profile for the app. Per-app **repository** secret — the profile is minted for that repo's own bundle id (Client `com.vpnhood.client.ios`, Connect `com.vpnhood.connect.ios`). |
| `IOS_PROVISION_EXT_BASE64` | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (iOS signing) | Base64 of the **App Store** provisioning profile for that app's Network Extension (`…ios.networkextension`). The extension needs its own profile. |
| `TVOS_PROVISION_APP_BASE64` / `TVOS_PROVISION_EXT_BASE64` | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (Apple TV signing) | The same two for the Apple TV: **tvOS App Store** profiles for the same two ids, as the Apple TV app is the same app's tvOS build. Set both or neither; absent → no Apple TV `.ipa` (a warning), the iOS build unchanged. |
| `ACCESS_KEY_AD` / `ACCESS_KEY_PREMIUM` | `_build_app_android.yml`, `_build_app_ios.yml`, `_build_app_windows.yml`, `_build_app_linux.yml` | **Required (Connect only)** | The `vh:…` default server access key embedded in each Connect distribution, written to `.user/VpnHoodConnect/access_key_ad.txt` / `access_key_premium.txt` before the build. Keys are per-entitlement, not per-store: `ACCESS_KEY_AD` = the ad-supported Android Google (Play) build only; `ACCESS_KEY_PREMIUM` = every ad-free distribution (iOS **+ Android web APK + Windows setup + Linux**). Absent on a strict publish → the build **FAILS** (`Assert-DefaultAccessKey`): Connect without a default server opens on an empty server list. Ignored by Client builds, and skipped entirely for a fork with no `PUBLISH` variable. |
| `APPSTORE_CONNECT_API_KEY` (+ `_API_KEY_ID` + `APPSTORE_CONNECT_ISSUER_ID`) | `publish_client.yml` (in `Vpnhood.App.Client`), `connect_publish.yml` (in `Vpnhood.App.Connect`) | Optional (App Store upload) | The App Store Connect API key: the `.p8` **contents** (raw PEM text, NOT base64), its Key ID, and the Issuer ID. Team-wide like the cert — suits an **organization** secret. Present → the `.ipa` is uploaded to TestFlight (prerelease) / App Store (stable). Absent → the upload is skipped with a warning (job stays green). |

## Building your own app (fork-friendly)

The publish scripts are written so a fork can build and release its **own** app without editing any
committed file. Two things are configurable:

**1. Release repository (where artifacts are published and what the generated `*.json` update URLs
point to).** Resolved in this order:

1. `VH_PUBLISH_REPO` env/secret/**variable** — `owner/repo` (Connect can be split off with
   `VH_CONNECT_PUBLISH_REPO`; unset = same repo as the client).
2. `GITHUB_REPOSITORY` — automatically set in GitHub Actions, so a fork's CI publishes **to itself**.
3. The clone's `origin` remote (local desktop builds).
4. If nothing resolves, an obvious placeholder (`https://your-company-domain/your-product`) so the
   build still succeeds and the unconfigured URL is visible in the generated JSON.

In CI, `publish_app.yml` and every `_build_app_*` module read the `VH_PUBLISH_REPO` **repository
variable of the calling repo** and fall back to `GITHUB_REPOSITORY`. Setting it is what lets a
store-asset repo publish an app whose Releases page lives somewhere else — the client is dispatched
from `Vpnhood.App.Client` but releases into `vpnhood/VpnHood`, so existing download links, README
badges and in-app update URLs keep resolving.

Two things must both be true for that split, and each fails loudly if it is not:

- **The builds must see it too, not just the release job.** The generated `*.json` install/update
  URLs are written during the per-platform builds. That is why the variable is read in all four
  `_build_app_*` modules — reading it only at release time would ship JSON pointing at a repo with
  no releases, and nothing in the run would go red.
- **A cross-repo release needs `PUBLISHER_APP_CLIENT_ID` + `PUBLISHER_APP_PRIVATE_KEY`** on the publishing
  repo (see the table above). `github.token` is scoped to the caller and cannot create a release
  elsewhere.

**2. Per-app identity (optional, never committed).** All **non-secret** build settings live in one
`publish.json` at the app root — easy to manage and mirrored by a single GitHub **variable**. The app's
runtime `appsettings.json` is a single **shared** file at the app root, embedded (as `AppSettings.json`)
by every distribution (google, web, windows, linux, ios) — a superset where each distribution
reads the keys it needs and ignores the rest. Signing keys/passwords live in a per-store subfolder
(`google/`, `web/`), one file per GitHub **secret**, with the store in the filename so it matches the
secret name (`android_keystore_google.p12` ↔ `ANDROID_KEYSTORE_GOOGLE_BASE64`):

```
.user/VpnHoodClient/publish.json                            all non-secret config (below)
.user/VpnHoodClient/appsettings.json                        shared app settings (all distributions), embedded
.user/VpnHoodClient/appsettings.Debug.json                  Debug-config override (optional)
.user/VpnHoodClient/google/android_keystore_google.p12      signing key   — secret
.user/VpnHoodClient/google/android_keystore_google_password.txt  store password — secret
.user/VpnHoodConnect/access_key_ad.txt                      Connect default access key, ad-supported builds (Android Google and Samsung)
.user/VpnHoodConnect/access_key_ad.Debug.txt                Debug-config override (optional)
.user/VpnHoodConnect/access_key_premium.txt                 same, for EVERY ad-free distribution (iOS, Android web APK, Windows setup, Linux)
.user/VpnHoodConnect/access_key_premium.Debug.txt           Debug-config override (optional)
.user/VpnHoodClient/web/… , .user/VpnHoodConnect/web/…       (per-store signing keys only)
.user/<app>/ios/ios_provision_app.mobileprovision           App Store profile, app        — secret IOS_PROVISION_APP_BASE64
.user/<app>/ios/ios_provision_ext.mobileprovision           App Store profile, extension  — secret IOS_PROVISION_EXT_BASE64
.user/<app>/ios/tvos_provision_app.mobileprovision          tvOS App Store profile, app   — secret TVOS_PROVISION_APP_BASE64
.user/<app>/ios/tvos_provision_ext.mobileprovision          tvOS App Store profile, extension — secret TVOS_PROVISION_EXT_BASE64
.user/<app>/ios/ios_signing.json                            local marker ({ "Signed": false } = build unsigned); CI regenerates it from the secrets
.user/vendors/apple/apple_distribution_cert.p12 (+ _password.txt)         not per-app: one Apple Distribution cert signs every app — org secret APPLE_DISTRIBUTION_CERT_BASE64/_PASSWORD
.user/vendors/apple/appstore_connect_api_key_<KEYID>.p8 (+ id/issuer txt) not per-app: App Store Connect API key — org secrets APPSTORE_CONNECT_API_KEY/_API_KEY_ID/_ISSUER_ID
```

`publish.json` is **all-or-nothing**: its mere presence switches the build into STRICT mode, where
every required key must be there or the build throws. There is no field-level fallback, so a
half-filled config can never silently ship to the wrong repo (`pub/lib/AppPublishConfig.ps1`).

It says how a release ships, not who the app is. Every id comes from the app's identity, the
product's id base with the platform, and `.web` for the website's builds
(`src/apps/<Product>/Directory.Build.props`, see
[source-layout](../source-layout.md#the-apps-identity)); a fork sets its own base there. The published
files are named after the app's folder here (`VpnHoodClient`), its package title.

```jsonc
{
  "RepoUrl": "https://github.com/owner/repo",          // REQUIRED — release repo for this app
  "InstallationPageUrl": "https://.../download",       // REQUIRED — Windows install page
  "Distributions": {                                   // each block OPTIONAL
    "Google": { "AndroidKeystoreAlias": "" },          // google = Play AAB
    "Web":    { "AndroidKeystoreAlias": "" }           // web = web + arm64 APKs
  }
}
```

- The two top-level keys are **required once the file exists** — omitting either throws.
- `AndroidKeystoreAlias` — the signing alias (non-secret, hence in the config); optional, absent =
  auto-detect the single key entry, or the optional `ANDROID_KEYSTORE_<NAME>_ALIAS` secret for a
  multi-entry keystore.
- `PackageTitle` and `AndroidPackageId`, which an older file may still carry, are ignored: the
  identity gives both.

> **Field names are exact.** `AndroidKeystoreAlias` — NOT `KeystoreAlias`. A misnamed key reads as
> absent.

With **no** `publish.json` at all the build is lenient: built-in csproj defaults, and no `.user` or
GitHub config is looked up at all — the local/dev quick-build path.
(`.user` lives outside the repo and is never committed; create these files when you want to override.)

## Per-platform setup

### Linux client — `publish_app.yml` (via `publish_client.yml` (in `Vpnhood.App.Client`))
No secrets required. Builds self-contained `linux-x64` / `linux-arm64` packages.
**Connect** additionally requires `ACCESS_KEY_PREMIUM` (Linux has no ads, so it embeds the 'premium'
key shared by every ad-free distribution); the build fails without it on a strict publish.

### Android client — build (`publish_app.yml`, via `publish_client.yml` (in `Vpnhood.App.Client`))
Builds the Google AAB, the Web APK, and the Web arm64 APK on an `ubuntu-latest` runner,
reusing the existing publish scripts. A JDK 17 and the `.NET` Android workload are set up
on the runner, and the Android SDK is auto-provisioned.

**Signing (optional):** signing config is built by `pub/lib/Initialize-CiAndroidSigning.ps1`.

- Each keystore below is independent: set a key's group and its real keystore is used.
- If a key's secrets are absent, an **ephemeral throwaway keystore** is generated so the build still
  completes — but those artifacts are **not** release/Play-Store grade. Never upload the
  production app-signing key to a public/test repo just to make a test build pass.

To sign with real keys (encode the keystore first: `base64 -w0 my.keystore`):

- `ANDROID_KEYSTORE_GOOGLE_BASE64` / `ANDROID_KEYSTORE_GOOGLE_PASSWORD`
  — the keystore that signs the **Client Google** AAB.
- `ANDROID_KEYSTORE_WEB_BASE64` / `ANDROID_KEYSTORE_WEB_PASSWORD`
  — the keystore that signs the **Client Web** and **Web-arm64** APKs.

Key aliases are **auto-detected** from each keystore at publish time, so you can use your own
keystore without matching our alias or editing the repo. Only if your keystore holds **more than one
key entry** (auto-detect won't guess) set the optional `ANDROID_KEYSTORE_<NAME>_ALIAS` secret naming
the key to use — e.g. `ANDROID_KEYSTORE_GOOGLE_ALIAS`.

**Connect uses the same secret NAMES**, set on its own repo (`Vpnhood.App.Connect`):
`ANDROID_KEYSTORE_GOOGLE_BASE64` / `_PASSWORD` and `ANDROID_KEYSTORE_WEB_BASE64` / `_PASSWORD`. The
`CONNECT_`-prefixed names that appear in `_build_app_android.yml` are internal **environment**
variables — the workflow routes the same secret into `ANDROID_KEYSTORE_CLIENT_*` or
`ANDROID_KEYSTORE_CONNECT_*` depending on which app is building, so only the active app's keystore is
exposed to the build. Do **not** create secrets under the `CONNECT_` names: they would never be read,
and the build would fall back to an ephemeral keystore that Play rejects.
`Initialize-CiAndroidSigning.ps1` materializes each into `.user/<app>/<store>/android_keystore_<store>.p12`
(+ `_password.txt`, optional `_alias.txt`) — see `pub/lib/android-signing.json` for the secret→app/store map.

### Android client — Google Play (`publish_client.yml` (in `Vpnhood.App.Client`); the store LISTING ships separately via `publish_listing.yml`)
- `GOOGLE_PLAY_API_KEY`: create a service account in the Google Play Console with the
  *Release* permission, generate a JSON key, and store the file contents.
- Update `fastlane/Appfile` (`package_name`) to **your** application ID — the current
  value `com.vpnhood.client.android` belongs to the upstream project and you cannot
  publish to it.
- Track mapping is automatic: prereleases → `alpha`, stable → `production`.

### Store listings — `publish_listing.yml` (reusable; dispatched from the store-asset repos)

Listing text + screenshots (Google Play and the App Store) do **not** ship with releases: the
store-asset repos (`Vpnhood.App.Client` / `Vpnhood.App.Connect`) dispatch their `publish_listing.yml`
stub, which calls this repo's reusable workflow. It runs in the caller's context, so the caller repo
needs the credentials (`GOOGLE_PLAY_API_KEY`, `APPSTORE_CONNECT_*`) and gets the published-state
commit — no PAT anywhere. The full maintainer's map for the listing pipeline (tools, invariants,
verification commands, Apple failure lore) lives in
[`tools/StoreListing/README.md`](../../tools/StoreListing/README.md) — read it before changing any of these workflows.

### Windows client — `publish_app.yml` (via `publish_client.yml` (in `Vpnhood.App.Client`))
The setup is built with **NSIS** (`pub/lib/vh-installer/win/install-client.nsi`, packed by `New-ClientSetup.ps1` beside it) on a
`windows-latest` runner, whose image carries `makensis` (else Chocolatey installs it); it needs no license or secret. An app
outside this repository finds the same scripts in the package `VpnHood.AppHosting.Desktop.WindowsTun`, in the folder that its
`VhWindowsSetupDir` property names: the app template's `src/VpnApp.Windows.Web/_publish.ps1` shows how.

- **`ACCESS_KEY_PREMIUM`** (Connect only) — the default access key baked into the setup. Windows has no
  ads, so it embeds the 'premium' key shared by every ad-free distribution. The build fails without it
  on a strict publish, so an installer can never ship with an empty server list.

**Microsoft Defender:** `Invoke-DefenderScan.ps1`, in the same folder, scans the app's files and then its setup with the newest
definitions, in every build, and what it finds stops the build before anything is signed: Microsoft suspends the account that
signed a file its Defender calls malware, by mistake too. The files are scanned in their folder because Defender does not look
into a setup. On a PC where another antivirus has Defender's place, the scan is left out with a warning; on a GitHub runner
that is an error. It needs no account. A clean scan promises nothing for the next day, as the definitions change daily. Microsoft
checks a file by hand at [its file submission page](https://www.microsoft.com/wdsi/filesubmission), which takes a sign-in: send it a
setup whose own code changed before it is released, and a file that Defender calls malware by mistake.

**Code signing (optional, `publish_client.yml` (in `Vpnhood.App.Client`)):** signing is **off unless the Azure
credential and the Trusted Signing target are both present**, in which case the build signs
every published binary that does not already carry a vendor signature (the two apphost `.exe`s - the
app's and its VPN host's - plus our own `VpnHood*.dll` assemblies, and the install root's two launchers; the .NET runtime
keeps its Microsoft signature) and then the setup and the uninstaller inside it (NSIS's
`!uninstfinalize` runs `pub/lib/Sign-File.ps1` on it while it packs it), via Azure Trusted Signing — now surfaced as
**Artifact Signing** (`sign code artifact-signing`; the old `trusted-signing` verb still works but the
CLI marks it obsolete). Any file that already carries a signature is never re-signed, and a signing
failure is fatal. The same pair (via `SignFiles.ps1`) is honoured by `publish_nugets.yml`, which
signs each package's own assembly between build and pack. The `.nupkg` wrapper is deliberately left
to nuget.org's own repository signature, applied at ingestion. Do NOT add author signing: it requires
registering a long-lived certificate on the nuget.org account, after which *every* future push must
be signed with it — impossible with Trusted Signing's ~3-day rotating certificates, so the whole
suite would stop publishing at the next rotation (NuGetGallery#10027). They are an all-or-nothing **pair**: with **neither** set the setup is built **unsigned** with a
warning (the fork-friendly path), but with **exactly one** set the build **fails** — a half-configured
signer otherwise ships an unsigned installer from a green run, which is how every release before
8.1.843 went out unsigned unnoticed (the org had the credential; the target was never set anywhere).
The NSIS script itself carries no signer. To enable it under **your own organization's identity**:

- `AZURE_SIGNING_CREDENTIAL` — the single JSON credential you download from Azure for a service
  principal with the *Trusted Signing Certificate Profile Signer* role, scoped to your signing
  account. Paste the whole file as the secret value (it carries `AZURE_TENANT_ID`,
  `AZURE_CLIENT_ID`, and `AZURE_CLIENT_SECRET`; any extra fields like `subscriptionId` are ignored).
  Locally, the same file is read from `.user/vendors/azure/azure_signing_credential.json`.
- `AZURE_SIGNING_TARGET` — a single JSON in Azure Trusted Signing's own `metadata.json` schema
  (the file `signtool`'s dlib consumes), not secret:
  - `CodeSigningAccountName` — your Trusted Signing account name.
  - `CertificateProfileName` — the certificate profile to sign with.
  - `Endpoint` — the regional endpoint, e.g. `https://wus2.codesigning.azure.net/`.

  ```json
  { "Endpoint": "https://wus2.codesigning.azure.net/", "CodeSigningAccountName": "…", "CertificateProfileName": "…" }
  ```

  Locally, the same file is read from `.user/vendors/azure/azure_signing_target.json`.
- `CODE_SIGNING` — a **repository variable** of the repo whose workflow runs. Set to `off`, it builds the Windows
  apps and the NuGet packages unsigned on purpose, with the pair still in place: for the days when the signing
  account is suspended or its certificate revoked. Delete it to sign again.

Do not reuse a third-party/previous signer — the published identity comes from the
certificate profile, so verify it resolves to **your** organization before shipping.

### Microsoft Store — `publish_app.yml` (via the app's repo)
The Store edition (`<Prefix>.Windows.Microsoft`, a sandboxed MSIX with a VPN plug-in) is built by
`_build_app_winstore.yml` on a `windows-latest` runner, whose Windows SDK has the packing tools, when the
app's repository has the variable `MSSTORE_PRODUCT_ID`: on every publish, prereleases too, so a change that
breaks the package shows before a release. It needs the same `.user` files as the Windows setup above
(`ACCESS_KEY_PREMIUM` for Connect, as the Store edition is ad-free). The package is unsigned: Partner Center
signs it.

On a stable release, `publish-msstore` submits it through Partner Center's submission API
(`pub/lib/publish-msstore.mjs`, Node built-ins only): a new submission made from the last published one, with
the new package in place of the old and, when the caller's repository has the compiled listing
(`fastlane/metadata/microsoft/<language>/`, from the `microsoft.*` texts of `store-i18n`, and the screenshots in
`store/microsoft/<language>/screenshots/`), every language's short description, description, product features,
search terms and screenshots in place of the old ones, languages the listing lacks added; then it commits it to
certification and waits until Partner Center has taken it in. Microsoft takes a package and its listing in one
submission, so the listing rides with the release, as Galaxy Store's does. It needs the `MSSTORE_TENANT_ID`,
`MSSTORE_CLIENT_ID` and `MSSTORE_CLIENT_SECRET` secrets; without the last it warns and submits nothing. With the
variable `MSSTORE_PUBLISH_MODE` (`Immediate` or `Manual`), the submission takes that publish mode, so
`Immediate` puts each certified update live without a **Publish now**; without it, the mode is the last
submission's. It leaves the Store alone while a submission is in certification, and fails on a draft left in
Partner Center. `--check` reports what a release would change, sending nothing. The first submission is made by
hand, and the Store's part of the pipeline
works only after it is published ([the Store guide](../publish-your-app/microsoft-store.md), step 9). Neither
job holds the GitHub release back. Set `build_winstore` or `publish_msstore` to false in a caller of
`publish_app.yml` to leave either out.

### Galaxy Store — `publish_app.yml` (via the app's repo)
The Galaxy Store APK (`<Prefix>.Android.Samsung`) is built in the Google AAB leg of `_build_app_android.yml`, signed
with the Play build's key, and kept as the artifact `<app>-android-samsung-apk`, never on the GitHub release. On a
stable release, when the app's repository has the variable `GALAXYSTORE_CONTENT_ID`, `publish-galaxystore` runs
`pub/lib/publish-galaxystore.mjs`: it reads the app's state through Seller Portal's Content Publish API and does
nothing while a submission is in review or when the live app already has the version; otherwise it uploads the APK,
writes the listing from the caller's `fastlane/metadata/android/<locale>/` (each language's title, description,
What's new and phone screenshots, the screenshots only where their files differ from the live ones), adds the binary
on the old one's devices, removes the old one and submits the update for review. Samsung reviews a text change as an
update too, so the Galaxy listing rides with the release, not with `publish_listing.yml`. `--check` reads and reports
what would change. It does not hold the GitHub release back. Set `publish_galaxystore` to false in a caller of
`publish_app.yml` to leave it out ([the Galaxy Store guide](../publish-your-app/galaxy-store.md), section 5).

### iOS (Client and Connect)
`publish_client.yml` (in `Vpnhood.App.Client`) and `connect_publish.yml` (in `Vpnhood.App.Connect`) each drive a
`build-ios` → `publish-appstore-ios` pair (mirroring Android → Play); the secrets resolve from whichever app repo
dispatches the run. On a stable release the brand repo's workflow then pushes the App Store listing to the version the
upload made (`publish_listing.yml`, `stores: appstore`) and sends that version to App Review
(`publish_appstore_review.yml`, the same `APPSTORE_CONNECT_*` secrets): it waits for each platform's build to be
processed, sets What's New from the caller's `fastlane/metadata/ios/<locale>/release_notes.txt`, attaches the build and
submits, the iPhone's and the Apple TV's apart; a platform with a submission in review is left alone with a warning.
Play's listing never goes with a release: Play reviews the two as one submission and holds both, so it goes by
`publish_listing.yml` (`stores: play`) once Play has published the release. Like every store leg it is **skip-with-warning**
when its secrets are absent, but note two hard prerequisites:

- **Runner.** The project targets `net11.0-ios` and needs the .NET 11 SDK + `ios` workload and **the exact
  Xcode that workload names** (27.3 for the workload 27.3.11109). `build-ios` runs on GitHub's hosted **`xcode-27`** image,
  installs .NET 11 and its newest workload itself, and selects the Xcode the installed workload is named after; `publish-appstore-ios` only uploads the `.ipa`, on the same image — no
  self-hosted mac required.
- **Signing can't self-sign.** An App Store `.ipa` requires an **Apple Distribution** certificate and
  **App Store** provisioning profiles issued by Apple — there is no ephemeral fallback. Without them the
  build is unsigned (no `.ipa`) and the upload is skipped.
- **Export compliance is a hard upload gate.** All four iOS plists declare
  `ITSAppUsesNonExemptEncryption=false` — Apple's prescribed value for standards-body-only crypto
  with no French-store distribution ("no documentation needed"); it makes uploads pass with no
  per-build compliance questions. **Never flip it to `true`**: true requires an Apple-issued code
  the non-France flow never grants, and every upload is then rejected with error 90592. Semantics,
  the one-time wizard, the BIS annual report, and the description text Apple asks for are all in
  [docs/legal/APP_STORE_EXPORT_COMPLIANCE.md](../legal/developer/APP_STORE_EXPORT_COMPLIANCE.md).

Secrets: `APPLE_DISTRIBUTION_CERT_BASE64` + `_PASSWORD`, `IOS_PROVISION_APP_BASE64`,
`IOS_PROVISION_EXT_BASE64`, the Apple TV's `TVOS_PROVISION_APP_BASE64` + `TVOS_PROVISION_EXT_BASE64`
(build/signing) and `APPSTORE_CONNECT_API_KEY` + `_API_KEY_ID` + `APPSTORE_CONNECT_ISSUER_ID` (upload).
`pub/lib/Initialize-CiIosSigning.ps1` materializes the cert/profiles into a CI keychain at build time
(writing `.user/<app>/ios/ios_signing.json`); `pub/lib/Publish-IosApp.ps1` produces the `.ipa` +
`<PackageTitle>-ios.json`, and with the Apple TV's profiles `<PackageTitle>-tvos.ipa`, which the upload
job sends to the same App Store record as an Apple TV build unless the caller turns `publish_appletv`
off. The Apple TV app has no json of its own: it is the same head, and checks the iOS one
for its updates.

#### Obtaining the Apple-issued iOS assets (fork checklist)

Every asset below must be **issued by Apple** for your own developer account — none can be generated
locally, and without them the build runs unsigned (compile check only, no `.ipa`). Substitute your own
bundle ids throughout; each app needs its **own pair** of App Store profiles (app + Network Extension),
while the certificate and the API key are one-per-team.

| You need | GitHub secret | How to get it |
|---|---|---|
| Apple **Distribution** cert `.p12` (incl. private key) | `APPLE_DISTRIBUTION_CERT_BASE64` | Xcode → Settings → Accounts → Manage Certificates → **+ → Apple Distribution**, then export from Keychain Access as `.p12`. (Or the developer portal: Certificates → **Apple Distribution** from a CSR.) |
| …its export password | `APPLE_DISTRIBUTION_CERT_PASSWORD` | The password you chose when exporting the `.p12`. |
| **App Store** provisioning profile for the app | `IOS_PROVISION_APP_BASE64` | Developer portal → Profiles → **+ → App Store** → the app's App ID → the Distribution cert. Download the `.mobileprovision`. |
| **App Store** provisioning profile for the extension | `IOS_PROVISION_EXT_BASE64` | Same, for the `…networkextension` App ID. The extension needs its **own** profile. |
| **tvOS App Store** profiles for the app and the extension (Apple TV) | `TVOS_PROVISION_APP_BASE64`, `TVOS_PROVISION_EXT_BASE64` | Developer portal → Profiles → **+ → tvOS App Store** → the same two App IDs and the Distribution cert. Before the first upload, add the **tvOS** platform to the app in App Store Connect (the app's page → **+** beside the platforms). |
| App Store Connect API key `.p8` contents | `APPSTORE_CONNECT_API_KEY` | App Store Connect → Users and Access → **Integrations → App Store Connect API** → generate a key (App Manager role). Download the `AuthKey_XXXX.p8` — Apple offers it **once**. |
| …the key's Key ID | `APPSTORE_CONNECT_API_KEY_ID` | Shown next to the key. |
| …the Issuer ID | `APPSTORE_CONNECT_ISSUER_ID` | Shown at the top of the API keys page. |

Turn the files into secrets and set them on the **app repo** that dispatches the publish (the cert and
API key rows suit organization secrets when several app repos share them):

```bash
base64 -i AppleDistribution.p12 | gh secret set APPLE_DISTRIBUTION_CERT_BASE64 -R <owner>/<app-repo>
base64 -i App.mobileprovision   | gh secret set IOS_PROVISION_APP_BASE64      -R <owner>/<app-repo>
base64 -i Ext.mobileprovision   | gh secret set IOS_PROVISION_EXT_BASE64      -R <owner>/<app-repo>
base64 -i TvApp.mobileprovision | gh secret set TVOS_PROVISION_APP_BASE64     -R <owner>/<app-repo>
base64 -i TvExt.mobileprovision | gh secret set TVOS_PROVISION_EXT_BASE64     -R <owner>/<app-repo>
gh secret set APPSTORE_CONNECT_API_KEY -R <owner>/<app-repo> < AuthKey_XXXX.p8   # raw .p8 text, NOT base64
```

Two Apple gotchas that cost real time (details in
[docs/ios/build-deploy-and-provisioning.md](../ios/build-deploy-and-provisioning.md), which also
carries the full white-label checklist for in-app purchase, Sign in with Apple and App Store Server
Notifications):

- **Changing capabilities on an App ID invalidates every existing profile on it.** Regenerate + re-download
  the profiles and refresh the `IOS_PROVISION_*` and `TVOS_PROVISION_*` secrets afterwards — Apple never
  retrofits a profile.
- **Renaming a profile in the portal regenerates it** (new UUID) — re-download and refresh the secret.

### Server (separate repo — `vpnhood/VpnHood.App.Server`)

The server releases from a **separate repo**, the same split as Connect: the server's code + version
live in this monorepo, but the release (GitHub release + Docker image) is produced by
`server_publish.yml` **in `vpnhood/VpnHood.App.Server`**, which checks out this monorepo at build time.
That repo has only a `main` branch (no `develop` — there is no code there); the `develop → main`
prerelease/stable model lives here in the monorepo via `bump.yml`. Trigger it with
`pub/Server/PublishByGithub.ps1` (bumps this monorepo, then dispatches the server workflow).

Because the workflow runs **inside** the server repo, it creates the release with the automatic
`github.token` — **no cross-repo PAT needed** (same trick as Connect). One ubuntu job builds both the
Linux packages and the Windows-x64 zip (the server has no Windows-only packaging step, so Windows
cross-builds on Linux). Secrets/variables live on **that** repo, not here:

| Secret / Variable | Required? | What it is |
|---|---|---|
| `GITHUB_TOKEN` | automatic | Creates the release in the server repo. No setup. |
| `DOCKERHUB_USERNAME` | Optional (Docker push) | Docker Hub account/org that owns the image. Absent → the multi-arch image push is skipped with a warning (the release still ships Linux/Windows + compose files). |
| `DOCKERHUB_TOKEN` | Optional (Docker push) | Docker Hub **access token** (not the password), with Read/Write/Delete on the image repo. |
| `DOCKER_IMAGE` (variable) | Optional | Docker Hub image name (default `vpnhood/vpnhoodserver`). Set for a fork. |
| `CODE_REPO` (variable) | Optional | Monorepo to build the server from (default `vpnhood/VpnHood`). Set for a fork. |

Locally, `pub/Server/Publish.ps1` is **build-only** for smoke tests (add `-docker 1` for a local
host-arch image via `buildx --load`); it never pushes and never creates a release — distribution is
CI-only, like the client.

## When a release goes out

The `release` job of `publish_app.yml` runs when `publish_release` is on, Linux succeeded, and no other
job failed or was cancelled. Each platform is then judged by its own job:

| The platform's job | The release |
| --- | --- |
| Succeeded | Takes its files. A missing file stops the release. |
| Was skipped | Goes out without that platform. |
| Failed or was cancelled | Does not go out at all. |

The one file that may be absent is the Play-signed APK: without `GOOGLE_PLAY_API_KEY` its job succeeds and
makes none. GitHub sometimes cancels a single job, such as one that waited too long for a runner, so a run
can stop here with nothing wrong in your code. Re-run its failed jobs within a day, while the artifacts
last: a release that fails keeps them for that.

## Maintainers: keep this in sync
When you add or remove a `secrets.*` reference in any workflow under
`.github/workflows/`, update the table and the relevant section above so forkers
always have an accurate, complete list. The **server** workflow lives in the separate
`vpnhood/VpnHood.App.Server` repo; keep its secrets documented in the Server section above.
