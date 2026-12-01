# A Microsoft Store head's MSIX (its _publish.ps1): the app and its VPN host, each published
# self-contained for win-x64, staged with the C#/WinRT component's metadata, the logos and the manifest
# stamped, then packed and signed. A development certificate is made here and kept beside the package
# while it matches -publisher; Install-WinStoreApp.ps1 trusts it. With -store, the Microsoft Store's upload
# package, in its own folder: the publisher Partner Center gave the app, and unsigned, as Partner Center signs it.
param(
	# the head: its project, its Package.appxmanifest and its bin
	[Parameter(Mandatory=$true)] [String]$projectDir,
	# the VPN host's project, the head's sibling (<product>.Windows.VpnPlugin)
	[Parameter(Mandatory=$true)] [String]$vpnHostProjectDir,
	[Parameter(Mandatory=$false)] [ValidateSet("Debug", "Release")] [String]$configuration = "Release",
	[Parameter(Mandatory=$false)] [String]$publisher = "CN=VpnHoodDevelopment",
	# Windows updates an installed package in place only to another version, and an uninstall first
	# can strand the VPN plug-in (the fork's lesson 14), so a development package's revision is its
	# build's minute; a Store package's is 0, the only one the Store takes.
	[Parameter(Mandatory=$false)] [int]$revision = [int](([DateTime]::UtcNow - [DateTime]::new(2026, 1, 1)).TotalMinutes % 65535),
	[Parameter(Mandatory=$false)] [switch]$store,
	# Connect, which embeds its built-in key: a strict publish refuses a build without it (Assert-DefaultAccessKey)
	[switch]$connect
)

$ErrorActionPreference = "Stop";
. "$PSScriptRoot/AppPublishConfig.ps1";
if ($store -and ($PSBoundParameters.ContainsKey("publisher") -or $PSBoundParameters.ContainsKey("revision"))) {
	throw "-store takes the publisher Partner Center gave and revision 0.";
}
$solutionDir = Split-Path -Parent -Path (Split-Path -Parent -Path $PSScriptRoot);
function Get-ProjectFile([string]$dir) {
	$projects = @(Get-ChildItem -LiteralPath $dir -Filter "*.csproj");
	if ($projects.Count -ne 1) { throw "Expected one project in $dir, found $($projects.Count)." }
	return $projects[0].FullName;
}
$appProject = Get-ProjectFile $projectDir;
$vpnHostProject = Get-ProjectFile $vpnHostProjectDir;
$componentDir = Join-Path $solutionDir "src/libs/Core/VpnHood.Core.Client.VpnServices.Host.WindowsVpnPlugin";
$componentName = "VpnHood.Core.Client.VpnServices.Host.WindowsVpnPlugin";

$outDir = Join-Path $projectDir "bin/Publish-microsoft$(if ($store) { '-store' })";
$appDir = Join-Path $outDir "app";
$vpnHostDir = Join-Path $outDir "vpn-host";
$stageDir = Join-Path $outDir "stage";
$logosDir = Join-Path $outDir "logos"; # MakePri's root: the logos alone, at their path in the package
$pfxPath = Join-Path $outDir "dev-certificate.pfx";
$cerPath = Join-Path $outDir "dev-certificate.cer";
$pfxPassword = "VpnHoodDevelopment"; # a throwaway certificate's, for sideloading only

# MSBuild answers in JSON only for two properties or more, so a second one rides along.
function Get-ProjectProperties([string]$project, [string[]]$names) {
	$json = dotnet msbuild $project -nologo "-p:Configuration=$configuration" (($names + "TargetFramework") | ForEach-Object { "-getProperty:$_" });
	if ($LASTEXITCODE -ne 0) { throw "Could not read the properties of $project." }
	return ($json | Out-String | ConvertFrom-Json).Properties;
}

# what the manifest names, from the projects themselves
$app = Get-ProjectProperties $appProject @("AssemblyName", "VhAppDisplayName", "Version", "ApplicationIcon",
	"VhAppMsixIdentityName", "VhAppMsixPublisher", "VhAppMsixPublisherDisplayName", "VhAppPackageTitle");
