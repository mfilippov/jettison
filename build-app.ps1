# Publishes Jettison as a single-file, self-contained, trimmed Windows executable (GUI + CLI).
# Runs C# unit tests (Jettison.Tests) by default before publishing.
# Uses system dotnet.exe if installed, otherwise local .dotnet\dotnet.exe.
#
# Usage:
#   .\build-app.ps1                                # runs tests, builds dist\win-arm64\Jettison.exe
#   .\build-app.ps1 -Rid win-x64                   # runs tests, builds dist\win-x64\Jettison.exe
#   .\build-app.ps1 -Rid all                       # runs tests, builds & smoke-tests win-arm64 + win-x64
#   .\build-app.ps1 -Rid all -PackageRelease       # also creates dist\release-v<ver>\ zips + SHA256SUMS.txt
#   .\build-app.ps1 -Rid all -SkipTests            # skips dotnet test
param(
    [ValidateSet('win-arm64', 'win-x64', 'all')][string]$Rid = 'win-arm64',
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$PackageRelease
)
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$sln  = "$root\Jettison.sln"
$proj = "$root\src\Jettison.App\Jettison.App.csproj"

[xml]$csprojXml = Get-Content -Raw -Encoding UTF8 $proj
$version = ($csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '0.2.0' }

$dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
if (-not $dotnet -and (Test-Path "$root\.dotnet\dotnet.exe")) {
    $dotnet = "$root\.dotnet\dotnet.exe"
}
if (-not $dotnet -and (Test-Path 'C:\Program Files\dotnet\dotnet.exe')) {
    $dotnet = 'C:\Program Files\dotnet\dotnet.exe'
}
if (-not $dotnet) {
    throw "dotnet.exe (.NET 10+ SDK) not found in PATH, .dotnet\, or C:\Program Files\dotnet\."
}

if (-not $SkipTests) {
    Write-Output "Running unit tests (Jettison.sln, $Configuration)..."
    & $dotnet test $sln -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed ($LASTEXITCODE)" }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-Sha256Hex([string]$filePath) {
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($filePath)
    try {
        return ([System.BitConverter]::ToString($sha256.ComputeHash($fs)) -replace '-', '').ToLowerInvariant()
    } finally {
        $fs.Dispose()
        $sha256.Dispose()
    }
}

$hostArch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$rids = if ($Rid -eq 'all') { @('win-arm64', 'win-x64') } else { @($Rid) }
$publishedExes = New-Object System.Collections.Generic.List[object]

foreach ($r in $rids) {
    $outDir = "$root\dist\$r"
    if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
    Write-Output "Publishing single-file self-contained trimmed Jettison.exe v$version ($r, $Configuration)..."
    & $dotnet publish $proj -c $Configuration -r $r --self-contained true -o $outDir `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:PublishTrimmed=true `
        -p:TrimMode=partial `
        -p:BuiltInComInteropSupport=true `
        -p:_SuppressWpfTrimError=true `
        -p:DebugType=none `
        -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $r ($LASTEXITCODE)" }

    $exe = "$outDir\Jettison.exe"
    if (-not (Test-Path $exe)) { throw "Expected binary not found: $exe" }
    $files = @(Get-ChildItem -Path $outDir -Force)
    if ($files.Count -ne 1 -or $files[0].Name -ne 'Jettison.exe') {
        $names = ($files | ForEach-Object { $_.Name }) -join ', '
        throw "Expected single-file output containing only Jettison.exe in $outDir, found: $names"
    }
    $bytes = (Get-Item $exe).Length
    $mb = [math]::Round($bytes / 1MB, 2)
    $sha = Get-Sha256Hex $exe
    Write-Output "Published single file: $exe ($mb MB, SHA256=$sha)"
    $publishedExes.Add([pscustomobject]@{ Rid = $r; Path = $exe; SizeBytes = $bytes; SizeMB = $mb; Sha256 = $sha })

    $canExec = ($r -eq 'win-x64') -or ($r -eq 'win-arm64' -and $hostArch -eq 'Arm64')
    if ($canExec) {
        $verOut = (& $exe --version | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $verOut -notmatch [regex]::Escape("Jettison $version")) {
            throw "Smoke check --version failed for $r ($LASTEXITCODE): $verOut"
        }
        $smoke = (& $exe --list-profiles | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $smoke -notmatch 'recommended' -or $smoke -notmatch 'lean') {
            throw "Smoke check --list-profiles failed for $r ($LASTEXITCODE): $smoke"
        }
        $items = (& $exe --list-items --profile recommended | Out-String).Trim()
        $itemLines = @($items -split "`r?`n" | Where-Object { $_ -match '^- \[' })
        if ($LASTEXITCODE -ne 0 -or $itemLines.Count -lt 46) {
            throw "Smoke check --list-items failed for $r ($LASTEXITCODE): $items"
        }
        $stOut = (& $exe --list-startup | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $stOut -notmatch 'Jettison STARTUP APPS') {
            throw "Smoke check --list-startup failed for $r ($LASTEXITCODE): $stOut"
        }
        Write-Output "Smoke OK ($r): $verOut | --list-profiles + --list-items ($($itemLines.Count) items in recommended) + --list-startup"
    }
}

# Write dist\SHA256SUMS.txt for all existing dist\<rid>\Jettison.exe binaries
$distSums = New-Object System.Collections.Generic.List[string]
foreach ($r in @('win-arm64', 'win-x64')) {
    $p = "$root\dist\$r\Jettison.exe"
    if (Test-Path $p) {
        $h = Get-Sha256Hex $p
        $distSums.Add("$h  $r/Jettison.exe")
    }
}
if ($distSums.Count -gt 0) {
    Set-Content -Path "$root\dist\SHA256SUMS.txt" -Value ($distSums -join "`n") -Encoding Ascii
    Write-Output "Wrote $root\dist\SHA256SUMS.txt"
}

if ($PackageRelease) {
    $relDir = "$root\dist\release-v$version"
    if (Test-Path $relDir) { Remove-Item -Recurse -Force $relDir }
    New-Item -ItemType Directory -Force $relDir | Out-Null

    $relSums = New-Object System.Collections.Generic.List[string]
    foreach ($entry in $publishedExes) {
        $stage = Join-Path $relDir "_stage-$($entry.Rid)"
        New-Item -ItemType Directory -Force $stage | Out-Null
        Copy-Item $entry.Path -Destination "$stage\Jettison.exe"
        foreach ($doc in @("$root\README.md", "$root\LICENSE", "$root\CHANGELOG.md", "$root\debloat\THIRD-PARTY-NOTICES.md")) {
            if (Test-Path $doc) { Copy-Item $doc -Destination $stage }
        }
        $zipName = "Jettison-v$version-$($entry.Rid).zip"
        $zipPath = Join-Path $relDir $zipName
        [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        Remove-Item -Recurse -Force $stage

        $zipSha = Get-Sha256Hex $zipPath
        $zipMb  = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
        Write-Output "Packaged release archive: $zipPath ($zipMb MB, SHA256=$zipSha)"
        $relSums.Add("$zipSha  $zipName")
        $relSums.Add("$($entry.Sha256)  $($entry.Rid)/Jettison.exe")
    }
    $relSumsPath = Join-Path $relDir 'SHA256SUMS.txt'
    Set-Content -Path $relSumsPath -Value ($relSums -join "`n") -Encoding Ascii
    Write-Output "Wrote release checksums: $relSumsPath"
}
