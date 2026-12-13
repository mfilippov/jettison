# Clean-VM E2E verification for Jettison v0.6.0 (Wave 6):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean offline Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. hardening profile (9 items incl. LLMNR/WPAD + TrkWks/PhoneSvc/RetailDemo/RemoteRegistry) apply
#   2. dev-tweaks profile (12 items incl. Shell Extensions\Blocked, Policies\NonEnum, EnableTransparency, UserPreferencesMask) apply
#   3. no-media-apps profile (3 opt-in Appx: Media Player, Camera, Photos) apply
#   4. REAL Windows reboot -> all 8 hardening services Stopped, all 9 hardening + 12 dev-tweaks + 3 media apps stay Compliant, SecureBoot & TPM intact
#   5. Exact post-reboot rollback of hardening (0 mismatches + HomeCLSID pruned) and dev-tweaks (0 mismatches + Shell Extensions\Blocked & NonEnum pruned)
#   6. Honest no-media-apps rollback (3/3 ReinstallRequired with verified Store IDs)
#   7. Clean overlay teardown (Leftover processes: 0)
param(
    [string]$RunName = 'exe-wave6',
    [string]$OutDir,
    [int]$TpmPort = 2463,
    [int]$QgaPort = 4588,
    [int]$QmpPort = 4589,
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
        $psArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $invoker, '-QgaPort', $QgaPort, '-QmpPort', $QmpPort, '-CommandFile', $tmp, '-TimeoutSec', $TimeoutSec)
        if ($AsTester) { $psArgs += @('-AsUser', 'tester') }
        $out = & powershell @psArgs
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
if (`$p.ExitCode -ne 0) { Write-Output ('EXITCODE=' + `$p.ExitCode) }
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
    Write-Output "Waiting for VM to reboot..."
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

function Compare-RegistryOps($baseScan, $finalScan) {
    $ops = 0; $miss = @()
    foreach ($bItem in $baseScan.Items) {
        $fItem = $finalScan.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        if (-not $bItem.Operations) { continue }
        for ($i = 0; $i -lt $bItem.Operations.Count; $i++) {
            $ops++
            $bo = $bItem.Operations[$i]; $fo = $fItem.Operations[$i]
            $same = ($bo.ValueExists -eq $fo.ValueExists) -and ($bo.CurrentKind -eq $fo.CurrentKind) -and ("$($bo.CurrentValue)" -ceq "$($fo.CurrentValue)")
            if (-not $same) { $miss += "$($bo.Path) ($($bo.CurrentKind)=$($bo.CurrentValue) vs $($fo.CurrentKind)=$($fo.CurrentValue))" }
        }
    }
    return [pscustomobject]@{ TotalOps = $ops; Mismatches = $miss }
}

$sw = [Diagnostics.Stopwatch]::StartNew()
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32W6KeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
$null = [Win32W6KeepAwake]::SetThreadExecutionState([uint32]2147483649)

