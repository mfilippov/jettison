# Historical profile counts belong to the original release. Check metadata
# before creating the VM and never execute an archived binary on the host.
param([Parameter(Mandatory)][string]$Version, [string]$ExePath)
$ErrorActionPreference = 'Stop'
if (-not $ExePath) {
    throw "Historical test for Jettison v$Version. Supply its archived ARM64 executable with -ExePath."
}
$binary = Get-Item -LiteralPath $ExePath
$actual = ($binary.VersionInfo.ProductVersion -split '\+')[0]
if ($actual -ne $Version) {
    throw "Historical test requires Jettison v$Version. Found '$actual' at $ExePath."
}
$binary.FullName
