#Requires -Version 5.1
# Run as the elevated interactive guest user. EnginePID identifies the host, which may
# be shared. Private bytes belong to that process, never to an individual task.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Elevation required.' }
if (-not (Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue)) { throw 'qemu-ga not running (VM guard).' }

$os = Get-CimInstance -ClassName Win32_OperatingSystem
$bootAgeSec = [math]::Round(((Get-Date).ToUniversalTime() - $os.LastBootUpTime.ToUniversalTime()).TotalSeconds, 1)
$wlan = Get-Service -Name 'WlanSvc' -ErrorAction SilentlyContinue
$wlanState = if ($wlan) { [string]$wlan.Status } else { $null }
$wlanStartType = if ($wlan) { [string]$wlan.StartType } else { $null }
$cds = Get-ScheduledTask -TaskPath '\Microsoft\Windows\WlanSvc\' -TaskName 'CDSSync' -ErrorAction SilentlyContinue | Select-Object -First 1
$cdsState = if ($cds) { [string]$cds.State } else { $null }
$cdsInfo = if ($cds) { $cds | Get-ScheduledTaskInfo -ErrorAction SilentlyContinue } else { $null }
$cdsLastResult = if ($cdsInfo) { $cdsInfo.LastTaskResult } else { $null }

$sched = New-Object -ComObject 'Schedule.Service'
$sched.Connect()
$byPid = @{}
foreach ($rt in @($sched.GetRunningTasks(1))) {
    if ($null -eq $rt) { continue }
    $enginePid = [int]$rt.EnginePID
    $leaf = ([string]$rt.Name).Split('\')[-1]
    if (-not $byPid.ContainsKey($enginePid)) { $byPid[$enginePid] = New-Object System.Collections.Generic.List[string] }
    $byPid[$enginePid].Add($leaf)
}

$targetMods = @('WiFiCloudStore.dll', 'wininet.dll', 'PlaySndSrv.dll')
$hostItems = @(foreach ($procId in @($byPid.Keys | Sort-Object)) {
    $proc = if ($procId -gt 0) { Get-Process -Id $procId -ErrorAction SilentlyContinue } else { $null }
    $imageName = $null; $startedUtc = $null; $privateBytes = $null; $cpuSec = $null; $matchedMods = $null
    if ($proc) {
        try { $imageName = $proc.ProcessName } catch {}
        try { if ($proc.MainModule.ModuleName) { $imageName = $proc.MainModule.ModuleName } } catch {}
        try { $startedUtc = $proc.StartTime.ToUniversalTime().ToString('o') } catch {}
        try { $privateBytes = [int64]$proc.PrivateMemorySize64 } catch {}
        try { $cpuSec = [math]::Round($proc.TotalProcessorTime.TotalSeconds, 3) } catch {}
        try {
            $modList = $proc.Modules
            if ($null -ne $modList) {
                $matchedMods = @($modList | ForEach-Object { $_.ModuleName } | Where-Object { $targetMods -contains $_ } | Sort-Object -Unique)
            }
        } catch { $matchedMods = $null }
    }
    $taskNames = @($byPid[$procId] | Sort-Object)
    [pscustomobject]@{
        PID          = $procId
        ImageName    = $imageName
        StartedUtc   = $startedUtc
        PrivateBytes = $privateBytes
        CpuSeconds   = $cpuSec
        TaskCount    = $taskNames.Count
        TaskNames    = $taskNames
        Modules      = $matchedMods
    }
})

[pscustomobject]@{
    BootAgeSeconds    = $bootAgeSec
    WlanSvcState      = $wlanState
    WlanSvcStartType  = $wlanStartType
    CDSSyncState      = $cdsState
    CDSSyncLastResult = $cdsLastResult
    Hosts             = $hostItems
}
