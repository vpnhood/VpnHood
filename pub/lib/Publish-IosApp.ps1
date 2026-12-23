param(
	[Parameter(Mandatory=$true)] [String]$projectDir,
	# The .user/<appFolder>/ config folder name, the app's package title: also the bin module dir name
	# and the title of every published file. Repo-url is read from that folder's publish.json, and
	# falls back to the resolved repo when publish.json is absent. Mirrors Publish-AndroidApp.ps1.
	[Parameter(Mandatory=$true)] [String]$appFolder,
	[Parameter(Mandatory=$true)] [String]$distribution,   # "ios"
	# Release repo for Connect (VH_CONNECT_PUBLISH_REPO) vs client; the URL itself is resolved below.
	[switch]$connect)

# iOS App Store publish, structured exactly like Publish-AndroidApp.ps1 so the CI wiring and the
# release job treat it the same way: build -> $packagesRootDir/$appFolder/ios/<title>-ios.{ipa,json}.
# A head that targets the Apple TV too gets <title>-tvos.ipa beside it: the same app's tvOS build, which
# App Store Connect files under the same record. The Apple TV app checks the iOS sidecar for its updates,
# as it is the same head, so it has no json of its own.
#
# SIGNING is read from a marker the CI signing step writes (Initialize-CiIosSigning.ps1) at
#   .user/<appFolder>/ios/ios_signing.json  ->  { "Signed": bool, "CodesignKey": "...", "AppProvision": "...", "ExtProvision": "...",
#   "TvAppProvision": "...", "TvExtProvision": "..." } (the last two empty without the Apple TV's profiles)
# Unlike Android there is NO ephemeral fallback: an App Store .ipa cannot be self-signed. When the
# marker says Signed=false (distribution cert / profiles absent) we do a codesign-DISABLED build as a
# compile check and emit the sidecar json only (no .ipa) with a warning — the pipeline stays green and
# the App Store upload job simply finds no .ipa to send. Add the secrets to turn signing on.
#
# Requires the net11 iOS toolchain on PATH (this repo targets net11.0-ios): the .NET 11 SDK + `ios`
# workload and the exact Xcode that workload demands (its pack names it, as Microsoft.iOS.Sdk.net11.0_27.3). Nothing bypasses that check —
# there is no ValidateXcodeVersion=false in this repo — so an older Xcode fails the build outright,
# naming the version it wants. CI selects the installed workload's in .github/workflows/_build_app_ios.yml.

. "$PSScriptRoot/Common.ps1"

$projectFile = (Get-ChildItem -path $projectDir -file -Filter "*.csproj").FullName;
$tfm = "net11.0-ios";
$rid = "ios-arm64";
$tvTfm = "net11.0-tvos";
$tvRid = "tvos-arm64";
$tvTarget = (Get-ProjectProperty $projectFile "TargetFrameworks") -split ';' -contains $tvTfm;

# Per-app identity from .user/<appFolder>/publish.json (see AppPublishConfig.ps1). The iOS BUNDLE ID is
# NOT part of publish.json's schema (it is Android-only), so it is always the head's ApplicationId, as
# the app's identity makes it (src/apps/<Product>/Directory.Build.props) — never a throw when the
# (optional) iOS block is absent from a strict publish.json.
$appUserDir = Join-Path "$solutionDir/../.user/" $appFolder;
$appConfig = Get-AppPublishConfig $appFolder;
$packageId = Get-ProjectProperty $projectFile "ApplicationId" -framework $tfm;
if ([string]::IsNullOrWhiteSpace($packageId)) { Throw "The head has no ApplicationId: $projectFile."; }
$packageFileTitle = $appFolder;
$repoUrl = if ($appConfig.repoUrl) { $appConfig.repoUrl } else { Resolve-PublishRepoUrl -Connect:$connect };
# iOS installs come from the App Store, so the "installation page" is the store/download page, not the
# .ipa (which iOS can't sideload). Fall back to the repo release when publish.json has no page.
$installationPageUrl = if ($appConfig.installationPageUrl) { $appConfig.installationPageUrl } else { $repoUrl };
# Strict: in strict mode (publish.json present) the app's shared appsettings must exist.
Assert-AppSettings $appFolder;
# Strict: Connect must carry a default server access key. iOS is ad-free, so "ios" maps to the
# 'premium' key (access_key_premium.txt) inside Assert-DefaultAccessKey.
Assert-DefaultAccessKey $appFolder $distribution -Connect:$connect;

