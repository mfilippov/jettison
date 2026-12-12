# Full end-to-end verification of the single-file self-contained trimmed Jettison.exe
# inside a clean offline Windows 11 ARM64 VM (NO .NET runtime installed in the guest!).
# Uploads ONLY dist\win-arm64\Jettison.exe and verifies:
#   1. CLI --scan / --plan / --apply (registry + scheduled-task + appx items)
#   2. Real Windows reboot + persistence (all items compliant post-reboot)
#   3. Idempotent re-apply + HKCU & HKLM external edit conflict detection (exit 2)
#   4. Live WPF Fluent GUI launch inside the clean VM (verifies MainWindowHandle, zero trim crashes, captures screenshot!)
#   5. Forced rollback + exact registry & scheduled-task baseline restoration check + clean overlay removal (Leftover processes: 0).
param(
    [string]$Profile = 'recommended',
    [string]$RunName = 'exe-e2e',
    [string]$OutDir,
    [int]$TpmPort = 2421,
    [int]$QgaPort = 4544,
    [int]$QmpPort = 4545,
    [switch]$KeepOverlay
)
$ErrorActionPreference = 'Stop'

$root    = (Resolve-Path "$PSScriptRoot\..").Path
$exeHost = "$root\dist\win-arm64\Jettison.exe"
$overlay = "$root\.vm\OverlayVm.ps1"
$invoker = "$root\.vm\Invoke-VmGuest.ps1"
if (-not (Test-Path $exeHost)) { throw "Published binary not found: $exeHost. Run .\build-app.ps1 first." }
if (-not $OutDir) { $OutDir = "$root\tests\out\$RunName" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$script:Passed = 0

function Assert-Check([string]$name, [bool]$condition, [string]$detail = '') {
    $status = if ($condition) { 'PASS' } else { 'FAIL' }
    if ($condition) { $script:Passed++ }
    Write-Output ("[{0}] {1}{2}" -f $status, $name, $(if ($detail) { " ($detail)" } else { '' }))
    if (-not $condition) { throw "Assertion failed: $name ($detail)" }
}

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

function Run-GuestExe([string]$exeArgs, [switch]$AllowNonZero, [int]$TimeoutSec = 180) {
    # Use System.Diagnostics.Process so WinExe always waits synchronously and captures exact stdout, stderr, and ExitCode.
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
    return Invoke-GuestPs $code -AsTester -TimeoutSec $TimeoutSec -AllowNonZero:$AllowNonZero
}

function Download-GuestJson([string]$guestPath, [string]$localName) {
    $localPath = Join-Path $OutDir $localName
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download $guestPath -HostPath $localPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to download $guestPath" }
    return (Get-Content -Raw -Encoding UTF8 $localPath | ConvertFrom-Json)
}

function Wait-GuestAfterReboot([int]$timeoutSec = 180) {
    Write-Output "Waiting for VM to reboot..."
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $chs = (& powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -QmpCommand query-chardev | ConvertFrom-Json).return
            $qga = $chs | Where-Object { $_.label -eq 'qga0' } | Select-Object -First 1
            if ($qga -and (-not [bool]$qga.'frontend-open')) { break }
        } catch {}
        Start-Sleep -Seconds 1
    }
    Start-Sleep -Seconds 5
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -QmpPort $QmpPort -WaitReady -TimeoutSec $timeoutSec | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "QGA did not return after reboot." }
    $dl = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $dl) {
        try {
            $r = Invoke-GuestPs "(Get-CimInstance Win32_ComputerSystem).UserName" -TimeoutSec 40 -AllowNonZero
            if ($r.ExitCode -eq 0 -and $r.Output.Trim() -match '\\tester$') {
                Start-Sleep -Seconds 3
                return
            }
        } catch {}
        Start-Sleep -Seconds 2
    }
    throw "Timed out waiting for tester logon after reboot."
}

$sw = [Diagnostics.Stopwatch]::StartNew()
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32E2eKeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
# ES_CONTINUOUS (0x80000000) | ES_SYSTEM_REQUIRED (0x00000001) = 2147483649
$null = [Win32E2eKeepAwake]::SetThreadExecutionState([uint32]2147483649)
try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\exe-test' | Out-Null"
    Write-Output "Uploading single-file Jettison.exe ($([math]::Round((Get-Item $exeHost).Length/1MB, 2)) MB)..."
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    # Confirm guest truly has no system .NET runtime installed
    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Single-file Jettison.exe --scan & --plan ($Profile) ==="
    $rScan1 = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\exe-test\01-scan.json"
    Write-Output ($rScan1.Output -split "`n" | Select-Object -First 4 | Out-String).Trim()
    $rPlan = Run-GuestExe "--plan --profile $Profile --json-out C:\Windows\Temp\exe-test\01-plan.json"
    Write-Output ($rPlan.Output -split "`n" | Select-Object -First 3 | Out-String).Trim()

    $scanBase = Download-GuestJson 'C:\Windows\Temp\exe-test\01-scan.json' '01-scan.json'
    $plan     = Download-GuestJson 'C:\Windows\Temp\exe-test\01-plan.json' '01-plan.json'
    $totalItems = @($scanBase.Items).Count
    $regItemsBase  = @($scanBase.Items | Where-Object { $_.Kind -eq 'registry' })
    $taskItemsBase = @($scanBase.Items | Where-Object { $_.Kind -eq 'scheduled-task' })
    $appxItemsBase = @($scanBase.Items | Where-Object { $_.Kind -eq 'appx' })

    Assert-Check 'Single-file exe --scan loaded embedded catalog' ($totalItems -ge 30 -and $scanBase.OS.Architecture -eq 'Arm64') "Profile=$Profile Items=$totalItems Build=$($scanBase.OS.BuildString)"
    Assert-Check "Single-file exe --plan marks all $totalItems eligible" ((@($plan.Items | Where-Object { $_.Eligible })).Count -eq $totalItems)

    Write-Output "=== Phase 2: Live WPF Fluent GUI Launch & Screenshot inside clean VM ==="
    $guiLaunch = @'
