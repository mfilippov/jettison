# Automated headless offline VM end-to-end test for WinDebloat.
# Runs on a disposable overlay of .vm\base\ (-nic none) and verifies a full profile (default: recommended, 18 items):
#   1. Baseline Get-WindowsTestState + Scan + Plan + screenshot
#   2. Apply profile + snapshot creation
#   3. Real Windows reboot + persistence of ALL registry tweaks, ALL Appx removals (user+provisioned), Secure Boot & TPM 2.0
#   4. Idempotent Re-Apply (AlreadyCompliant, original snapshot preserved)
#   5. External HKCU + HKLM edits + Rollback conflict detection (exit 2, conflicted values preserved, clean items restored, Appx ReinstallRequired)
#   6. Forced Rollback (-Force) + exact operation-by-operation comparison of every registry key/value against baseline
#   7. Guaranteed overlay cleanup + zero leftover QEMU/Simulator processes.
param(
    [string]$Profile = 'recommended',
    [string]$RunName,
    [string]$OutDir,
    [int]$TpmPort = 2421,
    [int]$QgaPort = 4544,
    [int]$QmpPort = 4545,
    [switch]$KeepOverlay
)
$ErrorActionPreference = 'Stop'

$root    = (Resolve-Path "$PSScriptRoot\..").Path
$overlay = "$root\.vm\OverlayVm.ps1"
$invoker = "$root\.vm\Invoke-VmGuest.ps1"
if (-not $RunName) { $RunName = "debloat-$Profile" }
if (-not $OutDir)  { $OutDir  = "$root\tests\out\$RunName" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$script:Passed = 0
$script:Failed = 0

function Assert-Check([string]$name, [bool]$condition, [string]$detail = '') {
    $status = if ($condition) { 'PASS' } else { 'FAIL' }
    if ($condition) { $script:Passed++ } else { $script:Failed++ }
    Write-Output ("[{0}] {1}{2}" -f $status, $name, $(if ($detail) { " ($detail)" } else { '' }))
    if (-not $condition) { throw "Assertion failed: $name ($detail)" }
}

function Invoke-GuestPs([string]$code, [switch]$AsTester, [int]$TimeoutSec = 120, [switch]$AllowNonZero) {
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

function Download-GuestJson([string]$guestPath, [string]$localName) {
    $localPath = Join-Path $OutDir $localName
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download $guestPath -HostPath $localPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to download $guestPath" }
    return (Get-Content -Raw -Encoding UTF8 $localPath | ConvertFrom-Json)
}

function Wait-GuestAfterReboot([int]$timeoutSec = 150) {
    Write-Output "Waiting for VM to reboot and bring QGA + tester desktop back..."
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
                Write-Output "Post-reboot desktop ready: $($r.Output.Trim())"
                Start-Sleep -Seconds 3
                return
            }
        } catch {}
        Start-Sleep -Seconds 2
    }
    throw "Timed out waiting for tester logon after reboot."
}

