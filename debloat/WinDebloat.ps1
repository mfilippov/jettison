# Windows 11 Debloat CLI: ListProfiles / ListItems / Scan / Plan / Apply / Rollback.
# Designed for elevated interactive PowerShell on Windows 11 ARM64/x64.
#
# Examples:
#   .\WinDebloat.ps1 -Action ListProfiles
#   .\WinDebloat.ps1 -Action Scan -Profile recommended
#   .\WinDebloat.ps1 -Action Plan -Profile ui-safe
#   .\WinDebloat.ps1 -Action Apply -Profile recommended -RunId run-001
#   .\WinDebloat.ps1 -Action Rollback -RunId run-001
#   .\WinDebloat.ps1 -Action Rollback -RunId run-001 -Force
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('ListProfiles', 'ListItems', 'Scan', 'Plan', 'Apply', 'Rollback')][string]$Action,
    [string]$CatalogPath,
    [string]$ProfilesPath,
    [string]$Profile,
    [string[]]$Category,
    [string[]]$ItemIds,
    [string]$StateDir = 'C:\ProgramData\WinDebloat\runs',
    [string]$RunId,
    [switch]$Force,
    [switch]$RestartExplorer,
    [string]$JsonOut
)

$ErrorActionPreference = 'Stop'
if (-not $CatalogPath)  { $CatalogPath  = Join-Path $PSScriptRoot 'catalog.json' }
if (-not $ProfilesPath) { $ProfilesPath = Join-Path $PSScriptRoot 'profiles.json' }

function Get-OsInfo {
    $cv = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return [ordered]@{
        ProductName    = [string]$cv.ProductName
        EditionId      = [string]$cv.EditionID
        DisplayVersion = [string]$cv.DisplayVersion
        Build          = [int]$cv.CurrentBuild
        UBR            = [int]$cv.UBR
        BuildString    = "$($cv.CurrentBuild).$($cv.UBR)"
        Architecture   = $arch
        User           = $identity.Name
        IsElevated     = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    }
}

function Get-RegistryHiveRoot([string]$hiveName) {
    switch ($hiveName.ToUpperInvariant()) {
        'HKCU' { return [Microsoft.Win32.Registry]::CurrentUser }
        'HKLM' { return [Microsoft.Win32.Registry]::LocalMachine }
        default { throw "Unsupported registry hive: $hiveName" }
    }
}

function ConvertTo-SerializableRegValue($value, [Microsoft.Win32.RegistryValueKind]$kind) {
    if ($null -eq $value) { return $null }
    switch ($kind) {
        'DWord'        { return [int64]$value }
        'QWord'        { return [int64]$value }
        'Binary'       { return [Convert]::ToBase64String([byte[]]$value) }
        'MultiString'  { return @([string[]]$value) }
        default        { return [string]$value }
    }
}

function ConvertFrom-TypedRegValue($value, [string]$kindName) {
    $kind = [Microsoft.Win32.RegistryValueKind]::Parse([Microsoft.Win32.RegistryValueKind], $kindName)
    switch ($kind) {
        'DWord'        { return @{ Kind = $kind; Value = [int]$value } }
        'QWord'        { return @{ Kind = $kind; Value = [int64]$value } }
        'Binary'       { return @{ Kind = $kind; Value = [Convert]::FromBase64String([string]$value) } }
        'MultiString'  { return @{ Kind = $kind; Value = [string[]]@($value) } }
        default        { return @{ Kind = $kind; Value = [string]$value } }
    }
}

function Test-RegValuesEqual([bool]$existsA, [string]$kindA, $valA, [bool]$existsB, [string]$kindB, $valB) {
    if ($existsA -ne $existsB) { return $false }
    if (-not $existsA) { return $true }
    if ($kindA -ne $kindB) { return $false }
    if ($kindA -eq 'MultiString') {
        $a = @($valA); $b = @($valB)
        if ($a.Count -ne $b.Count) { return $false }
        for ($i = 0; $i -lt $a.Count; $i++) { if ($a[$i] -cne $b[$i]) { return $false } }
        return $true
    }
    if ($kindA -in @('DWord', 'QWord')) {
        return ([int64]$valA -eq [int64]$valB)
    }
    return ([string]$valA -ceq [string]$valB)
}