Write-Host "";
Write-Host "*** Publishing $projectFile (iOS) ..." -BackgroundColor Blue -ForegroundColor White;

# prepare module folder (keyed by the stable app folder, not the overridable artifact title)
$moduleDir = "$packagesRootDir/$appFolder/ios";
$moduleDirLatest = "$packagesRootDirLatest/$appFolder/ios";
PrepareModuleFolder $moduleDir $moduleDirLatest;

$module_baseFileName = "$packageFileTitle-ios";
$module_infoFile = "$moduleDir/$module_baseFileName.json";
$module_packageFile = "$moduleDir/$module_baseFileName.ipa";
$module_tvPackageFile = "$moduleDir/$packageFileTitle-tvos.ipa";
$module_infoFileName = $(Split-Path "$module_infoFile" -leaf);
$module_packageFileName = $(Split-Path "$module_packageFile" -leaf);

# ----- signing marker (written by Initialize-CiIosSigning.ps1 in CI, or by hand locally) -----
$iosDir = Join-Path $appUserDir "ios";
$signingFile = Join-Path $iosDir "ios_signing.json";
$signed = $false; $codesignKey = ""; $appProvision = ""; $extProvision = ""; $tvAppProvision = ""; $tvExtProvision = "";
if (Test-Path $signingFile) {
	$s = Get-Content $signingFile -Raw | ConvertFrom-Json;
	$signed = [bool]$s.Signed;
	$codesignKey = "$($s.CodesignKey)";
	$appProvision = "$($s.AppProvision)";
	$extProvision = "$($s.ExtProvision)";
	$tvAppProvision = "$($s.TvAppProvision)";
	$tvExtProvision = "$($s.TvExtProvision)";
}
if ($signed -and (!$appProvision -or !$extProvision)) { Throw "$signingFile is Signed but lacks AppProvision or ExtProvision: the app and its extension each sign with their own App Store profile."; }

$outputPath = Join-Path $projectDir "bin/Release-ios/publish/";

Write-Host;
Write-Host "*** Creating $module_packageFileName ..." -BackgroundColor Blue -ForegroundColor White;

