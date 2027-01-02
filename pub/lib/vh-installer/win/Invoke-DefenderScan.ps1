# Scans files and folders with Microsoft Defender's newest definitions, and fails when Defender finds anything. A Windows app
# goes through it before it is signed (Publish-WinApp.ps1, install-client.nsi): Microsoft suspends the account that signed a file
# its Defender calls malware, by mistake too. A clean scan promises nothing for later, as the definitions change every day.
#
# Give it an app's files before they are packed, and then the setup: Defender says nothing of what is inside a setup
# (tried on 2027-01-02 with the antivirus test file in one, under every setting), though it looks into a zip.
#
# Runs in PowerShell 7 and in Windows PowerShell.
param(
	[Parameter(Mandatory = $true)] [string[]]$path
)

$ErrorActionPreference = "Stop";

# a machine that GitHub lends has Defender, so no release goes past it there; elsewhere another antivirus may have its place
function Write-ScanProblem([string]$message) {
	if ($env:RUNNER_ENVIRONMENT -eq "github-hosted") { throw $message; }
	Write-Warning $message;
}

$status = try { Get-MpComputerStatus } catch { $null };
if (-not $status.AntivirusEnabled) {
	Write-ScanProblem "Not scanned, as Microsoft Defender is off on this computer: $($path -join ', ')";
	return;
}

# by its own program, as PowerShell's Start-MpScan skips excluded folders, which on GitHub's machines is every drive
$mpCmdRun = Get-ChildItem "$env:ProgramData/Microsoft/Windows Defender/Platform/[0-9]*/MpCmdRun.exe" -ErrorAction SilentlyContinue |
	Sort-Object { [Version]($_.Directory.Name -replace '-.*$') } | Select-Object -Last 1 -ExpandProperty FullName;
if (-not $mpCmdRun) { $mpCmdRun = "$env:ProgramFiles/Windows Defender/MpCmdRun.exe"; }

# Again and again while they are old: an update is refused while another runs, as Defender's own does on a machine that has
# just started, and GitHub's machines start with definitions of weeks ago.
$deadline = (Get-Date).AddMinutes(3);
do {
	& $mpCmdRun -SignatureUpdate | Out-Null;
	$status = Get-MpComputerStatus;
	$isOld = $status.AntivirusSignatureAge -gt 1;
	if ($isOld) { Start-Sleep -Seconds 5; }
} while ($isOld -and (Get-Date) -lt $deadline);
$definitions = $status.AntivirusSignatureVersion;
if ($isOld) {
	Write-ScanProblem "Microsoft Defender's definitions ($definitions) are $($status.AntivirusSignatureAge) days old, and no newer ones could be had.";
}

foreach ($item in $path) {
	# It only reports: a file it finds stays where it is. A "\" at a folder's end would escape the quote after it.
	$file = (Resolve-Path -LiteralPath $item).ProviderPath.TrimEnd('\');
	$output = & $mpCmdRun -Scan -ScanType 3 -File $file -DisableRemediation;
	if ($LASTEXITCODE -ne 0) {
		throw "Microsoft Defender ($definitions) did not pass '$item' (exit $LASTEXITCODE). Neither sign it nor give it out.`n$($output -join "`n")";
	}
	Write-Host "Microsoft Defender ($definitions) finds nothing in '$item'." -ForegroundColor Green;
}
