# Automated VM Benchmark: Clean Windows 11 ARM64 (Baseline) vs Jettison Debloat.
#
# Methodology (apples-to-apples on frozen .vm\base\):
#   1. Creates two fresh disposable overlays from identical .vm\base\ (base.qcow2 + vars.fd + NVChip):
#        - "<RunName>-base"     : unmodified Windows 11 Pro ARM64 baseline
#        - "<RunName>-jettison" : Jettison.exe --apply --profile <Profile> applied
#   2. Warmup / Setup boot (NOT measured):
#        - Baseline : boots once, settles 20s (so post-OOBE first-boot tasks finish), shuts down cleanly.
#        - Jettison : boots once, uploads & runs Jettison.exe --apply --profile <Profile>, verifies 100%
#                     compliance, removes the temporary C:\Tools\Jettison.exe copy (keeping real snapshot
#                     in C:\ProgramData\Jettison\runs\), settles 20s, shuts down cleanly.
#   3. Measured cold boots (default 2 iterations per arm):
#        - Cold power-on via OverlayVm.ps1 -Action Start (records HostStartToDesktopSec & OS-internal
#          ExplorerStartAfterBootSec).
#        - Waits SettleSeconds (default 30s) after desktop ready.
#        - Samples RAM (In-Use & Committed), Process/Thread/Handle counts, Running Services, Idle CPU %
#          (10s counter window), Disk Used/Free (C:), Appx counts (CurrentUser & Provisioned), Top-10
#          processes by Working Set, and Secure Boot / TPM integrity.
#        - Clean shutdown (OverlayVm.ps1 -Action Stop) between iterations.
#   4. Writes structured JSON (benchmark.json) + Markdown report (benchmark.md) and tears down all
#      overlays in finally (verifying Leftover processes: 0).
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Invoke-DebloatBenchmark.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Invoke-DebloatBenchmark.ps1 -Profile recommended -Iterations 2
param(
    [string]$Profile = 'recommended',
    [string]$RunName = 'bench-recommended',
    [int]$Iterations = 2,
    [int]$SettleSeconds = 30,
    [string]$OutDir,
    [int]$TpmPort = 2441,
    [int]$QgaPort = 4564,
    [int]$QmpPort = 4565,
    [switch]$KeepOverlays,
    [string]$RenderReportFromJson
)
$ErrorActionPreference = 'Stop'

if ($Iterations -lt 1 -or $Iterations -gt 5) {
    throw "Iterations must be between 1 and 5 (got $Iterations)."
}

