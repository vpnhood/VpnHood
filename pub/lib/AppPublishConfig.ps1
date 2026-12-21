# Loads the optional per-app publish config from a single JSON file: .user/<appFolder>/publish.json.
# These are NON-secret build settings, so one file (mirrored by one GitHub *variable*) is far easier to
# manage than a folder of tiny files. Anyone who forks the repo can build their OWN app without editing a
# committed file. The app's runtime appsettings is a single SHARED file at the app root
# (.user/<app>/appsettings.json), embedded across all distributions. Signing keys/passwords/access keys
# stay as their own files in per-store subfolders (.user/<app>/<store>/) because each is its own GitHub
# secret — see Publish-AndroidApp.ps1 / Initialize-CiAndroidSigning.ps1.
#
# ALL-OR-NOTHING (strict) by design — the presence of publish.json is the switch:
#   * publish.json ABSENT  -> lenient: the build uses the committed built-in defaults (the head's own
#                             ApplicationId, from the app's identity, etc.). This is the local/dev
#                             quick-build path.
#   * publish.json PRESENT  -> STRICT: every required key must be there or we THROW. There is NO
#                             field-level fallback to defaults, so a half-filled config can never
#                             silently ship the wrong id/repo. Same on GitHub: if the variable exists,
#                             the build refuses to run half-configured.
#
# publish.json shape - how a release ships, not who the app is: the ids and the title come from the
# app's identity (src/apps/<Product>/Directory.Build.props), the published files are named after the
# app's folder (.user/<appFolder>), and a PackageTitle or AndroidPackageId left over from before the
# identity is ignored:
#   {
#     "RepoUrl": "https://github.com/owner/repo",        REQUIRED  release repo for this app
#     "InstallationPageUrl": "https://.../download",     REQUIRED  Windows install/download page
#     "Distributions": {                                 optional per store (google = Play AAB, web = APKs)
#       "Google": { "AndroidKeystoreAlias": "" },
#       "Web":    { "AndroidKeystoreAlias": "" }
#     }
#   }
#
# AndroidKeystoreAlias is optional: it's the signing alias, auto-detected from the keystore when omitted
# (that's derivation from the real key, not a guessed default).

function Get-AppPublishConfig {
    param([Parameter(Mandatory = $true)][string]$appFolder)

    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot);
    $jsonPath = Join-Path (Join-Path "$repoRoot/../.user" $appFolder) "publish.json";

    # Same shape regardless of whether the file exists, so callers never null-check the container.
    # `exists` is the strict-mode switch (see header): callers use it to decide default vs throw.
    $result = @{ exists = $false; repoUrl = $null; installationPageUrl = $null; keystoreAlias = @{} };
    if (-not (Test-Path $jsonPath)) { return $result; }
    $result.exists = $true;

    try { $json = Get-Content $jsonPath -Raw | ConvertFrom-Json; }
    catch { Throw "publish.json is not valid JSON ($jsonPath): $($_.Exception.Message)"; }

    # STRICT top-level: both are required once publish.json exists (shared by win/linux/android).
    foreach ($k in @('RepoUrl', 'InstallationPageUrl')) {
        if ([string]::IsNullOrWhiteSpace($json.$k)) {
            Throw "publish.json is present ($jsonPath) but '$k' is missing/empty. In strict mode every key is required (no fallback to defaults). Add '$k', or remove publish.json to build with built-in defaults.";
        }
    }
    $result.repoUrl             = $json.RepoUrl.Trim();
    $result.installationPageUrl = $json.InstallationPageUrl.Trim();

    # Distributions keyed by store (google | web); member access is case-insensitive. AndroidKeystoreAlias
    # is optional (auto-detected otherwise).
    foreach ($store in @('google', 'web')) {
        $dist = $json.Distributions.$store;
        if ($null -eq $dist) { continue; }
        if (-not [string]::IsNullOrWhiteSpace($dist.AndroidKeystoreAlias)) { $result.keystoreAlias[$store] = $dist.AndroidKeystoreAlias.Trim(); }
    }
    return $result;
}

