param(
    [Parameter(Mandatory = $true)] [string]$projectDir,
    # Optional: an explicit release base URL (Server passes one). When omitted it is taken from the
    # per-app .user override or resolved from the current repo (see below).
    [Parameter(Mandatory = $false)] [string]$repoBaseUrl,
    [Parameter(Mandatory = $true)] [string]$publishDirName,
    # Optional: an app's head takes it from its identity (VhAppCommandName, see
    # Publish-InstallerImpl.ps1); the server, which states none, passes it.
    [Parameter(Mandatory = $false)] [string]$launcherName,
    [Parameter(Mandatory = $true)] [string]$os,
    # Release repo for Connect (VH_CONNECT_PUBLISH_REPO) vs client.
    [switch]$connect,
    # Passed through to both CPU builds; see Publish-InstallerImpl.ps1 for what it means.
    [Parameter(Mandatory = $false)] [string]$installTemplate = "install",
    [ValidateSet("client", "connect", "server")] [string]$openWrtProduct
)

# Per-app config + repo resolution. Publish-InstallerImpl.ps1 sources Common.ps1, but we need these before the
# first call to pass a resolved -repoBaseUrl, so dot-source the (side-effect-free) helpers here. The
# config lives at .user/<publishDirName>/publish.json (publishDirName is the app's packageFileTitle).
# Linux has no packageId, so only repoUrl is read here.
. "$PSScriptRoot/../Resolve-PublishRepo.ps1";
. "$PSScriptRoot/../AppPublishConfig.ps1";
$appConfig = Get-AppPublishConfig $publishDirName;
$repoBaseUrl =
    if ($appConfig.repoUrl) { $appConfig.repoUrl }
    elseif (-not [string]::IsNullOrWhiteSpace($repoBaseUrl)) { $repoBaseUrl }   # explicit (e.g. Server)
    else { Resolve-PublishRepoUrl -Connect:$connect };
# Strict: the app's shared appsettings (embedded as AppSettings.json) must exist when strict.
# Server has no publish.json, so Assert-AppSettings short-circuits (exists=false) and never throws.
Assert-AppSettings $publishDirName;
# Strict: Connect must carry a default server access key. Installers are ad-free direct downloads, so
# "web" maps to the 'premium' key (access_key_premium.txt) inside Assert-DefaultAccessKey. No-ops for
# Client and Server (neither passes -connect).
Assert-DefaultAccessKey $publishDirName "web" -Connect:$connect;

# Build x64
. "$PSScriptRoot/Publish-InstallerImpl.ps1" `
    -projectDir $projectDir -repoBaseUrl $repoBaseUrl -os $os `
    -publishDirName $publishDirName -launcherName $launcherName `
    -installTemplate $installTemplate -installationPageUrl $appConfig.installationPageUrl `
    -cpu "x64";

$installerUrl_x64 = $module_installerUrl;

# Build arm64
. "$PSScriptRoot/Publish-InstallerImpl.ps1" `
    -projectDir $projectDir -repoBaseUrl $repoBaseUrl -os $os `
    -publishDirName $publishDirName -launcherName $launcherName `
    -installTemplate $installTemplate -installationPageUrl $appConfig.installationPageUrl `
    -cpu "arm64";

$installerUrl_arm64 = $module_installerUrl;


# -----------------
# save the any file
# -----------------

# Prepare module folders
$moduleDir = "$packagesRootDir/$publishDirName/$os-any";
$moduleDirLatest = "$packagesRootDirLatest/$publishDirName/$os-any";
$module_installScriptFile = "$moduleDir/$assemblyName-$os.$shellExt";
PrepareModuleFolder $moduleDir $moduleDirLatest;

# load install-any shell file and replace installerUrls
Write-Host "Preparing installer script for any CPU..." -ForegroundColor Green
$installAnyFile = "$PSScriptRoot/$os/install-any.$shellExt";
$installAnyContent = Get-Content -Path $installAnyFile -Raw;
$installAnyContent = $installAnyContent.Replace('$installerUrl_arm64', $installerUrl_arm64);
$installAnyContent = $installAnyContent.Replace('$installerUrl_x64', $installerUrl_x64);
$installAnyContent = $installAnyContent -replace "`r`n", $lineEnding;
$installAnyContent | Out-File -FilePath $module_installScriptFile -Encoding ASCII -Force -NoNewline;

