#Requires -Version 5.1
#Requires -RunAsAdministrator
# Run as the interactive administrator in a disposable guest. Keep the result local.
# Startup enumerates registrations, including disabled ones. Inspect Security4688 for launches.
# TaskRuns needs Task Scheduler operational history. Enable successful process creation auditing before reboot.
if (-not (Get-Process -Name qemu-ga -ErrorAction SilentlyContinue)) { throw "Expected a running QEMU guest agent." }
$ProgressPreference = 'SilentlyContinue'
$errors = [ordered]@{}

$bootTime = $null
$bootAgeSec = $null
try {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
    $bootTime = $os.LastBootUpTime
    $bootAgeSec = [int][math]::Round(((Get-Date) - $bootTime).TotalSeconds)
} catch {
    $errors['BootTime'] = $_.Exception.Message
}

$processes = @()
try {
    $processes = @(Get-Process -ErrorAction Stop |
        Sort-Object -Property ProcessName, Id |
        ForEach-Object {
            [pscustomobject][ordered]@{
                Name      = $_.ProcessName
                PID       = [int]$_.Id
                PrivateMB = [math]::Round(($_.PrivateMemorySize64 / 1MB), 2)
                CPU       = if ($null -ne $_.CPU) { [math]::Round([double]$_.CPU, 2) } else { $null }
            }
        })
} catch {
    $errors['Processes'] = $_.Exception.Message
}

$services = @()
try {
    $services = @(Get-CimInstance -ClassName Win32_Service -ErrorAction Stop |
        Sort-Object -Property Name |
        ForEach-Object {
            [pscustomobject][ordered]@{
                Name      = $_.Name
                State     = $_.State
                StartMode = $_.StartMode
                PID       = [int]$_.ProcessId
            }
        })
} catch {
    $errors['Services'] = $_.Exception.Message
}

$tasks = @()
try {
    $tasks = @(Get-ScheduledTask -ErrorAction Stop |
        ForEach-Object {
            [pscustomobject][ordered]@{
                Name  = "$($_.TaskPath)$($_.TaskName)"
                State = $_.State.ToString()
            }
        } |
        Sort-Object -Property Name)
} catch {
    $errors['Tasks'] = $_.Exception.Message
}

$apps = @()
try {
    $apps = @(Get-AppxPackage -AllUsers -ErrorAction Stop |
        Group-Object -Property Name |
        Sort-Object -Property Name |
        ForEach-Object {
            $first = $_.Group[0]
            [pscustomobject][ordered]@{
                Name         = $first.Name
                NonRemovable = [bool]$first.NonRemovable
                IsFramework  = [bool]$first.IsFramework
            }
        })
} catch {
    $errors['Apps'] = $_.Exception.Message
}

$provisioned = @()
try {
    $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop |
        ForEach-Object { $_.DisplayName } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Sort-Object -Unique)
} catch {
    $errors['Provisioned'] = $_.Exception.Message
}

$regViews = @(
    @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Registry64 },
    @{ Hive = [Microsoft.Win32.RegistryHive]::LocalMachine; View = [Microsoft.Win32.RegistryView]::Registry32 },
    @{ Hive = [Microsoft.Win32.RegistryHive]::CurrentUser;  View = [Microsoft.Win32.RegistryView]::Default }
)

$programs = @()
try {
    $progSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($spec in $regViews) {
        $baseKey = $null
        $rootKey = $null
        try {
            $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey($spec.Hive, $spec.View)
            $rootKey = $baseKey.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall')
            if ($null -ne $rootKey) {
                foreach ($subName in $rootKey.GetSubKeyNames()) {
                    $itemKey = $null
                    try {
                        $itemKey = $rootKey.OpenSubKey($subName)
                        if ($null -ne $itemKey) {
                            $dn = $itemKey.GetValue('DisplayName')
                            if ($dn -is [string] -and -not [string]::IsNullOrWhiteSpace($dn)) {
                                [void]$progSet.Add($dn.Trim())
                            }
                        }
                    } catch [System.Security.SecurityException] {
                        $errors["ProgramsAccess"] = "At least one uninstall entry was inaccessible."
                    } finally {
                        if ($null -ne $itemKey) { $itemKey.Dispose() }
                    }
                }
            }
        } finally {
            if ($null -ne $rootKey) { $rootKey.Dispose() }
            if ($null -ne $baseKey) { $baseKey.Dispose() }
        }
    }
    $programs = @($progSet | Sort-Object)
} catch {
    $errors['Programs'] = $_.Exception.Message
}

$features = @()
try {
    $features = @(Get-WindowsOptionalFeature -Online -ErrorAction Stop |
        Where-Object { $_.State.ToString() -eq 'Enabled' } |
        ForEach-Object { $_.FeatureName } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Sort-Object -Unique)
} catch {
    $errors['Features'] = $_.Exception.Message
}