$vpnHost = Get-ProjectProperties $vpnHostProject @("AssemblyName");
# an ad-free build's key, the premium one
Assert-DefaultAccessKey $app.VhAppPackageTitle "microsoft" -Connect:$connect;
if (-not $app.VhAppMsixIdentityName -or -not $app.VhAppMsixPublisher -or -not $app.VhAppMsixPublisherDisplayName) {
	throw "The app has no Microsoft Store identity: VhAppMsixIdentityName, VhAppMsixPublisher and VhAppMsixPublisherDisplayName, from its product's Product identity page in Partner Center.";
}
# The Store takes a package only under its own identity for the app and the name reserved, which Debug's is not.
if ($store) {
	if ($configuration -ne "Release") { throw "A Store package is Release: Debug's name is not the reserved one." }
	$publisher = $app.VhAppMsixPublisher;
	$revision = 0;
}
$numbers = [Version]($app.Version.Split('-')[0]);
$packageVersion = "$($numbers.Major).$($numbers.Minor).$($numbers.Build).$revision";
$packagePath = Join-Path $outDir "$($app.AssemblyName).msix";

# a clean stage every time, so no file of another build or configuration reaches the package
foreach ($dir in @($appDir, $vpnHostDir, $stageDir, $logosDir)) {
	Remove-Item $dir -Recurse -Force -ErrorAction Ignore;
}
New-Item -ItemType Directory -Path (Join-Path $stageDir "Assets") -Force | Out-Null;

# The component's metadata is the one file of it its consumers do not get: removed first, so the
# build below writes it again and the package never carries an older one.
$componentOutput = Join-Path $componentDir "bin/x64/$configuration";
Get-ChildItem -Path $componentOutput -Recurse -Filter "$componentName.winmd" -ErrorAction Ignore |
	Remove-Item -Force;

dotnet publish $appProject -c $configuration -o $appDir;
if ($LASTEXITCODE -ne 0) { throw "The app's publish failed with exit code $LASTEXITCODE." }
# x64, or CsWinRT gives the component its x86 WinRT.Host.dll, which Windows refuses in this package (0x80073CFC).
dotnet publish $vpnHostProject -c $configuration -p:Platform=x64 -o $vpnHostDir;
if ($LASTEXITCODE -ne 0) { throw "The VPN host's publish failed with exit code $LASTEXITCODE." }

$winmd = @(Get-ChildItem -Path $componentOutput -Recurse -Filter "$componentName.winmd");
if ($winmd.Count -ne 1) { throw "Expected one $componentName.winmd after the build, found $($winmd.Count)." }

# the app first, then the VPN host, whose WinRT.Host.runtimeconfig.json is the component's own
Copy-Item -Path (Join-Path $appDir "*") -Destination $stageDir -Recurse -Force;
Copy-Item -Path (Join-Path $vpnHostDir "*") -Destination $stageDir -Recurse -Force;
Copy-Item -LiteralPath $winmd[0].FullName -Destination $stageDir -Force;

# Without its runtime section, activation fails (0x80008093, the fork's lesson 3).
$runtimeConfig = Get-Content -Raw (Join-Path $stageDir "WinRT.Host.runtimeconfig.json") | ConvertFrom-Json;
if (-not $runtimeConfig.runtimeOptions) {
	throw "The staged WinRT.Host.runtimeconfig.json lacks the runtime options.";
}

# The two causes of a VPN host that never activates: an x86 WinRT.Host.dll, and the component loaded a second time
# beside the one the host's Main runs (the VPN host's CsWinRTLoadComponentsInDefaultALC).
$winrtHost = [IO.File]::ReadAllBytes((Join-Path $stageDir "WinRT.Host.dll"));
if ([BitConverter]::ToUInt16($winrtHost, [BitConverter]::ToInt32($winrtHost, 60) + 4) -ne 0x8664) {
	throw "The staged WinRT.Host.dll is not the x64 one.";
}
$vpnHostConfig = Get-Content -Raw (Join-Path $stageDir "$($vpnHost.AssemblyName).runtimeconfig.json") | ConvertFrom-Json;
if ($vpnHostConfig.runtimeOptions.configProperties.CSWINRT_LOAD_COMPONENTS_IN_DEFAULT_ALC -ne $true) {
	throw "The staged VPN host's runtimeconfig does not load components into the default context.";
}

