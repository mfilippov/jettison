# Separate networked overlay health test:
# Uploads ONLY single-file dist\win-arm64\Jettison.exe to a fresh disposable overlay WITH -Network,
# applies the chosen profile (default 'recommended', or 'lean' for all 36 Wave 2 items), reboots Windows, and verifies:
#   1. All applied items remain 100% Compliant after reboot even with active network/Store;
#   2. Windows Update (wuauserv/UsoSvc/BITS/WinDefend + live Microsoft.Update.Session online search) works cleanly;
#   3. Microsoft Store & App Installer packages + InstallService are healthy;
#   4. Removed Appx packages (Microsoft.BingNews 9WZDNCRFHVFW + Wave 2 Microsoft.Todos 9NBLGGH5R558) resolve live via WinGet msstore;
#   5. With -TestReinstall, Microsoft.BingNews cleanly reinstalls via WinGet msstore even with DisableWindowsConsumerFeatures=1 active;
#   6. Secure Boot & TPM 2.0 remain intact;
#   7. Networked overlay is completely torn down and deleted in finally (Leftover processes: 0).
param(
    [string]$Profile = 'recommended',
    [string]$RunName = 'health-store-wu',
    [string]$OutDir,
    [int]$TpmPort = 2421,
    [int]$QgaPort = 4544,
    [int]$QmpPort = 4545,
    [switch]$TestReinstall,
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

function Wait-GuestAfterReboot([int]$timeoutSec = 240) {
    Write-Output "Waiting for VM to reboot (timeout ${timeoutSec}s)..."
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
    if ($LASTEXITCODE -ne 0) {
        try { & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QmpPort $QmpPort -Screenshot "$OutDir\reboot-timeout.png" | Out-Null } catch {}
        throw "QGA did not return after reboot (see $OutDir\reboot-timeout.png)."
    }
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

# Keep host awake (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) while networked VM test runs
if (-not ([System.Management.Automation.PSTypeName]'Win32PowerKeepAwakeNet').Type) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class Win32PowerKeepAwakeNet {
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint esFlags);
}
"@
}
[void][Win32PowerKeepAwakeNet]::SetThreadExecutionState([uint32]2147483649)

