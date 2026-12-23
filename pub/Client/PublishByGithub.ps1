# Releases VpnHood! CLIENT. The client's code + version live in THIS monorepo, but the client is now
# PUBLISHED from a separate repo (vpnhood/Vpnhood.App.Client), whose workflow checks out this code at
# build time and supplies the fastlane tree + store secrets. Its GitHub release still lands back HERE
# — that repo sets VH_PUBLISH_REPO=vpnhood/VpnHood — so every existing download link, README badge and
# in-app update URL keeps working.
#
# Four steps, one command (the same shape as Connect's dispatcher beside this one):
#   1. Bump the MONOREPO in CI (bump.yml) with the nuget publish OFF — so PubVersion.json advances and
#      is pushed to develop + main. Waits for it to finish; a failed bump publishes nothing.
#   2. Dispatch publish_client.yml in the CLIENT repo (ref = develop) to build from the freshly bumped
#      code. No bump and no NuGet happen in the client repo.
#   3. Start the build of developer.vpnhood.com (vpnhood/VpnHood.Developer), which documents the freshly
#      bumped develop (lib/Start-DeveloperSiteBuild.ps1).
#   4. On a stable bump, start the NuGet publish of the bumped commit (lib/Start-NugetPublish.ps1), so nuget.org
#      carries the version the site documents.
#
# Why two dispatches instead of letting bump.yml chain the publish: bump.yml runs here, and dispatching
# a workflow in the client repo from there would need a cross-repo `actions: write` credential this
# repo deliberately does not hold. Your own gh login already has that reach locally, so the two-step
# costs no new credential and keeps this repo unable to trigger anything in a brand repo.
#
# Usage:
#   ./PublishByGithub.ps1                       # prompts for both, then bumps + releases the client
#   ./PublishByGithub.ps1 -bump 2               # prerelease (alpha; rollout not asked)
#   ./PublishByGithub.ps1 -bump 1 -githubOnly   # stable release on GitHub alone: no store's leg runs
#   ./PublishByGithub.ps1 -bump 1 -skipStores play,appstore   # every store but these, as where one still reviews the app
#   ./PublishByGithub.ps1 -bump 1 -rollout 20   # stable release staged to 20% on Google Play
#   ./PublishByGithub.ps1 -bump 2 -watch        # follow the client run to completion

param(
	# 1 = release, 2 = prerelease (alpha). 0 (default) => prompt.
	[ValidateSet(0, 1, 2)] [int]$bump = 0,
	# Google Play audience ratio as a percent (1-100). 0 (default) => prompt (release only).
	[int]$rollout = 0,
	# The monorepo that holds bump.yml, the version and the client code. Defaults to this repo's slug.
	[string]$monoRepo,
	# The client PUBLISH repo (holds publish_client.yml + fastlane + store secrets). Note this is not
	# where the release lands — that is the monorepo, per the client repo's VH_PUBLISH_REPO variable.
	[string]$clientRepo = "vpnhood/Vpnhood.App.Client",
	# Follow the triggered client run in the console until it finishes.
	[switch]$watch,
	# Skip the final confirmation prompt (for non-interactive use).
	[switch]$yes,
	# GitHub's release alone, with every store's leg off (Play, the App Store, the Microsoft Store, Galaxy Store and
	# the listings): a release made for what only GitHub carries, as the OpenWrt packages, reaches no store, so no
	# store's review restarts. Android still builds, for the release's APKs.
	[switch]$githubOnly,
	# The stores that get nothing from this release, as one that still reviews the last one, where an upload would start its
	# review again. Every other leg runs as usual.
	[ValidateSet("play", "appstore", "msstore", "galaxystore")] [string[]]$skipStores = @(),
	# A commit of the monorepo already bumped to the version to release (e.g. the other app's release just bumped it):
	# builds it without a bump, so both apps ship one version. Its channel must be the one -bump names.
	[string]$ref
);

$ErrorActionPreference = "Stop";

# gh authenticates the dispatch from its own login (gh auth login / keyring) or an ambient
# GITHUB_TOKEN — no token file. Run `gh auth login` once if dispatch fails with a 401.

# Resolve the monorepo the same way the build does (no side effects: this resolver does NOT bump the
# version, unlike Common.ps1, so it is safe to dot-source here).
. "$PSScriptRoot/../lib/Resolve-PublishRepo.ps1";
. "$PSScriptRoot/../lib/Start-DeveloperSiteBuild.ps1";
. "$PSScriptRoot/../lib/Invoke-GithubBump.ps1";
. "$PSScriptRoot/../lib/Start-NugetPublish.ps1";
if ([string]::IsNullOrWhiteSpace($monoRepo)) { $monoRepo = Resolve-PublishRepoSlug; }
if ([string]::IsNullOrWhiteSpace($monoRepo)) {
	throw "Could not resolve the monorepo. Set -monoRepo owner/name or VH_PUBLISH_REPO.";
}

# --- Mandatory prompt 1: release or prerelease -------------------------------------------------
if ($bump -notin @(1, 2)) {
	do {
		$ans = Read-Host "Release type - 1: release (stable), 2: prerelease (alpha)";
	} until ($ans -in @("1", "2"));
	$bump = [int]$ans;
}
$prerelease = ($bump -eq 2);
if ($githubOnly) { $skipStores = @("play", "appstore", "msstore", "galaxystore"); }

