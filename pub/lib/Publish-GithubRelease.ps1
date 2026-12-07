param(
	# What differs between the products' releases is passed IN, so this script stays generic (no
	# product knowledge baked in). The callers that supply it are .github/workflows/publish_app.yml
	# (per-app values resolved there) and the server repo's server_publish.yml.
	# Bin/module folder name + .user app-config key, e.g. "VpnHoodClient" / "VpnHoodConnect".
	[Parameter(Mandatory = $true)] [string]$packageDirName,
	# GitHub repo to release to (owner/name), already resolved by the caller (Resolve-PublishRepoSlug).
	[Parameter(Mandatory = $true)] [string]$repoName,
	# The OTHER product's CHANGELOG tag, whose lines are dropped from this release note ("#connect" for
	# a client release, "#client" for a connect release).
	[Parameter(Mandatory = $true)] [string]$dropChangelogTag,
	# Which changelog file to read the release note from. Client/Connect share CHANGELOG.md; the Server
	# has its own CHANGELOG.Server.md.
	[Parameter(Mandatory = $false)] [string]$changelogFileName = "CHANGELOG.md",
	# Which asset layout to attach: "app" = the Client/Connect set (Android/Linux/Windows-MSI),
	# "server" = the Server set (Linux tar.gz + Windows-x64 zip + docker compose files). Keeping one
	# release creator for every product (see pub/RELEASE-STRATEGY.md) instead of a per-product script.
	[Parameter(Mandatory = $false)] [ValidateSet("app", "server")] [string]$assetSet = "app",
	# Exact commit the version tag must point at. It has to be a commit that EXISTS in $repoName, so only
	# the caller can resolve it (.github/workflows/publish_app.yml does). Empty = let GitHub choose, which
	# means its default-branch tip — acceptable only for a manual desktop run.
	[Parameter(Mandatory = $false)] [string]$targetCommitish = "",
	# Commit of the vpnhood/VpnHood code these binaries were built from, recorded in the release note.
	# A thin caller repo (Connect) carries no source, so its tag CANNOT point at the built code; this
	# line is then the only link between the release and the code that produced it.
	[Parameter(Mandatory = $false)] [string]$codeCommit = ""
)

Write-Host "*** Publish $packageDirName release to GitHub" -BackgroundColor Blue

. "$PSScriptRoot/Common.ps1"
. "$PSScriptRoot/utils/ChangelogUtils.ps1"

# gh reads its token from the environment: CI passes github.token as GITHUB_TOKEN; locally it uses
# your `gh auth login` (keyring) or an ambient GITHUB_TOKEN. No token file.

# Downloads the Play build's feed, and its APK where it has one, from the newest stable release of $repoName that has
# the feed. A repo none of whose releases has it - a fork whose app is not on Play - gets a warning: it has no Play
# build to tell.
function Copy-LastGoogleRelease([string]$repoName, [string]$feedName, [string]$apkName, [string]$targetDir)
{
	$tags = @(gh release list --repo $repoName --exclude-pre-releases --exclude-drafts --limit 50 --json tagName --jq ".[].tagName");
	if ($LASTEXITCODE -ne 0) { throw "Could not list the releases of $repoName. Exit code: $LASTEXITCODE"; }

	foreach ($tag in $tags) {
		$names = @(gh release view $tag --repo $repoName --json assets --jq ".assets[].name");
		if ($LASTEXITCODE -ne 0) { throw "Could not read the assets of $tag in $repoName. Exit code: $LASTEXITCODE"; }
		if ($names -notcontains $feedName) { continue; }

		$patterns = @("--pattern", $feedName);
		if ($names -contains $apkName) { $patterns += @("--pattern", $apkName); }

		$null = New-Item -ItemType Directory -Force -Path $targetDir;
		gh release download $tag --repo $repoName --dir $targetDir --clobber @patterns;
		if ($LASTEXITCODE -ne 0) { throw "Could not download the Play build's files from $tag. Exit code: $LASTEXITCODE"; }

		Write-Host "The Play build's files carried over from ${tag}: $feedName$(if ($names -contains $apkName) { ", $apkName" })";
		return;
	}

	Write-Warning "No stable release of $repoName has $feedName; the release goes out without the Play build's feed.";
}

# The app's folder names its files, as the builds named them (Publish-AndroidApp.ps1 and the rest).
$packageFileTitle = $packageDirName;
# $releaseRootDir already resolves to pub/bin/latest on a stable release and pub/bin/<tag> on a
# prerelease (pub/lib/Common.ps1), so this one path covers both — there is no separate "latest" dir to
# mirror into here, unlike the per-platform publishers that write pub/bin/<tag> and pub/bin/latest.
$packageDir = "$releaseRootDir/$packageDirName";

# Read the CHANGELOG for the release note: its first section, the hand-kept `# Latest`. This script only
# reads the changelog — it never rewrites or commits it, and neither does the bump.
$changeLog = Get-Content "$solutionDir/$changelogFileName" -Raw;