$sw = [Diagnostics.Stopwatch]::StartNew()
try {
    Write-Output "=== Phase 0: Start NETWORKED disposable overlay '$RunName' & upload Jettison.exe ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File $overlay -Action Start -RunName $RunName -Network -TpmPort $TpmPort -QgaPort $QgaPort -QmpPort $QmpPort
    if ($LASTEXITCODE -ne 0) { throw "OverlayVm Start -Network failed ($LASTEXITCODE)" }

    $null = Invoke-GuestPs "New-Item -ItemType Directory -Force 'C:\Tools', 'C:\Windows\Temp\debloat-net' | Out-Null"
    Write-Output "Uploading single-file Jettison.exe ($([math]::Round((Get-Item $exeHost).Length/1MB, 2)) MB)..."
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $exeHost -GuestPath 'C:\Tools\Jettison.exe' -TimeoutSec 180 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload Jettison.exe" }

    Write-Output "=== Phase 1: Apply '$Profile' via Jettison.exe & Reboot ==="
    $rApply = Run-GuestExe "--apply --profile $Profile --run-id net-01 --json-out C:\Windows\Temp\debloat-net\apply.json" -TimeoutSec 480
    Write-Output $rApply.Output

    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot

    Write-Output "=== Phase 2: Post-Reboot Compliance + Store, Windows Update & WinGet Health ==="
    $rScan = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\debloat-net\post-scan.json"
    $localScan = Join-Path $OutDir 'post-scan.json'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download 'C:\Windows\Temp\debloat-net\post-scan.json' -HostPath $localScan | Out-Null
    $scanAfter = Get-Content -Raw -Encoding UTF8 $localScan | ConvertFrom-Json
    Assert-Check "All $($scanAfter.TotalItems) '$Profile' items remain Compliant after networked reboot" ($scanAfter.CompliantItems -eq $scanAfter.TotalItems) "Compliant=$($scanAfter.CompliantItems)/$($scanAfter.TotalItems)"

    $healthScript = @'
$ErrorActionPreference = 'Continue'
$res = [ordered]@{}

# 1. Core services must NOT be disabled
$svcs = @{}
foreach ($sName in @('wuauserv', 'UsoSvc', 'BITS', 'InstallService', 'CryptSvc', 'WinDefend')) {
    $s = Get-CimInstance Win32_Service -Filter "Name='$sName'" -ErrorAction SilentlyContinue
    $svcs[$sName] = if ($s) { [ordered]@{ StartMode=$s.StartMode; State=$s.State } } else { $null }
}
$res['Services'] = $svcs

# 2. Store & AppInstaller packages healthy
$storePkg = Get-AppxPackage -Name 'Microsoft.WindowsStore' | Select-Object -First 1
$wingetPkg = Get-AppxPackage -Name 'Microsoft.DesktopAppInstaller' | Select-Object -First 1
$res['StorePackage'] = if ($storePkg) { [ordered]@{ Version=$storePkg.Version; Status=$storePkg.Status.ToString() } } else { $null }
$res['AppInstallerPackage'] = if ($wingetPkg) { [ordered]@{ Version=$wingetPkg.Version; Status=$wingetPkg.Status.ToString() } } else { $null }

# 3. Network + Store endpoint reachability
$dnsOk = $false
try {
    $null = Resolve-DnsName -Name 'storeedgefd.dsx.mp.microsoft.com' -ErrorAction Stop
    $dnsOk = $true
} catch {}
$res['StoreDnsResolved'] = $dnsOk

# 4. Live Windows Update COM online search
$wuOk = $false; $wuErr = $null; $wuCount = -1; $wuRc = -1
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $searcher = $session.CreateUpdateSearcher()
    $searcher.Online = $true
    $sr = $searcher.Search("IsInstalled=0 and Type='Software'")
    $wuRc = [int]$sr.ResultCode
    $wuCount = [int]$sr.Updates.Count
    $wuOk = ($wuRc -in @(2, 3)) # 2=Succeeded, 3=SucceededWithErrors
} catch {
    $wuErr = $_.Exception.Message
}
$res['WindowsUpdate'] = [ordered]@{ Ok=$wuOk; ResultCode=$wuRc; UpdatesFound=$wuCount; Error=$wuErr }

# 5. WinGet msstore catalog queries for removed packages (Wave 1 BingNews + Wave 2 Microsoft.Todos)
$wingetExe = Get-Command winget.exe -ErrorAction SilentlyContinue
$wgBingOk = $false; $wgBingOut = ''
$wgTodosOk = $false; $wgTodosOut = ''
if ($wingetExe) {
    $wgLines = & $wingetExe.Source show --id 9WZDNCRFHVFW --source msstore --accept-source-agreements 2>&1
    $wgExit = $LASTEXITCODE
    $wgBingOut = ($wgLines | Out-String).Trim()
    $wgBingOk = ($wgExit -eq 0 -and $wgBingOut -match '9WZDNCRFHVFW')

    $wgLines2 = & $wingetExe.Source show --id 9NBLGGH5R558 --source msstore --accept-source-agreements 2>&1
    $wgExit2 = $LASTEXITCODE
    $wgTodosOut = ($wgLines2 | Out-String).Trim()
    $wgTodosOk = ($wgExit2 -eq 0 -and $wgTodosOut -match '9NBLGGH5R558')
}
$res['WinGetStoreShow'] = [ordered]@{
    Available = [bool]$wingetExe
    BingNewsOk = $wgBingOk
    TodosOk = $wgTodosOk
    Snippet = ($wgBingOut.Substring(0, [Math]::Min(300, $wgBingOut.Length)))
}