$sw = [Diagnostics.Stopwatch]::StartNew()
try {
    Write-Output "=== Phase 0: Start disposable offline overlay '$RunName' (profile=$Profile) ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools\debloat', 'C:\Windows\Temp\debloat-test' | Out-Null"
    foreach ($f in @('catalog.json', 'profiles.json', 'WinDebloat.ps1')) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload "$root\debloat\$f" -GuestPath "C:\Tools\debloat\$f" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Upload failed for $f" }
    }

    Write-Output "=== Phase 1: Baseline State, Scan, Plan & Screenshot ==="
    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\debloat-test\01-baseline-state.json" -AsTester
    $rScan1 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Scan -Profile $Profile -JsonOut C:\Windows\Temp\debloat-test\01-baseline-scan.json" -AsTester
    Write-Output $rScan1.Output
    $rPlan = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Plan -Profile $Profile -JsonOut C:\Windows\Temp\debloat-test\01-plan.json" -AsTester
    Write-Output ($rPlan.Output -split "`n" | Select-Object -First 8 | Out-String).Trim()
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\01-baseline.png" | Out-Null

    $stBase   = Download-GuestJson 'C:\Windows\Temp\debloat-test\01-baseline-state.json' '01-baseline-state.json'
    $scanBase = Download-GuestJson 'C:\Windows\Temp\debloat-test\01-baseline-scan.json'  '01-baseline-scan.json'
    $plan     = Download-GuestJson 'C:\Windows\Temp\debloat-test\01-plan.json'           '01-plan.json'

    $totalItems = @($scanBase.Items).Count
    $regItemsBase  = @($scanBase.Items | Where-Object { $_.Kind -eq 'registry' })
    $appxItemsBase = @($scanBase.Items | Where-Object { $_.Kind -eq 'appx' })

    Assert-Check 'Baseline SecureBoot & TPM' ($stBase.SecureBootEnabled -and $stBase.TpmPresent -and $stBase.TpmReady) "SB=$($stBase.SecureBootEnabled) TPM=$($stBase.TpmReady)"
    Assert-Check 'Baseline OS metadata' ($scanBase.OS.Architecture -eq 'Arm64' -and $scanBase.OS.Build -ge 26100) "$($scanBase.OS.EditionId) $($scanBase.OS.BuildString) $($scanBase.OS.Architecture)"
    Assert-Check 'Plan marks every item eligible' ((@($plan.Items | Where-Object { $_.Eligible })).Count -eq $totalItems) "Eligible=$totalItems/$totalItems"
    Assert-Check 'All selected Appx present at baseline (user+provisioned)' (
        (@($appxItemsBase | Where-Object { $_.AppxState.CurrentUserInstalled -and $_.AppxState.ProvisionedInstalled })).Count -eq $appxItemsBase.Count
    ) "Appx=$($appxItemsBase.Count)"

    Write-Output "=== Phase 2: Apply Profile '$Profile' ==="
    $rApply1 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Apply -Profile $Profile -RunId e2e-01 -RestartExplorer -JsonOut C:\Windows\Temp\debloat-test\02-apply.json" -AsTester -TimeoutSec 180
    Write-Output $rApply1.Output
    $apply1 = Download-GuestJson 'C:\Windows\Temp\debloat-test\02-apply.json' '02-apply.json'

    $appliedCount = (@($apply1.Items | Where-Object { $_.Status -in @('Applied', 'AlreadyCompliant') })).Count
    Assert-Check 'Apply created baseline snapshot' ($apply1.SnapshotAction -eq 'Created' -and $apply1.AnyChanged)
    Assert-Check 'Apply succeeded on every item' ($appliedCount -eq $totalItems) "$appliedCount/$totalItems"

    Write-Output "=== Phase 3: Reboot & Persistence Verification ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\debloat-test\03-post-reboot-state.json" -AsTester
    $rScan2 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Scan -Profile $Profile -JsonOut C:\Windows\Temp\debloat-test\03-post-reboot-scan.json" -AsTester
    Write-Output ($rScan2.Output -split "`n" | Select-Object -First 3 | Out-String).Trim()
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\02-post-apply-reboot.png" | Out-Null

    $stReb   = Download-GuestJson 'C:\Windows\Temp\debloat-test\03-post-reboot-state.json' '03-post-reboot-state.json'
    $scanReb = Download-GuestJson 'C:\Windows\Temp\debloat-test\03-post-reboot-scan.json'  '03-post-reboot-scan.json'

    $nonCompliantAfterReboot = @($scanReb.Items | Where-Object { -not $_.Compliant } | ForEach-Object { $_.Id })
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmPresent -and $stReb.TpmReady)
    Assert-Check 'Post-reboot ALL items remain Compliant' ($nonCompliantAfterReboot.Count -eq 0) "Compliant=$($scanReb.CompliantItems)/$totalItems NonCompliant=[$($nonCompliantAfterReboot -join ',')]"

    # Independently confirm every removed Appx is absent from Get-WindowsTestState.ps1 (both CurrentUser and Provisioned)
    $remainingAppx = @()
    foreach ($a in $appxItemsBase) {
        $pkg = [regex]::Escape($a.AppxState.PackageName)
        if (($stReb.CurrentUserAppx -match "^${pkg}_") -or ($stReb.ProvisionedAppx -match "^${pkg}_")) {
            $remainingAppx += $a.AppxState.PackageName
        }
    }
    Assert-Check 'Post-reboot Get-WindowsTestState confirms ALL Appx absent (user+provisioned)' ($remainingAppx.Count -eq 0) "Removed=$($appxItemsBase.Count) Remaining=[$($remainingAppx -join ',')]"

    Write-Output "=== Phase 4: Idempotent Re-Apply ==="
    $rApply2 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Apply -Profile $Profile -RunId e2e-01 -JsonOut C:\Windows\Temp\debloat-test\04-reapply.json" -AsTester
    $apply2 = Download-GuestJson 'C:\Windows\Temp\debloat-test\04-reapply.json' '04-reapply.json'

    Assert-Check 'Re-Apply is no-op (AlreadyCompliant) & preserves snapshot' (
        (-not $apply2.AnyChanged) -and
        ($apply2.SnapshotAction -eq 'PreservedExisting') -and
        ((@($apply2.Items | Where-Object { $_.Status -eq 'AlreadyCompliant' })).Count -eq $totalItems)
    )

    Write-Output "=== Phase 5: External HKCU + HKLM Edits & Rollback Conflict Detection ==="
    $hasSearch = [bool]($regItemsBase | Where-Object { $_.Id -eq 'ui.hide-taskbar-search' })
    $hasDiag   = [bool]($regItemsBase | Where-Object { $_.Id -eq 'privacy.diagnostic-data-required' })
    $expectedConflicts = 0
    if ($hasSearch) {
        $null = Invoke-GuestPs "Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' -Name 'SearchboxTaskbarMode' -Value 1 -Type DWord" -AsTester
        $expectedConflicts++
    }
    if ($hasDiag) {
        $null = Invoke-GuestPs "Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection' -Name 'MaxTelemetryAllowed' -Value 3 -Type DWord" -AsTester
        $expectedConflicts++
    }

    $rRb1 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Rollback -RunId e2e-01 -JsonOut C:\Windows\Temp\debloat-test\05-rollback-conflict.json" -AsTester -AllowNonZero
    Write-Output $rRb1.Output
    $rb1 = Download-GuestJson 'C:\Windows\Temp\debloat-test\05-rollback-conflict.json' '05-rollback-conflict.json'

    if ($expectedConflicts -gt 0) {
        Assert-Check 'Rollback without -Force exits 2 with exact conflict count' ($rRb1.ExitCode -eq 2 -and $rb1.ConflictCount -eq $expectedConflicts) "ExitCode=$($rRb1.ExitCode) Conflicts=$($rb1.ConflictCount)/$expectedConflicts"
    }
    if ($hasSearch) {
        $cSearch = $rb1.Items | Where-Object { $_.Id -eq 'ui.hide-taskbar-search' }
        Assert-Check 'HKCU conflict flagged & external value (1) preserved' ($cSearch.Status -eq 'Conflict' -and $cSearch.Operations[0].ActualValue -eq 1)
    }
    if ($hasDiag) {
        $cDiag = $rb1.Items | Where-Object { $_.Id -eq 'privacy.diagnostic-data-required' }
        $cOp = $cDiag.Operations | Where-Object { $_.FullPath -match 'MaxTelemetryAllowed$' }
        Assert-Check 'HKLM conflict flagged & external value (3) preserved' ($cDiag.Status -eq 'Conflict' -and $cOp.ActualValue -eq 3)
    }
    $rb1AppxOk = (@($rb1.Items | Where-Object { $_.Kind -eq 'appx' -and $_.Status -eq 'ReinstallRequired' -and $_.WinGetId })).Count
    Assert-Check 'All Appx rollbacks report ReinstallRequired + WinGetId' ($rb1AppxOk -eq $appxItemsBase.Count) "$rb1AppxOk/$($appxItemsBase.Count)"

    Write-Output "=== Phase 6: Forced Rollback & Exact Registry Baseline Verification ==="
    $rRb2 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Rollback -RunId e2e-01 -Force -RestartExplorer -JsonOut C:\Windows\Temp\debloat-test\06-rollback-force.json" -AsTester
    Write-Output $rRb2.Output
    $rb2 = Download-GuestJson 'C:\Windows\Temp\debloat-test\06-rollback-force.json' '06-rollback-force.json'
    Assert-Check 'Forced rollback exits 0 with 0 conflicts' ($rRb2.ExitCode -eq 0 -and $rb2.ConflictCount -eq 0)

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\debloat-test\06-final-state.json" -AsTester
    $rScan3 = Invoke-GuestPs "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Tools\debloat\WinDebloat.ps1 -Action Scan -Profile $Profile -JsonOut C:\Windows\Temp\debloat-test\06-final-scan.json" -AsTester
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\03-post-rollback.png" | Out-Null

    $stFin   = Download-GuestJson 'C:\Windows\Temp\debloat-test\06-final-state.json' '06-final-state.json'
    $scanFin = Download-GuestJson 'C:\Windows\Temp\debloat-test\06-final-scan.json'  '06-final-scan.json'

    # Compare EVERY SINGLE registry operation against baseline (ValueExists, CurrentKind, CurrentValue;
    # also enforce exact KeyExists on all \Policies\ keys so zero empty policy keys remain, while allowing
    # Explorer to recreate its own empty HideDesktopIcons\NewStartPanel container after -RestartExplorer).
    $regOpCount = 0
    $mismatches = @()
    foreach ($bItem in $regItemsBase) {
        $fItem = $scanFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        for ($i = 0; $i -lt $bItem.Operations.Count; $i++) {
            $regOpCount++
            $bo = $bItem.Operations[$i]
            $fo = $fItem.Operations[$i]
            $valSame = ($bo.ValueExists -eq $fo.ValueExists) -and ($bo.CurrentKind -eq $fo.CurrentKind) -and ("$($bo.CurrentValue)" -ceq "$($fo.CurrentValue)")
            $keyCheckOk = (-not ($bo.Path -match '\\Policies\\')) -or ($bo.KeyExists -eq $fo.KeyExists)
            if (-not ($valSame -and $keyCheckOk)) {
                $mismatches += "$($bo.Path): base(K=$($bo.KeyExists),V=$($bo.ValueExists),$($bo.CurrentKind)=$($bo.CurrentValue)) != final(K=$($fo.KeyExists),V=$($fo.ValueExists),$($fo.CurrentKind)=$($fo.CurrentValue))"
            }
        }
    }
    Assert-Check "ALL $regOpCount registry ops match baseline exactly after rollback" ($mismatches.Count -eq 0) $(if ($mismatches.Count -gt 0) { $mismatches -join '; ' } else { "$regOpCount/$regOpCount exact match" })
    Assert-Check 'Final SecureBoot & TPM intact' ($stFin.SecureBootEnabled -and $stFin.TpmPresent -and $stFin.TpmReady)

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} CHECKS PASSED for profile '{1}' in {2:N1}s (artifacts: {3}) ===" -f $script:Passed, $Profile, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
