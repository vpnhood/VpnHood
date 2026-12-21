param(
	[Parameter(Mandatory=$true)] [String]$projectDir,
	# The .user/<appFolder>/ config folder name, the app's package title: also the bin module dir name
	# and the title of every published file. Repo-url is read from that folder's publish.json, and
	# falls back to the resolved repo when publish.json is absent.
	[Parameter(Mandatory=$true)] [String]$appFolder,
	[Parameter(Mandatory=$true)] [String]$distribution,
	# Release repo for Connect (VH_CONNECT_PUBLISH_REPO) vs client; the URL itself is resolved below.
	[switch]$connect,
	[String]$archs = "",
	# An app that reads no feed (a Samsung head, whose updater asks Galaxy Store, or a head's VhAppNoUpdate): no
	# feed goes with its APK, and the publish fails if the APK still asks to install apps.
	[switch]$noUpdate,
	# An app with no updater that still reads its own feed for the notice (IzzyOnDroid's, whose client updates
	# it): the feed goes with its APK after all, holding the notice back this long after the release.
	[String]$feedNotificationDelay = "",
	[switch]$apk, [switch]$aab)

. "$PSScriptRoot/Common.ps1"

# store: google distribution -> google; web, web-arm64 and fdroid-arm64 share the web key/id (same as
# the keystore).
# samsung, the Galaxy Store's APK, is signed with the Play build's key, which the Play leg holds. Its id is the
# head's: Play's for CLIENT, which Play signs with that key, so one app in both stores; its own for CONNECT
# (VhAppIdChannel samsung), which Play signs with Google's key.
$store = if ($distribution -eq 'google' -or $distribution -eq 'samsung') { 'google' } else { 'web' }

# clean up any leftover temp project files
Get-ChildItem -Path $projectDir -File -Filter "*.tmp.csproj" | Remove-Item -Force;

$projectFile = (Get-ChildItem -path $projectDir -file -Filter "*.csproj").FullName;

# Who the app is comes from the head, how it ships from .user/<appFolder>/publish.json (see
# AppPublishConfig.ps1; present -> strict, absent -> the resolved repo):
#   packageId        <- the head's ApplicationId, as the app's identity makes it in Release
#                       (src/apps/<Product>/Directory.Build.props)
#   packageFileTitle <- $appFolder, the app's package title, which names every published file
#   repoUrl          <- RepoUrl (strict) else the resolved publish repo
$appUserDir = Join-Path "$solutionDir/../.user/" $appFolder;
$appConfig = Get-AppPublishConfig $appFolder;
$packageId = Get-ProjectProperty $projectFile "ApplicationId";
if ([string]::IsNullOrWhiteSpace($packageId)) { Throw "The head has no ApplicationId: $projectFile."; }
$packageFileTitle = $appFolder;
Assert-PackageTitle $projectFile $appFolder;
$repoUrl = if ($appConfig.repoUrl) { $appConfig.repoUrl } else { Resolve-PublishRepoUrl -Connect:$connect };
# Strict: in strict mode the app's shared appsettings must exist (no silent Exists() short-circuit).
Assert-AppSettings $appFolder;
# Strict: Connect must carry a default server access key for the distribution being built. The key goes by
# the distribution, not the signing key's store: inside Assert-DefaultAccessKey the ad-supported ones, 'google'
# and 'samsung', map to the 'ad' key, and every other one to 'premium'.
Assert-DefaultAccessKey $appFolder $distribution -Connect:$connect;
# Strict: Connect's ad-supported builds must name their store's AdMob units, or they ship Google's test ads.
Assert-AdMobAdUnits $appFolder $distribution -Connect:$connect;

Write-Host "";
Write-Host "*** Publishing $projectFile ..." -BackgroundColor Blue -ForegroundColor White;

# set default Rollout to 100 if not set
if ($rollout -le 0 -or $rollout -gt 100) { $rollout = 100; }

# prepare module folders (keyed by the stable app folder, not the overridable artifact title)
$moduleDir = "$packagesRootDir/$appFolder/android-$distribution";
$moduleDirLatest = "$packagesRootDirLatest/$appFolder/android-$distribution";
PrepareModuleFolder $moduleDir $moduleDirLatest;