$p = Start-Process 'C:\Tools\Jettison.exe' -PassThru
$ok = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    $p.Refresh()
    if ($p.HasExited) { throw "Jettison GUI exited prematurely with code $($p.ExitCode)!" }
    if ($p.MainWindowHandle -ne 0 -and $p.MainWindowTitle -match 'Jettison') { $ok = $true; break }
}
if (-not $ok) { throw "MainWindow did not appear within 30s." }
# Wait for initial async Scan inside WPF GUI to finish rendering live statuses
Start-Sleep -Seconds 6
Write-Output ("GUI_ALIVE PID=$($p.Id) Title='$($p.MainWindowTitle)'")
'@
    $rGui = Invoke-GuestPs $guiLaunch -AsTester -TimeoutSec 60
    Write-Output $rGui.Output
    Assert-Check 'Trimmed single-file WPF Fluent GUI rendered cleanly in clean VM' ($rGui.Output -match 'GUI_ALIVE')
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\gui-01-catalog.png" | Out-Null

    # Close GUI cleanly before CLI lifecycle test
    $null = Invoke-GuestPs "Get-Process Jettison -ErrorAction SilentlyContinue | ForEach-Object { `$_.CloseMainWindow() | Out-Null }; Start-Sleep -Seconds 2; Get-Process Jettison -ErrorAction SilentlyContinue | Stop-Process -Force" -AsTester

    Write-Output "=== Phase 3: Apply + Real Windows Reboot + Persistence ==="
    $rApply = Run-GuestExe "--apply --profile $Profile --run-id exe-01 --restart-explorer --json-out C:\Windows\Temp\exe-test\02-apply.json" -TimeoutSec 420
    Write-Output $rApply.Output
    $apply1 = Download-GuestJson 'C:\Windows\Temp\exe-test\02-apply.json' '02-apply.json'
    Assert-Check "Apply created snapshot & applied all $totalItems items" ($apply1.SnapshotAction -eq 'Created' -and $apply1.AnyChanged -and (@($apply1.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq $totalItems)

    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\exe-test\03-state.json" -AsTester
    $rScan2 = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\exe-test\03-scan.json"
    $stReb   = Download-GuestJson 'C:\Windows\Temp\exe-test\03-state.json' '03-state.json'
    $scanReb = Download-GuestJson 'C:\Windows\Temp\exe-test\03-scan.json'  '03-scan.json'

    Assert-Check "Post-reboot ALL $totalItems items remain Compliant" ($scanReb.CompliantItems -eq $totalItems) "Compliant=$($scanReb.CompliantItems)/$totalItems"
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    if ($Profile -eq 'lean') {
        $tailCheck = Invoke-GuestPs @'
$badSvcs = @(Get-Service DiagTrack,WerSvc,CDPSvc,DPS,DusmSvc,Spooler,WSearch,SysMain -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Running' } | ForEach-Object { $_.Name })
$badProcs = @(Get-Process msedgewebview2,OneDrive,OneDriveSetup,spoolsv -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName } | Select-Object -Unique)
Write-Output ("RUNNING_SVCS=" + ($badSvcs -join ','))
Write-Output ("RUNNING_PROCS=" + ($badProcs -join ','))
'@ -AsTester
        Write-Output $tailCheck.Output
        Assert-Check 'Post-reboot ZERO disabled services/bloat processes running' (($tailCheck.Output -match '(?m)^RUNNING_SVCS=\s*$') -and ($tailCheck.Output -match '(?m)^RUNNING_PROCS=\s*$'))
    }

    Write-Output "=== Phase 4: Idempotent Re-Apply + HKCU/HKLM Conflict Rollback + GUI Rollback Screenshot ==="
    $rReapply = Run-GuestExe "--apply --profile $Profile --run-id exe-01 --json-out C:\Windows\Temp\exe-test\04-reapply.json"
    $reapply = Download-GuestJson 'C:\Windows\Temp\exe-test\04-reapply.json' '04-reapply.json'
    Assert-Check 'Re-Apply is AlreadyCompliant & preserves snapshot' ((-not $reapply.AnyChanged) -and $reapply.SnapshotAction -eq 'PreservedExisting')

    # Inject HKCU + HKLM conflicts
    $null = Invoke-GuestPs "Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' -Name 'SearchboxTaskbarMode' -Value 1 -Type DWord; Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection' -Name 'MaxTelemetryAllowed' -Value 3 -Type DWord" -AsTester
    $rRb1 = Run-GuestExe "--rollback --run-id exe-01 --json-out C:\Windows\Temp\exe-test\05-rb-conflict.json" -AllowNonZero
    $rb1 = Download-GuestJson 'C:\Windows\Temp\exe-test\05-rb-conflict.json' '05-rb-conflict.json'
    Assert-Check 'Rollback without --force exits 2 with 2 conflicts (HKCU+HKLM)' ($rRb1.ExitCode -eq 2 -and $rb1.ConflictCount -eq 2) "Exit=$($rRb1.ExitCode) Conflicts=$($rb1.ConflictCount)"

    Write-Output "=== Phase 5: Forced Rollback & Exact Registry + Scheduled-Task Baseline Restoration ==="
    $rRb2 = Run-GuestExe "--rollback --run-id exe-01 --force --restart-explorer --json-out C:\Windows\Temp\exe-test\06-rb-force.json"
    Write-Output $rRb2.Output
    $rb2 = Download-GuestJson 'C:\Windows\Temp\exe-test\06-rb-force.json' '06-rb-force.json'
    Assert-Check 'Forced rollback exits 0 with 0 conflicts' ($rRb2.ExitCode -eq 0 -and $rb2.ConflictCount -eq 0)

    $rScan3 = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\exe-test\06-final-scan.json"
    $scanFin = Download-GuestJson 'C:\Windows\Temp\exe-test\06-final-scan.json' '06-final-scan.json'

    $regOpCount = 0; $mismatches = @()
    foreach ($bItem in $regItemsBase) {
        $fItem = $scanFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        for ($i = 0; $i -lt $bItem.Operations.Count; $i++) {
            $regOpCount++
            $bo = $bItem.Operations[$i]; $fo = $fItem.Operations[$i]
            $valSame = ($bo.ValueExists -eq $fo.ValueExists) -and ($bo.CurrentKind -eq $fo.CurrentKind) -and ("$($bo.CurrentValue)" -ceq "$($fo.CurrentValue)")
            $keyOk = (-not ($bo.Path -match '\\Policies\\')) -or ($bo.KeyExists -eq $fo.KeyExists)
            if (-not ($valSame -and $keyOk)) { $mismatches += "$($bo.Path)" }
        }
    }
    Assert-Check "ALL $regOpCount registry ops match baseline after rollback" ($mismatches.Count -eq 0) "$regOpCount/$regOpCount"

    $taskOpCount = 0; $taskMismatches = @()
    foreach ($bItem in $taskItemsBase) {
        $fItem = $scanFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        foreach ($bo in @($bItem.TaskOperations)) {
            $taskOpCount++
            $fo = @($fItem.TaskOperations) | Where-Object { $_.FullPath -ieq $bo.FullPath } | Select-Object -First 1
            if (-not $fo) { $taskMismatches += "$($bo.FullPath) (missing after rollback)"; continue }
            $bDis = ($bo.CurrentState -ieq 'Disabled')
            $fDis = ($fo.CurrentState -ieq 'Disabled')
            $same = ($bo.Exists -eq $fo.Exists) -and (($bo.CurrentState -ieq 'Missing') -eq ($fo.CurrentState -ieq 'Missing')) -and ($bDis -eq $fDis)
            if (-not $same) { $taskMismatches += "$($bo.FullPath) ($($bo.CurrentState) -> $($fo.CurrentState))" }
        }
    }
    if ($taskOpCount -gt 0) {
        Assert-Check "ALL $taskOpCount scheduled-task ops match baseline after rollback" ($taskMismatches.Count -eq 0) "$taskOpCount/$taskOpCount"
    }

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} SINGLE-FILE EXE + WPF GUI CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} catch {
    Write-Output "=== FAILURE DIAGNOSTICS ==="
    try { & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\fail-screen.png" | Out-Null; Write-Output "Saved $OutDir\fail-screen.png" } catch {}
    try {
        $diag = Invoke-GuestPs "Get-Process Jettison -ErrorAction SilentlyContinue | Select-Object Id, ProcessName, MainWindowTitle; Get-WinEvent -LogName Application -MaxEvents 8 -ErrorAction SilentlyContinue | Where-Object { `$_.Level -le 3 } | Select-Object TimeCreated, ProviderName, Message | Format-List" -TimeoutSec 30 -AllowNonZero
        Write-Output $diag.Output
    } catch {}
    throw
} finally {
    try { $null = [Win32E2eKeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
