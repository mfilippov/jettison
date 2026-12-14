#Requires -Version 5.1
#Requires -RunAsAdministrator
# Read-only. Enable successful process creation/termination auditing and the Task Scheduler operational log before guest boot.
# A missing exit with StillRunning=false is inconclusive, including when a PID has been reused.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable['PSEdition'] -ne 'Desktop' -or $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { throw 'Requires Windows PowerShell 5.1.' }
$qgaSvc = Get-Service -Name 'QEMU-GA' -ErrorAction SilentlyContinue
if (($null -eq $qgaSvc -or $qgaSvc.Status -ne 'Running') -and $null -eq (Get-Process -Name 'qemu-ga' -ErrorAction SilentlyContinue)) { throw 'Requires running qemu-ga.' }

function ConvertTo-IntId([string]$val) {
    if ([string]::IsNullOrWhiteSpace($val)) { return $null }
    $s = $val.Trim()
    if ($s -match '^0[xX]([0-9a-fA-F]+)$') { return [convert]::ToInt32($Matches[1], 16) }
    $n = 0; if ([int]::TryParse($s, [ref]$n)) { return $n }
    return $null
}
function Get-ImageLeaf([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $null }
    $i = $path.LastIndexOf('\'); if ($i -ge 0) { return $path.Substring($i + 1) } else { return $path }
}
function Get-StartupEventData([System.Diagnostics.Eventing.Reader.EventRecord]$ev) {
    $map = @{}; $doc = [xml]$ev.ToXml()
    $nodes = $doc.SelectNodes("/*/*[local-name()='EventData']/*[local-name()='Data']")
    if ($null -ne $nodes) { foreach ($node in $nodes) { $k = $node.GetAttribute('Name'); if ($k -and $k -ne 'CommandLine') { $map[$k] = $node.InnerText } } }
    return $map
}
function Get-StartupLogEvents([hashtable]$filter) {
    try { return ,@(Get-WinEvent -FilterHashtable $filter -Oldest -ErrorAction Stop) }
    catch { if ($_.FullyQualifiedErrorId -match 'NoMatchingEventsFound') { return ,@() }; throw }
}

$boot = (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime
$targets = @{ 'MicrosoftEdgeUpdate.exe' = $true; 'mobsync.exe' = $true; 'SoftLandingTask.exe' = $true; 'upfc.exe' = $true }
$secEvents = Get-StartupLogEvents @{ LogName = 'Security'; Id = 4688, 4689; StartTime = $boot }
$total4688 = 0; $total4689 = 0; $explorerStarts = 0
$createsByPid = @{}; $exitsByPid = @{}; $targetCreates = [System.Collections.Generic.List[object]]::new()
foreach ($ev in $secEvents) {
    $d = Get-StartupEventData $ev; $recId = [int64]$ev.RecordId
    if ($ev.Id -eq 4688) {
        $total4688++; $procId = ConvertTo-IntId $d['NewProcessId']
        if ($null -ne $procId) {
            if (-not $createsByPid.ContainsKey($procId)) { $createsByPid[$procId] = [System.Collections.Generic.List[object]]::new() }
            $createsByPid[$procId].Add([pscustomobject]@{ Time = $ev.TimeCreated; RecId = $recId })
        }
        $leaf = Get-ImageLeaf $d['NewProcessName']
        if ($leaf -ieq 'explorer.exe') { $explorerStarts++ }
        if ($leaf -and $targets.ContainsKey($leaf)) {
            $targetCreates.Add([pscustomobject]@{ Image = $leaf; ProcId = $procId; ParentProcId = ConvertTo-IntId $d['ProcessId']; ParentImage = Get-ImageLeaf $d['ParentProcessName']; Time = $ev.TimeCreated; RecId = $recId })
        }
    } elseif ($ev.Id -eq 4689) {
        $total4689++; $leaf = Get-ImageLeaf $d['ProcessName']; $procId = ConvertTo-IntId $d['ProcessId']
        if ($null -ne $procId -and $leaf -and $targets.ContainsKey($leaf)) {
            if (-not $exitsByPid.ContainsKey($procId)) { $exitsByPid[$procId] = [System.Collections.Generic.List[object]]::new() }
            $exitsByPid[$procId].Add([pscustomobject]@{ Image = $leaf; Time = $ev.TimeCreated; RecId = $recId })
        }
    }
}

$liveByPid = @{}
foreach ($lp in @(Get-Process -Name 'MicrosoftEdgeUpdate','mobsync','SoftLandingTask','upfc' -ErrorAction SilentlyContinue)) {
    if ($null -ne $lp) { try { $liveByPid[[int]$lp.Id] = [pscustomobject]@{ Image = "$($lp.ProcessName).exe"; StartTime = $lp.StartTime; PrivateBytes = [int64]$lp.PrivateMemorySize64 } } catch {} }
}
$procResults = [System.Collections.Generic.List[object]]::new()
foreach ($c in $targetCreates) {
    $nextCreate = $null
    if ($null -ne $c.ProcId -and $createsByPid.ContainsKey($c.ProcId)) {
        foreach ($cr in $createsByPid[$c.ProcId]) { if ($cr.RecId -gt $c.RecId) { $nextCreate = $cr; break } }
    }
    $durMs = $null
    if ($null -ne $c.ProcId -and $exitsByPid.ContainsKey($c.ProcId)) {
        foreach ($ex in $exitsByPid[$c.ProcId]) {
            if ($ex.RecId -gt $c.RecId -and $ex.Time -ge $c.Time -and $ex.Image -ieq $c.Image -and ($null -eq $nextCreate -or ($ex.RecId -lt $nextCreate.RecId -and $ex.Time -lt $nextCreate.Time))) {
                $durMs = [int64][math]::Round(($ex.Time - $c.Time).TotalMilliseconds); break
            }
        }
    }
    $stillRunning = $false; $privBytes = $null
    if ($null -eq $durMs -and $null -eq $nextCreate -and $null -ne $c.ProcId -and $liveByPid.ContainsKey($c.ProcId)) {
        $lp = $liveByPid[$c.ProcId]
        if ($lp.Image -ieq $c.Image -and [math]::Abs(($lp.StartTime - $c.Time).TotalMilliseconds) -le 1000) { $stillRunning = $true; $privBytes = $lp.PrivateBytes }
    }
    $procResults.Add([pscustomobject][ordered]@{ Image = $c.Image; Pid = $c.ProcId; ParentPid = $c.ParentProcId; ParentImage = $c.ParentImage; StartOffsetMs = [int64][math]::Round(($c.Time - $boot).TotalMilliseconds); DurationMs = $durMs; StillRunning = $stillRunning; PrivateBytes = $privBytes })
}

$taskEvents = [System.Collections.Generic.List[object]]::new()
foreach ($ev in (Get-StartupLogEvents @{ LogName = 'Microsoft-Windows-TaskScheduler/Operational'; Id = 100,102,107,110,118,119,129,200,201; StartTime = $boot })) {
    $d = Get-StartupEventData $ev
    $tn = if ($d.ContainsKey('TaskName') -and $d['TaskName']) { $d['TaskName'].TrimStart('\') } else { $null }
    if (-not $tn -or $tn -notlike 'MicrosoftEdgeUpdateTaskMachine*') { continue }
    $instId = if ($d.ContainsKey('InstanceId')) { $d['InstanceId'] } elseif ($d.ContainsKey('TaskInstanceId')) { $d['TaskInstanceId'] } else { $null }
    $taskEvents.Add([pscustomobject][ordered]@{ OffsetMs = [int64][math]::Round(($ev.TimeCreated - $boot).TotalMilliseconds); TaskName = $tn; InstanceId = $instId; EventId = [int]$ev.Id; ProcessID = ConvertTo-IntId $d['ProcessID']; EnginePID = ConvertTo-IntId $d['EnginePID'] })
}
$svcMap = @{}
foreach ($s in @(Get-CimInstance -ClassName Win32_Service -Filter "Name='EdgeUpdate' OR Name='edgeupdatem'")) { if ($null -ne $s) { $svcMap[$s.Name] = $s } }
$services = @(foreach ($sn in 'EdgeUpdate', 'edgeupdatem') {
    $s = $svcMap[$sn]
    [pscustomobject][ordered]@{ Name = $sn; StartMode = if ($null -ne $s) { [string]$s.StartMode } else { $null }; State = if ($null -ne $s) { [string]$s.State } else { 'NotFound' }; ProcessId = if ($null -ne $s) { [int]$s.ProcessId } else { $null } }
})
$tasks = [System.Collections.Generic.List[object]]::new()
foreach ($t in @(Get-ScheduledTask -TaskName 'MicrosoftEdgeUpdateTaskMachine*' -ErrorAction SilentlyContinue)) {
    if ($null -eq $t) { continue }
    $ti = Get-ScheduledTaskInfo -TaskName $t.TaskName -TaskPath $t.TaskPath -ErrorAction SilentlyContinue
    $tasks.Add([pscustomobject][ordered]@{ TaskName = [string]$t.TaskName; State = [string]$t.State; LastTaskResult = if ($null -ne $ti) { [uint32]$ti.LastTaskResult } else { $null } })
}
[pscustomobject][ordered]@{
    BootTime = $boot.ToString("o"); ElapsedBootMs = [int64][math]::Round(((Get-Date) - $boot).TotalMilliseconds)
    Total4688 = $total4688; Total4689 = $total4689; ExplorerStarts = $explorerStarts
    Processes = $procResults.ToArray(); TaskEvents = $taskEvents.ToArray(); Services = $services; Tasks = $tasks.ToArray()
}