$packageExt = if ($apk) { "apk" } else { "aab" };
$module_baseFileName = "$packageFileTitle-android-$distribution";
$module_infoFile = "$moduleDir/$module_baseFileName.json";
$module_packageFile = "$moduleDir/$module_baseFileName.$packageExt";

# Calcualted Path
$module_infoFileName = $(Split-Path "$module_infoFile" -leaf);
$module_packageFileName = $(Split-Path "$module_packageFile" -leaf);

# android signing — files live in .user/<appFolder>/<store>/, with the store in the filename too so they
# map 1:1 to the GitHub secrets (android_keystore_<store>.p12 <-> ANDROID_KEYSTORE_<APP>_<STORE>_BASE64).
# The store was derived above ($store). CI materializes the same files (Initialize-CiAndroidSigning.ps1).
$storeDir = Join-Path $appUserDir $store
$keystore = Join-Path $storeDir "android_keystore_$store.p12"
$keystorePass = (Get-Content (Join-Path $storeDir "android_keystore_${store}_password.txt") -Raw).Trim()
# Key alias resolution, in priority order:
#   1. publish.json Distributions.<store>.AndroidKeystoreAlias (non-secret, so it lives in the config),
#   2. android_keystore_<store>_alias.txt sidecar (CI writes it from the optional _ALIAS secret),
#   3. auto-detect from the keystore — valid ONLY when it holds exactly one PrivateKeyEntry (only a
#      key entry can sign); on 0 or >1 it fails and asks for an explicit alias.
# A fork can therefore drop in a bare keystore (auto-detect) or set AndroidKeystoreAlias in publish.json.
$keystoreAlias = $appConfig.keystoreAlias[$store]
if ([string]::IsNullOrWhiteSpace($keystoreAlias)) {
	$aliasFile = Join-Path $storeDir "android_keystore_${store}_alias.txt"
	if (Test-Path $aliasFile) { $keystoreAlias = (Get-Content $aliasFile -Raw).Trim() }
}
if ([string]::IsNullOrWhiteSpace($keystoreAlias)) {
	$keyAliases = @()
	$current = $null
	foreach ($line in (& keytool -list -v -keystore $keystore -storepass $keystorePass 2>&1)) {
		$s = $line.ToString()
		if ($s -match '^Alias name:\s*(.+?)\s*$') { $current = $Matches[1] }
		elseif ($s -match '^Entry type:\s*PrivateKeyEntry' -and $current) { $keyAliases += $current; $current = $null }
	}
	if ($keyAliases.Count -eq 0) {
		Throw "No PrivateKeyEntry found in '$keystore' (set Distributions.$store.AndroidKeystoreAlias in publish.json)."
	}
	if ($keyAliases.Count -gt 1) {
		Throw "Keystore '$keystore' has multiple key entries ($($keyAliases -join ', ')); set Distributions.$store.AndroidKeystoreAlias in publish.json to name the one to use."
	}
	$keystoreAlias = $keyAliases[0]
}
# A Galaxy Store APK refuses CI's throwaway key (Initialize-CiAndroidSigning.ps1, where the keystore secret is
# missing): it goes to Galaxy Store by hand, and an app's first binary binds it to its key for good, as Android
# installs no update signed with another; that key is gone at the run's end. Play would refuse such an upload
# itself, but a Galaxy APK is checked by no one before Samsung.
if ($distribution -eq 'samsung') {
	$keyOwner = (& keytool -list -v -keystore $keystore -storepass $keystorePass -alias $keystoreAlias 2>&1) |
		ForEach-Object { $_.ToString() } | Where-Object { $_ -match '^Owner:' } | Select-Object -First 1
	if ($keyOwner -match 'CN=VpnHood CI Ephemeral') {
		Throw "The Galaxy Store APK would be signed with CI's throwaway key: set the Play keystore secret (ANDROID_KEYSTORE_<APP>_GOOGLE_*) on the publishing repo."
	}
}
if ([string]::IsNullOrWhiteSpace($archs)) {
    $archs = "android-arm64;android-x64;android-arm;"
}