# Strict guard for the app's SHARED appsettings (.user/<app>/appsettings.json, embedded as AppSettings.json
# by every distribution's csproj via Condition="Exists"). One file per app is shared across all stores /
# platforms (google, web, windows, linux, ios): it's a superset — each distribution reads the
# keys it needs and ignores the rest. Enforced ONLY when publish.json exists (strict mode): with NO
# publish.json we build from built-in defaults and deliberately do NOT look for this — or any other —
# .user / GitHub config. Throws when strict and the file is absent, so a real build can never silently
# ship default settings via the csproj's Exists() short-circuit.
function Assert-AppSettings {
    param([Parameter(Mandatory = $true)][string]$appFolder)

    if (-not (Get-AppPublishConfig $appFolder).exists) { return; }   # no publish.json -> defaults only, no lookups
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot);
    $file = Join-Path (Join-Path "$repoRoot/../.user" $appFolder) "appsettings.json";
    if (-not (Test-Path $file)) {
        Throw "publish.json is present (strict mode) but the shared appsettings is missing: '$file'. It is embedded as AppSettings.json; a build without it would silently ship default settings. Add it, or remove publish.json to build with built-in defaults.";
    }
}

# Strict guard for CONNECT's default server access key (.user/<app>/access_key_<kind>.txt, embedded as
# access_key_default.txt by each Connect distribution's csproj via Condition="Exists"). Connect is
# useless without it: the app ships with DefaultAccessKey=null and the UI opens on an empty server list, which is
# exactly how a keyless Windows installer went out in 8.1.838-prerelease. The csproj Exists() short-circuit and the
# CI "secret not set" warning both fail OPEN, so nothing downstream notices — this is the one place that fails CLOSED.
#
# CLIENT never embeds a key (it prompts for one by design), so this is Connect-only: callers pass -connect.
# Gated on strict mode like Assert-AppSettings, so a fork with no publish.json still builds keyless.
#
# Keys are per-ENTITLEMENT, not per-distribution: the Android Google and Samsung builds are the ad-supported
# ones and embed access_key_ad; every other distribution (web, ios — and windows/linux, which share 'web')
# is ad-free and embeds access_key_premium. Callers still pass their $distribution and the ad/premium
# mapping lives here, so a new distribution gets the premium key unless this one map says otherwise.
# The file maps 1:1 to its GitHub secret: ACCESS_KEY_AD / ACCESS_KEY_PREMIUM.
function Assert-DefaultAccessKey {
    param(
        [Parameter(Mandatory = $true)][string]$appFolder,
        [Parameter(Mandatory = $true)][string]$distribution,
        # Only Connect embeds a default key; the switch keeps the call sites uniform across shared
        # publishers (Publish-Installer.ps1 serves Client, Connect AND Server from one script).
        [switch]$connect)

    if (-not $connect) { return; }
    if (-not (Get-AppPublishConfig $appFolder).exists) { return; }   # no publish.json -> defaults only, no lookups
    $keyKind = if ($distribution -eq "google" -or $distribution -eq "samsung") { "ad" } else { "premium" };
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot);
    $file = Join-Path (Join-Path "$repoRoot/../.user" $appFolder) "access_key_$keyKind.txt";
    if (-not (Test-Path $file)) {
        Throw "publish.json is present (strict mode) but Connect's default access key is missing: '$file' (the '$keyKind' key, embedding for the '$distribution' distribution). It is embedded as access_key_default.txt; a build without it ships with NO default server and the app opens on an empty server list. In CI this file is written from the ACCESS_KEY_$($keyKind.ToUpperInvariant()) secret — set it on the publishing repo. Locally, drop the vh: key in that path.";
    }
    if ([string]::IsNullOrWhiteSpace((Get-Content $file -Raw))) {
        Throw "Connect's default access key file is present but EMPTY: '$file'. An empty file embeds an empty resource, which the app treats as no default server at all. In CI this means the ACCESS_KEY_$($keyKind.ToUpperInvariant()) secret is set to an empty value.";
    }
}

