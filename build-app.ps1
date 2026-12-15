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
$version = ($csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) {
    throw "Could not read <Version> from $proj"
}
if ($env:GITHUB_REF -like 'refs/tags/v*' -and $env:GITHUB_REF -cne "refs/tags/v$version") {
    throw "Release tag '$env:GITHUB_REF' does not match project version v$version."
}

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

function Get-ExpectedProfileItemIds($catalogDoc, $profilesDoc, [string]$profileId) {
    $prof = @($profilesDoc.profiles | Where-Object { $_.id -ieq $profileId }) | Select-Object -First 1
    if (-not $prof) {
        throw "Profile '$profileId' not found in $root\debloat\profiles.json"
    }
    $catSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $catProp = $prof.PSObject.Properties['categories']
    if ($catProp -and $catProp.Value) {
        foreach ($c in $catProp.Value) { [void]$catSet.Add([string]$c) }
    }
    $idSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($it in $catalogDoc.items) {
        if ($catSet.Contains([string]$it.category)) { [void]$idSet.Add([string]$it.id) }
    }
    $itemsProp = $prof.PSObject.Properties['items']
    if ($itemsProp -and $itemsProp.Value) {
        foreach ($id in $itemsProp.Value) { [void]$idSet.Add([string]$id) }
    }
    return @($catalogDoc.items | Where-Object { $idSet.Contains([string]$_.id) } | ForEach-Object { [string]$_.id })
}

$catalogDoc  = Get-Content -Raw -Encoding UTF8 "$root\debloat\catalog.json"  | ConvertFrom-Json
$profilesDoc = Get-Content -Raw -Encoding UTF8 "$root\debloat\profiles.json" | ConvertFrom-Json
$expectedProfileCount   = @($profilesDoc.profiles).Count
$expectedRecommendedIds = @(Get-ExpectedProfileItemIds $catalogDoc $profilesDoc 'recommended')
$expectedAllIds         = @(Get-ExpectedProfileItemIds $catalogDoc $profilesDoc 'all')
if ($expectedProfileCount -le 0 -or $expectedRecommendedIds.Count -le 0 -or $expectedAllIds.Count -le 0) {
    throw "Failed to resolve expected catalog/profile counts from debloat\catalog.json and debloat\profiles.json"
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
        $verRc = $LASTEXITCODE
        if ($verRc -ne 0 -or $verOut -notmatch ("(?i)^Jettison\s+" + [regex]::Escape($version) + "(\s|$)")) {
            throw "Smoke check --version failed for $r ($verRc): $verOut"
        }
        $smoke = (& $exe --list-profiles | Out-String).Trim()
        $smokeRc = $LASTEXITCODE
        $profileLines = @($smoke -split "`r?`n" | Where-Object { $_ -match '^- ' })
        if ($smokeRc -ne 0 -or $smoke -notmatch 'recommended' -or $smoke -notmatch 'lean' -or $profileLines.Count -ne $expectedProfileCount) {
            throw "Smoke check --list-profiles failed for $r ($smokeRc): expected $expectedProfileCount profiles, got $($profileLines.Count)`n$smoke"
        }
        $items = (& $exe --list-items --profile recommended | Out-String).Trim()
        $itemsRc = $LASTEXITCODE
        $itemLines = @($items -split "`r?`n" | Where-Object { $_ -match '^- \[' })
        $actualRecommendedIds = @($itemLines | ForEach-Object {
            if ($_ -match '^- \[[^\]]+\]\s+(\S+)') { $Matches[1] }
        })
        $missingRecIds = @($expectedRecommendedIds | Where-Object { $actualRecommendedIds -notcontains $_ })
        $extraRecIds   = @($actualRecommendedIds   | Where-Object { $expectedRecommendedIds -notcontains $_ })
        if ($itemsRc -ne 0 -or $itemLines.Count -ne $expectedRecommendedIds.Count -or $actualRecommendedIds.Count -ne $expectedRecommendedIds.Count -or $missingRecIds.Count -gt 0 -or $extraRecIds.Count -gt 0) {
            throw "Smoke check --list-items --profile recommended failed for $r ($itemsRc): expected $($expectedRecommendedIds.Count) items, got $($itemLines.Count) (missing=[$($missingRecIds -join ', ')], extra=[$($extraRecIds -join ', ')])"
        }
        $allItems = (& $exe --list-items --profile all | Out-String).Trim()
        $allItemsRc = $LASTEXITCODE
        $allItemLines = @($allItems -split "`r?`n" | Where-Object { $_ -match '^- \[' })
        if ($allItemsRc -ne 0 -or $allItemLines.Count -ne $expectedAllIds.Count) {
            throw "Smoke check --list-items --profile all failed for $r ($allItemsRc): expected $($expectedAllIds.Count) items, got $($allItemLines.Count)"
        }
        $stOut = (& $exe --list-startup | Out-String).Trim()
        $stRc = $LASTEXITCODE
        if ($stRc -ne 0 -or $stOut -notmatch 'Jettison STARTUP APPS') {
            throw "Smoke check --list-startup failed for $r ($stRc): $stOut"
        }
        Write-Output "Smoke OK ($r): $verOut | --list-profiles ($($profileLines.Count)/$expectedProfileCount) + --list-items (recommended=$($itemLines.Count)/$($expectedRecommendedIds.Count), all=$($allItemLines.Count)/$($expectedAllIds.Count)) + --list-startup"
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