# The logos, drawn from the app's icon (the head's ApplicationIcon, the website edition's too) at each size Windows
# shows them, none above its 256-pixel picture: Square44x44Logo's target sizes are the taskbar's and Start's,
# unplated, one set for a dark taskbar and one for a light: Windows plates the icon on the accent colour for a
# taskbar that has no set of its own. Each from the icon's smallest PNG picture as large as it, as Windows picks
# from the icon itself, so a small logo shows what the icon's small pictures do (CLIENT's and CONNECT's drop the
# name they carry from 128 pixels).
$icon = [IO.File]::ReadAllBytes((Join-Path $projectDir $app.ApplicationIcon));
$pictures = @();
for ($i = 0; $i -lt [BitConverter]::ToUInt16($icon, 4); $i++) {
	$entry = 6 + 16 * $i;
	$offset = [BitConverter]::ToInt32($icon, $entry + 12);
	# a width byte of 0 is 256 pixels; bitmap pictures are left out, as System.Drawing reads only the PNG ones
	if ($icon[$offset] -eq 0x89) {
		$pictures += [pscustomobject]@{ Size = ($icon[$entry] -eq 0 ? 256 : $icon[$entry]);
			Bytes = [byte[]]$icon[$offset..($offset + [BitConverter]::ToInt32($icon, $entry + 8) - 1)] };
	}
}
$pictures = @($pictures | Sort-Object Size);
if ($pictures.Count -eq 0 -or $pictures[-1].Size -ne 256) {
	throw "The app's icon has no 256-pixel PNG picture to draw the package's logos from.";
}

$logos = @{ "StoreLogo.scale-100" = 50; "StoreLogo.scale-200" = 100; "Square44x44Logo.scale-100" = 44;
	"Square44x44Logo.scale-200" = 88; "Square150x150Logo.scale-100" = 150; "Square150x150Logo.scale-150" = 225 };
foreach ($size in @(16, 24, 32, 48, 256)) {
	$logos["Square44x44Logo.targetsize-$size"] = $size;
	$logos["Square44x44Logo.targetsize-${size}_altform-unplated"] = $size;
	$logos["Square44x44Logo.targetsize-${size}_altform-lightunplated"] = $size;
}

Add-Type -AssemblyName System.Drawing;
New-Item -ItemType Directory -Path (Join-Path $logosDir "Assets") -Force | Out-Null;
foreach ($logo in $logos.GetEnumerator()) {
	$picture = ($pictures | Where-Object { $_.Size -ge $logo.Value } | Select-Object -First 1).Bytes;
	$image = [System.Drawing.Image]::FromStream([IO.MemoryStream]::new($picture));
	try {
		$bitmap = [System.Drawing.Bitmap]::new($logo.Value, $logo.Value);
		$graphics = [System.Drawing.Graphics]::FromImage($bitmap);
		$graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic;
		$graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality;
		$graphics.DrawImage($image, 0, 0, $logo.Value, $logo.Value);
		$graphics.Dispose();
		$bitmap.Save((Join-Path $logosDir "Assets/$($logo.Key).png"), [System.Drawing.Imaging.ImageFormat]::Png);
		$bitmap.Dispose();
	}
	finally {
		$image.Dispose();
	}
}
Copy-Item -Path (Join-Path $logosDir "Assets/*") -Destination (Join-Path $stageDir "Assets") -Force;

# the manifest, stamped
$manifestPath = Join-Path $stageDir "AppxManifest.xml";
[xml]$manifest = Get-Content -Raw (Join-Path $projectDir "Package.appxmanifest");
$manifest.Package.Identity.Name = $app.VhAppMsixIdentityName;
$manifest.Package.Identity.Publisher = $publisher;
$manifest.Package.Identity.Version = $packageVersion;
$manifest.Package.Properties.DisplayName = $app.VhAppDisplayName;
$manifest.Package.Properties.PublisherDisplayName = $app.VhAppMsixPublisherDisplayName;
foreach ($application in $manifest.Package.Applications.Application) {
	if ($application.Id -eq "VpnPluginHost") {
		$application.Executable = "$($vpnHost.AssemblyName).exe";
		# its entry in Start, which opens the app and connects (Package.appxmanifest); never "Connect", a product's name
		$application.VisualElements.DisplayName = "$($app.VhAppDisplayName) - Quick Launch";
		# one server, the VPN host, for the VPN task and the app service
		foreach ($extension in $application.Extensions.Extension) {
			foreach ($server in @($extension.BackgroundTasks, $extension.AppService)) {
				if ($server) { $server.ServerName = $vpnHost.AssemblyName; }
			}
		}
	}
	else {
		$application.Executable = "$($app.AssemblyName).exe";
		$application.VisualElements.DisplayName = $app.VhAppDisplayName;
	}
}
$manifest.Save($manifestPath);