# create release note (drop the other product's lines)
$releaseNote = Changelog_GetRecentSecion $changeLog @($dropChangelogTag);

# Stamp the provenance of the binaries. The tag can only ever pin a commit in $repoName, and a thin
# caller repo (Connect) has no source of its own, so without this footer nothing on the release
# identifies which monorepo commit was actually built.
if ($codeCommit) {
	$releaseNote = $releaseNote.TrimEnd() + "`n`n---`nBuilt from vpnhood/VpnHood@$codeCommit`n";
}

$releaseNote | Out-File -FilePath "$packageDir/ReleaseNote.txt" -Encoding utf8 -Force -NoNewline;

# Replace a previous release for this version, but NEVER its tag — note the absence of --cleanup-tag.
# A version tag is immutable: once cut it keeps pointing at the commit it was cut from, forever.
# --cleanup-tag deleted the tag along with the release, and the `gh release create` below then recreated
# it at $repoName's DEFAULT BRANCH tip — so every re-publish silently MOVED the tag onto whatever was
# on that branch at that moment. Two things broke: the tag stopped identifying the released code (after
# Connect's default branch became `develop`, its tags landed on commits not even reachable from `main`),
# and it rewrote already-published history, leaving every clone that had fetched the old tag unable to
# push tags at all ("! [rejected] ... already exists"). Keeping the tag makes a re-publish idempotent:
# gh reuses the existing tag and only the release object is replaced.
Write-Host "delete old release if exists (its tag is kept): $versionTag";
$null = gh release view "$versionTag" --repo $repoName 2>&1;
if ($LASTEXITCODE -eq 0) {
	gh release delete "$versionTag" --repo $repoName --yes;
	if ($LASTEXITCODE -ne 0) {
		throw "Failed to delete the existing $versionTag release. Exit code: $LASTEXITCODE";
	}
}

# publish new release
Write-Host "create new release: $versionTag";

