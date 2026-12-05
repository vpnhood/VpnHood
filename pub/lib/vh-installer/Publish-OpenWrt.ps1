param(
    [Parameter(Mandatory = $true)] [string]$ProjectDir,
    [Parameter(Mandatory = $true)] [ValidateSet("client", "connect", "server")] [string]$Product,
    [Parameter(Mandatory = $true)] [string]$PackageTitle
)

$ErrorActionPreference = "Stop";
. "$PSScriptRoot/../Common.ps1";

$toolsDir = Join-Path $solutionDir "tools/openwrt";
$apkVersion = if ($prerelease) { "${versionParam}_pre-r0" } else { "$versionParam-r0" };
# One ARM64 build under each of OpenWrt's ARM64 package architectures, which apk matches by name: generic (Rockchip,
# armsr), Cortex-A53 (MediaTek Filogic, Qualcomm IPQ807x), Cortex-A72 (Raspberry Pi 4) and Cortex-A76 (Raspberry Pi 5)
$architectures = @(
    @{ Cpu = "x64"; OpenWrt = @("x86_64") },
    @{ Cpu = "arm64"; OpenWrt = @("aarch64_generic", "aarch64_cortex-a53", "aarch64_cortex-a72", "aarch64_cortex-a76") }
);

foreach ($architecture in $architectures) {
    $cpu = $architecture.Cpu;
    $output = "$packagesRootDir/$PackageTitle/linux-$cpu";
    $publish = Join-Path ([System.IO.Path]::GetTempPath()) "vpnhood-openwrt-$([Guid]::NewGuid().ToString('N'))";
    New-Item -ItemType Directory -Path $publish, $output -Force | Out-Null;
    try {
        # Use the regular Linux project's release configuration and embedded product settings, with musl instead.
        dotnet publish $ProjectDir -c Release --framework net11.0 --self-contained --runtime "linux-musl-$cpu" `
            --output $publish -p:SolutionDir="$solutionDir" -p:Version="$versionParam" -t:Clean;
        if ($LASTEXITCODE -ne 0) { throw "The OpenWrt $Product $cpu publish failed ($LASTEXITCODE)."; }

        foreach ($arch in $architecture.OpenWrt) {
            docker run --rm --network none `
                --mount "type=bind,source=$toolsDir,target=/tools,readonly" `
                --mount "type=bind,source=$publish,target=/publish,readonly" `
                --mount "type=bind,source=$output,target=/output" `
                alpine:3.24 sh /tools/build-apk.sh $Product $arch $apkVersion /publish /output;
            if ($LASTEXITCODE -ne 0) { throw "The OpenWrt $Product $arch package failed ($LASTEXITCODE)."; }

            if ($isLatest) {
                Copy-Item -LiteralPath "$output/$PackageTitle-openwrt-$arch.apk" `
                    -Destination "$packagesRootDirLatest/$PackageTitle/linux-$cpu/" -Force;
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $publish -Recurse -Force;
    }
}