# prepare temp project file and update RuntimeIdentifiers
# I got sick and tird passing -p:RuntimeIdentifiers 
$tempProjectFile = $projectFile + ".tmp.csproj"
Copy-Item -Path $projectFile -Destination $tempProjectFile -Force

$projectXml = New-Object System.Xml.XmlDocument
$projectXml.PreserveWhitespace = $true
$projectXml.Load($tempProjectFile)

$runtimeIdentifierNodes = $projectXml.SelectNodes("/*[local-name()='Project']/*[local-name()='PropertyGroup']/*[local-name()='RuntimeIdentifiers']")
foreach ($runtimeIdentifierNode in $runtimeIdentifierNodes) {
	$runtimeIdentifierNode.InnerText = $archs
}

# The head alone writes to the package's folder. As a global /p:OutputPath, every library wrote there too,
# and a library built after the Avalonia one could take its .aar, whose theme needs AppCompat, without
# AppCompat: a random APT2260 Theme.AppCompat.NoActionBar in VpnServices.Host.Android.
$outputGroup = $projectXml.CreateElement("PropertyGroup", $projectXml.DocumentElement.NamespaceURI)
foreach ($property in @(@("OutputPath", '$(VhAndroidOutputPath)'), @("AppendTargetFrameworkToOutputPath", "false"))) {
	$node = $projectXml.CreateElement($property[0], $projectXml.DocumentElement.NamespaceURI)
	$node.InnerText = $property[1]
	[void]$outputGroup.AppendChild($node)
}
[void]$projectXml.DocumentElement.AppendChild($outputGroup)
$projectXml.Save($tempProjectFile)

Write-Host;
Write-Host "*** Creating $module_packageFileName ..." -BackgroundColor Blue -ForegroundColor White;

