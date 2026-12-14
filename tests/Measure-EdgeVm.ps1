# Read-only Edge / WebView2 / DMA state probe for Jettison VM testing.
# Intended ONLY for execution inside the Windows ARM64 QEMU guest (guarded via qemu-ga service).
# Emits a single compact JSON object to stdout with zero personal data.
# Windows PowerShell 5.1 compatible.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Guard: refuse to run outside the QEMU guest.
$qgaService = Get-Service -Name 'qemu-ga' -ErrorAction SilentlyContinue
if ($null -eq $qgaService) {
    throw 'Refusing to run outside the QEMU guest: service "qemu-ga" was not found.'
}
function Get-RegVal([string]$Path, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try { (Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction Stop).$Name } catch { $null }
}
function Get-ExeVer([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $v = (Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue).VersionInfo
    if (-not $v) { return $null }
    [ordered]@{ fileVersion = $v.FileVersion; productVersion = $v.ProductVersion }
}
function Get-SvcInfo([string]$Name) {
    $s = try { Get-Service -Name $Name -ErrorAction Stop } catch { $null }
    if (-not $s) { return [ordered]@{ present = $false; status = $null; startType = $null } }
    $st = try { $s.StartType.ToString() } catch { $null }
    [ordered]@{ present = $true; status = $s.Status.ToString(); startType = $st }
}
function Resolve-GeoIdRegionCode($GeoId) {
    if ($null -eq $GeoId) { return $null }
    $id = 0
    if (-not [int]::TryParse([string]$GeoId, [ref]$id)) { return $null }
    $codes = @{}
    foreach ($c in [System.Globalization.CultureInfo]::GetCultures([System.Globalization.CultureTypes]::SpecificCultures)) {
        try {
            $ri = New-Object System.Globalization.RegionInfo $c.Name
            if ($ri.GeoId -eq $id -and $ri.TwoLetterISORegionName -match '^[A-Za-z]{2}$') {
                $codes[$ri.TwoLetterISORegionName.ToUpperInvariant()] = $true
            }
        } catch {}
    }
    if ($codes.Count -eq 1) { return @($codes.Keys)[0] }
    return $null
}
function Get-Utf8Sha256($Text) {
    if ($null -eq $Text) { return $null }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$Text)
        return ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '')
    } finally {
        $sha.Dispose()
    }
}
function Get-SafeFileOwner([string]$Path) {
    try {
        if (-not (Test-Path -LiteralPath $Path -PathType Leaf -ErrorAction Stop)) { return $null }
        $acl = Get-Acl -LiteralPath $Path -ErrorAction Stop
        $sid = $acl.GetOwner([System.Security.Principal.SecurityIdentifier])
        if ($null -eq $sid) { return $null }
        $sidValue = $sid.Value
        # Resolve account names only for well-known system/service/built-in SIDs to avoid user or machine names.
        if ($sidValue -match '^S-1-(0-0|1-0|3-0|5-(18|19|20|32-\d+|80-[\d-]+))$') {
            try { return $sid.Translate([System.Security.Principal.NTAccount]).Value } catch { return $sidValue }
        }
        return 'NonSystemAccount'
    } catch {
        return $null
    }
}
function Get-EdgeRegionPolicy([string]$RegionCode) {
    $guid = '1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6'
    $path = Join-Path $env:SystemRoot 'System32\IntegratedServicesRegionPolicySet.json'
    $fileSha256 = $null
    $fileOwner = $null
    $otherPoliciesSha256 = $null
    $entry = $null
    $exists = try { Test-Path -LiteralPath $path -PathType Leaf -ErrorAction Stop } catch { $false }
    if ($exists) {
        $fileSha256 = try { (Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash } catch { $null }
        $fileOwner = Get-SafeFileOwner $path
        try {
            $doc = Get-Content -LiteralPath $path -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
            if ($doc -and ($doc.policies -is [System.Array])) {
                $entry = @($doc.policies | Where-Object {
                    $_ -and $_.guid -and ($_.guid.ToString().Trim('{}') -ieq $guid)
                }) | Select-Object -First 1
                try {
                    $otherPolicies = @($doc.policies | Where-Object {
                        -not ($_ -and $_.guid -and ($_.guid.ToString().Trim('{}') -ieq $guid))
                    })
                    $otherJson = ConvertTo-Json -InputObject $otherPolicies -Depth 32 -Compress -ErrorAction Stop
                    $otherPoliciesSha256 = Get-Utf8Sha256 $otherJson
                } catch {
                    $otherPoliciesSha256 = $null
                }
            }
        } catch {
            $entry = $null
            $otherPoliciesSha256 = $null
        }
    }
    $defaultState = $null
    $enabled = $null
    if ($entry) {
        $defaultState = $entry.defaultState
        if ($entry.conditions -and $entry.conditions.region -and ($null -ne $entry.conditions.region.enabled)) {
            $enabled = @($entry.conditions.region.enabled | ForEach-Object { ([string]$_).ToUpperInvariant() })
        }
    }
    $listed = if ($RegionCode -and ($null -ne $enabled)) { [bool]($enabled -contains $RegionCode) } else { $null }
    [ordered]@{
        guid = $guid
        defaultState = $defaultState
        enabledCountryCodes = $enabled
        deviceRegionListed = $listed
        fileSha256 = $fileSha256
        fileOwner = $fileOwner
        otherPoliciesSha256 = $otherPoliciesSha256
    }
}
$roots = [ordered]@{ ProgramFiles = $env:ProgramFiles; ProgramFilesX86 = ${env:ProgramFiles(x86)} }
$edgeBrowser = @(); $webView2 = @()
foreach ($r in $roots.GetEnumerator()) {
    if (-not $r.Value) { continue }
    $ev = Get-ExeVer (Join-Path $r.Value 'Microsoft\Edge\Application\msedge.exe')
    $edgeBrowser += [ordered]@{ root = $r.Key; present = ($null -ne $ev); fileVersion = $(if ($ev) { $ev.fileVersion } else { $null }); productVersion = $(if ($ev) { $ev.productVersion } else { $null }) }
    $wvBase = Join-Path $r.Value 'Microsoft\EdgeWebView\Application'
    if (Test-Path -LiteralPath $wvBase -PathType Container) {
        foreach ($d in (Get-ChildItem -LiteralPath $wvBase -Directory -ErrorAction SilentlyContinue)) {
            $fv = Get-ExeVer (Join-Path $d.FullName 'msedgewebview2.exe')
            if ($fv) { $webView2 += [ordered]@{ root = $r.Key; versionDir = $d.Name; fileVersion = $fv.fileVersion; productVersion = $fv.productVersion } }
        }
    }
}
$uPaths = [ordered]@{ '64' = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'; '32' = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' }
$edgeUninstall = foreach ($u in $uPaths.GetEnumerator()) {
    Get-ItemProperty -Path ($u.Value + '\*') -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like 'Microsoft Edge*' } |
        Select-Object DisplayName, DisplayVersion, NoRemove
}
$edgeTasks = Get-ScheduledTask | Where-Object TaskName -like 'MicrosoftEdgeUpdateTaskMachine*' |
    Select-Object TaskName, @{Name='State'; Expression={$_.State.ToString()}}