# the newest Windows SDK that has the packing tools
$sdkBins = @(Get-ChildItem -LiteralPath "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
	Where-Object { $_.Name -match '^\d+(\.\d+){3}$' -and (Test-Path (Join-Path $_.FullName "x64/makeappx.exe")) } |
	Sort-Object { [Version]$_.Name } -Descending);
if ($sdkBins.Count -eq 0) { throw "No Windows SDK with MakeAppx.exe was found." }
$makeAppx = Join-Path $sdkBins[0].FullName "x64/makeappx.exe";
$makePri = Join-Path $sdkBins[0].FullName "x64/makepri.exe";
$signTool = Join-Path $sdkBins[0].FullName "x64/signtool.exe";

# resources.pri, by which Windows finds a logo's scaled and sized files under the manifest's name for it, and takes
# the name literally without it: MakePri's own configuration, less the resource packs only a bundle splits off.
$priConfigPath = Join-Path $outDir "priconfig.xml";
& $makePri createconfig /cf $priConfigPath /dq en-US /o | Out-Null;
if ($LASTEXITCODE -ne 0) { throw "MakePri could not write its configuration (exit code $LASTEXITCODE)." }
[xml]$priConfig = Get-Content -Raw $priConfigPath;
$priConfig.resources.RemoveChild($priConfig.resources.packaging) | Out-Null;
$priConfig.Save($priConfigPath);
& $makePri new /pr $logosDir /cf $priConfigPath /mn $manifestPath /of (Join-Path $stageDir "resources.pri") /o | Out-Null;
if ($LASTEXITCODE -ne 0) { throw "MakePri failed with exit code $LASTEXITCODE." }

Remove-Item -LiteralPath $packagePath -Force -ErrorAction Ignore;
& $makeAppx pack /d $stageDir /p $packagePath /o;
if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed with exit code $LASTEXITCODE." }
if ($store) {
	Write-Host "Package: $packagePath ($packageVersion, $publisher), unsigned: Partner Center signs it" -ForegroundColor Green;
	return;
}

# Windows installs no package whose publisher differs from its signer's subject, so a kept
# certificate serves only while it names -publisher and has a day left.
$needCertificate = $true;
if (Test-Path -LiteralPath $pfxPath) {
	$kept = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfxPath, $pfxPassword);
	try {
		$needCertificate = $kept.Subject -ne $publisher -or $kept.NotAfter -le (Get-Date).AddDays(1);
	}
	finally {
		$kept.Dispose();
	}
}
if ($needCertificate) {
	Remove-Item -LiteralPath $pfxPath, $cerPath -Force -ErrorAction Ignore;
	$certificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature `
		-FriendlyName "VpnHood development package" -CertStoreLocation "Cert:\CurrentUser\My" `
		-TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3");
	Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password (ConvertTo-SecureString $pfxPassword -AsPlainText -Force) | Out-Null;
	Export-Certificate -Cert $certificate -FilePath $cerPath | Out-Null;

	# Windows makes a certificate only in a store, and copies it to the intermediate authorities too;
	# the .pfx signs, so neither copy stays.
	Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey;
	$caCopy = "Cert:\CurrentUser\CA\$($certificate.Thumbprint)";
	if (Test-Path -LiteralPath $caCopy) { Remove-Item -LiteralPath $caCopy; }
}

& $signTool sign /fd SHA256 /f $pfxPath /p $pfxPassword $packagePath;
if ($LASTEXITCODE -ne 0) { throw "SignTool failed with exit code $LASTEXITCODE." }

Write-Host "Package: $packagePath ($packageVersion, $publisher)" -ForegroundColor Green;
Write-Host "Certificate: $cerPath" -ForegroundColor Green;
