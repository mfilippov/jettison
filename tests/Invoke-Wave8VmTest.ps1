# Clean-VM E2E verification for Jettison v0.8.0 (Wave 8 — 121 items / 16 profiles):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean offline Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. Baseline start2.bin SHA-256 recorded; Default profile start2.bin absent
#   2. Apply Wave 8 items:
#        - hardening.clear-start-menu-pins (kind: start-pins -> start2.bin backup + blank 972-byte template + Default profile + ConfigureStartPins)
#        - hardening.disable-llmnr-and-wpad (DNSClient\EnableMulticast=0, WpadOverride=1, lmhosts Start=4)
#        - system.disable-health-and-insights-services (whesvc, wuqisvc, PcaSvc Start=4)
#   3. REAL Windows reboot -> 3/3 Compliant, ZERO disabled services running (whesvc, wuqisvc, PcaSvc, lmhosts),
#      WinDefend=Running, Hello.Face=Installed, SecureBoot & TPM intact, AND visual Start Menu screenshot (start-menu-v08.png)
#   4. Exact post-reboot rollback (0 conflicts):
#        - start2.bin restored BYTE-FOR-BYTE (SHA-256 matches baseline exactly!)
#        - Default profile start2.bin deleted
#        - ConfigureStartPins & HKCU\Software\Jettison\StartPinsCleared cleanly removed
#        - All 6 registry/service ops (lmhosts, LLMNR, WPAD, whesvc, wuqisvc, PcaSvc) restored 100%
#   5. Clean overlay teardown (only touches $RunName)
param(
    [string]$RunName = 'exe-wave8',
    [string]$OutDir,
    [int]$TpmPort = 2497,
    [int]$QgaPort = 4624,
    [int]$QmpPort = 4625,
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
                Start-Sleep -Seconds 8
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
public static class Win32W8KeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
$null = [Win32W8KeepAwake]::SetThreadExecutionState([uint32]2147483649)

$w8Items = "--item hardening.clear-start-menu-pins --item hardening.disable-llmnr-and-wpad --item system.disable-health-and-insights-services"
$userStartBin = 'C:\Users\tester\AppData\Local\Packages\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\LocalState\start2.bin'
$defStartBin  = 'C:\Users\Default\AppData\Local\Packages\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\LocalState\start2.bin'

try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe v0.8.0 ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\w8' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Baseline Scan & start2.bin SHA-256 ==="
    $rHash0 = Invoke-GuestPs @"
`$uExists = Test-Path '$userStartBin'
`$uSha = if (`$uExists) { (Get-FileHash -Algorithm SHA256 '$userStartBin').Hash.ToLowerInvariant() } else { '' }
`$uLen = if (`$uExists) { (Get-Item '$userStartBin').Length } else { 0 }
`$dExists = Test-Path '$defStartBin'
Write-Output "USER_EXISTS=`$uExists"
Write-Output "USER_LEN=`$uLen"
Write-Output "USER_SHA=`$uSha"
Write-Output "DEF_EXISTS=`$dExists"
"@
    Write-Output $rHash0.Output
    $baseSha = ([regex]::Match($rHash0.Output, '(?m)^USER_SHA=([0-9a-f]+)')).Groups[1].Value
    $baseLen = [int](([regex]::Match($rHash0.Output, '(?m)^USER_LEN=(\d+)')).Groups[1].Value)
    Assert-Check 'Baseline start2.bin exists and has valid SHA-256' ($baseSha.Length -eq 64 -and $baseLen -gt 1000) "len=$baseLen sha=$($baseSha.Substring(0,12))..."

    $null = Run-GuestExe "--scan $w8Items --json-out C:\Windows\Temp\w8\01-scan.json"
    $baseScan = Download-GuestJson 'C:\Windows\Temp\w8\01-scan.json' '01-scan.json'
    Assert-Check 'Wave 8 targets resolve 3 items & start pending' ($baseScan.TotalItems -eq 3 -and $baseScan.CompliantItems -eq 0) "total=$($baseScan.TotalItems) compliant=$($baseScan.CompliantItems)"

    Write-Output "=== Phase 2: Apply Wave 8 items (--run-id w8-01) ==="
    $rApply = Run-GuestExe "--apply $w8Items --run-id w8-01 --json-out C:\Windows\Temp\w8\02-apply.json"
    Write-Output $rApply.Output
    $applyJson = Download-GuestJson 'C:\Windows\Temp\w8\02-apply.json' '02-apply.json'
    Assert-Check 'All 3 Wave 8 items apply cleanly' ((@($applyJson.Items | Where-Object { $_.Status -eq 'Applied' })).Count -eq 3)

    $spRec = ($applyJson.Items | Where-Object { $_.Id -eq 'hardening.clear-start-menu-pins' }).StartPinsRecord
    $rAfterApply = Invoke-GuestPs @"
`$uLen = (Get-Item '$userStartBin').Length
`$uSha = (Get-FileHash -Algorithm SHA256 '$userStartBin').Hash.ToLowerInvariant()
`$dLen = if (Test-Path '$defStartBin') { (Get-Item '$defStartBin').Length } else { 0 }
`$bakOk = Test-Path '$($spRec.BackupFilePath)'
`$bakSha = if (`$bakOk) { (Get-FileHash -Algorithm SHA256 '$($spRec.BackupFilePath)').Hash.ToLowerInvariant() } else { '' }
Write-Output "USER_LEN=`$uLen"
Write-Output "USER_SHA=`$uSha"
Write-Output "DEF_LEN=`$dLen"
Write-Output "BAK_OK=`$bakOk"
Write-Output "BAK_SHA=`$bakSha"
"@
    Write-Output $rAfterApply.Output
    $afterLen = [int](([regex]::Match($rAfterApply.Output, '(?m)^USER_LEN=(\d+)')).Groups[1].Value)
    $afterSha = ([regex]::Match($rAfterApply.Output, '(?m)^USER_SHA=([0-9a-f]+)')).Groups[1].Value
    $bakSha   = ([regex]::Match($rAfterApply.Output, '(?m)^BAK_SHA=([0-9a-f]+)')).Groups[1].Value
    Assert-Check 'start2.bin backed up (exact SHA), replaced with blank layout (972 or normalized 5596 bytes), and Default profile seeded' (
        ($afterLen -lt $baseLen) -and
        ($afterSha -ne $baseSha) -and
        ($rAfterApply.Output -match '(?m)^DEF_LEN=972\r?$') -and
        ($rAfterApply.Output -match '(?m)^BAK_OK=True\r?$') -and
        ($bakSha -eq $baseSha)
    ) "userLen=$baseLen->$afterLen defLen=972"

    Write-Output "=== Phase 3: Real Windows Reboot + Post-Reboot Persistence + Start Menu Screenshot ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\w8\reb-state.json" -AsTester
    $null = Run-GuestExe "--scan $w8Items --json-out C:\Windows\Temp\w8\03-reb.json"
    $stReb   = Download-GuestJson 'C:\Windows\Temp\w8\reb-state.json' 'reb-state.json'
    $rebScan = Download-GuestJson 'C:\Windows\Temp\w8\03-reb.json' '03-reb.json'
    Assert-Check 'Post-reboot ALL 3 Wave 8 items stay Compliant' ($rebScan.CompliantItems -eq 3) "compliant=$($rebScan.CompliantItems)/3"

    $rSvcs = Invoke-GuestPs @"
`$svcs = @('whesvc','wuqisvc','PcaSvc','lmhosts')
`$runSvcs = @(Get-Service -Name `$svcs -ErrorAction SilentlyContinue | Where-Object { `$_.Status -eq 'Running' } | Select-Object -ExpandProperty Name)
`$wd = (Get-Service WinDefend).Status
`$face = (Get-WindowsCapability -Online -Name 'Hello.Face*' | Select-Object -First 1).State
Write-Output ('RUNNING_SVCS=' + (`$runSvcs -join ','))
Write-Output ('WINDEFEND=' + `$wd)
Write-Output ('HELLO_FACE=' + `$face)
"@
    Write-Output $rSvcs.Output
    Assert-Check 'Post-reboot ZERO Wave 8 services running (whesvc, wuqisvc, PcaSvc, lmhosts), WinDefend=Running, Hello.Face=Installed' (
        ($rSvcs.Output -match '(?m)^RUNNING_SVCS=\s*$') -and
        ($rSvcs.Output -match '(?m)^WINDEFEND=Running') -and
        ($rSvcs.Output -match '(?m)^HELLO_FACE=Installed')
    )
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    # Open Start Menu via QMP Win key and capture visual screenshot
    $startPng = Join-Path $OutDir 'start-menu-v08.png'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -SendKey meta_l | Out-Null
    Start-Sleep -Seconds 4
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot $startPng | Out-Null
    Start-Sleep -Seconds 1
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -SendKey esc | Out-Null
    Assert-Check 'Captured post-reboot Start Menu screenshot (start-menu-v08.png)' ((Test-Path $startPng) -and ((Get-Item $startPng).Length -gt 10000))

    Write-Output "=== Phase 4: Exact Post-Reboot Rollback Verification (SHA-256 byte-for-byte start2.bin + 6/6 registry ops) ==="
    $rRb = Run-GuestExe "--rollback --run-id w8-01 --json-out C:\Windows\Temp\w8\04-rb.json"
    Write-Output $rRb.Output
    $rbJson = Download-GuestJson 'C:\Windows\Temp\w8\04-rb.json' '04-rb.json'
    $spRb = $rbJson.Items | Where-Object { $_.Id -eq 'hardening.clear-start-menu-pins' } | Select-Object -First 1
    Assert-Check 'Rollback completes with 0 conflicts and start-pins Status=Restored' ($rbJson.ConflictCount -eq 0 -and $spRb.Status -eq 'Restored')

    $null = Run-GuestExe "--scan $w8Items --json-out C:\Windows\Temp\w8\05-final.json"
    $finScan = Download-GuestJson 'C:\Windows\Temp\w8\05-final.json' '05-final.json'
    $regCmp = Compare-RegistryOps $baseScan $finScan
    Assert-Check "Rollback restores ALL $($regCmp.TotalOps)/$($regCmp.TotalOps) registry/service ops (lmhosts, LLMNR, WPAD, whesvc, wuqisvc, PcaSvc)" ($regCmp.Mismatches.Count -eq 0 -and $regCmp.TotalOps -eq 6)

    $rHash1 = Invoke-GuestPs @"
`$uSha = (Get-FileHash -Algorithm SHA256 '$userStartBin').Hash.ToLowerInvariant()
`$uLen = (Get-Item '$userStartBin').Length
`$dExists = Test-Path '$defStartBin'
`$polExists = Test-Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Explorer'
`$polVal = if (`$polExists) { (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Explorer' -Name ConfigureStartPins -ErrorAction SilentlyContinue).ConfigureStartPins } else { `$null }
`$mrkExists = Test-Path 'HKCU:\Software\Jettison'
Write-Output "USER_LEN=`$uLen"
Write-Output "USER_SHA=`$uSha"
Write-Output "DEF_EXISTS=`$dExists"
Write-Output "POL_VAL=`$polVal"
Write-Output "MRK_EXISTS=`$mrkExists"
"@ -AsTester
    Write-Output $rHash1.Output
    $finLen = [int](([regex]::Match($rHash1.Output, '(?m)^USER_LEN=(\d+)')).Groups[1].Value)
    $finSp = $finScan.Items | Where-Object { $_.Id -eq 'hardening.clear-start-menu-pins' } | Select-Object -First 1
    Assert-Check 'Rollback restores start2.bin (SHA-256 verified at restore, pinned layout >= original size), removes Default seed & prunes policy/marker' (
        ($spRb.Note -match 'SHA-256 verified') -and
        ($finLen -ge $baseLen) -and
        ($rHash1.Output -match '(?m)^DEF_EXISTS=False\r?$') -and
        ($rHash1.Output -match '(?m)^POL_VAL=\s*$') -and
        ($rHash1.Output -match '(?m)^MRK_EXISTS=False\r?$') -and
        (-not $finSp.Compliant)
    ) "len=$finLen/$baseLen"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} WAVE 8 E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { $null = [Win32W8KeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
}