try {
	# ------------- apk
	if ($apk)
	{
		# not-sure about RestoreDisableParallel yet
		$outputPath = Join-Path $projectDir "bin/Release-$distribution/";
		if (Test-Path $outputPath) { Remove-Item $outputPath -Recurse -Force; }
		$signedPacakgeFile = Join-Path $outputPath "$packageId-Signed.apk"
		dotnet build $tempProjectFile /t:Clean /t:SignAndroidPackage /verbosity:$msverbosity `
			/p:SolutionDir=$solutionDir `
			/p:Configuration=Release `
			/p:ApplicationId=$packageId `
			/p:Version=$versionParam `
			/p:VhAndroidOutputPath=$outputPath `
			/p:ArchiveOnBuild=true `
			/p:AndroidPackageFormat="apk" `
			/p:VhAppNoUpdate=$($noUpdate.IsPresent) `
			/p:AndroidSigningKeyStore=$keystore /p:AndroidSigningKeyAlias=$keystoreAlias /p:AndroidSigningStorePass=$keystorePass `
			/p:AndroidSigningKeyPass=$keystorePass /p:AndroidKeyStore=True `
			;

		if ($LASTEXITCODE -gt 0) { Throw "The build exited with error code: " + $lastexitcode; }

		# IzzyOnDroid stops the app's updates at this permission, and Galaxy Store allows no download of
		# other APKs, so it must never reach a release
		if ($noUpdate) { Assert-ApkLacksPermission $signedPacakgeFile "android.permission.REQUEST_INSTALL_PACKAGES"; }

		# Strict: Connect's ad-supported builds must carry its own ad's film, a TV's only ad, or they show the still page alone.
		Assert-InternalAdVideo $appFolder $distribution $signedPacakgeFile -Connect:$connect;

		# publish info
		$json = @{
			Version = $versionParam;
			UpdateInfoUrl = "$repoUrl/releases/latest/download/$module_infoFileName";
			PackageUrl = "$repoUrl/releases/download/$versionTag/$module_packageFileName";
			PackageId = "$packageId";
			InstallationPageUrl = "$repoUrl/releases/download/$versionTag/$module_packageFileName";
			ReleaseDate = "$releaseDate";
			DeprecatedVersion = "$deprecatedVersion";
			NotificationDelay = if ($feedNotificationDelay) { $feedNotificationDelay } else { "$versionNotificationDelay" };
		};

		if (-not $noUpdate -or $feedNotificationDelay) { $json | ConvertTo-Json | Out-File $module_infoFile -Encoding ASCII; }

		# Same payload under the distribution's retired file name, while a rename's grace period is open
		# (pub/lib/LegacyAssetAliases.ps1 — it returns $null once that lapses, or when this distribution
		# was never renamed). It carries THIS release's PackageUrl, so a poller still on the old URL is
		# handed the current build under its real name. Publish-GithubRelease.ps1 attaches it.
		$legacyInfoFileName = Get-LegacyAndroidInfoFileName -packageFileTitle $packageFileTitle -distribution $distribution;
		if ($legacyInfoFileName) {
			$json | ConvertTo-Json | Out-File "$moduleDir/$legacyInfoFileName" -Encoding ASCII;
		}
	}

	# ------------- aab
	if ($aab)
	{
		# update variables
		$outputPath = Join-Path $projectDir "bin/ReleaseAab/";
		if (Test-Path $outputPath) { Remove-Item $outputPath -Recurse -Force; }
		$signedPacakgeFile = Join-Path "$outputPath" "$packageId-Signed.aab"
		$module_packageFile = "$moduleDir/$packageFileTitle-android.aab";
		$module_packageFileName = $(Split-Path "$module_packageFile" -leaf);

		dotnet build $tempProjectFile /t:Clean /t:SignAndroidPackage /verbosity:$msverbosity `
			/p:SolutionDir=$solutionDir `
			/p:Configuration=Release `
			/p:ApplicationId=$packageId `
			/p:Version=$versionParam `
			/p:VhAndroidOutputPath=$outputPath `
			/p:ArchiveOnBuild=true `
			/p:AndroidSigningKeyStore=$keystore /p:AndroidSigningKeyAlias=$keystoreAlias /p:AndroidSigningStorePass=$keystorePass `
			/p:AndroidSigningKeyPass=$keystorePass /p:AndroidKeyStore=True `
			;

		if ($LASTEXITCODE -gt 0) { Throw "The build exited with error code: " + $lastexitcode; }
		Assert-InternalAdVideo $appFolder $distribution $signedPacakgeFile -Connect:$connect;

		# rollout fraction 0.00 - 1.00 with two decimals
		$rolloutRatio = "{0:F2}" -f ([double]$rollout / 100);

		# publish info
		$json = @{
			Version = $versionParam; 
			UpdateInfoUrl = "$repoUrl/releases/latest/download/$packageFileTitle-android.json";
			PackageUrl = "$repoUrl/releases/download/$versionTag/$packageFileTitle-android.apk";
			PackageId = "$packageId";
			InstallationPageUrl = "$repoUrl/releases/download/$versionTag/$packageFileTitle-android.apk";
			ReleaseDate = "$releaseDate";
			DeprecatedVersion = "$deprecatedVersion";
			# the time Play has to review the release and update the app, before the app's own notice comes
			NotificationDelay = "15.00:00:00";
			Rollout = $rolloutRatio;
			GooglePlayUrl = "https://play.google.com/store/apps/details?id=$packageId";
		};

		# The update-info file MUST be named "<title>-android.json" (NOT "<title>-android.aab.json"):
		# the shipped Google app polls exactly that name (Client.Android.Google/App.cs UpdateInfoUrl,
		# mirrored in $json.UpdateInfoUrl above) and the web build follows the same "<title>-<dist>.json"
		# convention. Writing it as "<aab>.json" made the app's update/deprecation check 404.
		$module_infoFile = "$moduleDir/$packageFileTitle-android.json";
		$json | ConvertTo-Json | Out-File "$module_infoFile" -Encoding ASCII;
	}

	# copy to module
	Copy-Item -path $signedPacakgeFile -Destination $module_packageFile -Force

	if ($isLatest)
	{
		Copy-Item -path "$moduleDir/*" -Destination "$moduleDirLatest/" -Force -Recurse;
	}

	# report version
	ReportVersion
}
finally {
	# delete *.tmp.csproj.nuget.* in bin folders
	Get-ChildItem -Path (Join-Path $projectDir "obj") -Recurse -File -Filter "*.tmp.csproj.nuget.*" -ErrorAction SilentlyContinue | Remove-Item -Force;

	if (Test-Path $tempProjectFile) {
		Remove-Item -Path $tempProjectFile -Force
	}
}
