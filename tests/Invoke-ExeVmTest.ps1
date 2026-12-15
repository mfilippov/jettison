# Full end-to-end verification of the single-file self-contained trimmed Jettison.exe
# inside a clean offline Windows 11 ARM64 VM (NO .NET runtime installed in the guest!).
# -CheckRecovery instead runs isolated recovery probes and uploads a private
# Release test runner. Do not prime PcaSvc before the profile persistence test.
# The default run uploads only dist\win-arm64\Jettison.exe and verifies:
#   1. CLI --scan / --plan / --apply (registry + scheduled-task + appx items)
#   2. Real Windows reboot + persistence (all items compliant post-reboot)
#   3. Idempotent re-apply + HKCU & HKLM external edit conflict detection (exit 2)
#   4. Live WPF Fluent GUI launch inside the clean VM (verifies MainWindowHandle, zero trim crashes, captures screenshot!)
#   5. Forced rollback + exact registry & scheduled-task baseline restoration check + clean overlay removal (Leftover processes: 0).
# Opt-in -CheckAllStartup (requires -Profile all):
#   Runs a standalone disposable-guest verification flow via the VM helper (skipping the incompatible
#   full-profile rollback phases) that enables guest-only Process Creation (4688) Success auditing
#   before reboot, exports sorted leaf-only ImageCounts and separate SearchHost.exe / SearchIndexer.exe
#   launch counts in 03-startup-audit.json (without paths, command lines or raw event messages),
#   verifies post-reboot Event 4688 positive control (explorer.exe), ImageCounts consistency, zero
#   forbidden OneDrive/Xbox launches, and that XblGameSaveTask is disabled or absent.
param(
    [string]$Profile = 'recommended',
    [string]$RunName = 'exe-e2e',
    [string]$OutDir,
    [int]$TpmPort = 2421,
    [int]$QgaPort = 4544,
    [int]$QmpPort = 4545,
    [switch]$KeepOverlay,
    [switch]$CheckAllStartup,
    [switch]$CheckRecovery,
    [ValidateSet('Probe','FeatureFirst','CapabilityFirst')][string]$CheckPlayerOrder
)
$ErrorActionPreference = 'Stop'

if ($CheckPlayerOrder -and $CheckAllStartup) {
    throw 'Use separate VMs for focused player removal and the full all profile.'
}
if ($CheckRecovery -and $CheckAllStartup) {
    throw 'Use separate disposable VMs for -CheckRecovery and -CheckAllStartup.'
}
if ($CheckAllStartup -and ($Profile -ine 'all')) {
    throw "-CheckAllStartup requires -Profile all (got -Profile '$Profile')."
}

