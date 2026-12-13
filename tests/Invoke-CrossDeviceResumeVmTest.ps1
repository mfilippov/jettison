# Clean-VM E2E verification for user-scoped CrossDeviceResume disabling (PolicyManager + {USER_SID} + MDM guard):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean NETWORKED Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. Baseline: CrossDeviceResume.exe is running, ShellHost.exe count = 1, Jettison --scan resolves {USER_SID} cleanly
#   2. Apply system.disable-cross-device-resume -> 9/9 operations applied, including HKLM\...\PolicyManager\current\<SID>\Connectivity
#   3. Run gpupdate /force + REAL Windows reboot (with -Network active) + 35s settle:
#        - All 9/9 operations remain Compliant
#        - CrossDeviceResume.exe is ABSENT (0 processes)
#        - ShellHost.exe count == 1 (no extra ShellHost spawned)
#        - CDPSvc is Stopped, WinDefend is Running, SecureBoot & TPM intact
#   4. Rollback (0 conflicts) -> all 9/9 operations match baseline & Connectivity key pruned cleanly
#   5. REAL Windows reboot #2 + 30s settle -> CrossDeviceResume.exe returns (100% honest reversibility)
#   6. Live MDM-guard test: seed simulated MDM provider under PolicyManager\providers\<GUID>\<SID>\Connectivity\DisableCrossDeviceResume=0,
#      verify Jettison --apply skips the 2 PolicyManager values (Status=SkippedMdmManaged) without overwriting corporate value!
param(
    [string]$RunName = 'exe-cdr',
    [string]$OutDir,
    [int]$TpmPort = 2507,
    [int]$QgaPort = 4634,
    [int]$QmpPort = 4635,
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

function Wait-GuestAfterReboot([int]$timeoutSec = 300, [int]$settleSec = 35) {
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
                Write-Output "Tester logged on; settling for ${settleSec}s..."
                Start-Sleep -Seconds $settleSec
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
public static class Win32CdrKeepAwake {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@ -ErrorAction SilentlyContinue
$null = [Win32CdrKeepAwake]::SetThreadExecutionState([uint32]2147483649)

$itemArg = '--item system.disable-cross-device-resume'

try {
    Write-Output "=== Phase 0: Start clean NETWORKED VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -Network -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort -WaitTimeoutSec 300
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\cdr' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    Write-Output "=== Phase 1: Baseline process & scan checks ==="
    Start-Sleep -Seconds 15
    $rBase = Invoke-GuestPs @"
`$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
`$cdr = @(Get-Process -Name CrossDeviceResume -ErrorAction SilentlyContinue)
`$sh  = @(Get-Process -Name ShellHost -ErrorAction SilentlyContinue)
Write-Output "SID=`$sid"
Write-Output "CDR_COUNT=`$(`$cdr.Count)"
Write-Output "CDR_PIDS=`$((`$cdr | ForEach-Object Id) -join ',')"
Write-Output "SHELLHOST_COUNT=`$(`$sh.Count)"
"@ -AsTester
    Write-Output $rBase.Output
    $userSid = ([regex]::Match($rBase.Output, '(?m)^SID=(S-1-[^\r\n]+)')).Groups[1].Value.Trim()
    $baseCdrCount = [int](([regex]::Match($rBase.Output, '(?m)^CDR_COUNT=(\d+)')).Groups[1].Value)
    $baseShCount  = [int](([regex]::Match($rBase.Output, '(?m)^SHELLHOST_COUNT=(\d+)')).Groups[1].Value)
    Assert-Check 'Baseline has CrossDeviceResume.exe running and ShellHost.exe=1' ($baseCdrCount -ge 1 -and $baseShCount -eq 1 -and $userSid -like 'S-1-5-21-*') "SID=$userSid, CDR=$baseCdrCount, ShellHost=$baseShCount"

    $null = Run-GuestExe "--scan $itemArg --json-out C:\Windows\Temp\cdr\01-baseline.json"
    $baseScan = Download-GuestJson 'C:\Windows\Temp\cdr\01-baseline.json' '01-baseline.json'
    $baseItem = $baseScan.Items[0]
    $pmOps = @($baseItem.Operations | Where-Object { $_.Path -like "*PolicyManager\current\$userSid\Connectivity\DisableCrossDeviceResume*" })
    Assert-Check 'Baseline scan resolves {USER_SID} to real SID with 9 total ops (2 PolicyManager ops)' ($baseItem.Operations.Count -eq 9 -and $pmOps.Count -eq 2 -and (-not $baseItem.Compliant)) "ops=$($baseItem.Operations.Count), pmOps=$($pmOps.Count)"

    Write-Output "=== Phase 2: Apply system.disable-cross-device-resume + gpupdate /force + REAL reboot ==="
    $null = Run-GuestExe "--apply $itemArg --run-id cdr-01 --json-out C:\Windows\Temp\cdr\02-apply.json"
    $applyJson = Download-GuestJson 'C:\Windows\Temp\cdr\02-apply.json' '02-apply.json'
    Assert-Check 'Apply succeeds with Status=Applied' ($applyJson.AnyChanged -and $applyJson.Items[0].Status -eq 'Applied')

    $rGp = Invoke-GuestPs "gpupdate /force" -AsTester -TimeoutSec 120 -AllowNonZero
    Write-Output "gpupdate exit=$($rGp.ExitCode): $($rGp.Output.Trim())"

    $null = Invoke-GuestPs "Restart-Computer -Force" -AllowNonZero -TimeoutSec 30
    Wait-GuestAfterReboot -timeoutSec 300 -settleSec 35

    Write-Output "=== Phase 3: Post-reboot networked verification (CrossDeviceResume ABSENT, ShellHost=1, keys persisted) ==="
    $null = Run-GuestExe "--scan $itemArg --json-out C:\Windows\Temp\cdr\03-post-reboot.json"
    $postScan = Download-GuestJson 'C:\Windows\Temp\cdr\03-post-reboot.json' '03-post-reboot.json'
    Assert-Check 'All 9/9 operations remain Compliant after gpupdate + networked reboot' ($postScan.CompliantItems -eq 1 -and $postScan.Items[0].Compliant)

    $rPost = Invoke-GuestPs @"
`$cdr = @(Get-Process -Name CrossDeviceResume -ErrorAction SilentlyContinue)
`$sh  = @(Get-Process -Name ShellHost -ErrorAction SilentlyContinue)
`$exp = @(Get-Process -Name explorer -ErrorAction SilentlyContinue)
`$cdp = (Get-Service CDPSvc -ErrorAction SilentlyContinue).Status
`$def = (Get-Service WinDefend -ErrorAction SilentlyContinue).Status
`$sb  = Confirm-SecureBootUEFI
`$tpm = (Get-Tpm).TpmReady
Write-Output "CDR_COUNT=`$(`$cdr.Count)"
Write-Output "SHELLHOST_COUNT=`$(`$sh.Count)"
Write-Output "EXPLORER_COUNT=`$(`$exp.Count)"
Write-Output "CDPSVC=`$cdp"
Write-Output "WINDEFEND=`$def"
Write-Output "SECUREBOOT=`$sb"
Write-Output "TPM_READY=`$tpm"
"@ -AsTester
    Write-Output $rPost.Output
    Assert-Check 'CrossDeviceResume.exe is ABSENT post-reboot, ShellHost.exe=1, Explorer healthy' (
        ($rPost.Output -match '(?m)^CDR_COUNT=0\r?$') -and
        ($rPost.Output -match '(?m)^SHELLHOST_COUNT=1\r?$') -and
        ($rPost.Output -match '(?m)^EXPLORER_COUNT=[1-9]\d*\r?$')
    )
    Assert-Check 'CDPSvc stopped, WinDefend running, SecureBoot & TPM intact' (
        ($rPost.Output -match '(?m)^CDPSVC=Stopped\r?$') -and
        ($rPost.Output -match '(?m)^WINDEFEND=Running\r?$') -and
        ($rPost.Output -match '(?m)^SECUREBOOT=True\r?$') -and
        ($rPost.Output -match '(?m)^TPM_READY=True\r?$')
    )

    Write-Output "=== Phase 4: Rollback & REAL reboot #2 (verify CrossDeviceResume returns) ==="
    $null = Run-GuestExe "--rollback --run-id cdr-01 --json-out C:\Windows\Temp\cdr\04-rollback.json"
    $rbJson = Download-GuestJson 'C:\Windows\Temp\cdr\04-rollback.json' '04-rollback.json'
    Assert-Check 'Rollback completes with 0 conflicts and Status=Restored' ($rbJson.ConflictCount -eq 0 -and $rbJson.Items[0].Status -eq 'Restored')

    $null = Run-GuestExe "--scan $itemArg --json-out C:\Windows\Temp\cdr\05-post-rollback.json"
    $finScan = Download-GuestJson 'C:\Windows\Temp\cdr\05-post-rollback.json' '05-post-rollback.json'
    $cmp = Compare-RegistryOps $baseScan $finScan
    Assert-Check "Rollback restores ALL $($cmp.TotalOps)/$($cmp.TotalOps) registry/service/PolicyManager ops exactly" ($cmp.Mismatches.Count -eq 0 -and $cmp.TotalOps -eq 9) ($cmp.Mismatches -join '; ')

    $rKey = Invoke-GuestPs "Test-Path 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\$userSid\Connectivity'" -AsTester
    Assert-Check 'Created PolicyManager Connectivity key cleanly pruned on rollback' ($rKey.Output.Trim() -eq 'False')

    $null = Invoke-GuestPs "Restart-Computer -Force" -AllowNonZero -TimeoutSec 30
    Wait-GuestAfterReboot -timeoutSec 300 -settleSec 30

    $rRet = Invoke-GuestPs @"
`$cdr = @(Get-Process -Name CrossDeviceResume -ErrorAction SilentlyContinue)
Write-Output "CDR_COUNT=`$(`$cdr.Count)"
Write-Output "CDR_PIDS=`$((`$cdr | ForEach-Object Id) -join ',')"
"@ -AsTester
    Write-Output $rRet.Output
    Assert-Check 'CrossDeviceResume.exe returns cleanly after rollback + reboot' ($rRet.Output -match '(?m)^CDR_COUNT=[1-9]\d*\r?$')

    Write-Output "=== Phase 5: Live MDM-guard test (must NOT overwrite MDM-managed PolicyManager values) ==="
    $null = Invoke-GuestPs @"
`$provPath = 'HKLM:\SOFTWARE\Microsoft\PolicyManager\providers\11111111-2222-3333-4444-555555555555\$userSid\Connectivity'
`$curPath  = 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\$userSid\Connectivity'
New-Item -Path `$provPath -Force | Out-Null
New-Item -Path `$curPath -Force | Out-Null
New-ItemProperty -Path `$provPath -Name 'DisableCrossDeviceResume' -PropertyType DWord -Value 0 -Force | Out-Null
New-ItemProperty -Path `$curPath -Name 'DisableCrossDeviceResume' -PropertyType DWord -Value 0 -Force | Out-Null
"@ -AsTester

    $null = Run-GuestExe "--apply $itemArg --run-id cdr-mdm --json-out C:\Windows\Temp\cdr\06-mdm-apply.json"
    $mdmApply = Download-GuestJson 'C:\Windows\Temp\cdr\06-mdm-apply.json' '06-mdm-apply.json'
    $skippedOps = @($mdmApply.Items[0].Operations | Where-Object { $_.Status -eq 'SkippedMdmManaged' })
    $rMdmVal = Invoke-GuestPs "(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\$userSid\Connectivity' -Name DisableCrossDeviceResume).DisableCrossDeviceResume" -AsTester
    Assert-Check 'MDM guard skips both PolicyManager ops and preserves corporate value (0)' ($skippedOps.Count -eq 2 -and $rMdmVal.Output.Trim() -eq '0') "skipped=$($skippedOps.Count), liveVal=$($rMdmVal.Output.Trim())"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} CROSSDEVICERESUME E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { $null = [Win32CdrKeepAwake]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
}