function Get-DeepestExistingAncestor([string]$hiveName, [string]$subKey) {
    $root = Get-RegistryHiveRoot $hiveName
    $cur = $subKey.Trim('\')
    while ($cur.Length -gt 0) {
        $k = $root.OpenSubKey($cur, $false)
        if ($null -ne $k) {
            $k.Dispose()
            return $cur
        }
        $idx = $cur.LastIndexOf('\')
        if ($idx -lt 0) { break }
        $cur = $cur.Substring(0, $idx)
    }
    return ''
}

function Resolve-RegistrySubKey([string]$subKey) {
    if ($subKey -match '\{USER_SID\}') {
        $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        return ($subKey -replace '\{USER_SID\}', $sid)
    }
    return $subKey
}

function Read-RegistryOperationState($op) {
    $root = Get-RegistryHiveRoot $op.hive
    $resolvedSubKey = Resolve-RegistrySubKey $op.subKey
    $key = $root.OpenSubKey($resolvedSubKey, $false)
    if ($null -eq $key) {
        return [ordered]@{
            Hive                   = $op.hive
            SubKey                 = $resolvedSubKey
            FullPath               = "$($op.hive):\$resolvedSubKey"
            ValueName              = $op.valueName
            KeyExists              = $false
            ExistingAncestorSubKey = Get-DeepestExistingAncestor $op.hive $resolvedSubKey
            ValueExists            = $false
            Kind                   = 'None'
            Value                  = $null
        }
    }
    try {
        $raw = $key.GetValue($op.valueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $raw) {
            return [ordered]@{
                Hive                   = $op.hive
                SubKey                 = $resolvedSubKey
                FullPath               = "$($op.hive):\$resolvedSubKey"
                ValueName              = $op.valueName
                KeyExists              = $true
                ExistingAncestorSubKey = $resolvedSubKey
                ValueExists            = $false
                Kind                   = 'None'
                Value                  = $null
            }
        }
        $kind = $key.GetValueKind($op.valueName)
        return [ordered]@{
            Hive                   = $op.hive
            SubKey                 = $resolvedSubKey
            FullPath               = "$($op.hive):\$resolvedSubKey"
            ValueName              = $op.valueName
            KeyExists              = $true
            ExistingAncestorSubKey = $resolvedSubKey
            ValueExists            = $true
            Kind                   = $kind.ToString()
            Value                  = ConvertTo-SerializableRegValue $raw $kind
        }
    } finally {
        $key.Dispose()
    }
}

function Write-RegistryValue([string]$hiveName, [string]$subKey, [string]$valueName, [string]$kindName, $value) {
    $root = Get-RegistryHiveRoot $hiveName
    $typed = ConvertFrom-TypedRegValue $value $kindName
    # CreateSubKey opens an existing key without disturbing subkeys/values, or creates missing hierarchy atomically.
    $key = $root.CreateSubKey($subKey, $true)
    if ($null -eq $key) { throw "Failed to open/create registry key ${hiveName}:\$subKey" }
    try {
        $key.SetValue($valueName, $typed.Value, $typed.Kind)
    } finally {
        $key.Dispose()
    }
}

function Remove-RegistryValueAndPruneEmptyKeys([string]$hiveName, [string]$subKey, [string]$valueName, [bool]$pruneCreatedKeys, [string]$stopAtAncestor) {
    $root = Get-RegistryHiveRoot $hiveName
    $key = $root.OpenSubKey($subKey, $true)
    $deletedKeys = @()
    if ($null -ne $key) {
        try {
            $key.DeleteValue($valueName, $false)
        } finally {
            $key.Dispose()
        }
    }
    if (-not $pruneCreatedKeys) { return $deletedKeys }

    $stopNorm = if ($stopAtAncestor) { $stopAtAncestor.Trim('\').ToLowerInvariant() } else { '' }
    $cur = $subKey.Trim('\')
    while ($cur.Length -gt 0 -and $cur.ToLowerInvariant() -ne $stopNorm) {
        $k = $root.OpenSubKey($cur, $false)
        if ($null -eq $k) { break }
        $isEmpty = ($k.SubKeyCount -eq 0 -and $k.ValueCount -eq 0)
        $k.Dispose()
        if (-not $isEmpty) { break }
        try {
            $root.DeleteSubKey($cur, $false)
            $deletedKeys += "$hiveName`:\$cur"
        } catch {
            break
        }
        $idx = $cur.LastIndexOf('\')
        if ($idx -lt 0) { break }
        $cur = $cur.Substring(0, $idx)
    }
    return $deletedKeys
}

function Read-AppxItemState($item, [string]$knownFamilyName = $null) {
    $userPkg = $null
    for ($try = 0; $try -lt 3; $try++) {
        try {
            $userPkg = Get-AppxPackage -Name $item.packageName -ErrorAction SilentlyContinue | Select-Object -First 1
            break
        } catch {
            if ($try -eq 2) { $userPkg = $null } else { Start-Sleep -Milliseconds 700 }
        }
    }
    $provPkg = $null
    try {
        $provPkg = Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $item.packageName } | Select-Object -First 1
    } catch {
        $provPkg = $null
    }
    # -AllUsers enumerates every profile hive and can throw transient 0x800703FA when Store/AppXSVC updates in background.
    $allUsersPkg = $null
    try {
        $allUsersPkg = Get-AppxPackage -AllUsers -Name $item.packageName -ErrorAction SilentlyContinue | Select-Object -First 1
    } catch {
        $allUsersPkg = $null
    }

    $pfn = if ($userPkg) { $userPkg.PackageFamilyName } elseif ($allUsersPkg) { $allUsersPkg.PackageFamilyName } else { $knownFamilyName }
    $appDataPath = if ($pfn) { Join-Path "$env:LOCALAPPDATA\Packages" $pfn } else { $null }
    $appDataExists = if ($appDataPath) { Test-Path -LiteralPath $appDataPath } else { $false }

    return [ordered]@{
        PackageName              = $item.packageName
        CurrentUserInstalled     = [bool]$userPkg
        CurrentUserFullName      = if ($userPkg) { [string]$userPkg.PackageFullName } else { $null }
        CurrentUserFamilyName    = $pfn
        CurrentUserVersion       = if ($userPkg) { [string]$userPkg.Version } else { $null }
        CurrentUserLocation      = if ($userPkg) { [string]$userPkg.InstallLocation } else { $null }
        ProvisionedInstalled     = [bool]$provPkg
        ProvisionedPackageName   = if ($provPkg) { [string]$provPkg.PackageName } else { $null }
        ProvisionedVersion       = if ($provPkg) { [string]$provPkg.Version } else { $null }
        StagedForAllUsers        = [bool]$allUsersPkg
        StagedInstallLocation    = if ($allUsersPkg) { [string]$allUsersPkg.InstallLocation } else { $null }
        AppDataPath              = $appDataPath
        AppDataExists            = $appDataExists
    }
}

function Test-ItemEligibility($item, $os) {
    $reasons = @()
    if ($os.Build -lt [int]$item.minBuild) {
        $reasons += "Build $($os.Build) < minBuild $($item.minBuild)"
    }
    if ($item.architectures -and ($item.architectures -notcontains $os.Architecture)) {
        $reasons += "Architecture $($os.Architecture) not in [$($item.architectures -join ', ')]"
    }
    if ($item.supportedEditions -and ($item.supportedEditions -notcontains 'All') -and ($item.supportedEditions -notcontains $os.EditionId)) {
        $reasons += "Edition $($os.EditionId) not in [$($item.supportedEditions -join ', ')]"
    }
    return [ordered]@{
        Eligible = ($reasons.Count -eq 0)
        Reasons  = $reasons
    }
}

function Get-ItemScanResult($item, $os) {
    $elig = Test-ItemEligibility $item $os
    if ($item.kind -eq 'registry') {
        $ops = @()
        $allCompliant = $true
        foreach ($op in $item.operations) {
            $cur = Read-RegistryOperationState $op
            $desiredSer = ConvertTo-SerializableRegValue $op.desiredValue ([Microsoft.Win32.RegistryValueKind]::Parse([Microsoft.Win32.RegistryValueKind], $op.valueKind))
            $compliant = Test-RegValuesEqual $cur.ValueExists $cur.Kind $cur.Value $true $op.valueKind $desiredSer
            if (-not $compliant) { $allCompliant = $false }
            $ops += [ordered]@{
                Path         = "$($cur.FullPath)\$($cur.ValueName)"
                KeyExists    = $cur.KeyExists
                ValueExists  = $cur.ValueExists
                CurrentKind  = $cur.Kind
                CurrentValue = $cur.Value
                DesiredKind  = $op.valueKind
                DesiredValue = $desiredSer
                Compliant    = $compliant
            }
        }
        return [ordered]@{
            Id                = $item.id
            Title             = $item.title
            Category          = $item.category
            Kind              = $item.kind
            Risk              = $item.risk
            Scope             = $item.scope
            Eligible          = $elig.Eligible
            EligibilityNotes  = $elig.Reasons
            Compliant         = $allCompliant
            RebootRequirement = $item.rebootRequirement
            RollbackMethod    = $item.rollbackMethod
            Operations        = $ops
        }
    } elseif ($item.kind -eq 'appx') {
        $st = Read-AppxItemState $item
        $userOk = (-not [bool]$item.removeCurrentUser) -or (-not $st.CurrentUserInstalled)
        $provOk = (-not [bool]$item.removeProvisioned) -or (-not $st.ProvisionedInstalled)
        return [ordered]@{
            Id                = $item.id
            Title             = $item.title
            Category          = $item.category
            Kind              = $item.kind
            Risk              = $item.risk
            Scope             = $item.scope
            Eligible          = $elig.Eligible
            EligibilityNotes  = $elig.Reasons
            Compliant         = ($userOk -and $provOk)
            RebootRequirement = $item.rebootRequirement
            RollbackMethod    = $item.rollbackMethod
            AppxState         = $st
        }
    } else {
        throw "Unsupported item kind: $($item.kind)"
    }
}

function Load-AllCatalogItems([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Catalog not found: $path" }
    $cat = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
    return @($cat.items)
}

function Load-Profiles([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    $p = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
    return @($p.profiles)
}

function Resolve-SelectedItems($allItems, $profiles, [string]$profileId, [string[]]$categories, [string[]]$ids) {
    $selected = @($allItems)
    if ($profileId) {
        $prof = $profiles | Where-Object { $_.id -eq $profileId } | Select-Object -First 1
        if (-not $prof) {
            $avail = ($profiles | ForEach-Object { $_.id }) -join ', '
            throw "Unknown profile '$profileId'. Available profiles: $avail"
        }
        $pIds = @()
        if ($prof.categories) {
            $pIds += ($allItems | Where-Object { $prof.categories -contains $_.category } | ForEach-Object { $_.id })
        }
        if ($prof.items) {
            $pIds += @($prof.items)
        }
        $selected = @($allItems | Where-Object { $pIds -contains $_.id })
    }
    if ($categories -and $categories.Count -gt 0) {
        $selected = @($selected | Where-Object { $categories -contains $_.category })
    }
    if ($ids -and $ids.Count -gt 0) {
        $byId = @()
        foreach ($id in $ids) {
            $m = $allItems | Where-Object { $_.id -eq $id } | Select-Object -First 1
            if (-not $m) { throw "Unknown catalog item id: $id" }
            $byId += $m
        }
        $selected = $byId
    }
    return $selected
}

function Save-OptionalJson($obj, [string]$path) {
    if ($path) {
        $dir = Split-Path -Parent $path
        if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
        $obj | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $path -Encoding UTF8
    }
}

$allItems = Load-AllCatalogItems $CatalogPath
$profiles = Load-Profiles $ProfilesPath

if ($Action -eq 'ListProfiles') {
    $out = @($profiles | ForEach-Object {
        $resolved = Resolve-SelectedItems $allItems $profiles $_.id $null $null
        [ordered]@{
            Id          = $_.id
            Title       = $_.title
            Description = $_.description
            ItemCount   = $resolved.Count
            Items       = @($resolved | ForEach-Object { $_.id })
        }
    })
    Save-OptionalJson ([ordered]@{ Action = 'ListProfiles'; Profiles = $out }) $JsonOut
    Write-Output "=== WinDebloat PROFILES ==="
    foreach ($p in $out) {
        Write-Output ("- {0,-14} ({1,2} items): {2}" -f $p.Id, $p.ItemCount, $p.Title)
    }
    exit 0
}

if ($Action -eq 'ListItems') {
    $sel = Resolve-SelectedItems $allItems $profiles $Profile $Category $ItemIds
    Save-OptionalJson ([ordered]@{ Action = 'ListItems'; Items = $sel }) $JsonOut
    Write-Output ("=== WinDebloat ITEMS ({0}) ===" -f $sel.Count)
    foreach ($i in $sel) {
        Write-Output ("- [{0,-7}] {1,-42} ({2}, {3})" -f $i.category, $i.id, $i.scope, $i.rollbackMethod)
    }
    exit 0
}

$os = Get-OsInfo
$items = Resolve-SelectedItems $allItems $profiles $Profile $Category $ItemIds

switch ($Action) {
    'Scan' {
        $results = @($items | ForEach-Object { Get-ItemScanResult $_ $os })
        $compliantCount = (@($results | Where-Object { $_.Compliant })).Count
        $report = [ordered]@{
            Action         = 'Scan'
            Profile        = $Profile
            Timestamp      = (Get-Date).ToString('o')
            OS             = $os
            TotalItems     = $results.Count
            CompliantItems = $compliantCount
            PendingItems   = ($results.Count - $compliantCount)
            Items          = $results
        }
        Save-OptionalJson $report $JsonOut

        Write-Output ("=== WinDebloat SCAN (Items={0}, Compliant={1}, Pending={2}) ===" -f $report.TotalItems, $report.CompliantItems, $report.PendingItems)
        Write-Output ("OS: {0} ({1}) | Arch: {2} | Build: {3} | User: {4} (Elevated={5})" -f $os.EditionId, $os.DisplayVersion, $os.Architecture, $os.BuildString, $os.User, $os.IsElevated)
        foreach ($r in $results) {
            $tag = if ($r.Compliant) { 'COMPLIANT' } else { 'PENDING' }
            Write-Output ("[{0,-9}] [{1,-7}] {2} ({3}, scope={4})" -f $tag, $r.Category, $r.Id, $r.Kind, $r.Scope)
            if ($r.Kind -eq 'registry') {
                foreach ($o in $r.Operations) {
                    $curDesc = if ($o.ValueExists) { "$($o.CurrentKind)=$($o.CurrentValue)" } elseif ($o.KeyExists) { '<value absent>' } else { '<key+value absent>' }
                    Write-Output ("    {0} : current={1} -> target={2}={3}" -f $o.Path, $curDesc, $o.DesiredKind, $o.DesiredValue)
                }
            } elseif ($r.Kind -eq 'appx') {
                $a = $r.AppxState
                Write-Output ("    Package={0} | CurrentUser={1} ({2}) | Provisioned={3} ({4}) | AppDataExists={5}" -f `
                    $a.PackageName, $a.CurrentUserInstalled, ($a.CurrentUserVersion -as [string]), $a.ProvisionedInstalled, ($a.ProvisionedVersion -as [string]), $a.AppDataExists)
            }
        }
        exit 0
    }

    'Plan' {
        $planItems = @()
        foreach ($item in $items) {
            $scan = Get-ItemScanResult $item $os
            $targets = @()
            if ($item.kind -eq 'registry') {
                foreach ($o in $scan.Operations) {
                    $targets += [ordered]@{
                        ObjectType = 'RegistryValue'
                        Target     = $o.Path
                        Action     = if ($o.Compliant) { 'NoOp (already compliant)' } else { "Set $($o.DesiredKind)=$($o.DesiredValue)" }
                    }
                }
            } elseif ($item.kind -eq 'appx') {
                $a = $scan.AppxState
                if ($item.removeCurrentUser) {
                    $targets += [ordered]@{
                        ObjectType = 'AppxPackage (CurrentUser)'
                        Target     = if ($a.CurrentUserFullName) { $a.CurrentUserFullName } else { $item.packageName }
                        Action     = if ($a.CurrentUserInstalled) { 'Remove-AppxPackage' } else { 'NoOp (not installed for current user)' }
                    }
                }
                if ($item.removeProvisioned) {
                    $targets += [ordered]@{
                        ObjectType = 'AppxProvisionedPackage (NewUsers)'
                        Target     = if ($a.ProvisionedPackageName) { $a.ProvisionedPackageName } else { $item.packageName }
                        Action     = if ($a.ProvisionedInstalled) { 'Remove-AppxProvisionedPackage -Online' } else { 'NoOp (not provisioned)' }
                    }
                }
            }
            $planItems += [ordered]@{
                Id                 = $item.id
                Title              = $item.title
                Category           = $item.category
                Risk               = $item.risk
                Scope              = $item.scope
                RequiresElevation  = [bool]$item.requiresElevation
                SupportedEditions  = @($item.supportedEditions)
                MinBuild           = $item.minBuild
                Eligible           = $scan.Eligible
                EligibilityNotes   = $scan.EligibilityNotes
                WillChange         = (-not $scan.Compliant) -and $scan.Eligible
                RebootRequirement  = $item.rebootRequirement
                RollbackMethod     = $item.rollbackMethod
                RollbackNotes      = $item.rollbackNotes
                Source             = $item.source
                Targets            = $targets
            }
        }
        $willChangeCount = (@($planItems | Where-Object { $_.WillChange })).Count
        $report = [ordered]@{
            Action          = 'Plan'
            Profile         = $Profile
            Timestamp       = (Get-Date).ToString('o')
            OS              = $os
            TotalItems      = $planItems.Count
            WillChangeItems = $willChangeCount
            Items           = $planItems
        }
        Save-OptionalJson $report $JsonOut

        Write-Output ("=== WinDebloat PLAN (Items={0}, WillChange={1}) ===" -f $report.TotalItems, $report.WillChangeItems)
        Write-Output ("OS: {0} ({1}) | Arch: {2} | Build: {3}" -f $os.EditionId, $os.DisplayVersion, $os.Architecture, $os.BuildString)
        foreach ($p in $planItems) {
            Write-Output ("- [{0,-7}] {1}: {2}" -f $p.Category, $p.Id, $p.Title)
            Write-Output ("    Scope: {0} | Editions: {1} | Eligible: {2} | WillChange: {3} | Reboot: {4} | Rollback: {5}" -f `
                $p.Scope, ($p.SupportedEditions -join ','), $p.Eligible, $p.WillChange, $p.RebootRequirement, $p.RollbackMethod)
            foreach ($t in $p.Targets) {
                Write-Output ("    Target [{0}] {1} => {2}" -f $t.ObjectType, $t.Target, $t.Action)
            }
        }
        exit 0
    }

    'Apply' {
        $needsAdmin = (@($items | Where-Object { $_.requiresElevation })).Count -gt 0
        if ($needsAdmin -and -not $os.IsElevated) {
            throw "Selected items require an elevated PowerShell session (HKLM policies or provisioned Appx)."
        }
        if (-not $RunId) { $RunId = 'run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') }
        $runPath = Join-Path $StateDir $RunId
        $snapPath = Join-Path $runPath 'snapshot.json'
        $existingSnap = Test-Path -LiteralPath $snapPath

        New-Item -ItemType Directory -Force $runPath | Out-Null

        $itemRecords = @()
        $anyChanged = $false

        foreach ($item in $items) {
            $elig = Test-ItemEligibility $item $os
            if (-not $elig.Eligible) {
                $itemRecords += [ordered]@{
                    Id       = $item.id
                    Category = $item.category
                    Kind     = $item.kind
                    Status   = 'SkippedIneligible'
                    Reason   = ($elig.Reasons -join '; ')
                }
                continue
            }

            if ($item.kind -eq 'registry') {
                $opRecords = @()
                $itemChanged = $false
                foreach ($op in $item.operations) {
                    $resolvedSubKey = Resolve-RegistrySubKey $op.subKey
                    $before = Read-RegistryOperationState $op
                    $desiredKind = [Microsoft.Win32.RegistryValueKind]::Parse([Microsoft.Win32.RegistryValueKind], $op.valueKind)
                    $desiredSer = ConvertTo-SerializableRegValue $op.desiredValue $desiredKind
                    $already = Test-RegValuesEqual $before.ValueExists $before.Kind $before.Value $true $op.valueKind $desiredSer

                    if ($already) {
                        $opRecords += [ordered]@{
                            Hive                   = $op.hive
                            SubKey                 = $resolvedSubKey
                            FullPath               = "$($op.hive):\$resolvedSubKey\$($op.valueName)"
                            ValueName              = $op.valueName
                            Status                 = 'AlreadyCompliant'
                            Changed                = $false
                            KeyExistedBefore       = $before.KeyExists
                            ExistingAncestorSubKey = $before.ExistingAncestorSubKey
                            ValueExistedBefore     = $before.ValueExists
                            OriginalKind           = $before.Kind
                            OriginalValue          = $before.Value
                            AppliedKind            = $op.valueKind
                            AppliedValue           = $desiredSer
                        }
                    } else {
                        Write-RegistryValue $op.hive $resolvedSubKey $op.valueName $op.valueKind $op.desiredValue
                        $after = Read-RegistryOperationState $op
                        if (-not (Test-RegValuesEqual $after.ValueExists $after.Kind $after.Value $true $op.valueKind $desiredSer)) {
                            throw "Verification failed after writing $($op.hive):\$resolvedSubKey\$($op.valueName)"
                        }
                        $itemChanged = $true
                        $anyChanged = $true
                        $opRecords += [ordered]@{
                            Hive                   = $op.hive
                            SubKey                 = $resolvedSubKey
                            FullPath               = "$($op.hive):\$resolvedSubKey\$($op.valueName)"
                            ValueName              = $op.valueName
                            Status                 = 'Applied'
                            Changed                = $true
                            KeyExistedBefore       = $before.KeyExists
                            ExistingAncestorSubKey = $before.ExistingAncestorSubKey
                            ValueExistedBefore     = $before.ValueExists
                            OriginalKind           = $before.Kind
                            OriginalValue          = $before.Value
                            AppliedKind            = $after.Kind
                            AppliedValue           = $after.Value
                        }
                    }
                }
                $itemRecords += [ordered]@{
                    Id         = $item.id
                    Category   = $item.category
                    Kind       = 'registry'
                    Scope      = $item.scope
                    Status     = if ($itemChanged) { 'Applied' } else { 'AlreadyCompliant' }
                    Changed    = $itemChanged
                    Operations = $opRecords
                }
            } elseif ($item.kind -eq 'appx') {
                $before = Read-AppxItemState $item
                $removedUser = $false
                $removedProv = $false

                if ($item.removeCurrentUser -and $before.CurrentUserInstalled) {
                    Remove-AppxPackage -Package $before.CurrentUserFullName -ErrorAction Stop
                    $removedUser = $true
                }
                if ($item.removeProvisioned -and $before.ProvisionedInstalled) {
                    Remove-AppxProvisionedPackage -Online -PackageName $before.ProvisionedPackageName -ErrorAction Stop | Out-Null
                    $removedProv = $true
                }

                $after = Read-AppxItemState $item $before.CurrentUserFamilyName
                if ($item.removeCurrentUser -and $after.CurrentUserInstalled) {
                    throw "Failed to remove current-user Appx package $($item.packageName)"
                }
                if ($item.removeProvisioned -and $after.ProvisionedInstalled) {
                    throw "Failed to remove provisioned Appx package $($item.packageName)"
                }
                $itemChanged = ($removedUser -or $removedProv)
                if ($itemChanged) { $anyChanged = $true }

                $itemRecords += [ordered]@{
                    Id                 = $item.id
                    Category           = $item.category
                    Kind               = 'appx'
                    Scope              = $item.scope
                    PackageName        = $item.packageName
                    StoreId            = $item.storeId
                    WinGetId           = $item.wingetId
                    Status             = if ($itemChanged) { 'Applied' } else { 'AlreadyCompliant' }
                    Changed            = $itemChanged
                    CurrentUserRemoved = $removedUser
                    ProvisionedRemoved = $removedProv
                    Before             = $before
                    After              = $after
                }
            }
        }

        $report = [ordered]@{
            SchemaVersion = 1
            Action        = 'Apply'
            Profile       = $Profile
            RunId         = $RunId
            Timestamp     = (Get-Date).ToString('o')
            OS            = $os
            AnyChanged    = $anyChanged
            SnapshotPath  = $snapPath
            Items         = $itemRecords
        }

        # Preserve original baseline snapshot on idempotent re-apply against the same RunId!
        if (-not $existingSnap) {
            $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $snapPath -Encoding UTF8
            $snapshotAction = 'Created'
        } else {
            $snapshotAction = 'PreservedExisting'
        }
        $report['SnapshotAction'] = $snapshotAction
        Save-OptionalJson $report $JsonOut

        if ($RestartExplorer -and $anyChanged) {
            Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
            if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) {
                Start-Process explorer.exe
            }
        }

        Write-Output "=== WinDebloat APPLY (RunId=$RunId, Snapshot=$snapshotAction) ==="
        foreach ($r in $itemRecords) {
            Write-Output ("  [{0,-7}] {1,-42} => {2}" -f $r.Category, $r.Id, $r.Status)
        }
        exit 0
    }

    'Rollback' {
        if (-not $RunId) {
            $latest = Get-ChildItem -LiteralPath $StateDir -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if (-not $latest) { throw "No runs found in $StateDir" }
            $RunId = $latest.Name
        }
        $snapPath = Join-Path (Join-Path $StateDir $RunId) 'snapshot.json'
        if (-not (Test-Path -LiteralPath $snapPath)) { throw "Snapshot not found: $snapPath" }

        $snap = Get-Content -Raw -Encoding UTF8 -LiteralPath $snapPath | ConvertFrom-Json
        $snapItems = @($snap.Items)
        if ($ItemIds -and $ItemIds.Count -gt 0) {
            $snapItems = @($snapItems | Where-Object { $ItemIds -contains $_.Id })
        }
        if ($Category -and $Category.Count -gt 0) {
            $snapItems = @($snapItems | Where-Object { $Category -contains $_.Category })
        }

        # Check elevation if any snapshot registry item touches HKLM
        $touchesHklm = $false
        foreach ($rec in $snapItems) {
            if ($rec.Kind -eq 'registry') {
                foreach ($op in @($rec.Operations)) { if ($op.Hive -eq 'HKLM') { $touchesHklm = $true } }
            }
        }
        if ($touchesHklm -and -not $os.IsElevated) {
            throw "Rollback of HKLM entries requires an elevated PowerShell session."
        }

        $rollbackRecords = @()
        $conflictCount = 0

        # Roll back in reverse order so shared parent policy keys created earlier are pruned cleanly once all children are gone.
        [array]::Reverse($snapItems)
        $orderedResults = @()

        foreach ($rec in $snapItems) {
            if ($rec.Kind -eq 'registry') {
                $opResults = @()
                $itemHasConflict = $false
                $itemRestored = $false

                $opsRev = @($rec.Operations)
                [array]::Reverse($opsRev)

                foreach ($op in $opsRev) {
                    if (-not $op.Changed) {
                        $opResults += [ordered]@{
                            FullPath = $op.FullPath
                            Status   = 'SkippedUnchanged'
                        }
                        continue
                    }

                    $live = Read-RegistryOperationState @{ hive = $op.Hive; subKey = $op.SubKey; valueName = $op.ValueName }
                    $matchesApplied = Test-RegValuesEqual $live.ValueExists $live.Kind $live.Value $true $op.AppliedKind $op.AppliedValue
                    $matchesOriginal = Test-RegValuesEqual $live.ValueExists $live.Kind $live.Value ([bool]$op.ValueExistedBefore) $op.OriginalKind $op.OriginalValue
                    $stopAt = if ($op.PSObject.Properties['ExistingAncestorSubKey']) { [string]$op.ExistingAncestorSubKey } else { '' }

                    if ($matchesOriginal -and (-not $matchesApplied)) {
                        $deletedKeys = @()
                        if (-not [bool]$op.KeyExistedBefore -and $live.KeyExists) {
                            $deletedKeys = @(Remove-RegistryValueAndPruneEmptyKeys $op.Hive $op.SubKey $op.ValueName $true $stopAt)
                        }
                        $opResults += [ordered]@{
                            FullPath        = $op.FullPath
                            Status          = 'AlreadyRestored'
                            DeletedEmptyKey = ($deletedKeys.Count -gt 0)
                            DeletedKeys     = $deletedKeys
                        }
                        continue
                    }

                    if (-not $matchesApplied) {
                        if (-not $Force) {
                            $itemHasConflict = $true
                            $conflictCount++
                            $opResults += [ordered]@{
                                FullPath      = $op.FullPath
                                Status        = 'Conflict'
                                ExpectedKind  = $op.AppliedKind
                                ExpectedValue = $op.AppliedValue
                                ActualExists  = $live.ValueExists
                                ActualKind    = $live.Kind
                                ActualValue   = $live.Value
                                Message       = 'Value was modified externally after Apply; refusing to overwrite without -Force.'
                            }
                            continue
                        }
                    }

                    $conflictOverridden = (-not $matchesApplied) -and [bool]$Force
                    $deletedKeys = @()
                    if ([bool]$op.ValueExistedBefore) {
                        Write-RegistryValue $op.Hive $op.SubKey $op.ValueName $op.OriginalKind $op.OriginalValue
                    } else {
                        $deletedKeys = @(Remove-RegistryValueAndPruneEmptyKeys $op.Hive $op.SubKey $op.ValueName (-not [bool]$op.KeyExistedBefore) $stopAt)
                    }
                    $after = Read-RegistryOperationState @{ hive = $op.Hive; subKey = $op.SubKey; valueName = $op.ValueName }
                    if (-not (Test-RegValuesEqual $after.ValueExists $after.Kind $after.Value ([bool]$op.ValueExistedBefore) $op.OriginalKind $op.OriginalValue)) {
                        throw "Rollback verification failed for $($op.FullPath)"
                    }
                    $itemRestored = $true
                    $opResults += [ordered]@{
                        FullPath           = $op.FullPath
                        Status             = if ($conflictOverridden) { 'RestoredForced' } else { 'Restored' }
                        ConflictOverridden = $conflictOverridden
                        RestoredExisted    = [bool]$op.ValueExistedBefore
                        RestoredKind       = $op.OriginalKind
                        RestoredValue      = $op.OriginalValue
                        DeletedEmptyKey    = ($deletedKeys.Count -gt 0)
                        DeletedKeys        = $deletedKeys
                    }
                }

                [array]::Reverse($opResults)
                $itemStatus = if ($itemHasConflict) { 'Conflict' } elseif ($itemRestored) { 'Restored' } else { 'AlreadyRestored' }
                $orderedResults += [ordered]@{
                    Id         = $rec.Id
                    Category   = $rec.Category
                    Kind       = 'registry'
                    Status     = $itemStatus
                    Operations = $opResults
                }
            } elseif ($rec.Kind -eq 'appx') {
                $live = Read-AppxItemState @{ packageName = $rec.PackageName } $rec.Before.CurrentUserFamilyName
                if (-not $rec.Changed) {
                    $orderedResults += [ordered]@{
                        Id       = $rec.Id
                        Category = $rec.Category
                        Kind     = 'appx'
                        Status   = 'SkippedUnchanged'
                    }
                } else {
                    $orderedResults += [ordered]@{
                        Id                       = $rec.Id
                        Category                 = $rec.Category
                        Kind                     = 'appx'
                        PackageName              = $rec.PackageName
                        Status                   = 'ReinstallRequired'
                        RollbackMethod           = 'ReinstallRequired'
                        CurrentUserRemoved       = [bool]$rec.CurrentUserRemoved
                        ProvisionedRemoved       = [bool]$rec.ProvisionedRemoved
                        CurrentUserInstalledNow  = $live.CurrentUserInstalled
                        ProvisionedInstalledNow  = $live.ProvisionedInstalled
                        StagedForOfflineRegister = $live.StagedForAllUsers
                        StoreId                  = $rec.StoreId
                        WinGetId                 = $rec.WinGetId
                        ReinstallCommand         = if ($rec.WinGetId) { "winget install --id $($rec.WinGetId) --source msstore --accept-package-agreements --accept-source-agreements" } else { $null }
                        AppDataPath              = $live.AppDataPath
                        AppDataExistedBefore     = [bool]$rec.Before.AppDataExists
                        AppDataExistsNow         = [bool]$live.AppDataExists
                        Note                     = 'Removed Appx/provisioned package requires explicit reinstall from Store/WinGet; local AppData state is reported separately.'
                    }
                }
            }
        }

        [array]::Reverse($orderedResults)
        $rollbackRecords = $orderedResults

        $report = [ordered]@{
            Action        = 'Rollback'
            RunId         = $RunId
            Force         = [bool]$Force
            Timestamp     = (Get-Date).ToString('o')
            OS            = $os
            ConflictCount = $conflictCount
            Items         = $rollbackRecords
        }
        Save-OptionalJson $report $JsonOut

        if ($RestartExplorer -and ($rollbackRecords | Where-Object { $_.Status -in @('Restored', 'RestoredForced') })) {
            Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
            if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) {
                Start-Process explorer.exe
            }
        }

        Write-Output "=== WinDebloat ROLLBACK (RunId=$RunId, Force=$Force, Conflicts=$conflictCount) ==="
        foreach ($r in $rollbackRecords) {
            Write-Output ("  [{0,-7}] {1,-42} => {2}" -f $r.Category, $r.Id, $r.Status)
            if ($r.Kind -eq 'registry') {
                foreach ($o in $r.Operations) {
                    if ($o.Status -eq 'Conflict') {
                        Write-Output ("    CONFLICT {0}: expected {1}={2}, actual exists={3} {4}={5}" -f $o.FullPath, $o.ExpectedKind, $o.ExpectedValue, $o.ActualExists, $o.ActualKind, $o.ActualValue)
                    }
                }
            } elseif ($r.Kind -eq 'appx' -and $r.Status -eq 'ReinstallRequired') {
                Write-Output ("    Reinstall: {0} | AppDataBefore={1} AppDataNow={2}" -f $r.ReinstallCommand, $r.AppDataExistedBefore, $r.AppDataExistsNow)
            }
        }

        if ($conflictCount -gt 0) { exit 2 }
        exit 0
    }
}