$root    = (Resolve-Path "$PSScriptRoot\..").Path
$exeHost = "$root\dist\win-arm64\Jettison.exe"
$overlay = "$root\.vm\OverlayVm.ps1"
$invoker = "$root\.vm\Invoke-VmGuest.ps1"
if (-not (Test-Path $exeHost)) { throw "Published binary not found: $exeHost. Run .\build-app.ps1 first." }
if (-not $OutDir) { $OutDir = "$root\tests\out\$RunName" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$script:Passed = 0
$catalog = (Get-Content -Raw -Encoding UTF8 "$root\debloat\catalog.json" | ConvertFrom-Json).items
$selected = (Get-Content -Raw -Encoding UTF8 "$root\debloat\profiles.json" | ConvertFrom-Json).profiles | Where-Object { $_.id -eq $Profile }
if (-not $selected) { throw "Unknown profile $Profile" }
$expectedItems = @($catalog | Where-Object { $_.id -in $selected.items -or $_.category -in $selected.categories }).Count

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

function Run-GuestExe([string]$exeArgs, [switch]$AllowNonZero, [int]$TimeoutSec = 180, [switch]$AsSystem) {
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
    if ($AsSystem) {
        return Invoke-GuestPs $code -TimeoutSec $TimeoutSec -AllowNonZero:$AllowNonZero
    }
    return Invoke-GuestPs $code -AsTester -TimeoutSec $TimeoutSec -AllowNonZero:$AllowNonZero
}

function Get-SelectedLocalSystemTaskIds($scanReport) {
    $selected = @()
    $scanIds = @($scanReport.Items | ForEach-Object { $_.Id })
    if ($scanIds -contains 'tasks.disable-click-to-do-caching') {
        $selected += 'tasks.disable-click-to-do-caching'
    }
    if ($scanIds -contains 'tasks.disable-usage-insights-maintenance') {
        $selected += 'tasks.disable-usage-insights-maintenance'
    }
    return [string[]]$selected
}

function Get-LocalSystemItemArgs([string[]]$SelectedIds) {
    $SelectedIds = @($SelectedIds)
    $parts = @()
    if ($SelectedIds -contains 'tasks.disable-click-to-do-caching') {
        $parts += '--item tasks.disable-click-to-do-caching'
    }
    if ($SelectedIds -contains 'tasks.disable-usage-insights-maintenance') {
        $parts += '--item tasks.disable-usage-insights-maintenance'
    }
    if ($parts.Count -ne $SelectedIds.Count) {
        throw ("Unsupported LocalSystem item ID(s): " + ($SelectedIds -join ', '))
    }
    return ($parts -join ' ')
}

function Assert-PlanEligibility($plan, [int]$totalItems, [string[]]$SelectedLocalSystemIds) {
    $SelectedLocalSystemIds = @($SelectedLocalSystemIds)
    if ($SelectedLocalSystemIds.Count -eq 0) {
        Assert-Check "Single-file exe --plan marks all $totalItems eligible" ((@($plan.Items | Where-Object { $_.Eligible })).Count -eq $totalItems)
        return
    }
    $planIneligible = @($plan.Items | Where-Object { -not $_.Eligible })
    $planIneligibleIds = @($planIneligible | ForEach-Object { $_.Id })
    $unexpectedIneligible = @($planIneligibleIds | Where-Object { $_ -notin $SelectedLocalSystemIds })
    $missingIneligible = @($SelectedLocalSystemIds | Where-Object { $_ -notin $planIneligibleIds })
    $wrongScope = @($planIneligible | Where-Object { $_.Scope -ine 'LocalSystem' } | ForEach-Object { "$($_.Id)=$($_.Scope)" })
    $eligibleCount = (@($plan.Items | Where-Object { $_.Eligible })).Count
    $expectedEligible = $totalItems - $SelectedLocalSystemIds.Count
    $detailParts = @("Eligible=$eligibleCount/$totalItems", "LocalSystemIneligible=$($planIneligibleIds -join ',')")
    if ($unexpectedIneligible.Count -gt 0) { $detailParts += 'Unexpected=' + ($unexpectedIneligible -join ',') }
    if ($missingIneligible.Count -gt 0) { $detailParts += 'Missing=' + ($missingIneligible -join ',') }
    if ($wrongScope.Count -gt 0) { $detailParts += 'WrongScope=' + ($wrongScope -join ',') }
    Assert-Check "Single-file exe --plan marks $expectedEligible/$totalItems eligible ($($SelectedLocalSystemIds.Count) LocalSystem ineligible as admin)" (
        $eligibleCount -eq $expectedEligible -and
        $unexpectedIneligible.Count -eq 0 -and
        $missingIneligible.Count -eq 0 -and
        $wrongScope.Count -eq 0
    ) ($detailParts -join '; ')
}

function Invoke-GuestSystemLocalSystemApply([string[]]$SelectedIds) {
    $SelectedIds = @($SelectedIds)
    if ($SelectedIds.Count -eq 0) { return }
    $itemArgs = Get-LocalSystemItemArgs $SelectedIds
    $rSysApply = Run-GuestExe "--apply $itemArgs --run-id exe-machine --json-out C:\Windows\Temp\exe-test\02-apply-machine.json" -TimeoutSec 300 -AsSystem
    Write-Output $rSysApply.Output
    $sysApply = Download-GuestJson 'C:\Windows\Temp\exe-test\02-apply-machine.json' '02-apply-machine.json'
    $applyItems = @($sysApply.Items)
    $applyIds = @($applyItems | ForEach-Object { $_.Id })
    $unexpectedIds = @($applyIds | Where-Object { $_ -notin $SelectedIds })
    $missingIds = @($SelectedIds | Where-Object { $_ -notin $applyIds })
    $badStatuses = @($applyItems | Where-Object { $_.Status -notin @('Applied','AlreadyCompliant') } | ForEach-Object { "$($_.Id)=$($_.Status)" })
    $detailParts = @("RunId=$($sysApply.RunId)", "Exit=$($rSysApply.ExitCode)", "Snapshot=$($sysApply.SnapshotAction)", "Items=$($applyItems.Count)/$($SelectedIds.Count)")
    if ($unexpectedIds.Count -gt 0) { $detailParts += 'UnexpectedIds=' + ($unexpectedIds -join ',') }
    if ($missingIds.Count -gt 0) { $detailParts += 'MissingIds=' + ($missingIds -join ',') }
    if ($badStatuses.Count -gt 0) { $detailParts += 'BadStatus=' + ($badStatuses -join ',') }
    Assert-Check "Guest SYSTEM apply created snapshot & applied $($SelectedIds.Count) LocalSystem task item(s) (exe-machine)" (
        $rSysApply.ExitCode -eq 0 -and
        $sysApply.RunId -eq 'exe-machine' -and
        $sysApply.SnapshotAction -eq 'Created' -and
        (-not $sysApply.HasFailures) -and
        $sysApply.FailedCount -eq 0 -and
        $applyItems.Count -eq $SelectedIds.Count -and
        $unexpectedIds.Count -eq 0 -and
        $missingIds.Count -eq 0 -and
        $badStatuses.Count -eq 0
    ) ($detailParts -join '; ')
}

function Assert-AdminApplyResult($applyReport, [int]$totalItems, [string[]]$SelectedLocalSystemIds) {
    $SelectedLocalSystemIds = @($SelectedLocalSystemIds)
    if ($SelectedLocalSystemIds.Count -eq 0) {
        $applyBad = @($applyReport.Items | Where-Object { $_.Status -notin @('Applied','AlreadyCompliant') } | ForEach-Object { "$($_.Id)=$($_.Status)" })
        Assert-Check "Apply created snapshot & applied all $totalItems items" (
            $applyReport.SnapshotAction -eq 'Created' -and
            $applyReport.AnyChanged -and
            @($applyReport.Items).Count -eq $totalItems -and
            $applyBad.Count -eq 0
        ) $(if ($applyBad.Count -gt 0) { 'Unexpected=' + ($applyBad -join ', ') } else { "Applied/Compliant=$totalItems/$totalItems" })
        return
    }

    $skippedIds = @($applyReport.Items | Where-Object { $_.Status -eq 'SkippedIneligible' } | ForEach-Object { $_.Id })
    $unexpectedSkipped = @($skippedIds | Where-Object { $_ -notin $SelectedLocalSystemIds })
    $missingSkipped = @($SelectedLocalSystemIds | Where-Object { $_ -notin $skippedIds })
    $otherBad = @(
        $applyReport.Items |
        Where-Object { ($_.Id -notin $SelectedLocalSystemIds) -and ($_.Status -notin @('Applied','AlreadyCompliant')) } |
        ForEach-Object { "$($_.Id)=$($_.Status)" }
    )
    $appliedOrCompliantCount = (@($applyReport.Items | Where-Object { $_.Status -in @('Applied','AlreadyCompliant') })).Count
    $expectedAdminCount = $totalItems - $SelectedLocalSystemIds.Count
    $detailParts = @("AdminApplied/Compliant=$appliedOrCompliantCount/$expectedAdminCount", "ExpectedSkipped=$($skippedIds -join ',')")
    if ($unexpectedSkipped.Count -gt 0) { $detailParts += 'UnexpectedSkipped=' + ($unexpectedSkipped -join ',') }
    if ($missingSkipped.Count -gt 0) { $detailParts += 'MissingSkipped=' + ($missingSkipped -join ',') }
    if ($otherBad.Count -gt 0) { $detailParts += 'Unexpected=' + ($otherBad -join ',') }
    Assert-Check "Apply created snapshot & applied $expectedAdminCount/$totalItems items ($($SelectedLocalSystemIds.Count) LocalSystem SkippedIneligible)" (
        $applyReport.SnapshotAction -eq 'Created' -and
        $applyReport.AnyChanged -and
        @($applyReport.Items).Count -eq $totalItems -and
        $appliedOrCompliantCount -eq $expectedAdminCount -and
        $unexpectedSkipped.Count -eq 0 -and
        $missingSkipped.Count -eq 0 -and
        $otherBad.Count -eq 0
    ) ($detailParts -join '; ')
}

function Invoke-GuestSystemLocalSystemRollback([string[]]$SelectedIds) {
    $SelectedIds = @($SelectedIds)
    if ($SelectedIds.Count -eq 0) { return }
    $rSysRb = Run-GuestExe "--rollback --run-id exe-machine --json-out C:\Windows\Temp\exe-test\06-rb-machine.json" -TimeoutSec 300 -AsSystem
    Write-Output $rSysRb.Output
    $sysRb = Download-GuestJson 'C:\Windows\Temp\exe-test\06-rb-machine.json' '06-rb-machine.json'
    $rbItems = @($sysRb.Items)
    $rbIds = @($rbItems | ForEach-Object { $_.Id })
    $unexpectedIds = @($rbIds | Where-Object { $_ -notin $SelectedIds })
    $missingIds = @($SelectedIds | Where-Object { $_ -notin $rbIds })
    $badStatuses = @($rbItems | Where-Object { $_.Status -notin @('Restored','AlreadyRestored') } | ForEach-Object { "$($_.Id)=$($_.Status)" })
    $detailParts = @("RunId=$($sysRb.RunId)", "Exit=$($rSysRb.ExitCode)", "Conflicts=$($sysRb.ConflictCount)", "Items=$($rbItems.Count)/$($SelectedIds.Count)")
    if ($unexpectedIds.Count -gt 0) { $detailParts += 'UnexpectedIds=' + ($unexpectedIds -join ',') }
    if ($missingIds.Count -gt 0) { $detailParts += 'MissingIds=' + ($missingIds -join ',') }
    if ($badStatuses.Count -gt 0) { $detailParts += 'BadStatus=' + ($badStatuses -join ',') }
    Assert-Check "Guest SYSTEM rollback restored $($SelectedIds.Count) LocalSystem task item(s) (exe-machine)" (
        $rSysRb.ExitCode -eq 0 -and
        $sysRb.RunId -eq 'exe-machine' -and
        $sysRb.ConflictCount -eq 0 -and
        $rbItems.Count -eq $SelectedIds.Count -and
        $unexpectedIds.Count -eq 0 -and
        $missingIds.Count -eq 0 -and
        $badStatuses.Count -eq 0
    ) ($detailParts -join '; ')
}

function Download-GuestJson([string]$guestPath, [string]$localName) {
    $localPath = Join-Path $OutDir $localName
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Download $guestPath -HostPath $localPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to download $guestPath" }
    return (Get-Content -Raw -Encoding UTF8 $localPath | ConvertFrom-Json)
}

function Wait-GuestAfterReboot(
    [int]$timeoutSec = 180,
    [int]$shutdownWaitSec = 30,
    [int]$logonWaitSec = 90,
    [int]$postLogonSettleSec = 3
) {
    Write-Output "Waiting for VM to reboot..."
    for ($i = 0; $i -lt $shutdownWaitSec; $i++) {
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
    $dl = (Get-Date).AddSeconds($logonWaitSec)
    while ((Get-Date) -lt $dl) {
        try {
            $r = Invoke-GuestPs "(Get-CimInstance Win32_ComputerSystem).UserName" -TimeoutSec 40 -AllowNonZero
            if ($r.ExitCode -eq 0 -and $r.Output.Trim() -match '\\tester$') {
                Start-Sleep -Seconds $postLogonSettleSec
                return
            }
        } catch {}
        Start-Sleep -Seconds 2
    }
    throw "Timed out waiting for tester logon after reboot."
}

function Invoke-RecoveryGuestCheck {
    $bundle = & "$PSScriptRoot\New-GuestTestBundle.ps1" -OutDir $OutDir
    Write-Output "Uploading private offline test runner..."
    & powershell -NoProfile -ExecutionPolicy Bypass -File $invoker -QgaPort $QgaPort -Upload $bundle -GuestPath 'C:\Tools\runner.zip' -TimeoutSec 480 | Out-Null
    if ($LASTEXITCODE) { throw "Could not transfer test runner" }
    $suite = Invoke-GuestPs @'
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory('C:\Tools\runner.zip','C:\Tools\recovery')
Set-Location C:\Tools\recovery
$env:DOTNET_ROOT = (Get-Location).Path
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
# Windows PowerShell promotes the first native stderr line to a terminating
# error under Stop. Capture both streams so every failed test is reported.
$run = Start-Process -FilePath .\dotnet.exe -WindowStyle Hidden -PassThru -Wait -ArgumentList '.\runner\vstest.console.dll .\suite\Jettison.Tests.dll /Logger:trx /ResultsDirectory:C:\Windows\Temp\exe-test\results' -RedirectStandardOutput suite.out -RedirectStandardError suite.err
Get-Content suite.out, suite.err
$global:LASTEXITCODE = $run.ExitCode
'@ -AsTester -TimeoutSec 480 -AllowNonZero
    Write-Output $suite.Output
    Assert-Check 'Offline guest executes Release test suite' ($suite.ExitCode -eq 0 -and
        $suite.Output -match 'Passed!\s+- Failed:\s+0, Passed:\s+[1-9]\d*, Skipped:\s+0,')

    # Synthetic snapshot, no live task or feature is modified or deleted.
    $fixture = Invoke-GuestPs @'
$ErrorActionPreference = 'Stop'
$missing = 'C:\Windows\Temp\exe-test\state\missing'
$null = New-Item -ItemType Directory -Path $missing -Force
$report = @{
    Action='Apply'; SchemaVersion=1; RunId='missing'; OS=@{}; Timestamp=[DateTimeOffset]::Now.ToString('o')
    Items=@(
        @{Id='tasks.disable-telemetry-ceip'; Scope='Machine'; Kind='scheduled-task'; Changed=$true; TaskOperations=@(
            @{FullPath='\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser'; TaskName='Microsoft Compatibility Appraiser'; TaskPath='\Microsoft\Windows\Application Experience\'
              Changed=$true; ExistedBefore=$true; OriginalState='Ready'; AppliedState='Disabled'})}
        @{Id='features.disable-recall'; Scope='Machine'; Kind='optional-feature'; Changed=$true; FeatureOperations=@(
            @{FeatureName='JettisonReviewAbsentFeature'; Changed=$true; ExistedBefore=$true
              OriginalState='Enabled'; AppliedState='Disabled'})}
    )
}
[IO.File]::WriteAllText("$missing\snapshot.json", ($report | ConvertTo-Json -Depth 8))
'@ -AsTester
    $invalid = Run-GuestExe '--rollback --dry-run --force --run-id missing --state-dir C:\Windows\Temp\exe-test\state' -AllowNonZero
    Assert-Check 'Reject a mismatched feature target even with force' ($invalid.ExitCode -eq 1 -and $invalid.Output -match 'snapshot') $invalid.Output
    $absent = Run-GuestExe '--rollback --dry-run --item tasks.disable-telemetry-ceip --run-id missing --state-dir C:\Windows\Temp\exe-test\state --json-out C:\Windows\Temp\exe-test\missing.json' -AllowNonZero
    $result = Download-GuestJson 'C:\Windows\Temp\exe-test\missing.json' 'missing.json'
    Assert-Check 'Missing catalog task prevents successful rollback' ($absent.ExitCode -eq 2 -and
        $result.ConflictCount -eq 1 -and @($result.Items | Where-Object { $_.Status -eq 'Conflict' }).Count -eq 1) $absent.Output


    $scope = '--state-dir C:\Windows\Temp\exe-test\ownership --run-id owner'
    $original = Run-GuestExe "--apply --item ui.hide-taskview-button $scope"
    Assert-Check 'Tester created a current-user change' ($original.Output -match '=> Applied')
    $root = 'C:\Windows\Temp\exe-test\ownership'
    $snapshot = "$root\owner\snapshot.json"
    $before = Invoke-GuestPs "(Get-FileHash '$snapshot').Hash" -AsTester
    $collision = Run-GuestExe "--rollback --dry-run $scope --json-out $snapshot" -AllowNonZero
    $after = Invoke-GuestPs "(Get-FileHash '$snapshot').Hash" -AsTester
    Assert-Check 'Dry-run cannot overwrite snapshot' ($collision.ExitCode -ne 0 -and $before.Output -match '[0-9a-f]{64}' -and $before.Output -eq $after.Output) $collision.Output
    $null = Run-GuestExe "--apply --item ui.hide-taskview-button --state-dir $root --run-id newer"
    $null = Run-GuestExe "--apply --item ui.hide-taskview-button $scope"
    $report = 'C:\Windows\Temp\exe-test\implicit.json'
    $null = Run-GuestExe "--rollback --dry-run --state-dir $root --json-out $report"
    $implicit = Download-GuestJson $report 'implicit.json'
    Assert-Check 'Retrying owner does not displace newer run' ($implicit.DryRun -and $implicit.RunId -eq 'newer')
    $foreign = Run-GuestExe "--rollback --force $scope" -AsSystem -AllowNonZero
    Assert-Check 'SYSTEM cannot force rollback of tester HKCU' ($foreign.ExitCode -eq 1 -and $foreign.Output -match 'snapshot ownership') $foreign.Output
    $restored = Run-GuestExe "--rollback $scope"
    Assert-Check 'Tester restores their own snapshot' ($restored.Output -match '=> Restored')

    # Simulate interruption after the startup type was restored but before the service restarted.
    # Use the guest agent for service setup and observation. Jettison still
    # applies and rolls back from the tester session below.
    $pcaBefore = Invoke-GuestPs @'
$ErrorActionPreference = 'Stop'
$mode = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\PcaSvc').Start
if ($mode -notin @(2,3)) { throw "Unexpected PcaSvc mode $mode" }
Start-Service PcaSvc
(Get-Service PcaSvc).WaitForStatus('Running', [timespan]::FromSeconds(20))
Write-Output "READY=$mode"
'@
    if ($pcaBefore.Output -notmatch 'READY=([23])') { throw "Missing PcaSvc setup result (exit $($pcaBefore.ExitCode)): $($pcaBefore.Output)" }
    $originalMode = $Matches[1]
    $mode = if ($originalMode -eq '2') { 'auto' } else { 'demand' }
    $pcaArgs = '--run-id pca-retry --state-dir C:\Windows\Temp\exe-test\pca'
    $null = Run-GuestExe "--apply --item system.disable-health-and-insights-services $pcaArgs"
    $partial = Invoke-GuestPs @"
sc.exe config PcaSvc start= $mode
if (`$LASTEXITCODE -ne 0) { throw 'Could not restore PcaSvc startup type' }
`$start = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\PcaSvc' -ErrorAction Stop).Start
Write-Output "MODE=`$start STATE=`$((Get-Service PcaSvc -ErrorAction Stop).Status)"
"@
    Assert-Check 'PcaSvc has original startup type but remains stopped' ($partial.Output -match "MODE=$originalMode STATE=Stopped") $partial.Output
    $retry = Run-GuestExe "--rollback $pcaArgs"
    $state = Invoke-GuestPs "(Get-Service PcaSvc).Status.ToString()"
    Assert-Check 'Retry starts PcaSvc even with matching registry value' ($retry.Output -match '=> Restored' -and $state.Output.Trim() -eq 'Running')
}

function Invoke-AllStartupGuestCheck {
    Write-Output "=== Standalone Mode (-CheckAllStartup): Scan & Plan (-Profile all) ==="
    $rScan1 = Run-GuestExe "--scan --profile all --include-system --json-out C:\Windows\Temp\exe-test\01-scan.json" -TimeoutSec 300
    Write-Output ($rScan1.Output -split "`n" | Select-Object -First 4 | Out-String).Trim()
    $rPlan = Run-GuestExe "--plan --profile all --include-system --json-out C:\Windows\Temp\exe-test\01-plan.json" -TimeoutSec 300
    Write-Output ($rPlan.Output -split "`n" | Select-Object -First 3 | Out-String).Trim()

    $scanBase = Download-GuestJson 'C:\Windows\Temp\exe-test\01-scan.json' '01-scan.json'
    $plan     = Download-GuestJson 'C:\Windows\Temp\exe-test\01-plan.json' '01-plan.json'
    $totalItems = @($scanBase.Items).Count
    [string[]]$selectedLocalSystemIds = @()

    Assert-Check 'Single-file exe --scan loaded embedded catalog (all)' ($totalItems -eq $expectedItems -and $scanBase.OS.Architecture -eq 'Arm64') "Profile=all Items=$totalItems Build=$($scanBase.OS.BuildString)"
    Assert-PlanEligibility $plan $totalItems $selectedLocalSystemIds

    Write-Output "=== Standalone Mode: Apply (-Profile all) + Enable Guest Process Creation Audit ==="
    $rApply = Run-GuestExe "--apply --profile all --include-system --run-id exe-01 --restart-explorer --json-out C:\Windows\Temp\exe-test\02-apply.json" -TimeoutSec 900
    Write-Output $rApply.Output
    $apply1 = Download-GuestJson 'C:\Windows\Temp\exe-test\02-apply.json' '02-apply.json'
    Assert-AdminApplyResult $apply1 $totalItems $selectedLocalSystemIds
    $playerOrder = @($apply1.Items.Id | Where-Object { $_ -in 'features.disable-windows-media-player-legacy','capabilities.remove-legacy-player' })
    Assert-Check 'Full profile disables the legacy player before package removal' (($playerOrder -join ',') -eq 'features.disable-windows-media-player-legacy,capabilities.remove-legacy-player')
    Assert-Check 'Recall data loss is disclosed in both plan and apply' (
        $rPlan.Output -match 'cannot recover deleted Recall snapshots' -and
        $rApply.Output -match 'cannot recover deleted Recall snapshots')

    # Enable Success Process Creation auditing inside the disposable guest ONLY (never on the host; no command-line auditing).
    $rAudit = Invoke-GuestPs @'
$ErrorActionPreference = 'Stop'
$setOut = @(& auditpol.exe /set '/subcategory:{0CCE922B-69AE-11D9-BED3-505054503030}' /success:enable 2>&1)
$setRc = $LASTEXITCODE
if ($setRc -ne 0) { throw ("auditpol /set failed (exit $setRc): " + ($setOut -join "`n")) }
$getOut = @(& auditpol.exe /get '/subcategory:{0CCE922B-69AE-11D9-BED3-505054503030}' /r 2>&1)
$getRc = $LASTEXITCODE
if ($getRc -ne 0) { throw ("auditpol /get failed (exit $getRc): " + ($getOut -join "`n")) }
$csvLines = @($getOut | ForEach-Object { "$_" } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
$csvRow = $csvLines | ConvertFrom-Csv | Select-Object -First 1
$incSetting = if ($null -ne $csvRow) { [string]$csvRow.'Inclusion Setting' } else { '' }
Write-Output ("AUDIT_INCLUSION=" + $incSetting)
if ($incSetting -notmatch 'Success') { throw "Unexpected Process Creation audit Inclusion Setting: '$incSetting'" }
'@ -TimeoutSec 60
    Write-Output $rAudit.Output
    Assert-Check 'Guest Process Creation (4688) Success audit enabled before reboot' ($rAudit.ExitCode -eq 0 -and ($rAudit.Output -match '(?m)^AUDIT_INCLUSION=.*Success'))

    Write-Output "=== Standalone Mode: Real Windows Reboot + Post-Reboot Persistence & Startup Audit ==="
    $null = Invoke-GuestPs "shutdown /r /t 1" -AllowNonZero
    Wait-GuestAfterReboot -timeoutSec 300 -shutdownWaitSec 60 -logonWaitSec 150 -postLogonSettleSec 15

    $null = Invoke-GuestPs "& C:\Tools\Get-WindowsTestState.ps1 -OutputPath C:\Windows\Temp\exe-test\03-state.json" -AsTester
    $null = Run-GuestExe "--scan --profile all --include-system --json-out C:\Windows\Temp\exe-test\03-scan.json" -TimeoutSec 300
    $stReb   = Download-GuestJson 'C:\Windows\Temp\exe-test\03-state.json' '03-state.json'
    $scanReb = Download-GuestJson 'C:\Windows\Temp\exe-test\03-scan.json'  '03-scan.json'

    # Preserve the launch report even when a service reverted during boot.
    Test-StartupAudit -scanReb $scanReb

    $nonCompliantIds = @($scanReb.Items | Where-Object { -not $_.Compliant } | ForEach-Object { $_.Id })
    Assert-Check "Post-reboot ALL $totalItems items remain Compliant" ($scanReb.CompliantItems -eq $totalItems) ("Compliant=$($scanReb.CompliantItems)/$totalItems" + $(if ($nonCompliantIds.Count -gt 0) { ' NonCompliant=' + ($nonCompliantIds -join ',') } else { '' }))
    Assert-Check 'Post-reboot SecureBoot & TPM intact' ($stReb.SecureBootEnabled -and $stReb.TpmReady)

    # Exercise both sides of a shared value without modifying post-boot state.
    foreach ($owner in 'privacy.disable-windows-suggestions','privacy.disable-settings-365-ads') {
        $partial = Run-GuestExe "--rollback --run-id exe-01 --dry-run --force --item $owner" -AllowNonZero
        Assert-Check "Shared target is protected for $owner" (
            $partial.ExitCode -eq 2 -and $partial.Output -match 'DisableConsumerAccountStateContent' -and
            $partial.Output -match 'shared target') $partial.Output
    }
}

function Test-StartupAudit($scanReb) {
    # Query Event 4688 since LastBootUpTime inside the disposable guest only.
    # Extract ONLY leaf executable image names from NewProcessName (never read or export CommandLine or raw event Message).
    $rStartupAudit = Invoke-GuestPs @'
$ErrorActionPreference = 'Stop'
$bootTime = (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime
$events = @()
try {
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Security'; Id = 4688; StartTime = $bootTime } -ErrorAction Stop)
} catch {
    if ($_.FullyQualifiedErrorId -match 'NoMatchingEventsFound') {
        $events = @()
    } else {
        throw
    }
}

$forbiddenPatterns = @(
    'OneDrive.exe',
    'OneDriveSetup.exe',
    'OneDriveLauncher.exe',
    'OneDriveStandaloneUpdater.exe',
    'XblGameSaveTask.exe',
    'Xbox*.exe'
)

$imageCounts = @{}
foreach ($ev in $events) {
    $xml = [xml]$ev.ToXml()
    $node = $xml.Event.EventData.Data | Where-Object { $_.GetAttribute('Name') -eq 'NewProcessName' } | Select-Object -First 1
    $procPath = if ($null -ne $node) { [string]$node.InnerText } else { '' }
    if ([string]::IsNullOrWhiteSpace($procPath)) { continue }
    $leaf = ($procPath.Trim() -split '[\\/]')[-1]
    if ([string]::IsNullOrWhiteSpace($leaf)) { continue }
    $key = $leaf.ToLowerInvariant()
    if (-not $imageCounts.ContainsKey($key)) {
        $imageCounts[$key] = [pscustomobject]@{ ImageName = $leaf; Count = 0 }
    }
    $imageCounts[$key].Count++
}

$sortedImageCounts = @($imageCounts.Values | Sort-Object ImageName)

$explorerCount      = if ($imageCounts.ContainsKey('explorer.exe')) { [int]$imageCounts['explorer.exe'].Count } else { 0 }
$searchHostCount    = if ($imageCounts.ContainsKey('searchhost.exe')) { [int]$imageCounts['searchhost.exe'].Count } else { 0 }
$searchIndexerCount = if ($imageCounts.ContainsKey('searchindexer.exe')) { [int]$imageCounts['searchindexer.exe'].Count } else { 0 }
$forbiddenMatches = @()
foreach ($entry in $sortedImageCounts) {
    foreach ($pat in $forbiddenPatterns) {
        if ($entry.ImageName -ilike $pat) {
            $forbiddenMatches += [pscustomobject]@{
                ImageName = $entry.ImageName
                Count     = [int]$entry.Count
            }
            break
        }
    }
}

$allTasks = @(Get-ScheduledTask -ErrorAction Stop)
$xblTasks = @($allTasks | Where-Object { $_.TaskName -ieq 'XblGameSaveTask' } | ForEach-Object {
    [pscustomobject]@{
        TaskPath = [string]$_.TaskPath
        TaskName = [string]$_.TaskName
        State    = $_.State.ToString()
    }
})
$xblTaskOk = ($xblTasks.Count -eq 0) -or ((@($xblTasks | Where-Object { $_.State -ine 'Disabled' })).Count -eq 0)

$report = [pscustomobject]@{
    BootTime              = $bootTime.ToString('o')
    Total4688Events       = [int]$events.Count
    UniqueImageCount      = [int]$imageCounts.Count
    ExplorerLaunches      = [int]$explorerCount
    SearchHostLaunches    = [int]$searchHostCount
    SearchIndexerLaunches = [int]$searchIndexerCount
    ImageCounts           = @($sortedImageCounts)
    ForbiddenMatches      = @($forbiddenMatches)
    XblGameSaveTasks      = @($xblTasks)
    XblGameSaveTaskOk     = [bool]$xblTaskOk
}
$report | ConvertTo-Json -Depth 5 | Set-Content -Path 'C:\Windows\Temp\exe-test\03-startup-audit.json' -Encoding UTF8
Write-Output ("AUDIT_4688_TOTAL={0} UNIQUE_IMAGES={1} EXPLORER={2} SEARCH_HOST={3} SEARCH_INDEXER={4} FORBIDDEN={5} XBL_TASK_OK={6}" -f $events.Count, $imageCounts.Count, $explorerCount, $searchHostCount, $searchIndexerCount, $forbiddenMatches.Count, $xblTaskOk)
'@ -TimeoutSec 120
    Write-Output $rStartupAudit.Output

    $startupAudit   = Download-GuestJson 'C:\Windows\Temp\exe-test\03-startup-audit.json' '03-startup-audit.json'
    $imageCountList = @($startupAudit.ImageCounts | Where-Object { $null -ne $_ })
    $forbiddenList  = @($startupAudit.ForbiddenMatches | Where-Object { $null -ne $_ })
    $xblTaskList    = @($startupAudit.XblGameSaveTasks | Where-Object { $null -ne $_ })

    # Report search launches separately. Do not assume every edition supports both controls.
    foreach ($control in @("hardening.disable-search-ui", "system.disable-windows-search-indexing", "system.disable-indexer-maintenance")) {
        $item = $scanReb.Items | Where-Object Id -eq $control | Select-Object -First 1
        if ($item) { Write-Output ("[INFO] {0} compliant={1}" -f $control, $item.Compliant) }
    }

    Assert-Check 'Post-reboot Event 4688 positive control observed explorer.exe launch' (
        [int]$startupAudit.Total4688Events -gt 0 -and
        [int]$startupAudit.ExplorerLaunches -ge 1
    ) "4688Events=$($startupAudit.Total4688Events) explorer.exe=$($startupAudit.ExplorerLaunches)"

    $imageCountTotal = ($imageCountList | Measure-Object -Property Count -Sum).Sum
    $invalid = @($imageCountList | Where-Object {
        ($_.PSObject.Properties.Name -join ",") -ne "ImageName,Count" -or
        [string]::IsNullOrWhiteSpace($_.ImageName) -or $_.ImageName -match "[\\/]" -or [int]$_.Count -lt 1
    })
    Assert-Check 'Startup image counts agree with the guest trace' (
        $invalid.Count -eq 0 -and $imageCountList.Count -eq $startupAudit.UniqueImageCount -and
        $imageCountTotal -le $startupAudit.Total4688Events
    ) "Images=$($imageCountList.Count) Classified=$imageCountTotal/$($startupAudit.Total4688Events)"

    $forbiddenDetail = if ($forbiddenList.Count -eq 0) { '0 forbidden launches' } else { ($forbiddenList | ForEach-Object { "$($_.ImageName)x$($_.Count)" }) -join ', ' }
    Assert-Check 'Post-reboot Event 4688 recorded ZERO OneDrive/Xbox startup launches' ($forbiddenList.Count -eq 0) $forbiddenDetail

    $xblDetail = if ($xblTaskList.Count -eq 0) { 'Absent' } else { ($xblTaskList | ForEach-Object { "$($_.TaskPath)$($_.TaskName)=$($_.State)" }) -join ', ' }
    Assert-Check 'Post-reboot scheduled task XblGameSaveTask is Disabled or absent' ([bool]$startupAudit.XblGameSaveTaskOk) $xblDetail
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

    foreach ($invalid in @('--apply --dry-run --profile smoke', '--scan --apply --profile smoke', '--apply')) {
        $rejected = Run-GuestExe "$invalid --run-id must-not-exist" -AllowNonZero
        Assert-Check "Reject unsafe arguments ($invalid)" ($rejected.ExitCode -eq 1)
    }
    $noRun = Invoke-GuestPs "Test-Path 'C:\ProgramData\Jettison\runs\must-not-exist'"
    Assert-Check 'Invalid CLI requests create no run' ($noRun.Output.Trim() -eq 'False')

    if ($CheckPlayerOrder) {
        if ($CheckRecovery) { Invoke-RecoveryGuestCheck }
        $feature = 'features.disable-windows-media-player-legacy'
        $cap = 'capabilities.remove-legacy-player'
        $pair = if ($CheckPlayerOrder -eq 'FeatureFirst') { "--item $feature --item $cap" } else { "--item $cap --item $feature" }
        $null = Run-GuestExe "--scan $pair --json-out C:\Windows\Temp\exe-test\before.json"
        $before = Download-GuestJson 'C:\Windows\Temp\exe-test\before.json' 'before.json'
        Assert-Check 'Both player components initially pending' (@($before.Items | Where-Object { !$_.Compliant }).Count -eq 2)
        $request = if ($CheckPlayerOrder -eq 'Probe') { "--item $cap" } else { $pair }
        $apply = Run-GuestExe "--apply $request --run-id player --json-out C:\Windows\Temp\exe-test\player.json" -TimeoutSec 520
        Write-Output $apply.Output
        $result = Download-GuestJson 'C:\Windows\Temp\exe-test\player.json' 'player.json'
        if ($CheckPlayerOrder -ne 'Probe') {
            Assert-Check 'Disable feature before removing capability' (($result.Items.Id -join ',') -eq "$feature,$cap" -and $result.FailedCount -eq 0)
        }
        $null = Run-GuestExe "--scan $pair --json-out C:\Windows\Temp\exe-test\after.json"
        $after = Download-GuestJson 'C:\Windows\Temp\exe-test\after.json' 'after.json'
        Write-Output ($after.Items.FeatureOperations | ConvertTo-Json -Compress)
        if ($CheckPlayerOrder -ne 'Probe') {
            Assert-Check 'Both player operations compliant' (@($after.Items | Where-Object Compliant).Count -eq 2)
        }
        Write-Output "=== ALL $script:Passed CHECKS PASSED (Player order $CheckPlayerOrder, recovery $CheckRecovery) ==="
    } elseif ($CheckRecovery) {
        Invoke-RecoveryGuestCheck
        $sw.Stop()
        Write-Output "=== ALL $script:Passed RECOVERY CHECKS PASSED ==="
    } elseif ($CheckAllStartup) {
        Invoke-AllStartupGuestCheck
        $sw.Stop()
        Write-Output ""
        Write-Output ("=== ALL {0} STANDALONE PROFILE 'all' STARTUP GUEST CHECKS PASSED in {1:N1}s (artifacts: {2}) ===" -f $script:Passed, $sw.Elapsed.TotalSeconds, $OutDir)
    } else {
    Write-Output "=== Phase 1: Single-file Jettison.exe --scan & --plan ($Profile) ==="
    $rScan1 = Run-GuestExe "--scan --profile $Profile --json-out C:\Windows\Temp\exe-test\01-scan.json"
    Write-Output ($rScan1.Output -split "`n" | Select-Object -First 4 | Out-String).Trim()
    $rPlan = Run-GuestExe "--plan --profile $Profile --json-out C:\Windows\Temp\exe-test\01-plan.json"
    Write-Output ($rPlan.Output -split "`n" | Select-Object -First 3 | Out-String).Trim()

    $scanBase = Download-GuestJson 'C:\Windows\Temp\exe-test\01-scan.json' '01-scan.json'
    $plan     = Download-GuestJson 'C:\Windows\Temp\exe-test\01-plan.json' '01-plan.json'
    $totalItems = @($scanBase.Items).Count
    [string[]]$selectedLocalSystemIds = @(Get-SelectedLocalSystemTaskIds $scanBase)
    $regItemsBase  = @($scanBase.Items | Where-Object { $_.Kind -eq 'registry' })
    $taskItemsBase = @($scanBase.Items | Where-Object { $_.Kind -eq 'scheduled-task' })
    $appxItemsBase = @($scanBase.Items | Where-Object { $_.Kind -eq 'appx' })

    Assert-Check 'Single-file exe --scan loaded embedded catalog' ($totalItems -eq $expectedItems -and $scanBase.OS.Architecture -eq 'Arm64') "Profile=$Profile Items=$totalItems Build=$($scanBase.OS.BuildString)"
    Assert-PlanEligibility $plan $totalItems $selectedLocalSystemIds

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
    if ($selectedLocalSystemIds.Count -gt 0) {
        Invoke-GuestSystemLocalSystemApply -SelectedIds $selectedLocalSystemIds
    }
    $rApply = Run-GuestExe "--apply --profile $Profile --run-id exe-01 --restart-explorer --json-out C:\Windows\Temp\exe-test\02-apply.json" -TimeoutSec 420
    Write-Output $rApply.Output
    $apply1 = Download-GuestJson 'C:\Windows\Temp\exe-test\02-apply.json' '02-apply.json'
    Assert-AdminApplyResult $apply1 $totalItems $selectedLocalSystemIds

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

    # Only exercise known safe targets actually changed by this run.
    $expectedConflicts = 0
    foreach ($target in @(
        @{Path='HKCU:\Software\Microsoft\Windows\CurrentVersion\Search'; Name='SearchboxTaskbarMode'; Values=1,2,0}
        @{Path='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection'; Name='MaxTelemetryAllowed'; Values=3,2,1,0}
    )) {
        $full = $target.Path + '\' + $target.Name
        $changed = @($apply1.Items.Operations | Where-Object { $_.Changed -and $_.FullPath -eq $full })
        if (!$changed.Count) { continue }
        $external = $target.Values | Where-Object {
            "$_" -ne $changed[0].AppliedValue -and "$_" -ne $changed[0].OriginalValue
        } | Select-Object -First 1
        if ($null -eq $external) { throw "No distinct conflict value for $full" }
        $null = Invoke-GuestPs "Set-ItemProperty -LiteralPath '$($target.Path)' -Name '$($target.Name)' -Value $external -Type DWord -ErrorAction Stop" -AsTester
        $expectedConflicts++
    }
    $rRb1 = Run-GuestExe "--rollback --run-id exe-01 --json-out C:\Windows\Temp\exe-test\05-rb-conflict.json" -AllowNonZero
    $rb1 = Download-GuestJson 'C:\Windows\Temp\exe-test\05-rb-conflict.json' '05-rb-conflict.json'
    $expectedExit = if ($expectedConflicts) { 2 } else { 0 }
    Assert-Check 'Safe rollback detects exactly the injected conflicts' ($rRb1.ExitCode -eq $expectedExit -and $rb1.ConflictCount -eq $expectedConflicts) "Exit=$($rRb1.ExitCode) Conflicts=$($rb1.ConflictCount) Expected=$expectedConflicts"

    Write-Output "=== Phase 5: Forced Rollback & Exact Registry + Scheduled-Task Baseline Restoration ==="
    $rRb2 = Run-GuestExe "--rollback --run-id exe-01 --force --restart-explorer --json-out C:\Windows\Temp\exe-test\06-rb-force.json"
    Write-Output $rRb2.Output
    $rb2 = Download-GuestJson 'C:\Windows\Temp\exe-test\06-rb-force.json' '06-rb-force.json'
    Assert-Check 'Forced rollback exits 0 with 0 conflicts' ($rRb2.ExitCode -eq 0 -and $rb2.ConflictCount -eq 0)

    if ($selectedLocalSystemIds.Count -gt 0) {
        Invoke-GuestSystemLocalSystemRollback -SelectedIds $selectedLocalSystemIds
    }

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
    }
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