try {
	if ($signed) {
		Write-Host "iOS distribution signing: identity='$codesignKey' appProfile='$appProvision' extProfile='$extProvision'" -ForegroundColor Cyan;

		# ArchiveOnBuild=true makes .NET-for-iOS produce an .xcarchive + .ipa. AutomaticProvisioning is
		# turned OFF so the build uses the EXACT App Store profiles installed by Initialize-CiIosSigning.ps1
		# (a hosted CI runner isn't signed into an Apple account, so Xcode auto-signing can't run).
		# The Network Extension (.appex) signs with its own profile: the app's reference to it drops
		# CodesignProvision, and the extension's csproj takes VhExtensionCodesignProvision instead.
		# The bundle's two versions follow from Version (VpnHood.AppLogic.App.targets): the whole, and its
		# third number as the build number App Store Connect takes only rising.
		dotnet publish $projectFile -c Release -f $tfm -r $rid `
			/verbosity:$msverbosity `
			/p:SolutionDir=$solutionDir `
			/p:RuntimeIdentifier=$rid `
			/p:ArchiveOnBuild=true `
			/p:Version=$versionParam `
			/p:AutomaticProvisioning=false `
			/p:CodesignKey="$codesignKey" `
			/p:CodesignProvision="$appProvision" `
			/p:VhExtensionCodesignProvision="$extProvision" `
			/p:OutputPath=$outputPath `
			;
		if ($LASTEXITCODE -gt 0) { Throw "The iOS build exited with error code: $LASTEXITCODE"; }

		# Locate the produced .ipa (name follows the app; search the output + standard publish paths).
		$ipa = Get-ChildItem -Path $projectDir -Recurse -File -Filter "*.ipa" -ErrorAction SilentlyContinue |
			Sort-Object LastWriteTime -Descending | Select-Object -First 1;
		if (-not $ipa) { Throw "Signed build succeeded but no .ipa was found under $projectDir."; }
		Copy-Item -Path $ipa.FullName -Destination $module_packageFile -Force;

		# The Apple TV: the same publish for the tvOS target, signed with the tvOS App Store profiles of the
		# same two ids. Its .ipa is the one written after this build began, as the iOS one is under the same
		# folder.
		if ($tvTarget -and $tvAppProvision) {
			Write-Host "Apple TV distribution signing: appProfile='$tvAppProvision' extProfile='$tvExtProvision'" -ForegroundColor Cyan;
			$tvStart = Get-Date;
			dotnet publish $projectFile -c Release -f $tvTfm -r $tvRid `
				/verbosity:$msverbosity `
				/p:SolutionDir=$solutionDir `
				/p:RuntimeIdentifier=$tvRid `
				/p:ArchiveOnBuild=true `
				/p:Version=$versionParam `
				/p:AutomaticProvisioning=false `
				/p:CodesignKey="$codesignKey" `
				/p:CodesignProvision="$tvAppProvision" `
				/p:VhExtensionCodesignProvision="$tvExtProvision" `
				/p:OutputPath=$(Join-Path $projectDir "bin/Release-tvos/publish/") `
				;
			if ($LASTEXITCODE -gt 0) { Throw "The Apple TV build exited with error code: $LASTEXITCODE"; }

			$tvIpa = Get-ChildItem -Path $projectDir -Recurse -File -Filter "*.ipa" -ErrorAction SilentlyContinue |
				Where-Object { $_.LastWriteTime -ge $tvStart } | Sort-Object LastWriteTime -Descending | Select-Object -First 1;
			if (-not $tvIpa) { Throw "Signed Apple TV build succeeded but no new .ipa was found under $projectDir."; }
			Copy-Item -Path $tvIpa.FullName -Destination $module_tvPackageFile -Force;
		}
		elseif ($tvTarget) {
			Write-Host "::warning title=Apple TV unsigned build::No Apple TV signing configured (ios_signing.json has no TvAppProvision); NOT producing the Apple TV .ipa. Add the TVOS_PROVISION_* secrets (see docs/cicd/deployment.md) to build it.";
		}
	}
	else {
		# No distribution signing -> emit the sidecar only, no .ipa. We deliberately DON'T run a device
		# build here: an ios-arm64 build requires code signing, so attempting one without a cert would
		# FAIL the job. Skipping it keeps the pipeline green (the whole point of skip-if-absent); the App
		# Store upload job then finds no .ipa and skips too. Add the signing secrets to switch it on.
		Write-Host "::warning title=iOS unsigned build::No iOS distribution signing configured (ios_signing.json Signed=false); NOT producing an .ipa. Add APPLE_DISTRIBUTION_CERT_* + IOS_PROVISION_* secrets (see docs/cicd/deployment.md) to build a store-uploadable .ipa.";
	}

	# publish info sidecar — MUST be "<title>-ios.json" (the app's update/deprecation check and the
	# "<title>-<dist>.json" convention shared with Android; see Publish-AndroidApp.ps1). The .ipa is
	# attached to the GitHub release for archival/TestFlight; end users update through the App Store,
	# so InstallationPageUrl points at the store/download page rather than the .ipa.
	$json = [ordered]@{
		Version = $versionParam;
		UpdateInfoUrl = "$repoUrl/releases/latest/download/$module_infoFileName";
		PackageUrl = "$repoUrl/releases/download/$versionTag/$module_packageFileName";
		PackageId = "$packageId";
		InstallationPageUrl = "$installationPageUrl";
		ReleaseDate = "$releaseDate";
		DeprecatedVersion = "$deprecatedVersion";
		NotificationDelay = "$versionNotificationDelay";
	};
	$json | ConvertTo-Json | Out-File $module_infoFile -Encoding ASCII;

	if ($isLatest) {
		Copy-Item -path "$moduleDir/*" -Destination "$moduleDirLatest/" -Force -Recurse;
	}

	ReportVersion
}
finally {
	Get-ChildItem -Path (Join-Path $projectDir "obj") -Recurse -File -Filter "*.tmp.csproj.nuget.*" -ErrorAction SilentlyContinue | Remove-Item -Force;
}
