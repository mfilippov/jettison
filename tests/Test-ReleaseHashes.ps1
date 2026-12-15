# Verify the two-architecture package produced by build-app.ps1 -Rid all -PackageRelease.
param([string]$Dist = "$PSScriptRoot\..\dist")
$ErrorActionPreference = 'Stop'
$project = [xml](Get-Content -Raw "$PSScriptRoot\..\src\Jettison.App\Jettison.App.csproj")
$version = @($project.Project.PropertyGroup.Version | Where-Object { $_ })[0]
if (-not $version) { throw 'Missing project version' }
$release = Join-Path $Dist "release-v$version"

# Derive expected paths independently. Never open paths supplied by a manifest.
$binaries = foreach ($rid in 'win-arm64', 'win-x64') {
    $name = "$rid/Jettison.exe"
    $hash = (Get-FileHash -LiteralPath (Join-Path $Dist $name) -Algorithm SHA256).Hash
    "$hash  $name"
}
$archives = foreach ($rid in 'win-arm64', 'win-x64') {
    $name = "Jettison-v$version-$rid.zip"
    $hash = (Get-FileHash -LiteralPath (Join-Path $release $name) -Algorithm SHA256).Hash
    "$hash  $name"
}
foreach ($dir in $Dist, $release) {
    $expected = @($binaries)
    if ($dir -eq $release) { $expected += $archives }
    $manifest = Join-Path $dir 'SHA256SUMS.txt'
    $actual = @(Get-Content -LiteralPath $manifest)
    if (Compare-Object $expected $actual) { throw "SHA-256 mismatch in $manifest" }
    Write-Output "Verified $($expected.Count) entries in $manifest"
}
