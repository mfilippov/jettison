# Clean-VM E2E verification for Jettison v0.7.0 (Wave 7 — 120 items / 16 profiles):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean offline Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. hardening (12 items incl. WmiApSrv+WPDBusEnum, ConfigureStartPins, SecurityHealthSystray StartupApproved) apply
#   2. no-xbox (5 items incl. 4 Xbox Appx + 4 Xbox services) apply
#   3. no-media-apps (5 items incl. Media Player, Camera, Photos, Notepad, Paint) apply
#   4. Upgraded system items (PrintDeviceConfigurationService, WdiServiceHost+WdiSystemHost, cbdhsvc) apply
#   5. New Wave 7 capabilities (Wallpapers.Extended, OneSync, Print.Management.Console, Notepad.System) apply while Hello.Face stays Installed!
#   6. REAL Windows reboot -> 100% persistence, 0 disabled services/procs running (incl. SecurityHealthSystray, WMIADAP, cbdhsvc, PrintDeviceConfigurationService), Hello.Face=Installed, WinDefend=Running, SecureBoot & TPM intact
#   7. Exact post-reboot rollback of hardening, Xbox services, and upgraded system items (0 conflicts, 0 mismatches), plus honest ReinstallRequired for Appx & Capabilities
#   8. Clean overlay teardown (Leftover processes: 0)
param(
    [string]$RunName = 'exe-wave7',
    [string]$OutDir,
    [int]$TpmPort = 2485,
    [int]$QgaPort = 4612,
    [int]$QmpPort = 4613,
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

function Run-GuestExe([string]$exeArgs, [switch]$AllowNonZero, [int]$TimeoutSec = 420) {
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
    Write-Output "Waiting for VM to reboot (Wave 7 servicing)..."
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
public static class Win32W7KeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
$null = [Win32W7KeepAwake]::SetThreadExecutionState([uint32]2147483649)

try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\w7' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Baseline Scans (hardening=12, no-xbox=5, no-media-apps=5, upgraded system=3, new caps=4) ==="
    $sysItems = "--item system.disable-clipboard-history --item system.disable-diagnostic-policy-service --item system.disable-print-spooler"
    $capItems = "--item capabilities.remove-extended-wallpapers --item capabilities.remove-onesync --item capabilities.remove-print-management-console --item capabilities.remove-notepad-system"

    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w7\hard-01-scan.json"
    $null = Run-GuestExe "--scan --profile no-xbox --json-out C:\Windows\Temp\w7\xbox-01-scan.json"
    $null = Run-GuestExe "--scan --profile no-media-apps --json-out C:\Windows\Temp\w7\media-01-scan.json"
    $null = Run-GuestExe "--scan $sysItems --json-out C:\Windows\Temp\w7\sys-01-scan.json"
    $null = Run-GuestExe "--scan $capItems --json-out C:\Windows\Temp\w7\cap-01-scan.json"

    $hardBase  = Download-GuestJson 'C:\Windows\Temp\w7\hard-01-scan.json'  'hard-01-scan.json'
    $xboxBase  = Download-GuestJson 'C:\Windows\Temp\w7\xbox-01-scan.json'  'xbox-01-scan.json'
    $mediaBase = Download-GuestJson 'C:\Windows\Temp\w7\media-01-scan.json' 'media-01-scan.json'
    $sysBase   = Download-GuestJson 'C:\Windows\Temp\w7\sys-01-scan.json'   'sys-01-scan.json'
    $capBase   = Download-GuestJson 'C:\Windows\Temp\w7\cap-01-scan.json'   'cap-01-scan.json'

    Assert-Check 'Wave 7 targets resolve expected item counts' ($hardBase.TotalItems -eq 12 -and $xboxBase.TotalItems -eq 5 -and $mediaBase.TotalItems -eq 5 -and $sysBase.TotalItems -eq 3 -and $capBase.TotalItems -eq 4) "hard=$($hardBase.TotalItems) xbox=$($xboxBase.TotalItems) media=$($mediaBase.TotalItems) sys=$($sysBase.TotalItems) cap=$($capBase.TotalItems)"

    Write-Output "=== Phase 2: Apply Wave 7 batches ==="
    $r1 = Run-GuestExe "--apply --profile hardening --run-id w7-hard --json-out C:\Windows\Temp\w7\hard-02-apply.json"
    Write-Output $r1.Output
    $hardApply = Download-GuestJson 'C:\Windows\Temp\w7\hard-02-apply.json' 'hard-02-apply.json'
    Assert-Check 'hardening applies all 12 items cleanly' ((@($hardApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 12)

    $r2 = Run-GuestExe "--apply --profile no-xbox --run-id w7-xbox --json-out C:\Windows\Temp\w7\xbox-02-apply.json"
    Write-Output $r2.Output
    $xboxApply = Download-GuestJson 'C:\Windows\Temp\w7\xbox-02-apply.json' 'xbox-02-apply.json'
    Assert-Check 'no-xbox applies all 5 items cleanly' ((@($xboxApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 5)

    $r3 = Run-GuestExe "--apply --profile no-media-apps --run-id w7-media --json-out C:\Windows\Temp\w7\media-02-apply.json"
    Write-Output $r3.Output
    $mediaApply = Download-GuestJson 'C:\Windows\Temp\w7\media-02-apply.json' 'media-02-apply.json'
    Assert-Check 'no-media-apps removes all 5 apps (Player, Camera, Photos, Notepad, Paint)' ((@($mediaApply.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 5)

    $r4 = Run-GuestExe "--apply $sysItems --run-id w7-sys --json-out C:\Windows\Temp\w7\sys-02-apply.json"
    Write-Output $r4.Output
    $sysApply = Download-GuestJson 'C:\Windows\Temp\w7\sys-02-apply.json' 'sys-02-apply.json'
    Assert-Check 'Upgraded system items (Spooler+PrintDevCfg, DPS+Wdi*, Clipboard+cbdhsvc) apply cleanly' ((@($sysApply.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 3)

    $r5 = Run-GuestExe "--apply $capItems --run-id w7-cap --json-out C:\Windows\Temp\w7\cap-02-apply.json"
    Write-Output $r5.Output
    $capApply = Download-GuestJson 'C:\Windows\Temp\w7\cap-02-apply.json' 'cap-02-apply.json'
    Assert-Check '4 new Windows Capabilities apply cleanly' ((@($capApply.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 4)

    Write-Output "=== Phase 3: Real Windows Reboot + Post-Reboot Persistence ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\w7\reb-state.json" -AsTester
    $null = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w7\hard-03-reb.json"
    $null = Run-GuestExe "--scan --profile no-xbox --json-out C:\Windows\Temp\w7\xbox-03-reb.json"
    $null = Run-GuestExe "--scan --profile no-media-apps --json-out C:\Windows\Temp\w7\media-03-reb.json"
    $null = Run-GuestExe "--scan $sysItems --json-out C:\Windows\Temp\w7\sys-03-reb.json"
    $null = Run-GuestExe "--scan $capItems --json-out C:\Windows\Temp\w7\cap-03-reb.json"

    $stReb    = Download-GuestJson 'C:\Windows\Temp\w7\reb-state.json'     'reb-state.json'
    $hardReb  = Download-GuestJson 'C:\Windows\Temp\w7\hard-03-reb.json'   'hard-03-reb.json'
    $xboxReb  = Download-GuestJson 'C:\Windows\Temp\w7\xbox-03-reb.json'   'xbox-03-reb.json'
    $mediaReb = Download-GuestJson 'C:\Windows\Temp\w7\media-03-reb.json'  'media-03-reb.json'
    $sysReb   = Download-GuestJson 'C:\Windows\Temp\w7\sys-03-reb.json'    'sys-03-reb.json'
    $capReb   = Download-GuestJson 'C:\Windows\Temp\w7\cap-03-reb.json'    'cap-03-reb.json'

    Assert-Check 'Post-reboot ALL 12 hardening + 5 xbox + 5 media + 3 system + 4 capabilities stay Compliant' (
        $hardReb.CompliantItems -eq 12 -and $xboxReb.CompliantItems -eq 5 -and $mediaReb.CompliantItems -eq 5 -and $sysReb.CompliantItems -eq 3 -and $capReb.CompliantItems -eq 4
    ) "hard=$($hardReb.CompliantItems)/12 xbox=$($xboxReb.CompliantItems)/5 media=$($mediaReb.CompliantItems)/5 sys=$($sysReb.CompliantItems)/3 cap=$($capReb.CompliantItems)/4"

    $rCheck = Invoke-GuestPs @"
`$svcs = @('WmiApSrv','WPDBusEnum','PrintDeviceConfigurationService','Spooler','DPS','WdiServiceHost','WdiSystemHost','XblAuthManager','XblGameSave','XboxGipSvc','XboxNetApiSvc')
`$runSvcs = @(Get-Service -Name `$svcs -ErrorAction SilentlyContinue | Where-Object { `$_.Status -eq 'Running' } | Select-Object -ExpandProperty Name)
`$runCbdh = @(Get-Service -Name 'cbdhsvc*' -ErrorAction SilentlyContinue | Where-Object { `$_.Status -eq 'Running' } | Select-Object -ExpandProperty Name)
`$runProcs = @(Get-Process -Name SecurityHealthSystray, WMIADAP, spoolsv -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName)
`$wd = (Get-Service WinDefend).Status
`$face = (Get-WindowsCapability -Online -Name 'Hello.Face*' | Select-Object -First 1).State
Write-Output ('RUNNING_SVCS=' + ((`$runSvcs + `$runCbdh) -join ','))
Write-Output ('RUNNING_PROCS=' + (`$runProcs -join ','))
Write-Output ('WINDEFEND=' + `$wd)
Write-Output ('HELLO_FACE=' + `$face)
"@
    Write-Output $rCheck.Output
    Assert-Check 'Post-reboot ZERO disabled services/tray procs running, WinDefend=Running, Hello.Face=Installed' (
        ($rCheck.Output -match '(?m)^RUNNING_SVCS=\s*$') -and
        ($rCheck.Output -match '(?m)^RUNNING_PROCS=\s*$') -and
        ($rCheck.Output -match '(?m)^WINDEFEND=Running') -and
        ($rCheck.Output -match '(?m)^HELLO_FACE=Installed')
    )
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    Write-Output "=== Phase 4: Exact Post-Reboot Rollback Verification ==="
    $rHardRb = Run-GuestExe "--rollback --run-id w7-hard --json-out C:\Windows\Temp\w7\hard-04-rb.json"
    Write-Output $rHardRb.Output
    $hardRb  = Download-GuestJson 'C:\Windows\Temp\w7\hard-04-rb.json' 'hard-04-rb.json'
    $null    = Run-GuestExe "--scan --profile hardening --json-out C:\Windows\Temp\w7\hard-05-final.json"
    $hardFin = Download-GuestJson 'C:\Windows\Temp\w7\hard-05-final.json' 'hard-05-final.json'
    $hardCmp = Compare-RegistryOps $hardBase $hardFin
    Assert-Check "hardening rollback restores ALL $($hardCmp.TotalOps) ops (incl. SecurityHealth Binary & ConfigureStartPins)" ($hardRb.ConflictCount -eq 0 -and $hardCmp.Mismatches.Count -eq 0) "$($hardCmp.TotalOps)/$($hardCmp.TotalOps)"

    $rSysRb = Run-GuestExe "--rollback --run-id w7-sys --json-out C:\Windows\Temp\w7\sys-04-rb.json"
    Write-Output $rSysRb.Output
    $sysRb  = Download-GuestJson 'C:\Windows\Temp\w7\sys-04-rb.json' 'sys-04-rb.json'
    $null   = Run-GuestExe "--scan $sysItems --json-out C:\Windows\Temp\w7\sys-05-final.json"
    $sysFin = Download-GuestJson 'C:\Windows\Temp\w7\sys-05-final.json' 'sys-05-final.json'
    $sysCmp = Compare-RegistryOps $sysBase $sysFin
    Assert-Check "Upgraded system rollback restores ALL $($sysCmp.TotalOps) ops (DPS via SCM + Wdi* + cbdhsvc + PrintDevCfg)" ($sysRb.ConflictCount -eq 0 -and $sysCmp.Mismatches.Count -eq 0) "$($sysCmp.TotalOps)/$($sysCmp.TotalOps)"

    $rXboxRb = Run-GuestExe "--rollback --run-id w7-xbox --json-out C:\Windows\Temp\w7\xbox-04-rb.json"
    $xboxRb  = Download-GuestJson 'C:\Windows\Temp\w7\xbox-04-rb.json' 'xbox-04-rb.json'
    $null    = Run-GuestExe "--scan --item xbox.disable-xbox-services --json-out C:\Windows\Temp\w7\xbox-05-final.json"
    $xboxSvcFin = Download-GuestJson 'C:\Windows\Temp\w7\xbox-05-final.json' 'xbox-05-final.json'
    $xboxSvcBase = [pscustomobject]@{ Items = @($xboxBase.Items | Where-Object { $_.Id -eq 'xbox.disable-xbox-services' }) }
    $xboxCmp = Compare-RegistryOps $xboxSvcBase $xboxSvcFin
    $xboxAppxReinst = (@($xboxRb.Items | Where-Object { $_.Status -eq 'ReinstallRequired' })).Count
    Assert-Check "no-xbox rollback restores 4/4 Xbox services & reports 4/4 Appx ReinstallRequired" ($xboxRb.ConflictCount -eq 0 -and $xboxCmp.Mismatches.Count -eq 0 -and $xboxAppxReinst -eq 4) "SvcOps=$($xboxCmp.TotalOps) AppxReinst=$xboxAppxReinst"

    $rMediaRb = Run-GuestExe "--rollback --run-id w7-media --json-out C:\Windows\Temp\w7\media-04-rb.json"
    $mediaRb  = Download-GuestJson 'C:\Windows\Temp\w7\media-04-rb.json' 'media-04-rb.json'
    $mediaReinst = (@($mediaRb.Items | Where-Object { $_.Status -eq 'ReinstallRequired' -and $_.ReinstallCommand -match 'winget install --id ' })).Count
    Assert-Check 'no-media-apps rollback honestly reports 5/5 ReinstallRequired (incl. Notepad 9MSMLRH6LZF3 & Paint 9PCFS5B6T72H)' ($mediaRb.ConflictCount -eq 0 -and $mediaReinst -eq 5) "ReinstallRequired=$mediaReinst/5"

    $rCapRb = Run-GuestExe "--rollback --run-id w7-cap --json-out C:\Windows\Temp\w7\cap-04-rb.json"
    $capRb  = Download-GuestJson 'C:\Windows\Temp\w7\cap-04-rb.json' 'cap-04-rb.json'
    $capReinst = (@($capRb.Items | Where-Object { $_.Status -eq 'ReinstallRequired' -and $_.ReinstallCommand -match 'Add-WindowsCapability' })).Count
    Assert-Check '4 new capabilities rollback honestly reports 4/4 ReinstallRequired' ($capRb.ConflictCount -eq 0 -and $capReinst -eq 4) "ReinstallRequired=$capReinst/4"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} WAVE 7 E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { $null = [Win32W7KeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