$capabilities = @()
try {
    $capabilities = @(Get-WindowsCapability -Online -ErrorAction Stop |
        Where-Object { $_.State.ToString() -eq 'Installed' } |
        ForEach-Object { $_.Name } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Sort-Object -Unique)
} catch {
    $errors['Capabilities'] = $_.Exception.Message
}

$startup = @()
try {
    $startupSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $runPaths = @(
        'SOFTWARE\Microsoft\Windows\CurrentVersion\Run',
        'SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce'
    )
    foreach ($spec in $regViews) {
        $baseKey = $null
        try {
            $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey($spec.Hive, $spec.View)
            foreach ($runPath in $runPaths) {
                $runKey = $null
                try {
                    $runKey = $baseKey.OpenSubKey($runPath)
                    if ($null -ne $runKey) {
                        foreach ($valName in $runKey.GetValueNames()) {
                            if (-not [string]::IsNullOrWhiteSpace($valName)) {
                                [void]$startupSet.Add($valName.Trim())
                            }
                        }
                    }
                } finally {
                    if ($null -ne $runKey) { $runKey.Dispose() }
                }
            }
        } finally {
            if ($null -ne $baseKey) { $baseKey.Dispose() }
        }
    }
    foreach ($folderKind in @('Startup', 'CommonStartup')) {
        $folderPath = [Environment]::GetFolderPath($folderKind)
        if (-not [string]::IsNullOrWhiteSpace($folderPath) -and (Test-Path -LiteralPath $folderPath)) {
            foreach ($entry in (Get-ChildItem -LiteralPath $folderPath -File -ErrorAction SilentlyContinue)) {
                if ($entry.Name -ne 'desktop.ini') {
                    [void]$startupSet.Add($entry.Name)
                }
            }
        }
    }
    $startup = @($startupSet | Sort-Object)
} catch {
    $errors['Startup'] = $_.Exception.Message
}

$taskRuns = @()
try {
    $taskRunSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $taskFilter = @{
        LogName = 'Microsoft-Windows-TaskScheduler/Operational'
        Id      = 100
    }
    if ($null -ne $bootTime) { $taskFilter['StartTime'] = $bootTime }
    foreach ($ev in (Get-WinEvent -FilterHashtable $taskFilter -ErrorAction Stop)) {
        if ($null -ne $ev.Properties -and $ev.Properties.Count -gt 0) {
            $taskName = [string]$ev.Properties[0].Value
            if (-not [string]::IsNullOrWhiteSpace($taskName)) {
                [void]$taskRunSet.Add($taskName.Trim())
            }
        }
    }
    $taskRuns = @($taskRunSet | Sort-Object)
} catch {
    if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') {
        $errors['TaskRuns'] = $_.Exception.Message
    }
}

$security4688 = @()
try {
    $secCounts = New-Object 'System.Collections.Hashtable' ([System.StringComparer]::OrdinalIgnoreCase)
    $secFilter = @{
        LogName = 'Security'
        Id      = 4688
    }
    if ($null -ne $bootTime) { $secFilter['StartTime'] = $bootTime }
    foreach ($ev in (Get-WinEvent -FilterHashtable $secFilter -ErrorAction Stop)) {
        if ($null -ne $ev.Properties -and $ev.Properties.Count -gt 5) {
            $imgPath = [string]$ev.Properties[5].Value
            if (-not [string]::IsNullOrWhiteSpace($imgPath)) {
                $leaf = ($imgPath.Trim() -split '[\\/]')[-1]
                if (-not [string]::IsNullOrWhiteSpace($leaf)) {
                    if ($secCounts.ContainsKey($leaf)) {
                        $secCounts[$leaf] = $secCounts[$leaf] + 1
                    } else {
                        $secCounts[$leaf] = 1
                    }
                }
            }
        }
    }
    $security4688 = @($secCounts.Keys | Sort-Object | ForEach-Object {
        [pscustomobject][ordered]@{
            Name  = $_
            Count = [int]$secCounts[$_]
        }
    })
} catch {
    if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') {
        $errors['Security4688'] = $_.Exception.Message
    }
}

[pscustomobject][ordered]@{
    CapturedUtc   = [DateTime]::UtcNow.ToString("o")
    BootAgeSec    = $bootAgeSec
    Processes     = $processes
    Services      = $services
    Tasks         = $tasks
    Apps          = $apps
    Provisioned   = $provisioned
    Programs      = $programs
    Features      = $features
    Capabilities  = $capabilities
    Startup       = $startup
    TaskRuns      = $taskRuns
    Security4688  = $security4688
    Errors        = $errors
}