$root    = (Resolve-Path "$PSScriptRoot\..").Path
$exeHost = "$root\dist\win-arm64\Jettison.exe"
$overlay = "$root\.vm\OverlayVm.ps1"
$invoker = "$root\.vm\Invoke-VmGuest.ps1"
if (-not (Test-Path $exeHost)) { throw "Published binary not found: $exeHost. Run .\build-app.ps1 first." }
if (-not $OutDir) { $OutDir = "$root\tests\out\$RunName" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$baseRunName     = "$RunName-base"
$jettisonRunName = "$RunName-jettison"
$activeRuns      = New-Object System.Collections.Generic.List[string]

function Invoke-GuestPs([string]$code, [switch]$AsTester, [int]$TimeoutSec = 180, [switch]$AllowNonZero) {
    $tmp = Join-Path $OutDir ('_cmd_' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.ps1')
    Set-Content -Path $tmp -Value $code -Encoding UTF8
    try {
        $args = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $invoker, '-QgaPort', $QgaPort, '-QmpPort', $QmpPort, '-CommandFile', $tmp, '-TimeoutSec', $TimeoutSec)
        if ($AsTester) { $args += @('-AsUser', 'tester') }
        $out = & powershell @args
        $rc = $LASTEXITCODE
        if (-not $AllowNonZero -and $rc -ne 0) {
            throw "Guest command failed (exit $rc):`n$($out -join "`n")"
        }
        return [pscustomobject]@{ ExitCode = $rc; Output = ($out -join "`n") }
    } finally {
        Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }
}

function Run-GuestExe([string]$exeArgs, [int]$TimeoutSec = 420) {
    $escapedArgs = $exeArgs.Replace("'", "''")
    $code = @"
`$psi = New-Object System.Diagnostics.ProcessStartInfo
`$psi.FileName = 'C:\Tools\Jettison.exe'
`$psi.Arguments = '$escapedArgs'
`$psi.UseShellExecute = `$false
`$psi.RedirectStandardOutput = `$true
`$psi.RedirectStandardError = `$true
`$psi.CreateNoWindow = `$true
`$p = [System.Diagnostics.Process]::Start(`$psi)
`$outTask = `$p.StandardOutput.ReadToEndAsync()
`$errTask = `$p.StandardError.ReadToEndAsync()
`$p.WaitForExit()
`$outText = `$outTask.GetAwaiter().GetResult()
`$errText = `$errTask.GetAwaiter().GetResult()
if (`$outText) { Write-Output `$outText.TrimEnd() }
if (`$errText) { Write-Output ('STDERR: ' + `$errText.TrimEnd()) }
`$global:LASTEXITCODE = `$p.ExitCode
"@
    return Invoke-GuestPs $code -AsTester -TimeoutSec $TimeoutSec
}

function Download-GuestJson([string]$guestPath, [string]$localName) {
    $localPath = Join-Path $OutDir $localName
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download $guestPath -HostPath $localPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to download $guestPath" }
    return (Get-Content -Raw -Encoding UTF8 $localPath | ConvertFrom-Json)
}

$script:LastBootSec = 0.0

function Start-OverlayCold([string]$vmName) {
    if (-not $activeRuns.Contains($vmName)) { $activeRuns.Add($vmName) }
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $vmName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed for $vmName ($LASTEXITCODE)" }

    # Wait until explorer.exe is running (query as SYSTEM to avoid scheduled-task overhead during early logon)
    $dl = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $dl) {
        $r = Invoke-GuestPs "if (Get-Process -Name explorer -ErrorAction SilentlyContinue) { 'READY' } else { 'WAIT' }" -TimeoutSec 30 -AllowNonZero
        if ($r.ExitCode -eq 0 -and $r.Output.Trim() -eq 'READY') { break }
        Start-Sleep -Seconds 1
    }
    $readyAt = Get-Date
    $metaPath = "$root\.vm\runs\$vmName\run.json"
    $meta = Get-Content -Raw $metaPath | ConvertFrom-Json
    $startedAt = [datetimeoffset]::Parse($meta.Started).LocalDateTime
    $script:LastBootSec = [math]::Round(($readyAt - $startedAt).TotalSeconds, 2)
}

function Stop-OverlayClean([string]$vmName, [switch]$Remove) {
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $vmName)
    if ($Remove) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Stop failed for $vmName ($LASTEXITCODE)" }
}