# 6. Secure Boot & TPM
$tpm = Get-Tpm
$res['SecureBoot'] = (Confirm-SecureBootUEFI)
$res['TpmReady'] = $tpm.TpmReady

$res | ConvertTo-Json -Depth 6 | Set-Content -Path 'C:\Windows\Temp\debloat-net\health.json' -Encoding UTF8
Write-Output 'HEALTH_COLLECTED'
'@
    $rH = Invoke-GuestPs $healthScript -AsTester -TimeoutSec 240
    Write-Output $rH.Output

    $localHealth = Join-Path $OutDir 'health.json'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download 'C:\Windows\Temp\debloat-net\health.json' -HostPath $localHealth | Out-Null
    $h = Get-Content -Raw -Encoding UTF8 $localHealth | ConvertFrom-Json

    $disabledSvcs = @()
    foreach ($p in $h.Services.PSObject.Properties) {
        if (-not $p.Value -or $p.Value.StartMode -eq 'Disabled') { $disabledSvcs += $p.Name }
    }
    Assert-Check 'Core Update, Store & Defender services not disabled' ($disabledSvcs.Count -eq 0) "Disabled=[$($disabledSvcs -join ',')]"
    Assert-Check 'Microsoft.WindowsStore package healthy' ($null -ne $h.StorePackage -and $h.StorePackage.Status -eq 'Ok') "Ver=$($h.StorePackage.Version)"
    Assert-Check 'Microsoft.DesktopAppInstaller healthy' ($null -ne $h.AppInstallerPackage -and $h.AppInstallerPackage.Status -eq 'Ok') "Ver=$($h.AppInstallerPackage.Version)"
    Assert-Check 'Store DNS resolved over guest network' ([bool]$h.StoreDnsResolved)
    Assert-Check 'Windows Update live online search succeeded' ([bool]$h.WindowsUpdate.Ok) "ResultCode=$($h.WindowsUpdate.ResultCode) Updates=$($h.WindowsUpdate.UpdatesFound) Err=$($h.WindowsUpdate.Error)"
    Assert-Check 'WinGet msstore lookup for BingNews (9WZDNCRFHVFW) & Wave 2 Todos (9NBLGGH5R558)' ([bool]$h.WinGetStoreShow.BingNewsOk -and [bool]$h.WinGetStoreShow.TodosOk) "Bing=$($h.WinGetStoreShow.BingNewsOk) Todos=$($h.WinGetStoreShow.TodosOk)"
    Assert-Check 'SecureBoot & TPM intact after networked debloat' ([bool]$h.SecureBoot -and [bool]$h.TpmReady)

    if ($TestReinstall) {
        Write-Output "=== Phase 3: Live Reinstall Test of Microsoft.BingNews via WinGet msstore ==="
        $rRe = Invoke-GuestPs "winget install --id 9WZDNCRFHVFW --source msstore --accept-package-agreements --accept-source-agreements --silent" -AsTester -TimeoutSec 240 -AllowNonZero
        Write-Output $rRe.Output
        $rChk = Invoke-GuestPs "if (Get-AppxPackage -Name 'Microsoft.BingNews') { 'INSTALLED' } else { 'MISSING' }" -AsTester
        Assert-Check 'Microsoft.BingNews reinstalled via WinGet msstore (with DisableWindowsConsumerFeatures=1 active)' ($rChk.Output.Trim() -eq 'INSTALLED')
    }

    $sw.Stop()
    Write-Output ""
    Write-Output ("=== ALL {0} STORE/UPDATE HEALTH CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
} finally {
    try { [void][Win32PowerKeepAwakeNet]::SetThreadExecutionState([uint32]2147483648) } catch {}
    $stopArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $overlay, '-Action', 'Stop', '-RunName', $RunName)
    if (-not $KeepOverlay) { $stopArgs += '-Remove' }
    & powershell @stopArgs
    $p = Get-Process qemu-system-aarch64, Simulator -ErrorAction SilentlyContinue
    Write-Output ("Leftover processes: " + @($p).Count)
}
