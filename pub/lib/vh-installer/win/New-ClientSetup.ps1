# Packs a published Windows app into its setup: NSIS runs install-client.nsi, beside this file, with the app's own names.
# For our own apps (Publish-WinApp.ps1), and for an app outside this repository, which finds this folder in the package
# VpnHood.AppHosting.Desktop.WindowsTun (VhWindowsSetupDir) or in a checkout.
#
# Scan the app's files and sign them before (Invoke-DefenderScan.ps1), and the setup after: neither reaches what is inside a
# setup. The uninstaller alone is made in here, so it is scanned here, and signed by -signScript.
#
# Runs in PowerShell 7 and in Windows PowerShell.
param(
	# the app's project, which knows its names, and the version that is packed
	[Parameter(Mandatory = $true)] [string]$project,
	[Parameter(Mandatory = $true)] [string]$version,
	# its publish, self-contained for win-x64, and the install root's two launchers that it made (-p:VhRootLaunchersDir)
	[Parameter(Mandatory = $true)] [string]$sourceDir,
	[Parameter(Mandatory = $true)] [string]$launchersDir,
	[Parameter(Mandatory = $true)] [string]$outputFile,
	# The install's publish.json, by which it looks for its updates: UpdateInfoUrl, the feed's address, with the Version,
	# ExeFile and CommandFile it has. Without one the setup brings no updater.
	[string]$publishInfoFile,
	# the upgrade code of the MSI that the app's earlier releases shipped, which the setup removes
	[string]$legacyMsiUpgradeCode,
	# a script that signs the uninstaller, called with -file and its path
	[string]$signScript
)

$ErrorActionPreference = "Stop";

# makensis: on the PATH, else where its installer puts it
$makensis = (Get-Command "makensis.exe" -ErrorAction SilentlyContinue).Source;
if (-not $makensis) {
	$makensis = @("${env:ProgramFiles(x86)}\NSIS\makensis.exe", "$env:ProgramFiles\NSIS\makensis.exe") |
		Where-Object { Test-Path $_ } | Select-Object -First 1;
}
if (-not $makensis) { throw "NSIS, which packs the setup, is not installed: winget install NSIS.NSIS"; }

# The names, as the app's build evaluates them. By a file, as the console's own encoding may lack a letter of them.
$project = (Resolve-Path -LiteralPath $project).ProviderPath;
$propertiesFile = [IO.Path]::GetTempFileName();
try {
	$names = "AssemblyName", "Product", "Company", "Copyright", "VhAppCommandName", "VhAppUpdaterName", "ApplicationIcon", "VhAppSetupImage" |
		ForEach-Object { "-getProperty:$_" };
	dotnet msbuild $project -nologo "-getResultOutputFile:$propertiesFile" -p:Configuration=Release "-p:Version=$version" @names;
	if ($LASTEXITCODE -ne 0) { throw "Could not read the names of $project (exit $LASTEXITCODE)."; }
	$app = (Get-Content -LiteralPath $propertiesFile -Raw -Encoding UTF8 | ConvertFrom-Json).Properties;
}
finally {
	Remove-Item -LiteralPath $propertiesFile;
}
# some come with VpnHood's packages, so a project that was never restored has none of those, and MSBuild says nothing of it
foreach ($name in @("AssemblyName", "VhAppCommandName", "ApplicationIcon") + @(if ($publishInfoFile) { "VhAppUpdaterName" })) {
	if (-not $app.$name) { throw "$project has no $name. Is it restored?"; }
}

# A name as NSIS can take it: it reads a dollar, a quote and a backquote as its own, and a plain apostrophe ends some of the
# setup's texts, so that one is written as print has it.
function ConvertTo-SetupText([string]$text, [string]$forbidden) {
	$forbidden += '"$`';
	$kept = -join ($text.ToCharArray() | Where-Object { $forbidden.IndexOf($_) -lt 0 });
	$kept = $kept.Replace("'", [string][char]0x2019).Trim();
	if ($kept) { $kept } else { $app.AssemblyName }
}

# the whole path of a file or folder, with no "\" at its end, which would escape the quote after it
function Get-FullPath([string]$path, [string]$folder = $PWD.ProviderPath) {
	[IO.Path]::GetFullPath([IO.Path]::Combine($folder, $path)).TrimEnd('\');
}

$projectDir = Split-Path -Parent $project;
$defines = @(
	# the shortcuts are files of this name
	"/DPRODUCT_NAME=$(ConvertTo-SetupText $app.Product '\/:*?<>|')",
	"/DINSTANCE_NAME=$($app.AssemblyName)",
	"/DCOMMAND_NAME=$($app.VhAppCommandName)",
	"/DVERSION=$version",
	"/DVERSION4=$((@($version.Split('-')[0].Split('.')) + @('0', '0', '0'))[0..3] -join '.')",
	"/DCOMPANY=$(ConvertTo-SetupText $app.Company)",
	"/DCOPYRIGHT=$(ConvertTo-SetupText $app.Copyright)",
	"/DICON=$(Get-FullPath $app.ApplicationIcon $projectDir)",
	"/DSOURCE_DIR=$(Get-FullPath $sourceDir)",
	"/DLAUNCHERS_DIR=$(Get-FullPath $launchersDir)",
	"/DOUTPUT_FILE=$(Get-FullPath $outputFile)",
	"/DPOWERSHELL=$PSHOME\$(if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' })"
);
if ($publishInfoFile) { $defines += "/DPUBLISH_INFO_FILE=$(Get-FullPath $publishInfoFile)", "/DUPDATER_NAME=$($app.VhAppUpdaterName)"; }
if ($legacyMsiUpgradeCode) { $defines += "/DLEGACY_MSI_UPGRADE_CODE=$legacyMsiUpgradeCode"; }
if ($signScript) { $defines += "/DSIGN_SCRIPT=$(Get-FullPath $signScript)"; }
# the Welcome and Finish pages' picture
if ($app.VhAppSetupImage) { $defines += "/DWELCOMEFINISHPAGE_BITMAP=$(Get-FullPath $app.VhAppSetupImage $projectDir)"; }

& $makensis /V2 /WX @defines "$PSScriptRoot\install-client.nsi";
if ($LASTEXITCODE -ne 0) { throw "makensis failed (exit $LASTEXITCODE)."; }