function Get-Median([double[]]$values) {
    if (-not $values -or $values.Count -eq 0) { return 0.0 }
    $sorted = @($values | Sort-Object)
    $n = $sorted.Count
    if (($n % 2) -eq 1) { return [math]::Round($sorted[$n -shr 1], 2) }
    return [math]::Round(($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2.0, 2)
}

function Measure-GuestMetrics([string]$arm, [int]$iter, [double]$hostStartToDesktopSec) {
    # 1. Measure OS-internal boot time (explorer.exe start - kernel boot) right away
    # 2. Wait SettleSeconds so post-logon spike settles uniformly across arms
    # 3. Take 3 samples (7s apart) of RAM / Processes / Threads / Handles / Services + 10s Idle CPU window
    # 4. Collect Disk / Appx / SecureBoot / TPM + Top 10 processes
    $guestOut = "C:\Windows\Temp\bench_${arm}_${iter}.json"

    # First collect CurrentUser Appx count as tester (interactive session)
    $rUserAppx = Invoke-GuestPs "@(Get-AppxPackage -ErrorAction SilentlyContinue).Count" -AsTester -TimeoutSec 60
    $userAppxCount = [int]($rUserAppx.Output.Trim() -split "`r?`n" | Select-Object -Last 1)

    $collector = @"
`$ErrorActionPreference = 'Stop'
`$settle = $SettleSeconds
`$os = Get-CimInstance Win32_OperatingSystem
`$bootTime = `$os.LastBootUpTime
`$exp = Get-Process -Name explorer -ErrorAction SilentlyContinue | Sort-Object StartTime | Select-Object -First 1
`$explorerAfterBootSec = if (`$exp) { [math]::Round((`$exp.StartTime - `$bootTime).TotalSeconds, 2) } else { -1.0 }

Start-Sleep -Seconds `$settle

`$ramUsedSamples = New-Object System.Collections.Generic.List[double]
`$ramCommitSamples = New-Object System.Collections.Generic.List[double]
`$procSamples = New-Object System.Collections.Generic.List[double]
`$threadSamples = New-Object System.Collections.Generic.List[double]
`$handleSamples = New-Object System.Collections.Generic.List[double]
`$svcSamples = New-Object System.Collections.Generic.List[double]

for (`$s = 0; `$s -lt 3; `$s++) {
    `$osNow = Get-CimInstance Win32_OperatingSystem
    `$usedMB = [math]::Round((`$osNow.TotalVisibleMemorySize - `$osNow.FreePhysicalMemory) / 1024.0, 2)
    `$ramUsedSamples.Add(`$usedMB)

    try {
        `$commitBytes = (Get-Counter '\Memory\Committed Bytes' -ErrorAction Stop).CounterSamples[0].CookedValue
        `$ramCommitSamples.Add([math]::Round(`$commitBytes / 1MB, 2))
    } catch {
        `$ramCommitSamples.Add([math]::Round((`$osNow.TotalVirtualMemorySize - `$osNow.FreeVirtualMemory) / 1024.0, 2))
    }

    `$procs = @(Get-Process)
    `$procSamples.Add([double]`$procs.Count)
    `$tSum = 0; `$hSum = 0
    foreach (`$p in `$procs) {
        try { `$tSum += `$p.Threads.Count } catch {}
        try { `$hSum += `$p.HandleCount } catch {}
    }
    `$threadSamples.Add([double]`$tSum)
    `$handleSamples.Add([double]`$hSum)
    `$svcSamples.Add([double](@(Get-Service | Where-Object { `$_.Status -eq 'Running' }).Count))

    if (`$s -lt 2) { Start-Sleep -Seconds 7 }
}

# 10-second idle CPU sample (5 samples @ 2s interval)
`$idleCpuAvg = -1.0
try {
    `$cpuSamples = (Get-Counter '\Processor(_Total)\% Processor Time' -SampleInterval 2 -MaxSamples 5 -ErrorAction Stop).CounterSamples | ForEach-Object { [double]`$_.CookedValue }
    `$idleCpuAvg = [math]::Round(((`$cpuSamples | Measure-Object -Average).Average), 2)
} catch {
    `$idleCpuAvg = -1.0
}

function Local-Median([System.Collections.Generic.List[double]]`$list) {
    `$arr = @(`$list | Sort-Object)
    `$n = `$arr.Count
    if (`$n -eq 0) { return 0.0 }
    if ((`$n % 2) -eq 1) { return [math]::Round(`$arr[`$n -shr 1], 2) }
    return [math]::Round((`$arr[`$n / 2 - 1] + `$arr[`$n / 2]) / 2.0, 2)
}

`$vol = Get-Volume -DriveLetter C
`$diskTotalMB = [math]::Round(`$vol.Size / 1MB, 2)
`$diskFreeMB  = [math]::Round(`$vol.SizeRemaining / 1MB, 2)
`$diskUsedMB  = [math]::Round((`$vol.Size - `$vol.SizeRemaining) / 1MB, 2)

`$provAppx = -1
try { `$provAppx = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop).Count } catch {}

`$sb = `$false
try { `$sb = [bool](Confirm-SecureBootUEFI) } catch {}
`$tpmReady = `$false
try { `$tpmReady = [bool](Get-Tpm).TpmReady } catch {}

`$topProcs = @(
    Get-Process |
    Group-Object ProcessName |
    ForEach-Object {
        `$ws = (`$_.Group | Measure-Object WorkingSet64 -Sum).Sum
        [pscustomobject]@{
            Name = `$_.Name
            Instances = `$_.Count
            WorkingSetMB = [math]::Round(`$ws / 1MB, 2)
        }
    } |
    Sort-Object WorkingSetMB -Descending |
    Select-Object -First 10
)

`$osFinal = Get-CimInstance Win32_OperatingSystem
`$regBuild = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
`$result = [pscustomobject]@{
    Arm                     = '$arm'
    Iteration               = $iter
    Timestamp               = (Get-Date).ToString('o')
    OSBuild                 = "`$(`$regBuild.CurrentBuild).`$(`$regBuild.UBR)"
    HostStartToDesktopSec   = $hostStartToDesktopSec
    ExplorerStartAfterBootSec = `$explorerAfterBootSec
    SettleSeconds           = `$settle
    RamTotalMB              = [math]::Round(`$osFinal.TotalVisibleMemorySize / 1024.0, 2)
    RamUsedMB               = (Local-Median `$ramUsedSamples)
    RamCommittedMB          = (Local-Median `$ramCommitSamples)
    ProcessCount            = (Local-Median `$procSamples)
    ThreadCount             = (Local-Median `$threadSamples)
    HandleCount             = (Local-Median `$handleSamples)
    RunningServicesCount    = (Local-Median `$svcSamples)
    IdleCpuPercent          = `$idleCpuAvg
    DiskTotalMB             = `$diskTotalMB
    DiskUsedMB              = `$diskUsedMB
    DiskFreeMB              = `$diskFreeMB
    CurrentUserAppxCount    = $userAppxCount
    ProvisionedAppxCount    = `$provAppx
    SecureBootEnabled       = `$sb
    TpmReady                = `$tpmReady
    TopProcessesByRam       = `$topProcs
}
`$result | ConvertTo-Json -Depth 6 | Set-Content -Path '$guestOut' -Encoding UTF8
Write-Output ("SAMPLE_OK arm=$arm iter=$iter bootHost=${hostStartToDesktopSec}s bootExplorer=`$(`$explorerAfterBootSec)s ramUsed=`$(`$result.RamUsedMB)MB procs=`$(`$result.ProcessCount) svcs=`$(`$result.RunningServicesCount) cpu=`$(`$result.IdleCpuPercent)% diskUsed=`$(`$result.DiskUsedMB)MB appxUser=$userAppxCount appxProv=`$provAppx")
"@
    $r = Invoke-GuestPs $collector -TimeoutSec 240
    return (Download-GuestJson $guestOut "sample_${arm}_${iter}.json")
}

function Aggregate-Arm([object[]]$samples) {
    $fields = @(
        'HostStartToDesktopSec',
        'ExplorerStartAfterBootSec',
        'RamTotalMB',
        'RamUsedMB',
        'RamCommittedMB',
        'ProcessCount',
        'ThreadCount',
        'HandleCount',
        'RunningServicesCount',
        'IdleCpuPercent',
        'DiskUsedMB',
        'DiskFreeMB',
        'CurrentUserAppxCount',
        'ProvisionedAppxCount'
    )
    $agg = [ordered]@{}
    foreach ($f in $fields) {
        $vals = @($samples | ForEach-Object { [double]$_.$f })
        $agg[$f] = Get-Median $vals
    }
    $agg['SecureBootAllTrue'] = (@($samples | Where-Object { -not $_.SecureBootEnabled }).Count -eq 0)
    $agg['TpmReadyAllTrue']   = (@($samples | Where-Object { -not $_.TpmReady }).Count -eq 0)
    return [pscustomobject]$agg
}

function Write-BenchmarkMarkdown([object]$reportObj, [string]$mdPath) {
    $bt = [char]96
    $prof = $reportObj.Profile
    $iters = $reportObj.IterationsPerArm
    $settle = $reportObj.SettleSeconds
    $applySummary = $reportObj.ApplySummary
    $baseAgg = $reportObj.BaselineMedian
    $jetAgg = $reportObj.JettisonMedian
    $comparisons = @($reportObj.Comparison)
    $bSamples = @($reportObj.BaselineSamples)
    $jSamples = @($reportObj.JettisonSamples)

    $md = New-Object System.Text.StringBuilder
    [void]$md.AppendLine("# Jettison VM Benchmark Report ($bt$prof$bt)")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("- **Generated:** $($reportObj.GeneratedAt)")
    [void]$md.AppendLine("- **Guest OS:** Windows 11 Pro ARM64 ($bt$($reportObj.OSBuild)$bt), frozen base ${bt}.vm\base\${bt}")
    [void]$md.AppendLine("- **VM Hardware:** $($reportObj.VmConfig)")
    [void]$md.AppendLine("- **Protocol:** 1 warmup/setup boot + **$iters** measured cold boots per arm, **${settle}s** post-desktop settle, 3 samples @ 7s (median) + 10s idle CPU window")
    [void]$md.AppendLine("- **Jettison Applied:** profile $bt$prof$bt ($($applySummary.CompliantItems)/$($applySummary.TotalItems) items compliant; single-file binary $($applySummary.ExeSizeMB) MB removed before disk measurement, snapshot kept in ${bt}C:\ProgramData\Jettison\runs\bench-01\${bt})")
    [void]$md.AppendLine("- **Security & Integrity:** Baseline SecureBoot=$($baseAgg.SecureBootAllTrue)/TPM=$($baseAgg.TpmReadyAllTrue) | Jettison SecureBoot=$($jetAgg.SecureBootAllTrue)/TPM=$($jetAgg.TpmReadyAllTrue)")
    [void]$md.AppendLine("- **Total Benchmark Runtime:** $($reportObj.TotalDurationSec)s")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("## Summary (Median Across $iters Cold Boots)")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("| Metric | Baseline | Jettison ($bt$prof$bt) | Delta | Delta % |")
    [void]$md.AppendLine("|---|---:|---:|---:|---:|")
    foreach ($c in $comparisons) {
        $u = if ($c.Unit) { " $($c.Unit)" } else { '' }
        $sign = if ([double]$c.Delta -gt 0) { '+' } else { '' }
        $pSign = if ([double]$c.DeltaPct -gt 0) { '+' } else { '' }
        [void]$md.AppendLine("| $($c.Label) | $($c.Baseline)$u | $($c.Jettison)$u | $sign$($c.Delta)$u | $pSign$($c.DeltaPct)% |")
    }

    [void]$md.AppendLine("")
    [void]$md.AppendLine("## Per-Iteration Raw Measurements")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("| Arm | Iter | Host Boot (s) | OS->Explorer (s) | RAM Used (MB) | RAM Commit (MB) | Procs | Threads | Handles | Svcs | Idle CPU (%) | Disk Used (MB) | Appx User/Prov |")
    [void]$md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
    foreach ($s in $bSamples) {
        [void]$md.AppendLine("| $($s.Arm) | $($s.Iteration) | $($s.HostStartToDesktopSec) | $($s.ExplorerStartAfterBootSec) | $($s.RamUsedMB) | $($s.RamCommittedMB) | $($s.ProcessCount) | $($s.ThreadCount) | $($s.HandleCount) | $($s.RunningServicesCount) | $($s.IdleCpuPercent) | $($s.DiskUsedMB) | $($s.CurrentUserAppxCount) / $($s.ProvisionedAppxCount) |")
    }
    foreach ($s in $jSamples) {
        [void]$md.AppendLine("| $($s.Arm) | $($s.Iteration) | $($s.HostStartToDesktopSec) | $($s.ExplorerStartAfterBootSec) | $($s.RamUsedMB) | $($s.RamCommittedMB) | $($s.ProcessCount) | $($s.ThreadCount) | $($s.HandleCount) | $($s.RunningServicesCount) | $($s.IdleCpuPercent) | $($s.DiskUsedMB) | $($s.CurrentUserAppxCount) / $($s.ProvisionedAppxCount) |")
    }

    [void]$md.AppendLine("")
    [void]$md.AppendLine("## Top 10 Processes by RAM (Final Iteration)")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("| # | Baseline Process (MB) | Jettison Process (MB) |")
    [void]$md.AppendLine("|---:|---|---|")
    $bTop = @($bSamples[$bSamples.Count - 1].TopProcessesByRam)
    $jTop = @($jSamples[$jSamples.Count - 1].TopProcessesByRam)
    for ($k = 0; $k -lt 10; $k++) {
        $bs = if ($k -lt $bTop.Count) { "$bt$($bTop[$k].Name)$bt ($($bTop[$k].WorkingSetMB) MB, x$($bTop[$k].Instances))" } else { '-' }
        $js = if ($k -lt $jTop.Count) { "$bt$($jTop[$k].Name)$bt ($($jTop[$k].WorkingSetMB) MB, x$($jTop[$k].Instances))" } else { '-' }
        [void]$md.AppendLine("| $($k + 1) | $bs | $js |")
    }

    Set-Content -Path $mdPath -Value $md.ToString() -Encoding UTF8
}

if ($RenderReportFromJson) {
    $srcJson = (Resolve-Path $RenderReportFromJson).Path
    $rep = Get-Content -Raw -Encoding UTF8 $srcJson | ConvertFrom-Json
    $targetMd = Join-Path (Split-Path $srcJson -Parent) 'benchmark.md'
    Write-BenchmarkMarkdown -reportObj $rep -mdPath $targetMd
    Write-Output "Rendered Markdown report: $targetMd"
    return
}

$sw = [Diagnostics.Stopwatch]::StartNew()
$baseSamples     = New-Object System.Collections.Generic.List[object]
$jettisonSamples = New-Object System.Collections.Generic.List[object]
$applySummary    = $null

# Keep host awake (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) during multi-boot VM benchmarks so Modern Standby does not expire QGA deadlines
if (-not ([System.Management.Automation.PSTypeName]'Win32PowerKeepAwake').Type) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32PowerKeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@
}
[void][Win32PowerKeepAwake]::SetThreadExecutionState([uint32]2147483649)

function Wait-WarmupMaintenance([string]$label, [int]$maxWaitSec = 180) {
    Write-Output "Waiting for overdue warmup tasks (NGEN / Defender Verification) to settle on $label..."
    $code = @"
`$ErrorActionPreference = 'SilentlyContinue'
# Drain any queued .NET Framework NGEN compilation synchronously during warmup (identical for Baseline & Jettison)
foreach (`$ngen in @(
    "`$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\ngen.exe",
    "`$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319\ngen.exe"
)) {
    if (Test-Path `$ngen) {
        & `$ngen executeQueuedItems /nologo 2>`$null | Out-Null
        if (`$LASTEXITCODE -ne 0) { throw "NGEN failed: `$ngen (`$LASTEXITCODE)" }
    }
}
`$dl = (Get-Date).AddSeconds($maxWaitSec)
while ((Get-Date) -lt `$dl) {
    `$busy = @(Get-Process -Name mscorsvw, ngentask, ngen, TiWorker -ErrorAction SilentlyContinue)
    `$tasks = @(Get-ScheduledTask | Where-Object { `$_.State -eq 'Running' -and (`$_.TaskName -match 'NGEN|Defender') })
    if (`$busy.Count -eq 0 -and `$tasks.Count -eq 0) { Write-Output 'WARMUP_SETTLED'; return }
    Start-Sleep -Seconds 5
}
throw 'Maintenance still active at warmup timeout.'
"@
    $warmup = Invoke-GuestPs $code -TimeoutSec ($maxWaitSec + 120)
    if ($warmup.Output -notmatch '(?m)^WARMUP_SETTLED\s*$') { throw "Warmup failed on $label." }
}

try {
    Write-Output "==================================================================="
    Write-Output " Jettison VM Benchmark: Baseline vs '$Profile' ($Iterations cold boots/arm, ${SettleSeconds}s settle)"
    Write-Output "==================================================================="

    # ---------------- ARM A: BASELINE ----------------
    Write-Output ""
    Write-Output "=== [Baseline 0/$Iterations] Warmup boot on fresh overlay '$baseRunName' ==="
    Start-OverlayCold $baseRunName
    $warmBaseSec = $script:LastBootSec
    Write-Output ("Warmup desktop ready in {0:N2}s; settling warmup maintenance before clean shutdown..." -f $warmBaseSec)
    Start-Sleep -Seconds 25
    Wait-WarmupMaintenance 'Baseline'
    Start-Sleep -Seconds 15
    Stop-OverlayClean $baseRunName

    for ($i = 1; $i -le $Iterations; $i++) {
        Write-Output ""
        Write-Output "=== [Baseline $i/$Iterations] Cold boot & measurement ==="
        Start-OverlayCold $baseRunName
        $bootSec = $script:LastBootSec
        $sample = Measure-GuestMetrics -arm 'baseline' -iter $i -hostStartToDesktopSec $bootSec
        Write-Output ("  -> bootHost={0}s osExplorer={1}s ramUsed={2}MB ramCommit={3}MB procs={4} svcs={5} cpu={6}% diskUsed={7}MB appx={8}/{9}" -f $sample.HostStartToDesktopSec, $sample.ExplorerStartAfterBootSec, $sample.RamUsedMB, $sample.RamCommittedMB, $sample.ProcessCount, $sample.RunningServicesCount, $sample.IdleCpuPercent, $sample.DiskUsedMB, $sample.CurrentUserAppxCount, $sample.ProvisionedAppxCount)
        $baseSamples.Add($sample)
        $removeNow = ($i -eq $Iterations) -and (-not $KeepOverlays)
        Stop-OverlayClean $baseRunName -Remove:$removeNow
    }

    # ---------------- ARM B: JETTISON ----------------
    Write-Output ""
    Write-Output "=== [Jettison 0/$Iterations] Setup boot on fresh overlay '$jettisonRunName' + apply '$Profile' ==="
    Start-OverlayCold $jettisonRunName
    $warmJetSec = $script:LastBootSec
    Write-Output ("Setup desktop ready in {0:N2}s; uploading & applying Jettison ($Profile)..." -f $warmJetSec)

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\bench' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rApply = Run-GuestExe "--apply --profile $Profile --run-id bench-01 --json-out C:\Windows\Temp\bench\apply.json"
    Write-Output ($rApply.Output -split "`n" | Select-Object -First 6 | Out-String).Trim()
    $applyJson = Download-GuestJson 'C:\Windows\Temp\bench\apply.json' 'jettison-apply.json'

    $rScan = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\bench\post-apply-scan.json"
    $scanJson = Download-GuestJson 'C:\Windows\Temp\bench\post-apply-scan.json' 'jettison-post-apply-scan.json'
    if ($scanJson.CompliantItems -ne $scanJson.TotalItems) {
        throw "Expected all items compliant after apply, got $($scanJson.CompliantItems)/$($scanJson.TotalItems)"
    }
    $applySummary = [pscustomobject]@{
        Profile        = $Profile
        TotalItems     = $scanJson.TotalItems
        CompliantItems = $scanJson.CompliantItems
        SnapshotAction = $applyJson.SnapshotAction
        ExeSizeMB      = [math]::Round((Get-Item $exeHost).Length / 1MB, 2)
    }

    # Remove temporary C:\Tools\Jettison.exe and temp JSONs so disk comparison reflects OS changes cleanly
    # (keeps persisted snapshot under C:\ProgramData\Jettison\runs\bench-01\snapshot.json)
    $null = Invoke-GuestPs "Remove-Item 'C:\Tools\Jettison.exe' -Force -ErrorAction SilentlyContinue; Remove-Item 'C:\Windows\Temp\bench' -Recurse -Force -ErrorAction SilentlyContinue"
    Write-Output "Applied $($scanJson.CompliantItems)/$($scanJson.TotalItems) items cleanly; settling warmup maintenance before clean shutdown..."
    Wait-WarmupMaintenance 'Jettison'
    Start-Sleep -Seconds 15
    Stop-OverlayClean $jettisonRunName

    for ($i = 1; $i -le $Iterations; $i++) {
        Write-Output ""
        Write-Output "=== [Jettison $i/$Iterations] Cold boot & measurement ==="
        Start-OverlayCold $jettisonRunName
        $bootSec = $script:LastBootSec
        $sample = Measure-GuestMetrics -arm 'jettison' -iter $i -hostStartToDesktopSec $bootSec
        Write-Output ("  -> bootHost={0}s osExplorer={1}s ramUsed={2}MB ramCommit={3}MB procs={4} svcs={5} cpu={6}% diskUsed={7}MB appx={8}/{9}" -f $sample.HostStartToDesktopSec, $sample.ExplorerStartAfterBootSec, $sample.RamUsedMB, $sample.RamCommittedMB, $sample.ProcessCount, $sample.RunningServicesCount, $sample.IdleCpuPercent, $sample.DiskUsedMB, $sample.CurrentUserAppxCount, $sample.ProvisionedAppxCount)
        $jettisonSamples.Add($sample)
        $removeNow = ($i -eq $Iterations) -and (-not $KeepOverlays)
        Stop-OverlayClean $jettisonRunName -Remove:$removeNow
    }

    # ---------------- AGGREGATE & REPORT ----------------
    $baseAgg = Aggregate-Arm $baseSamples.ToArray()
    $jetAgg  = Aggregate-Arm $jettisonSamples.ToArray()

    $metricDefs = @(
        @{ Key = 'HostStartToDesktopSec';     Label = 'Cold Boot to Desktop (host wall-clock)'; Unit = 's';  LowerBetter = $true },
        @{ Key = 'ExplorerStartAfterBootSec'; Label = 'OS Boot to explorer.exe (guest)';        Unit = 's';  LowerBetter = $true },
        @{ Key = 'RamUsedMB';                 Label = 'Idle RAM In-Use';                        Unit = 'MB'; LowerBetter = $true },
        @{ Key = 'RamCommittedMB';            Label = 'Idle RAM Committed';                     Unit = 'MB'; LowerBetter = $true },
        @{ Key = 'ProcessCount';              Label = 'Background Processes';                   Unit = '';   LowerBetter = $true },
        @{ Key = 'ThreadCount';               Label = 'OS Threads';                             Unit = '';   LowerBetter = $true },
        @{ Key = 'HandleCount';               Label = 'OS Handles';                             Unit = '';   LowerBetter = $true },
        @{ Key = 'RunningServicesCount';      Label = 'Running Services';                       Unit = '';   LowerBetter = $true },
        @{ Key = 'IdleCpuPercent';            Label = 'Idle CPU (10s avg)';                     Unit = '%';  LowerBetter = $true },
        @{ Key = 'DiskUsedMB';                Label = 'Disk Used (C:)';                         Unit = 'MB'; LowerBetter = $true },
        @{ Key = 'CurrentUserAppxCount';      Label = 'Appx Packages (CurrentUser)';            Unit = '';   LowerBetter = $true },
        @{ Key = 'ProvisionedAppxCount';      Label = 'Appx Packages (Provisioned)';            Unit = '';   LowerBetter = $true }
    )

    $comparisons = New-Object System.Collections.Generic.List[object]
    foreach ($m in $metricDefs) {
        $b = [double]$baseAgg.($m.Key)
        $j = [double]$jetAgg.($m.Key)
        $delta = [math]::Round($j - $b, 2)
        $pct = if ($b -ne 0) { [math]::Round((($j - $b) / $b) * 100.0, 2) } else { 0.0 }
        $comparisons.Add([pscustomobject]@{
            Key         = $m.Key
            Label       = $m.Label
            Unit        = $m.Unit
            Baseline    = $b
            Jettison    = $j
            Delta       = $delta
            DeltaPct    = $pct
        })
    }

    $sw.Stop()
    $reportObj = [pscustomobject]@{
        GeneratedAt       = (Get-Date).ToString('o')
        Profile           = $Profile
        IterationsPerArm  = $Iterations
        SettleSeconds     = $SettleSeconds
        TotalDurationSec  = [math]::Round($sw.Elapsed.TotalSeconds, 1)
        OSBuild           = $baseSamples[0].OSBuild
        VmConfig          = 'QEMU 11.1.3 ARM64 WHPX, 6 vCPU, 6144 MB RAM, virtio-blk-pci, TPM 2.0 + Secure Boot, offline (-nic none)'
        ApplySummary      = $applySummary
        BaselineMedian    = $baseAgg
        JettisonMedian    = $jetAgg
        Comparison        = $comparisons.ToArray()
        BaselineSamples   = $baseSamples.ToArray()
        JettisonSamples   = $jettisonSamples.ToArray()
    }

    $jsonPath = Join-Path $OutDir 'benchmark.json'
    $mdPath   = Join-Path $OutDir 'benchmark.md'
    $reportObj | ConvertTo-Json -Depth 8 | Set-Content -Path $jsonPath -Encoding UTF8
    Write-BenchmarkMarkdown -reportObj $reportObj -mdPath $mdPath

    Write-Output ""
    Write-Output "=== BENCHMARK COMPLETE in $($reportObj.TotalDurationSec)s ==="
    Write-Output "JSON report: $jsonPath"
    Write-Output "MD report  : $mdPath"
    Write-Output ""
    foreach ($c in $comparisons) {
        $u = if ($c.Unit) { " $($c.Unit)" } else { '' }
        $sign = if ($c.Delta -gt 0) { '+' } else { '' }
        Write-Output ("  {0,-40} Base={1,9}{2,-2}  Jet={3,9}{2,-2}  Delta={4}{5}{2} ({4}{6}%)" -f $c.Label, $c.Baseline, $u, $c.Jettison, $sign, $c.Delta, $c.DeltaPct)
    }
} finally {
    try { [void][Win32PowerKeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    foreach ($rn in $activeRuns) {
        try {
            $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $rn)
            if (-not $KeepOverlays) { $stopArgs += '-Remove' }
            & powershell @stopArgs | Out-Null
        } catch {}
    }
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
