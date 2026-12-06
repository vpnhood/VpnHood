param(
    [Parameter(Mandatory = $true)] [string]$ProjectDir,
    [Parameter(Mandatory = $true)] [ValidateSet("client", "connect", "server")] [string]$Product,
    [Parameter(Mandatory = $true)] [string]$PackageTitle,
    # the release repo, whose releases carry the packages and their feeds
    [Parameter(Mandatory = $true)] [string]$RepoBaseUrl,
    [Parameter(Mandatory = $false)] [string]$InstallationPageUrl
)

$ErrorActionPreference = "Stop";
. "$PSScriptRoot/../Common.ps1";

$toolsDir = Join-Path $solutionDir "tools/openwrt";
$apkVersion = if ($prerelease) { "${versionParam}_pre-r0" } else { "$versionParam-r0" };
if ([string]::IsNullOrWhiteSpace($InstallationPageUrl)) { $InstallationPageUrl = "$RepoBaseUrl/releases/latest"; }
# One ARM64 build under each of OpenWrt's ARM64 package architectures, which apk matches by name: generic (Rockchip,
# armsr), Cortex-A53 (MediaTek Filogic, Qualcomm IPQ807x), Cortex-A72 (Raspberry Pi 4) and Cortex-A76 (Raspberry Pi 5)
$architectures = @(
    @{ Cpu = "x64"; OpenWrt = @("x86_64") },
    @{ Cpu = "arm64"; OpenWrt = @("aarch64_generic", "aarch64_cortex-a53", "aarch64_cortex-a72", "aarch64_cortex-a76") }
);

# The app's own publish.json, in its package: the feed of its architecture, which vhupdate and the app's notice read,
# and its version and update code, which vhupdate compares. The server's package has no updater.
function New-PublishInfo([string]$arch) {
    return [ordered]@{
        Version = $versionParam;
        UpdateInfoUrl = "$RepoBaseUrl/releases/latest/download/$PackageTitle-openwrt-$arch.json";
        PackageUrl = "$RepoBaseUrl/releases/download/$versionTag/$PackageTitle-openwrt-$arch.apk";
        InstallationPageUrl = $InstallationPageUrl;
        ReleaseDate = $releaseDate;
        DeprecatedVersion = "$deprecatedVersion";
        NotificationDelay = "$versionNotificationDelay";
        # The compatibility contract of the router's packages, as Publish-InstallerImpl.ps1's of the other Linux
        # installs: changed only when an install cannot apply or run the release, which stops every update with an
        # error to install it by hand.
        UpdateCode = "46DD0305-39F3-42A8-82DD-ED72B0E2B2B5";
    };
}

foreach ($architecture in $architectures) {
    $cpu = $architecture.Cpu;
    $output = "$packagesRootDir/$PackageTitle/linux-$cpu";
    $publish = Join-Path ([System.IO.Path]::GetTempPath()) "vpnhood-openwrt-$([Guid]::NewGuid().ToString('N'))";
    $info = "$publish-info";
    New-Item -ItemType Directory -Path $publish, $info, $output -Force | Out-Null;
    try {
        # Use the regular Linux project's release configuration and embedded product settings, with musl instead.
        dotnet publish $ProjectDir -c Release --framework net11.0 --self-contained --runtime "linux-musl-$cpu" `
            --output $publish -p:SolutionDir="$solutionDir" -p:Version="$versionParam" -t:Clean;
        if ($LASTEXITCODE -ne 0) { throw "The OpenWrt $Product $cpu publish failed ($LASTEXITCODE)."; }

        foreach ($arch in $architecture.OpenWrt) {
            $publishInfoArgs = @();
            if ($Product -ne "server") {
                New-PublishInfo $arch | ConvertTo-Json | Out-File "$info/$arch.json" -Encoding ASCII;
                $publishInfoArgs = @("/info/$arch.json");
            }

            docker run --rm --network none `
                --mount "type=bind,source=$toolsDir,target=/tools,readonly" `
                --mount "type=bind,source=$publish,target=/publish,readonly" `
                --mount "type=bind,source=$info,target=/info,readonly" `
                --mount "type=bind,source=$output,target=/output" `
                alpine:3.24 sh /tools/build-apk.sh $Product $arch $apkVersion /publish /output @publishInfoArgs;
            if ($LASTEXITCODE -ne 0) { throw "The OpenWrt $Product $arch package failed ($LASTEXITCODE)."; }

            # the feed: the package's publish.json and its size, by which vhupdate checks the router's room before it
            # downloads
            $packageFile = "$output/$PackageTitle-openwrt-$arch.apk";
            $releaseFiles = @($packageFile);
            if ($Product -ne "server") {
                $feed = New-PublishInfo $arch;
                $feed.PackageSize = (Get-Item -LiteralPath $packageFile).Length;
                $feed | ConvertTo-Json | Out-File "$output/$PackageTitle-openwrt-$arch.json" -Encoding ASCII;
                $releaseFiles += "$output/$PackageTitle-openwrt-$arch.json";
            }

            if ($isLatest) {
                Copy-Item -LiteralPath $releaseFiles -Destination "$packagesRootDirLatest/$PackageTitle/linux-$cpu/" -Force;
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $publish, $info -Recurse -Force;
    }
}
