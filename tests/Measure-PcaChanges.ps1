#Requires -Version 5.1
#Requires -RunAsAdministrator
# Read-only guest probe. Enable Process Creation, Other Object Access Events and
# Task Scheduler operational history before boot. Caller attribution requires event data.
$ErrorActionPreference = "Stop"
$qgaSvc = Get-Service -Name 'qemu-ga' -ErrorAction SilentlyContinue
if ((-not $qgaSvc -or $qgaSvc.Status -ne 'Running') -and -not (Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue)) {
    throw 'Read-only probe requires an active qemu-ga guest.'
}
function Get-PcaEvents([hashtable]$Filter) {
    $Filter.StartTime = $bootUtc.ToLocalTime()
    try { @(Get-WinEvent -FilterHashtable $Filter -Oldest -ErrorAction Stop) }
    catch { if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { Write-Error -ErrorRecord $_ }; @() }
}
function Get-PcaEventData($Rec) {
    $map = @{}
    foreach ($node in @(([xml]$Rec.ToXml()).Event.EventData.Data)) {
        if ($node -is [System.Xml.XmlElement] -and ($attr = $node.GetAttribute('Name')) -and $attr -notin 'CommandLine','TaskContent','TaskContentNew') { $map[$attr] = $node.InnerText }
    }
    $map
}
function ConvertTo-PcaProcessId([string]$Raw) {
    if ([string]::IsNullOrWhiteSpace($Raw)) { return $null }
    $txt = $Raw.Trim(); $num = [int64]0; $style = [System.Globalization.NumberStyles]::None
    if ($txt.StartsWith('0x', [System.StringComparison]::OrdinalIgnoreCase)) { $txt = $txt.Substring(2); $style = [System.Globalization.NumberStyles]::HexNumber }
    if ([int64]::TryParse($txt, $style, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$num) -and $num -ge 0) { return $num }
    $null
}
$taskPath = '\Microsoft\Windows\Application Experience\'; $taskName = 'PcaPatchDbTask'; $taskFull = $taskPath + $taskName
$watchLeafs = @('OneDriveSetup.exe', 'FileSyncConfig.exe', 'OneDrive.exe', 'Jettison.exe')
$bootUtc = (Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime.ToUniversalTime()
$pcaStart = Get-ItemPropertyValue -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\PcaSvc' -Name 'Start' -ErrorAction SilentlyContinue
$pcaSvc = $null; $liveSvcsByPid = @{}; $liveStartByPid = @{}
foreach ($svc in @(Get-CimInstance -ClassName Win32_Service -ErrorAction SilentlyContinue)) {
    if ($svc.Name -eq 'PcaSvc') { $pcaSvc = $svc }
    if ($svc.ProcessId -gt 0) {
        $svcPid = [int64]$svc.ProcessId
        if (-not $liveSvcsByPid.ContainsKey($svcPid)) { $liveSvcsByPid[$svcPid] = [System.Collections.Generic.List[string]]::new() }
        $liveSvcsByPid[$svcPid].Add($svc.Name)
    }
}
foreach ($proc in @(Get-CimInstance -ClassName Win32_Process -Property ProcessId,CreationDate -ErrorAction SilentlyContinue)) {
    if ($proc.ProcessId -gt 0 -and $proc.CreationDate) { $liveStartByPid[[int64]$proc.ProcessId] = $proc.CreationDate.ToUniversalTime() }
}
$pcaTask = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskPath -eq $taskPath -and $_.TaskName -eq $taskName } | Select-Object -First 1
$tsLogName = 'Microsoft-Windows-TaskScheduler/Operational'
$tsLogEnabled = $false; $tsLogOk = $false
try { $tsLogEnabled = [bool](Get-WinEvent -ListLog $tsLogName -ErrorAction Stop).IsEnabled; $tsLogOk = $true }
catch { Write-Error -ErrorRecord $_ }
$timeline = [System.Collections.Generic.List[object]]::new()
foreach ($rec in (Get-PcaEvents @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7040 })) {
    if (-not $rec.TimeCreated) { continue }
    $d = Get-PcaEventData $rec
    if ($d['param4'] -ne 'PcaSvc') { continue }
    $utc = $rec.TimeCreated.ToUniversalTime()
    $timeline.Add([pscustomobject]@{
        BootOffsetMs = [int64][math]::Round(($utc - $bootUtc).TotalMilliseconds); TimeUtc = $utc.ToString('o')
        Log = 'System'; EventId = 7040; RecordId = [int64]$rec.RecordId
        Service = $d['param4']; OldStart = $d['param2']; NewStart = $d['param3']
    })
}
if ($tsLogOk) {
    foreach ($rec in (Get-PcaEvents @{ LogName = $tsLogName; Id = @(106, 140, 142) })) {
        if (-not $rec.TimeCreated) { continue }
        $d = Get-PcaEventData $rec
        if ($d['TaskName'] -ne $taskFull) { continue }
        $utc = $rec.TimeCreated.ToUniversalTime()
        $timeline.Add([pscustomobject]@{
            BootOffsetMs = [int64][math]::Round(($utc - $bootUtc).TotalMilliseconds); TimeUtc = $utc.ToString('o')
            Log = 'TaskScheduler/Operational'; EventId = [int]$rec.Id; RecordId = [int64]$rec.RecordId
            TaskName = $d['TaskName']
        })
    }
}
$sec4688Count = 0; $last4688ByPid = @{}
foreach ($rec in @(Get-PcaEvents @{ LogName = 'Security'; Id = @(4688, 4698, 4699, 4700, 4701, 4702) } | Sort-Object RecordId)) {
    if ($rec.Id -eq 4688) { $sec4688Count++ }
    if (-not $rec.TimeCreated) { continue }
    $d = Get-PcaEventData $rec; $utc = $rec.TimeCreated.ToUniversalTime()
    $off = [int64][math]::Round(($utc - $bootUtc).TotalMilliseconds)
    if ($rec.Id -eq 4688) {
        $newPid = ConvertTo-PcaProcessId $d['NewProcessId']; $parPid = ConvertTo-PcaProcessId $d['ProcessId']
        $leaf = if ($d['NewProcessName']) { ($d['NewProcessName'].TrimEnd('\', '/') -split '[\\/]')[-1] } else { $null }
        $parLeaf = if ($d['ParentProcessName']) { ($d['ParentProcessName'].TrimEnd('\', '/') -split '[\\/]')[-1] } else { $null }
        if ($null -ne $newPid) { $last4688ByPid[$newPid] = [pscustomobject]@{ Process = $leaf; TimeUtc = $utc } }
        if ($leaf -in $watchLeafs) {
            $timeline.Add([pscustomobject]@{
                BootOffsetMs = $off; TimeUtc = $utc.ToString('o'); Log = 'Security'; EventId = 4688; RecordId = [int64]$rec.RecordId
                Process = $leaf; ProcessId = $newPid; ParentProcess = $parLeaf; ParentProcessId = $parPid
            })
        }
    } elseif ($d['TaskName'] -eq $taskFull) {
        $cliPid = ConvertTo-PcaProcessId $d['ClientProcessId']
        $src = if ($null -ne $cliPid -and $last4688ByPid.ContainsKey($cliPid)) { $last4688ByPid[$cliPid] } else { $null }
        $svcs = if ($src -and $liveStartByPid.ContainsKey($cliPid) -and $liveSvcsByPid.ContainsKey($cliPid) -and [math]::Abs(($liveStartByPid[$cliPid] - $src.TimeUtc).TotalSeconds) -le 1) {
            @($liveSvcsByPid[$cliPid] | Sort-Object)
        } else { @() }
        $timeline.Add([pscustomobject]@{
            BootOffsetMs = $off; TimeUtc = $utc.ToString('o'); Log = 'Security'; EventId = [int]$rec.Id; RecordId = [int64]$rec.RecordId
            TaskName = $d['TaskName']; ClientProcessId = $cliPid; ClientProcess = if ($src) { $src.Process } else { $null }
            ClientCreatedUtc = if ($src) { $src.TimeUtc.ToString('o') } else { $null }; ParentProcessId = ConvertTo-PcaProcessId $d['ParentProcessId']; LiveServices = @($svcs | Where-Object { $_ })
        })
    }
}
[pscustomobject]@{
    BootUtc = $bootUtc.ToString('o')
    PcaSvc = [pscustomobject]@{ Start = $pcaStart; State = if ($pcaSvc) { $pcaSvc.State } else { $null }; PID = if ($pcaSvc) { [int]$pcaSvc.ProcessId } else { $null } }
    PcaPatchDbTaskState = if ($pcaTask) { $pcaTask.State.ToString() } else { 'Missing' }
    TaskSchedulerLogEnabled = $tsLogEnabled; Security4688Count = $sec4688Count
    Timeline = @($timeline | Sort-Object BootOffsetMs, TimeUtc, RecordId)
}