$store = Get-AppxPackage -Name Microsoft.WindowsStore | Select-Object -First 1
$deviceRegion = Get-RegVal 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion' 'DeviceRegion'
$deviceRegionCode = Resolve-GeoIdRegionCode $deviceRegion
$partOfDomain = try {
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem -Property PartOfDomain -ErrorAction Stop
    if ($null -ne $cs -and $null -ne $cs.PartOfDomain) { [bool]$cs.PartOfDomain } else { $null }
} catch { $null }
[ordered]@{
    edgeBrowser = $edgeBrowser
    webView2 = $webView2
    edgeUninstall = @($edgeUninstall)
    deviceRegion = $deviceRegion
    deviceRegionCode = $deviceRegionCode
    edgeRegionPolicy = Get-EdgeRegionPolicy $deviceRegionCode
    userHomeGeoId = (Get-WinHomeLocation).GeoId
    edgeUpdateTasks = @($edgeTasks)
    services = [ordered]@{
        edgeupdate = Get-SvcInfo 'edgeupdate'
        edgeupdatem = Get-SvcInfo 'edgeupdatem'
        wuauserv = Get-SvcInfo 'wuauserv'
    }
    windowsStore = if ($store) { $store.Status.ToString() } else { 'Missing' }
    autoUpdateCheckPeriodMinutes = Get-RegVal 'HKLM:\SOFTWARE\Policies\Microsoft\EdgeUpdate' 'AutoUpdateCheckPeriodMinutes'
    uninstallEdgePolicy = Get-RegVal 'HKLM:\SOFTWARE\Policies\Microsoft\EdgeUpdate' 'Uninstall{56eb18f8-b008-4cbd-b6d2-8c97fe7e9062}'
    partOfDomain = $partOfDomain
} | ConvertTo-Json -Depth 6 -Compress