# Strict guard for CONNECT's AdMob ad units in the shared appsettings (Assert-AppSettings's file). A head whose
# unit setting is missing runs Google's test unit and only logs a warning, and one set to a blank id gets no ad at
# all: both fail OPEN, and the app loader skips a name it does not know, so a setting left under an old name is
# missing too. The units go by the distribution, as each store has its own AdMob app: 'google' reads the
# AdMobGoogle... units and 'samsung' the AdMobSamsung... ones; every other distribution shows no AdMob ad.
# Gated on strict mode like Assert-AppSettings, which has already made sure the file is there.
function Assert-AdMobAdUnits {
    param(
        [Parameter(Mandatory = $true)][string]$appFolder,
        [Parameter(Mandatory = $true)][string]$distribution,
        # Only Connect shows AdMob ads; the switch keeps the call sites uniform, as Assert-DefaultAccessKey's.
        [switch]$connect)

    if (-not $connect) { return; }
    if (-not (Get-AppPublishConfig $appFolder).exists) { return; }   # no publish.json -> defaults only, no lookups
    $prefix = switch ($distribution) { "google" { "AdMobGoogle" } "samsung" { "AdMobSamsung" } default { $null } };
    if ($null -eq $prefix) { return; }
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot);
    $file = Join-Path (Join-Path "$repoRoot/../.user" $appFolder) "appsettings.json";
    $settings = Get-Content $file -Raw | ConvertFrom-Json;
    foreach ($name in @("${prefix}InterstitialAdUnitId", "${prefix}RewardedAdUnitId")) {
        if ([string]::IsNullOrWhiteSpace($settings.$name)) {
            Throw "publish.json is present (strict mode) but the shared appsettings has no '$name' for the '$distribution' distribution: '$file'. Without it the app shows Google's test ads, or none for a blank id. In CI this file is written from the APPSETTINGS variable — add the unit there. Locally, add it to that file.";
        }
    }
}

# CONNECT's own ad's film, which its ad-supported store builds pack from the brand repo beside the code
# (src/apps/Connect/InternalAdVideo.targets), optionally, so a test build made without it carries none. A
# release must carry it, stored, as the app plays it where it lies: it is a TV's only ad, and a package
# without it quietly shows the still page alone. Checked in the built package, which a missing file, a lost
# import or a deflated entry each leave without it.
function Assert-InternalAdVideo {
    param(
        [Parameter(Mandatory = $true)][string]$appFolder,
        [Parameter(Mandatory = $true)][string]$distribution,
        [Parameter(Mandatory = $true)][string]$packageFile,
        # Only Connect has the film; the switch keeps the call sites uniform, as Assert-AdMobAdUnits'.
        [switch]$connect)

    if (-not $connect) { return; }
    if (-not (Get-AppPublishConfig $appFolder).exists) { return; }   # no publish.json -> defaults only, no lookups
    if ($distribution -notin @("google", "samsung")) { return; }

    # A bundle keeps its base module's files under base/, and its entry may be deflated: Play's bundletool stores
    # an .mp4 in the APKs it makes (NO_COMPRESSION_EXTENSIONS)
    $isBundle = $packageFile.EndsWith(".aab");
    $entryName = if ($isBundle) { "base/assets/ads/internal-ad.mp4" } else { "assets/ads/internal-ad.mp4" };
    Add-Type -AssemblyName System.IO.Compression.FileSystem;
    $zip = [System.IO.Compression.ZipFile]::OpenRead($packageFile);
    try {
        $entry = $zip.GetEntry($entryName);
        if (-not $entry) {
            Throw "publish.json is present (strict mode) but '$packageFile' lacks CONNECT's own ad's film ($entryName): the '$distribution' build would show the still page alone, a TV's only ad. Check out the brand repo's promotions beside the code (Vpnhood.App.Connect/promotions/internal-ad.mp4).";
        }
        if (-not $isBundle -and $entry.CompressedLength -ne $entry.Length) {
            Throw "'$packageFile' carries CONNECT's own ad's film deflated ($entryName), which the app cannot play where it lies.";
        }
    }
    finally { $zip.Dispose(); }
}

# The app asks for its update feeds by its build's package title (VhAppPackageTitle, from the app's
# identity, src/apps/<Product>/Directory.Build.props), while the publish names every file after the
# app's folder. Two names for one thing: should they part, nothing fails, and the app hears of no
# update. A head with no package title (the server) has only the folder.
function Assert-PackageTitle {
    param(
        [Parameter(Mandatory = $true)][string]$projectFile,
        [Parameter(Mandatory = $true)][string]$appFolder
    )

    $packageTitle = Get-ProjectProperty $projectFile "VhAppPackageTitle";
    if ($packageTitle -and $packageTitle -cne $appFolder) {
        Throw "The app's package title is '$packageTitle' (VhAppPackageTitle of $projectFile), but its files are published as '$appFolder': the app would ask for updates under a name no release has. Make the two agree.";
    }
}