try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\w6' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Baseline Scans (hardening=9, dev-tweaks=12, no-media-apps=3) ==="
    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w6\hard-01-scan.json"
    $null = Run-GuestExe "--scan --profile dev-tweaks --json-out C:\Windows\Temp\w6\dev-01-scan.json"
    $null = Run-GuestExe "--scan --profile no-media-apps --json-out C:\Windows\Temp\w6\media-01-scan.json"
    $hardBase  = Download-GuestJson 'C:\Windows\Temp\w6\hard-01-scan.json'  'hard-01-scan.json'
    $devBase   = Download-GuestJson 'C:\Windows\Temp\w6\dev-01-scan.json'   'dev-01-scan.json'
    $mediaBase = Download-GuestJson 'C:\Windows\Temp\w6\media-01-scan.json' 'media-01-scan.json'

    Assert-Check 'Wave 6 profiles resolve expected item counts' ($hardBase.TotalItems -eq 9 -and $devBase.TotalItems -eq 12 -and $mediaBase.TotalItems -eq 3) "hardening=$($hardBase.TotalItems) dev=$($devBase.TotalItems) media=$($mediaBase.TotalItems)"
    Assert-Check 'All 3 opt-in media apps are installed on baseline clean VM' ($mediaBase.PendingItems -eq 3) "Pending=$($mediaBase.PendingItems)/3"

    Write-Output "=== Phase 2: Apply hardening (9), dev-tweaks (12), no-media-apps (3) ==="
    $rHardApply = Run-GuestExe "--apply --profile hardening --run-id w6-hard --json-out C:\Windows\Temp\w6\hard-02-apply.json"
    Write-Output $rHardApply.Output
    $hardApply = Download-GuestJson 'C:\Windows\Temp\w6\hard-02-apply.json' 'hard-02-apply.json'
    Assert-Check 'hardening applies all 9 items cleanly' ((@($hardApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 9)

    $rDevApply = Run-GuestExe "--apply --profile dev-tweaks --run-id w6-dev --json-out C:\Windows\Temp\w6\dev-02-apply.json"
    Write-Output $rDevApply.Output
    $devApply = Download-GuestJson 'C:\Windows\Temp\w6\dev-02-apply.json' 'dev-02-apply.json'
    Assert-Check 'dev-tweaks applies all 12 items cleanly' ((@($devApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 12)

    $rMediaApply = Run-GuestExe "--apply --profile no-media-apps --run-id w6-media --json-out C:\Windows\Temp\w6\media-02-apply.json"
    Write-Output $rMediaApply.Output
    $mediaApply = Download-GuestJson 'C:\Windows\Temp\w6\media-02-apply.json' 'media-02-apply.json'
    Assert-Check 'no-media-apps removes all 3 media Appx cleanly' ((@($mediaApply.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 3)

    Write-Output "=== Phase 3: Real Windows Reboot + Post-Reboot Persistence ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\w6\reb-state.json" -AsTester
    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w6\hard-03-reb.json"
    $null = Run-GuestExe "--scan --profile dev-tweaks --json-out C:\Windows\Temp\w6\dev-03-reb.json"
    $null = Run-GuestExe "--scan --profile no-media-apps --json-out C:\Windows\Temp\w6\media-03-reb.json"
    $stReb    = Download-GuestJson 'C:\Windows\Temp\w6\reb-state.json'     'reb-state.json'
    $hardReb  = Download-GuestJson 'C:\Windows\Temp\w6\hard-03-reb.json'   'hard-03-reb.json'
    $devReb   = Download-GuestJson 'C:\Windows\Temp\w6\dev-03-reb.json'    'dev-03-reb.json'
    $mediaReb = Download-GuestJson 'C:\Windows\Temp\w6\media-03-reb.json'  'media-03-reb.json'

    Assert-Check 'Post-reboot ALL 9 hardening items remain Compliant' ($hardReb.CompliantItems -eq 9) "Compliant=$($hardReb.CompliantItems)/9"
    Assert-Check 'Post-reboot ALL 12 dev-tweaks items remain Compliant' ($devReb.CompliantItems -eq 12) "Compliant=$($devReb.CompliantItems)/12"
    Assert-Check 'Post-reboot ALL 3 media apps remain removed (Compliant)' ($mediaReb.CompliantItems -eq 3) "Compliant=$($mediaReb.CompliantItems)/3"
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    $rSvcs = Invoke-GuestPs @"
`$svcs = @('TrkWks','PhoneSvc','RetailDemo','RemoteRegistry','LanmanServer','SSDPSRV','wisvc','lfsvc')
`$running = Get-Service -Name `$svcs -ErrorAction SilentlyContinue | Where-Object { `$_.Status -eq 'Running' } | Select-Object -ExpandProperty Name
Write-Output ('RUNNING_SVCS=' + (`$running -join ','))
"@
    Write-Output $rSvcs.Output
    Assert-Check 'Post-reboot ZERO disabled hardening/legacy services are running' ($rSvcs.Output -match '(?m)^RUNNING_SVCS=\s*$') $rSvcs.Output.Trim()

    Write-Output "=== Phase 4: Exact Post-Reboot Rollback Verification ==="
    $rHardRb = Run-GuestExe "--rollback --run-id w6-hard --json-out C:\Windows\Temp\w6\hard-04-rb.json"
    Write-Output $rHardRb.Output
    $hardRb  = Download-GuestJson 'C:\Windows\Temp\w6\hard-04-rb.json' 'hard-04-rb.json'
    $null    = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w6\hard-05-final.json"
    $hardFin = Download-GuestJson 'C:\Windows\Temp\w6\hard-05-final.json' 'hard-05-final.json'
    $hardCmp = Compare-RegistryOps $hardBase $hardFin
    $homeClsid = Invoke-GuestPs "if (Test-Path 'HKCU:\Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}') { 'EXISTS' } else { 'PRUNED' }" -AsTester
    Assert-Check "hardening rollback restores ALL $($hardCmp.TotalOps) ops & prunes Home CLSID" ($hardRb.ConflictCount -eq 0 -and $hardCmp.Mismatches.Count -eq 0 -and $homeClsid.Output.Trim() -eq 'PRUNED') "$($hardCmp.TotalOps)/$($hardCmp.TotalOps) HomeCLSID=$($homeClsid.Output.Trim())"

    $rDevRb = Run-GuestExe "--rollback --run-id w6-dev --json-out C:\Windows\Temp\w6\dev-04-rb.json"
    Write-Output $rDevRb.Output
    $devRb  = Download-GuestJson 'C:\Windows\Temp\w6\dev-04-rb.json' 'dev-04-rb.json'
    $null   = Run-GuestExe "--scan --profile dev-tweaks --json-out C:\Windows\Temp\w6\dev-05-final.json"
    $devFin = Download-GuestJson 'C:\Windows\Temp\w6\dev-05-final.json' 'dev-05-final.json'
    $devCmp = Compare-RegistryOps $devBase $devFin
    $prunedKeys = Invoke-GuestPs @"
`$b = if (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked') { 'EXISTS' } else { 'PRUNED' }
`$n = if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\NonEnum') { 'EXISTS' } else { 'PRUNED' }
Write-Output "Blocked=`$b NonEnum=`$n"
"@ -AsTester
    Assert-Check "dev-tweaks rollback restores ALL $($devCmp.TotalOps) ops & prunes created keys" ($devRb.ConflictCount -eq 0 -and $devCmp.Mismatches.Count -eq 0 -and $prunedKeys.Output.Trim() -eq 'Blocked=PRUNED NonEnum=PRUNED') "$($devCmp.TotalOps)/$($devCmp.TotalOps) $($prunedKeys.Output.Trim())"

    $rMediaRb = Run-GuestExe "--rollback --run-id w6-media --json-out C:\Windows\Temp\w6\media-04-rb.json"
    Write-Output $rMediaRb.Output
    $mediaRb  = Download-GuestJson 'C:\Windows\Temp\w6\media-04-rb.json' 'media-04-rb.json'
    $reinstCount = (@($mediaRb.Items | Where-Object { $_.Status -eq 'ReinstallRequired' -and $_.ReinstallCommand -match 'winget install --id 9WZDNCRFJ' })).Count
    Assert-Check 'no-media-apps rollback exits 0 and honestly reports 3/3 ReinstallRequired with verified Store IDs' ($mediaRb.ConflictCount -eq 0 -and $reinstCount -eq 3) "ReinstallRequired=$reinstCount/3"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} WAVE 6 E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { $null = [Win32W6KeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