# The MsQuic installer, without \r, named after the app as its any-CPU script is: every app's install
# script downloads <app>-linux-msquic.sh from the app's own release. The copy to latest below takes
# it along.
Write-Host "Copying msquic installer..." -ForegroundColor Green
$msquicSrc = "$solutionDir/src/apps/Server/pub/Linux/install-msquic.sh";
$msquicDst = "$moduleDir/$assemblyName-$os-msquic.sh";
New-Item -ItemType Directory -Path (Split-Path $msquicDst -Parent) -Force | Out-Null
(Get-Content $msquicSrc -Raw) -replace "`r", "" | Out-File -FilePath $msquicDst -Encoding ASCII -Force -NoNewline

# The server's operating-system updates script, the same way: its install script downloads
# <app>-linux-os-updates.sh from its own release. The clients have no such option.
if ($installTemplate -eq "install") {
    Write-Host "Copying OS updates script..." -ForegroundColor Green
    $osUpdatesSrc = "$solutionDir/src/apps/Server/pub/Linux/install-os-updates.sh";
    $osUpdatesDst = "$moduleDir/$assemblyName-$os-os-updates.sh";
    (Get-Content $osUpdatesSrc -Raw) -replace "`r", "" | Out-File -FilePath $osUpdatesDst -Encoding ASCII -Force -NoNewline
}

# The relay's installer, the same way: a machine on the users' side of a firewall runs <app>-linux-relay.sh from the
# server's release to pass a port on to the server (the website's relay page). It needs nothing from the build.
if ($installTemplate -eq "install") {
    Write-Host "Copying the relay installer..." -ForegroundColor Green
    $relaySrc = "$solutionDir/src/apps/Server/pub/Linux/install-relay.sh";
    $relayDst = "$moduleDir/$assemblyName-$os-relay.sh";
    (Get-Content $relaySrc -Raw) -replace "`r", "" | Out-File -FilePath $relayDst -Encoding ASCII -Force -NoNewline
}

# The server's installer for a user without root, from the server's own Linux-NoRoot folder: one for both CPUs,
# as it picks the package itself; with its release's values. Its updater downloads <app>-linux-noroot.sh from the
# release it installs.
if ($installTemplate -eq "install") {
    Write-Host "Preparing the installer script without root..." -ForegroundColor Green
    $noRootInstallContent = Get-Content -Path "$solutionDir/src/apps/Server/pub/Linux-NoRoot/install.sh" -Raw;
    $noRootInstallContent = $noRootInstallContent.Replace('$(releaseUrlParam)', "$releaseUrl");
    $noRootInstallContent = $noRootInstallContent.Replace('$(versionTagParam)', "$versionTag");
    $noRootInstallContent = $noRootInstallContent.Replace('$(productNameParam)', "$productName");
    $noRootInstallContent = $noRootInstallContent.Replace('$(assemblyNameParam)', "$assemblyName");
    $noRootInstallContent = $noRootInstallContent.Replace('$(launcherNameParam)', "$launcherName");
    $noRootInstallContent = $noRootInstallContent -replace "`r`n", $lineEnding;
    $noRootInstallContent | Out-File -FilePath "$moduleDir/$assemblyName-$os-noroot.$shellExt" -Encoding ASCII -Force -NoNewline;
}

# Copy the installer script to latest
if ($isLatest)
{
    Copy-Item -path "$moduleDir/*" -Destination "$moduleDirLatest/" -Force -Recurse
}

if ($env:GITHUB_ACTIONS -eq "true" -and $openWrtProduct) {
    & "$PSScriptRoot/Publish-OpenWrt.ps1" -ProjectDir $projectDir -Product $openWrtProduct -PackageTitle $publishDirName `
        -RepoBaseUrl $repoBaseUrl -InstallationPageUrl $appConfig.installationPageUrl;
}
