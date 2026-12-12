# Clean-VM E2E verification for Jettison v0.4.0 (Wave 4):
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a clean offline Windows 11 ARM64 VM (NO .NET installed) and verifies:
#   1. Startup Apps CLI (--list-startup, --disable-startup OneDriveSetup, --enable-startup OneDriveSetup)
#   2. Dev & Power Tweaks profile (8 items incl. default unnamed CLSID key for classic context menu) apply + exact rollback & key pruning
#   3. Windows Optional Features DISM profile (features-clean: 4 items) apply -> REAL Windows reboot -> 4/4 compliant -> rollback re-enables cleanly
#   4. Clean overlay teardown (Leftover processes: 0)
param(
    [string]$RunName = 'exe-wave4',
    [string]$OutDir,
    [int]$TpmPort = 2441,
    [int]$QgaPort = 4564,
    [int]$QmpPort = 4565,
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

function Invoke-GuestPs([string]$code, [switch]$AsTester, [int]$TimeoutSec = 240, [switch]$AllowNonZero) {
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

function Run-GuestExe([string]$exeArgs, [switch]$AllowNonZero, [int]$TimeoutSec = 240) {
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

function Wait-GuestAfterReboot([int]$timeoutSec = 240) {
    Write-Output "Waiting for VM to reboot (DISM servicing)..."
    for ($i = 0; $i -lt 45; $i++) {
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
    $dl = (Get-Date).AddSeconds(120)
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
try {
    Write-Output "=== Phase 0: Start clean offline VM (NO .NET installed) & upload ONLY Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\w4' | Out-Null"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    $rDot = Invoke-GuestPs "if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { 'PRESENT' } else { 'ABSENT' }"
    Assert-Check 'Clean guest has NO pre-installed .NET runtime' ($rDot.Output.Trim() -eq 'ABSENT')

    Write-Output "=== Phase 1: Startup Apps Audit & Native StartupApproved Toggle ==="
    $null = Run-GuestExe "--list-startup --json-out C:\Windows\Temp\w4\startup-01.json"
    $st1 = @(Download-GuestJson 'C:\Windows\Temp\w4\startup-01.json' 'startup-01.json')
    $od1 = $st1 | Where-Object { $_.Name -eq 'OneDriveSetup' } | Select-Object -First 1
    Assert-Check 'Startup Apps audit finds enabled OneDriveSetup' ($null -ne $od1 -and [bool]$od1.Enabled) "Total=$($st1.Count)"

    $rDis = Run-GuestExe "--disable-startup OneDriveSetup"
    Write-Output $rDis.Output
    $null = Run-GuestExe "--list-startup --json-out C:\Windows\Temp\w4\startup-02.json"
    $st2 = @(Download-GuestJson 'C:\Windows\Temp\w4\startup-02.json' 'startup-02.json')
    $od2 = $st2 | Where-Object { $_.Name -eq 'OneDriveSetup' } | Select-Object -First 1
    Assert-Check 'Startup Apps --disable-startup disables OneDriveSetup via StartupApproved' ($null -ne $od2 -and (-not [bool]$od2.Enabled))

    $rEn = Run-GuestExe "--enable-startup OneDriveSetup"
    Write-Output $rEn.Output
    $null = Run-GuestExe "--list-startup --json-out C:\Windows\Temp\w4\startup-03.json"
    $st3 = @(Download-GuestJson 'C:\Windows\Temp\w4\startup-03.json' 'startup-03.json')
    $od3 = $st3 | Where-Object { $_.Name -eq 'OneDriveSetup' } | Select-Object -First 1
    Assert-Check 'Startup Apps --enable-startup re-enables OneDriveSetup cleanly' ($null -ne $od3 -and [bool]$od3.Enabled)

    Write-Output "=== Phase 2: Dev & Power Tweaks (8 items incl. default CLSID value) Apply & Rollback ==="
    $null = Run-GuestExe "--scan --profile dev-tweaks --json-out C:\Windows\Temp\w4\dev-01-scan.json"
    $devBase = Download-GuestJson 'C:\Windows\Temp\w4\dev-01-scan.json' 'dev-01-scan.json'
    Assert-Check 'dev-tweaks profile resolves 8 items' ($devBase.TotalItems -eq 8)

    $rDevApply = Run-GuestExe "--apply --profile dev-tweaks --run-id w4-dev --json-out C:\Windows\Temp\w4\dev-02-apply.json"
    Write-Output $rDevApply.Output
    $devApply = Download-GuestJson 'C:\Windows\Temp\w4\dev-02-apply.json' 'dev-02-apply.json'
    Assert-Check 'dev-tweaks applies all 8 items cleanly' ((@($devApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 8)

    $rDevRb = Run-GuestExe "--rollback --run-id w4-dev --json-out C:\Windows\Temp\w4\dev-03-rb.json"
    $devRb = Download-GuestJson 'C:\Windows\Temp\w4\dev-03-rb.json' 'dev-03-rb.json'
    $null = Run-GuestExe "--scan --profile dev-tweaks --json-out C:\Windows\Temp\w4\dev-04-final.json"
    $devFin = Download-GuestJson 'C:\Windows\Temp\w4\dev-04-final.json' 'dev-04-final.json'

    $devOps = 0; $devMiss = @()
    foreach ($bItem in $devBase.Items) {
        $fItem = $devFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        for ($i = 0; $i -lt $bItem.Operations.Count; $i++) {
            $devOps++
            $bo = $bItem.Operations[$i]; $fo = $fItem.Operations[$i]
            $same = ($bo.KeyExists -eq $fo.KeyExists) -and ($bo.ValueExists -eq $fo.ValueExists) -and ($bo.CurrentKind -eq $fo.CurrentKind) -and ("$($bo.CurrentValue)" -ceq "$($fo.CurrentValue)")
            if (-not $same) { $devMiss += $bo.Path }
        }
    }
    $clsidCheck = Invoke-GuestPs "if (Test-Path 'HKCU:\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}') { 'EXISTS' } else { 'PRUNED' }" -AsTester
    Assert-Check "dev-tweaks rollback restores ALL $devOps ops & prunes CLSID key" ($devRb.ConflictCount -eq 0 -and $devMiss.Count -eq 0 -and $clsidCheck.Output.Trim() -eq 'PRUNED') "$devOps/$devOps CLSID=$($clsidCheck.Output.Trim())"

    Write-Output "=== Phase 3: Windows Optional Features (DISM) Apply + Real Reboot + Rollback ==="
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w4\feat-01-scan.json"
    $featBase = Download-GuestJson 'C:\Windows\Temp\w4\feat-01-scan.json' 'feat-01-scan.json'
    Assert-Check 'features-clean scans 4 DISM features cleanly' ($featBase.TotalItems -eq 4 -and $featBase.PendingItems -ge 2) "Pending=$($featBase.PendingItems)/4"

    $rFeatApply = Run-GuestExe "--apply --profile features-clean --run-id w4-feat --json-out C:\Windows\Temp\w4\feat-02-apply.json" -TimeoutSec 300
    Write-Output $rFeatApply.Output
    $featApply = Download-GuestJson 'C:\Windows\Temp\w4\feat-02-apply.json' 'feat-02-apply.json'
    Assert-Check 'features-clean DISM apply succeeds for all 4 items' ((@($featApply.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count -eq 4)

    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\w4\feat-03-state.json" -AsTester
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w4\feat-03-scan.json"
    $stReb = Download-GuestJson 'C:\Windows\Temp\w4\feat-03-state.json' 'feat-03-state.json'
    $featReb = Download-GuestJson 'C:\Windows\Temp\w4\feat-03-scan.json' 'feat-03-scan.json'
    Assert-Check 'Post-reboot ALL 4 DISM optional features remain Compliant' ($featReb.CompliantItems -eq 4) "Compliant=$($featReb.CompliantItems)/4"
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    Write-Output "=== Phase 4: DISM Optional Features Rollback ==="
    $rFeatRb = Run-GuestExe "--rollback --run-id w4-feat --json-out C:\Windows\Temp\w4\feat-04-rb.json" -TimeoutSec 300
    Write-Output $rFeatRb.Output
    $featRb = Download-GuestJson 'C:\Windows\Temp\w4\feat-04-rb.json' 'feat-04-rb.json'
    $null = Run-GuestExe "--scan --profile features-clean --json-out C:\Windows\Temp\w4\feat-05-final.json"
    $featFin = Download-GuestJson 'C:\Windows\Temp\w4\feat-05-final.json' 'feat-05-final.json'

    $featMismatches = @()
    foreach ($bItem in $featBase.Items) {
        $fItem = $featFin.Items | Where-Object { $_.Id -eq $bItem.Id } | Select-Object -First 1
        if ($bItem.Compliant -ne $fItem.Compliant) { $featMismatches += "$($bItem.Id): $($bItem.Compliant) -> $($fItem.Compliant)" }
    }
    Assert-Check 'DISM rollback restores all optional features to exact pre-apply compliance' ($featRb.ConflictCount -eq 0 -and $featMismatches.Count -eq 0) "Mismatches=$($featMismatches.Count)"

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} WAVE 4 E2E CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