# --- Mandatory prompt 2: Google Play audience ratio (release only) -----------------------------
if ($prerelease -or $skipStores -contains "play") {
	$rollout = 100;
}
elseif ($rollout -lt 1 -or $rollout -gt 100) {
	$parsed = 0;
	$ans = Read-Host "Google Play audience ratio % (1-100, default 100)";
	if ([string]::IsNullOrWhiteSpace($ans)) { $rollout = 100; }
	elseif ([int]::TryParse($ans, [ref]$parsed) -and $parsed -ge 1 -and $parsed -le 100) { $rollout = $parsed; }
	else { throw "Invalid audience ratio '$ans' (expected an integer 1-100)."; }
}

# Guard: both workflows must be indexed on their repos before they can be dispatched.
gh api "repos/$monoRepo/actions/workflows/bump.yml" --silent 2>$null | Out-Null;
if ($LASTEXITCODE -ne 0) { throw "GitHub has not indexed 'bump.yml' on $monoRepo yet (push a change to it first)."; }
gh api "repos/$clientRepo/actions/workflows/publish_client.yml" --silent 2>$null | Out-Null;
if ($LASTEXITCODE -ne 0) { throw "GitHub has not indexed 'publish_client.yml' on $clientRepo yet (push a change to it first)."; }

# The channel is DECLARED to publish_client.yml, which asserts it against the PubVersion.json the bump
# just wrote and refuses to build on disagreement. Deriving it from the same $prerelease that drives
# the bump is what keeps the two from ever drifting.
$releaseType = if ($prerelease) { "prerelease" } else { "release" };
$releaseKind = if ($prerelease) { "prerelease (alpha + TestFlight)" } else { "release (production + App Store)" };
$rolloutText = if ($prerelease) { "n/a (alpha ships complete)" } elseif ($skipStores -contains "play") { "n/a (left out)" } else { "$rollout%" };
if ($githubOnly) {
	$releaseKind = "$releaseType on GitHub alone (no store)";
	$rolloutText = "n/a (no store)";
}

Write-Host "";
Write-Host "*** Release VpnHood! CLIENT via GitHub Actions" -BackgroundColor Blue;
Write-Host "  1) bump monorepo : $monoRepo   (push develop + main; a stable bump then publishes NuGet)";
Write-Host "  2) publish client: $clientRepo   (build from monorepo develop)";
Write-Host "  GitHub release   : $monoRepo   (per the client repo's VH_PUBLISH_REPO)";
Write-Host "  type             : $releaseKind";
Write-Host "  Play audience    : $rolloutText";
if ($skipStores) { Write-Host "  stores left out  : $($skipStores -join ', ')" -ForegroundColor Yellow; }
Write-Host "";

if (-not $yes) {
	$confirm = Read-Host "Proceed? (y/N)";
	if ($confirm -notin @("y", "Y", "yes", "YES")) {
		Write-Host "Aborted." -ForegroundColor Yellow;
		return;
	}
}

# --- Step 1: bump the monorepo (nuget OFF), then wait for it to finish --------------------------
$isBumped = [string]::IsNullOrWhiteSpace($ref);
if ($isBumped) {
	$ref = (Invoke-GithubBump -monoRepo $monoRepo -prerelease $prerelease).Sha;
}
else {
	$sha = (gh api "repos/$monoRepo/commits/$ref" --jq .sha);
	if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($sha)) { throw "$monoRepo has no commit $ref."; }
	# the channel the commit's version file gives, before anything reaches a store: the listing goes before the build
	$pub = Get-GithubPubVersion -monoRepo $monoRepo -sha $sha;
	if ("$($pub.Prerelease)" -ne "$prerelease") { throw "$ref is $($pub.Version) with Prerelease=$($pub.Prerelease), where a $releaseType was asked for."; }
	$ref = $sha;
	Write-Host "Building $ref without a bump." -ForegroundColor Cyan;
}

# --- Step 2: dispatch the client release (build from the freshly bumped develop) ----------------
Write-Host "Dispatching client release on $clientRepo ..." -ForegroundColor Cyan;
# each store's legs, off for one left out
$play, $appstore, $msstore, $galaxystore = "play", "appstore", "msstore", "galaxystore" |
	ForEach-Object { if ($skipStores -contains $_) { "false" } else { "true" } };
gh workflow run publish_client.yml `
	--repo $clientRepo `
	--ref main `
	-f "ref=$ref" `
	-f "release_type=$releaseType" `
	-f "build_android=true" `
	-f "publish_play=$play" `
	-f "build_ios=$appstore" `
	-f "publish_appstore=$appstore" `
	-f "publish_listing=$appstore" `
	-f "submit_appstore=$appstore" `
	-f "build_winstore=$msstore" `
	-f "publish_msstore=$msstore" `
	-f "publish_galaxystore=$galaxystore" `
	-f "publish_release=true" `
	-f "rollout=$rollout";
if ($LASTEXITCODE -ne 0) { throw "Failed to dispatch publish_client.yml on $clientRepo."; }
Write-Host "Dispatched. View runs: https://github.com/$clientRepo/actions/workflows/publish_client.yml" -ForegroundColor Green;

# --- Step 3: developer.vpnhood.com documents the freshly bumped develop -------------------------
Start-DeveloperSiteBuild $monoRepo;

# --- Step 4: a stable bump's version goes to NuGet too; a rebuild without a bump has its packages already
if ($isBumped -and -not $prerelease) { Start-NugetPublish $monoRepo $ref; }

if ($watch) {
	Start-Sleep -Seconds 6;
	$runId = (gh run list --repo $clientRepo --workflow publish_client.yml -L 1 --json databaseId --jq '.[0].databaseId');
	if ([string]::IsNullOrWhiteSpace($runId)) {
		Write-Host "Could not find the queued client run yet; check the Actions tab." -ForegroundColor Yellow;
	} else {
		gh run watch $runId --repo $clientRepo --exit-status;
	}
}