# Assets to attach. A platform can be intentionally skipped in CI (e.g. Android when build_android is
# off, or Docker when the registry secrets are absent), so warn about each missing asset rather than
# failing the whole release on a non-existent file path.
if ($assetSet -eq "server") {
	# Server set: Linux (x64/arm64/any + msquic + OS updates + the installer for a user without root + the relay)
	# tar.gz/sh/json, Windows-x64 zip/ps1/json, and the two docker-compose helper files. The docker files keep
	# their literal "VpnHoodServer.docker.*" names (see src/apps/Server/pub/publish_docker.ps1), independent of
	# $packageFileTitle.
	$assets = @(
		"$packageDir/linux-any/$packageFileTitle-linux-msquic.sh",
		"$packageDir/linux-any/$packageFileTitle-linux-os-updates.sh",
		"$packageDir/linux-any/$packageFileTitle-linux.sh",
		# its updater downloads it from the release it installs (src/apps/Server/pub/Linux-NoRoot/updater.sh)
		"$packageDir/linux-any/$packageFileTitle-linux-noroot.sh",
		# the relay's installer, which the website's relay page runs from the latest release
		"$packageDir/linux-any/$packageFileTitle-linux-relay.sh",

		"$packageDir/linux-x64/$packageFileTitle-linux-x64.json",
		"$packageDir/linux-x64/$packageFileTitle-linux-x64.sh",
		"$packageDir/linux-x64/$packageFileTitle-linux-x64.tar.gz",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.json",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.sh",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.tar.gz",

		"$packageDir/win-x64/$packageFileTitle-win-x64.json",
		"$packageDir/win-x64/$packageFileTitle-win-x64.ps1",
		"$packageDir/win-x64/$packageFileTitle-win-x64.zip",

		"$packageDir/docker/VpnHoodServer.docker.yml",
		"$packageDir/docker/VpnHoodServer.docker.sh"
	);
}
else {
	# A stable release with Android but no Play leg (PublishByGithub.ps1 -githubOnly) carries the Play build's feed and
	# APK over from the last release that has them. The Play build reads its feed at latest/download, which answers 404
	# for one the latest release lacks; its check then has no answer, and "Check for update" says it could not check
	# (9.1.888, 2026-12-07). The feed it gets names the version Play has, which this release's own would not.
	$googleFeedName = "$packageFileTitle-android.json";
	if ($isLatest -and (Test-Path "$packageDir/android-web") -and
		-not (Test-Path "$packageDir/android-google/$googleFeedName")) {
		Copy-LastGoogleRelease -repoName $repoName -feedName $googleFeedName `
			-apkName "$packageFileTitle-android.apk" -targetDir "$packageDir/android-google";
	}

	$assets = @(
		"$packageDir/android-google/$packageFileTitle-android.aab",
		# Update-info file for the Google build; named "-android.json" (NOT "-android.aab.json") to match
		# the URL the shipped app polls (Android.Google/App.cs UpdateInfoUrl).
		"$packageDir/android-google/$packageFileTitle-android.json",
		# Google Play-signed universal APK (added by the publish-play-android CI job). Optional.
		"$packageDir/android-google/$packageFileTitle-android.apk",
		"$packageDir/android-web/$packageFileTitle-android-web.apk",
		"$packageDir/android-web/$packageFileTitle-android-web.json",
		"$packageDir/android-web-arm64/$packageFileTitle-android-web-arm64.apk",
		"$packageDir/android-web-arm64/$packageFileTitle-android-web-arm64.json",

		"$packageDir/linux-x64/$packageFileTitle-linux-x64.tar.gz",
		"$packageDir/linux-x64/$packageFileTitle-linux-x64.json",
		"$packageDir/linux-x64/$packageFileTitle-linux-x64.sh",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.tar.gz",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.json",
		"$packageDir/linux-arm64/$packageFileTitle-linux-arm64.sh",
		"$packageDir/linux-any/$packageFileTitle-linux.sh",
		# the MsQuic installer each Linux install downloads from its own release
		"$packageDir/linux-any/$packageFileTitle-linux-msquic.sh",

		"$packageDir/windows-web/$packageFileTitle-win-x64.exe",
		"$packageDir/windows-web/$packageFileTitle-win-x64.json"
	);

	# The arm64 update-info file under its retired name, written alongside the current one by
	# Publish-AndroidApp.ps1 while the rename's grace period is open. Get-LegacyAndroidInfoFileName
	# returns $null once it lapses, so the alias then drops out of both ends at once and the asset list
	# goes back to exactly the names above. See pub/lib/LegacyAssetAliases.ps1.
	$legacyArm64InfoFileName = Get-LegacyAndroidInfoFileName -packageFileTitle $packageFileTitle -distribution "web-arm64";
	if ($legacyArm64InfoFileName) {
		$assets += "$packageDir/android-web-arm64/$legacyArm64InfoFileName";
	}

	# CLIENT's website APK with no updater, which IzzyOnDroid takes from here (issue 803). Its own feed
	# holds the notice back 10 days, for that repository's client. Only where it was built: Connect has none.
	if (Test-Path "$packageDir/android-fdroid-arm64") {
		$assets += "$packageDir/android-fdroid-arm64/$packageFileTitle-android-fdroid-arm64.apk";
		$assets += "$packageDir/android-fdroid-arm64/$packageFileTitle-android-fdroid-arm64.json";
	}
}

# every product's router packages, and their feeds, one per OpenWrt architecture, which the package's vhupdate and a
# gateway's notice read (Publish-OpenWrt.ps1)
$assets += @(
	"$packageDir/linux-x64/$packageFileTitle-openwrt-x86_64.apk",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_generic.apk",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a53.apk",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a72.apk",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a76.apk",
	"$packageDir/linux-x64/$packageFileTitle-openwrt-x86_64.json",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_generic.json",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a53.json",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a72.json",
	"$packageDir/linux-arm64/$packageFileTitle-openwrt-aarch64_cortex-a76.json"
);

$missingAssets = $assets | Where-Object { -not (Test-Path $_) };
foreach ($missing in $missingAssets) {
	Write-Warning "Release asset not found, skipping: $missing";
}

# The website APK's two feeds go out together: an arm64 install reads the arm64 one and any other the
# universal one (AndroidWebAppUpdaterProvider.FeedDistribution), and latest/download answers 404 for a
# feed the latest release lacks, so a release with one alone tells half the installs of no update.
$webFeeds = @(@(
	"$packageDir/android-web/$packageFileTitle-android-web.json",
	"$packageDir/android-web-arm64/$packageFileTitle-android-web-arm64.json"
) | Where-Object { Test-Path $_ });
if ($webFeeds.Count -eq 1) {
	throw "Only one of the website APK's two update feeds was produced ($webFeeds); publish both android-web and android-web-arm64, or neither.";
}

$assets = $assets | Where-Object { Test-Path $_ };
if ($assets.Count -eq 0) {
	throw "No release assets were produced; aborting release creation.";
}

# --target pins a NEW tag to an exact commit; without it GitHub creates the tag at $repoName's
# default-branch tip, i.e. wherever that branch happened to be rather than what was released. GitHub
# ignores it when the tag already exists, which is precisely what keeps an existing tag immutable
# across re-publishes (see the delete note above).
$targetArgs = if ($targetCommitish) { @("--target", $targetCommitish) } else { @() };

gh release create "$versionTag" `
	--repo $repoName `
	--title "$versionTag" `
	-F $packageDir/ReleaseNote.txt `
	@targetArgs `
	$releaseFlag `
	$assets;

if ($LASTEXITCODE -ne 0) {
	$code = $LASTEXITCODE
	throw "Failed to create GitHub release. Exit code: $code"
}

# NOTE: this workflow no longer commits/pushes or touches the changelog. The version bump is committed
# once, up front, by the bump (bump.yml via pub/Invoke-VersionBump.ps1); the changelog is hand-maintained and read
# only (first "# Latest" section). See pub/RELEASE-STRATEGY.md.
