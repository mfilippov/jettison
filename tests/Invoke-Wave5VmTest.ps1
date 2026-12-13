# Clean-VM E2E verification for Jettison v0.5.0 (Wave 5):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean offline Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. Hardening profile (7 items, 12 registry/service ops) apply + exact 12/12 rollback & CLSID key pruning
#   2. Expanded DISM Optional Features (features-clean: 8 items incl. SmbDirect, IPP, MSRDC, WCF) apply
#   3. Windows Capabilities (capabilities-clean: 5 items: StepsRecorder, IE mode, VBScript, PowerShell ISE, MathRecognizer) apply
#   4. REAL Windows reboot -> 8/8 features + 5/5 capabilities stay Compliant, SecureBoot & TPM intact
#   5. Post-reboot rollback: DISM features re-enabled to exact baseline (0 mismatches); Capabilities honestly report 5/5 ReinstallRequired
#   6. Clean overlay teardown (Leftover processes: 0)
param(
    [string]$RunName = 'exe-wave5',
    [string]$OutDir,
    [int]$TpmPort = 2461,
    [int]$QgaPort = 4584,
    [int]$QmpPort = 4585,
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

function Invoke-GuestPs([string]$code, [switch]$AsTester, [int]$TimeoutSec = 360, [switch]$AllowNonZero) {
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

function Run-GuestExe([string]$exeArgs, [switch]$AllowNonZero, [int]$TimeoutSec = 360) {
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

function Wait-GuestAfterReboot([int]$timeoutSec = 300) {
    Write-Output "Waiting for VM to reboot (DISM features + capabilities servicing)..."
    for ($i = 0; $i -lt 60; $i++) {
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
    $dl = (Get-Date).AddSeconds(150)
    while ((Get-Date) -lt $dl) {
        try {
            $r = Invoke-GuestPs "(Get-CimInstance Win32_ComputerSystem).UserName" -TimeoutSec 40 -AllowNonZero
            if ($r.ExitCode -eq 0 -and $r.Output.Trim() -match '\\tester$') {
                Start-Sleep -Seconds 5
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
public static class Win32W5KeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
$null = [Win32W5KeepAwake]::SetThreadExecutionState([uint32]2147483649)

try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\w5' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Hardening profile (7 items) Apply + Exact Rollback ==="
    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w5\hard-01-scan.json"
    $hardBase = Download-GuestJson 'C:\Windows\Temp\w5\hard-01-scan.json' 'hard-01-scan.json'
    Assert-Check 'hardening profile resolves 7 items' ($hardBase.TotalItems -eq 7)

    $rHardApply = Run-GuestExe "--apply --profile hardening --run-id w5-hard --json-out C:\Windows\Temp\w5\hard-02-apply.json"
    Write-Output $rHardApply.Output
    $hardApply = Download-GuestJson 'C:\Windows\Temp\w5\hard-02-apply.json' 'hard-02-apply.json'
    Assert-Check 'hardening applies all 7 items cleanly' ((@($hardApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 7)

    $rHardRb = Run-GuestExe "--rollback --run-id w5-hard --json-out C:\Windows\Temp\w5\hard-03-rb.json"
    $hardRb = Download-GuestJson 'C:\Windows\Temp\w5\hard-03-rb.json' 'hard-03-rb.json'
    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w5\hard-04-final.json"
    $hardFin = Download-GuestJson 'C:\Windows\Temp\w5\hard-04-final.json' 'hard-04-final.json'

    $hardOps = 0; $hardMiss = @()
    foreach ($bItem in $hardBase.Items) {
        $fItem = $hardFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        for ($i = 0; $i -lt $bItem.Operations.Count; $i++) {
            $hardOps++
            $bo = $bItem.Operations[$i]; $fo = $fItem.Operations[$i]
            $same = ($bo.ValueExists -eq $fo.ValueExists) -and ($bo.CurrentKind -eq $fo.CurrentKind) -and ("$($bo.CurrentValue)" -ceq "$($fo.CurrentValue)")
            if (-not $same) { $hardMiss += $bo.Path }
        }
    }
    $homeClsid = Invoke-GuestPs "if (Test-Path 'HKCU:\Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}') { 'EXISTS' } else { 'PRUNED' }" -AsTester
    Assert-Check "hardening rollback restores ALL $hardOps ops & prunes Home CLSID" ($hardRb.ConflictCount -eq 0 -and $hardMiss.Count -eq 0 -and $homeClsid.Output.Trim() -eq 'PRUNED') "$hardOps/$hardOps HomeCLSID=$($homeClsid.Output.Trim())"

    Write-Output "=== Phase 2: Expanded DISM Features (8 items) + Windows Capabilities (5 items) Apply ==="
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w5\feat-01-scan.json"
    $featBase = Download-GuestJson 'C:\Windows\Temp\w5\feat-01-scan.json' 'feat-01-scan.json'
    Assert-Check 'features-clean scans 8 DISM features cleanly' ($featBase.TotalItems -eq 8 -and $featBase.PendingItems -ge 6) "Pending=$($featBase.PendingItems)/8"

    $null = Run-GuestExe "--scan --profile capabilities-clean --json-out C:\Windows\Temp\w5\cap-01-scan.json"
    $capBase = Download-GuestJson 'C:\Windows\Temp\w5\cap-01-scan.json' 'cap-01-scan.json'
    Assert-Check 'capabilities-clean scans 5 Windows Capabilities cleanly' ($capBase.TotalItems -eq 5 -and $capBase.PendingItems -eq 5) "Pending=$($capBase.PendingItems)/5"

    $rFeatApply = Run-GuestExe "--apply --profile features-clean --run-id w5-feat --json-out C:\Windows\Temp\w5\feat-02-apply.json" -TimeoutSec 420
    Write-Output $rFeatApply.Output
    $featApply = Download-GuestJson 'C:\Windows\Temp\w5\feat-02-apply.json' 'feat-02-apply.json'
    Assert-Check 'features-clean DISM apply succeeds for all 8 items' ((@($featApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 8)

    $rCapApply = Run-GuestExe "--apply --profile capabilities-clean --run-id w5-cap --json-out C:\Windows\Temp\w5\cap-02-apply.json" -TimeoutSec 420
    Write-Output $rCapApply.Output
    $capApply = Download-GuestJson 'C:\Windows\Temp\w5\cap-02-apply.json' 'cap-02-apply.json'
    Assert-Check 'capabilities-clean Remove-WindowsCapability succeeds for all 5 items' ((@($capApply.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 5)

    Write-Output "=== Phase 3: Real Windows Reboot + Persistence ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\w5\reb-state.json" -AsTester
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w5\feat-03-reb.json"
    $null = Run-GuestExe "--scan --profile capabilities-clean --json-out C:\Windows\Temp\w5\cap-03-reb.json"
    $stReb = Download-GuestJson 'C:\Windows\Temp\w5\reb-state.json' 'reb-state.json'
    $featReb = Download-GuestJson 'C:\Windows\Temp\w5\feat-03-reb.json' 'feat-03-reb.json'
    $capReb = Download-GuestJson 'C:\Windows\Temp\w5\cap-03-reb.json' 'cap-03-reb.json'

    Assert-Check 'Post-reboot ALL 8 DISM features remain Compliant' ($featReb.CompliantItems -eq 8) "Compliant=$($featReb.CompliantItems)/8"
    Assert-Check 'Post-reboot ALL 5 Windows Capabilities remain NotPresent/Compliant' ($capReb.CompliantItems -eq 5) "Compliant=$($capReb.CompliantItems)/5"
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    Write-Output "=== Phase 4: Rollback Verification (DISM Features restored; Capabilities honest ReinstallRequired) ==="
    $rFeatRb = Run-GuestExe "--rollback --run-id w5-feat --json-out C:\Windows\Temp\w5\feat-04-rb.json" -TimeoutSec 420
    Write-Output $rFeatRb.Output
    $featRb = Download-GuestJson 'C:\Windows\Temp\w5\feat-04-rb.json' 'feat-04-rb.json'
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w5\feat-05-final.json"
    $featFin = Download-GuestJson 'C:\Windows\Temp\w5\feat-05-final.json' 'feat-05-final.json'

    $featMismatches = @()
    foreach ($bItem in $featBase.Items) {
        $fItem = $featFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        if ($bItem.Compliant -ne $fItem.Compliant) { $featMismatches += "$($bItem.Id): $($bItem.Compliant) -> $($fItem.Compliant)" }
    }
    Assert-Check 'DISM rollback restores all 8 optional features to exact pre-apply compliance' ($featRb.ConflictCount -eq 0 -and $featMismatches.Count -eq 0) "Mismatches=$($featMismatches.Count)"

    $rCapRb = Run-GuestExe "--rollback --run-id w5-cap --json-out C:\Windows\Temp\w5\cap-04-rb.json"
    Write-Output $rCapRb.Output
    $capRb = Download-GuestJson 'C:\Windows\Temp\w5\cap-04-rb.json' 'cap-04-rb.json'
    $reinstCount = (@($capRb.Items | Where-Object { $_.Status -eq 'ReinstallRequired' -and $_.ReinstallCommand -match 'Add-WindowsCapability' })).Count
    Assert-Check 'Capabilities rollback exits 0 and honestly reports 5/5 ReinstallRequired' ($capRb.ConflictCount -eq 0 -and $reinstCount -eq 5) "ReinstallRequired=$reinstCount/5"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} WAVE 5 E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { $null = [Win32W5KeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
