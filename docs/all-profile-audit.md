# What still starts after applying `all`

See the [component audit](component-audit.md) for the item-by-item follow-up and the five additions in the 131-item catalog. The measurements below refer to their respective earlier builds.

On 2026-12-13 we tested the 121-item catalog at `fe26c05` on an offline Windows 11 Pro ARM64 26300.9457 VM. The executable SHA-256 was `599A5F58AA3AA78EBDAD0D33A611E25E52795AD8E52127AEB0866748E3545EB0`. The CLI applied 118 items and reported three already compliant. All 121 passed the post-reboot scan.

| Inventory | Initial sign-in | First reboot with all |
|---|---:|---:|
| Processes at sampling time | 148 | 87 |
| Running services | 87 | 63 |
| Running system drivers | 118 | 115 |
| Scheduled tasks outside Disabled state | 215 | 190 |
| Appx entries returned by Get-AppxPackage -AllUsers | 104 | 73 |
| Provisioned packages | 46 | 18 |
| Installed capabilities | 19 | 10 |
| Enabled optional features | 14 | 8 |

These are inventory snapshots. The sampling times and background maintenance differed. The counts include the guest agent and data collection tools. They cannot establish a memory saving.

## A missed OneDrive launch

On the next reboot we recorded 252 Security event 4688 process starts. Explorer launched OneDrive.exe about seven seconds after boot. The process had already exited by the time we checked the process list. The user Run entry pointed to OneDrive.exe. The original startup tweak covered OneDriveSetup. The OneDrive startup, reporting and standalone update tasks were enabled, but none had run since boot.

We ran the installed per-user OneDriveSetup.exe with its registered /uninstall argument and disabled the single scheduled task `\Microsoft\XblGameSave\XblGameSaveTask` in the disposable VM. On the following boot we captured 125 process starts over roughly two minutes, including Explorer. None launched OneDrive, Xbox or XblGameSave. The OneDrive uninstall entry, user Run entry, Start shortcut and all three tasks disappeared. The local application directory went from 708.9 to 293.7 MiB. A previous version directory, setup data and logs remained. Two service-account Run entries still referred to the Windows installer. We left synced content and Windows binaries alone.

Four Xbox services were already disabled. Windows flagged Microsoft.XboxGameCallableUI as non-removable. GameInputSvc was stopped and configured for manual start. We left shared input support intact.

## Updated 123-item profile

On a fresh overlay the revised ARM64 CLI applied 120 items and found three already compliant. Before applying, the user had OneDrive.exe, its uninstall registration and three OneDrive tasks. The executable ran the fixed Windows System32 installer with /uninstall. The signed-in user no longer had OneDrive.exe, its uninstall entry or those three tasks after reboot.

All 123 items passed the post-reboot scan. Among 158 process creation events, Explorer was present and OneDrive, Xbox, XblGameSaveTask and CrossDeviceResume were absent. The four Xbox services were stopped and disabled, and XblGameSaveTask was disabled. Defender was running, Hello.Face was installed, and Secure Boot and TPM readiness were true. These results cover the observed offline session. They do not predict future Store updates or new user profiles.

The extended check covered 310 starts across 59 image names with one Explorer launch and zero matches for OneDrive or Xbox. The full rollback recorded 81 restored items, three already restored, 39 requiring reinstall and zero conflicts. XblGameSaveTask returned to Ready. OneDrive remained absent with the command `winget install --id Microsoft.OneDrive -e` in the report.

To repeat the startup check with a newly built ARM64 executable in `dist`, run `tests\Invoke-ExeVmTest.ps1 -Profile all -CheckAllStartup -RunName all-startup` on the testbench. The startup check runs separately from rollback.

## OneDrive cleanup after uninstall

The signed Windows uninstaller removed the client registration and active version, but left a copy of 25.087.0506.0001 in the local application directory. The 400 files had identical relative paths, lengths and SHA-256 digests before and after uninstall and reboot. We captured that inventory in [the embedded file list](../debloat/onedrive-25.087.0506.0001.tsv). It contains hashes, byte counts and paths relative to that version directory. It contains no binaries or user identifiers.

The files totalled 307,095,503 logical bytes (292.87 MiB). On a second clean overlay, both `compact.exe` and `GetCompressedFileSizeW` reported 132,331,686 bytes (126.20 MiB) of stored data. Windows compression explains the difference. The CLI reports logical bytes. The change in volume free space also depends on filesystem allocation and concurrent activity.

In an orphan-only test, a one-byte modification left a DLL's length unchanged. Jettison removed 399 verified files totalling 305,401,479 bytes and preserved the modified DLL, an unrelated text file and another version's directory. Restoring the original test DLL made exactly one more file eligible. A third pass removed nothing. The orphan-only rollback result was `NotReversible`, with no request to reinstall an application that was already absent.

On a fresh overlay with OneDrive installed, the revised `all` run removed the 400 matching files with zero reported file failures. The Microsoft setup log recorded `PerUserResult=0x0` and `PerMachineResult=0x8004069b`. The parent returned the latter value. Jettison recorded the exit code and checked the signed-in user's executable and uninstall entry. About 20 MiB remained in a second version directory until reboot. After reboot both version directories were gone. The only files left under the application directory were 22 setup logs totalling 914,286 bytes. All 123 items passed the scan, and no OneDrive launch appeared among 160 process starts. The rollback preview required reinstall for OneDrive.

The updated ARM64 suite passed 51 tests inside the VM. Coverage includes changed and locked files, reparse points, hard links, named NTFS streams and cleanup when no OneDrive client is installed. The manifest is specific to the measured build. Recheck both inventory and compression when testing another image.

## SoftLanding follow-up

On Windows 11 Pro ARM64 26300.9457 we tested the user task and settings in a fresh disposable VM. The task points to the Creative Refresh COM handler. The CBS manifest also registers other handlers in the same executable. We matched Security events 4688 and 4689 by process ID in the same boot.

| Experiment after restart | Observed SoftLandingTask.exe |
|---|---|
| Disable only the user's SoftLandingCreativeManagementTask | Launched with the task still disabled |
| Re-enable the task and disable SoftLandingEnabled, subscriptions 338382 and 338389, and Windows tips policy | Ran for 489 ms |
| Also turn off the SoftLanding notification entry and Windows Spotlight policies | Ran for 505 ms, with no recorded run of the task |
| Also turn off content delivery, cloud-optimized content and the scheduled task | Ran for 518 ms, with the task still disabled |

[Microsoft documents the Windows tips policy](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#allowwindowstips) for other editions and does not list Pro as supported. These measurements concern process lifetime, not CPU time or whether a tip appeared. We found no evidence that disabling the task prevents launch or saves persistent memory. No new SoftLanding tweak was added.

### Boot ETW activation trace

On a clean offline ARM64 guest boot, `Microsoft-Windows-Kernel-Process` event 1 recorded `SoftLandingTask.exe` (PID 6172) starting under parent PID 596 (`svchost -k DcomLaunch`). Stack-enabled `Microsoft-Windows-COM-Perf` events traced that activation to `explorer.exe` (PID 5016, TID 4664) under a single `CausalityId` (`7da4cfbe-7ed7-4b4d-a5c3-d1b5d0766eeb`): event 5 (`CreateInstance`) fired at -21.0 ms relative to process creation, followed by event 39 to `RPCSS` (PID 908) at -19.4 ms, event 40 (success), and then event 6. At +382.6 ms, the same thread issued event 39 to PID 6172, matching server event 43 at +384.4 ms for IID `6cca2f8c-3382-5550-bb57-c8ced5925b3b` method 7. The activation stack included `twinui.dll+0x2E4D34`, and the method call return address was `twinui.dll+0x2E4D70`. The manifest declares `SoftLandingExtension` (`A7451292-7906-414C-BB7B-DFD32C749E5C`), though the trace did not expose the CLSID.

We tried four cumulative changes in the disposable guest. Security event 4688 recorded a launch after each reboot.

| Change | Time from Explorer start to SoftLandingTask start |
|---|---:|
| Set `Supported=0` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\SoftLanding` | 1.410 s |
| Repeat under HKLM | 1.511 s |
| Add `ActivationDelayTimeInMilliseconds=12500` under both keys | 1.246 s |
| Add the extension CLSID to `Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked` in both hives | 1.172 s |

These experiments establish that the tested settings failed to suppress the sign-in launch on this build. They do not establish that Explorer reads those values on this path.

### Registry trace, symbol resolution and task registration

In a second boot trace capturing `Microsoft-Windows-Kernel-Registry` (`OpenKey`/`QueryValueKey`) alongside `Microsoft-Windows-COM-Perf`, `explorer.exe` TID 4888 looked up `com.microsoft.windows.extension.softlanding`, followed by COM event 5 and a successful packaged class lookup for `A7451292-7906-414C-BB7B-DFD32C749E5C` ~29 ms before Security event 4688 for `SoftLandingTask.exe` (PID 6588), then a call on the same IID, method 7, to PID 6588. The trace showed no `SoftLandingEnabled` or `DisableSoftLanding` queries on that thread.

Matching Microsoft public `twinui.pdb` (`38AFBE30AA5800CB4BAAE645E3A5133B1`) resolves the previous ARM64 stack: after successful WNF subscriptions and `CreateWindowsTipWpnRegistration`, `CSoftLandingExperienceManager::OnShellReady` uses `SoftLandingTaskCrashHangFix` to queue (lambda `+0x16C660`) or directly call `SoftLandingV2Helper::CreateRefreshTask` (`+0x2E4D08`). Both paths call `CreateSoftLandingExtension`.

Across two separate guest reboots after exporting and unregistering only the current user's `SoftLandingCreativeManagementTask`, `TaskScheduler/Operational` event 106 confirmed registration 171 ms and 593 ms after `SoftLandingTask.exe` launch respectively (baseline, then with tips, SoftLanding notifications, Spotlight and `ContentDeliveryAllowed` disabled via settings). In both runs the task was `Ready` with handler `F576B2F9-7850-4226-ADB0-E5993FED4F02` and no recorded run, which differs from disabling the task (where it remains disabled). No safe selective switch was found for this build. These observations do not exclude all possible controls.

### Feature flags for WindowsTips and SoftLandingV2

In a new disposable guest on the same build, public symbols for `twinui.dll` and `Windows.ImmersiveShell.ServiceProvider.dll` identify `WindowsTips` (ID 11355840), and `twinui.dll` also identifies `SoftLandingV2` (ID 56624753). Security event 4688 recorded `SoftLandingTask.exe` launching after Explorer at 4.415 s in the baseline, at 1.353 s with `WindowsTips` disabled at priority 8, and at 1.481 s after additionally turning off tips and Spotlight policies, SoftLanding notifications and content delivery via settings.

A lower priority 8 request to disable `SoftLandingV2` had no effect because priority 15 remained enabled. Only in the disposable VM, we temporarily granted the key owner SetValue on the exact V2 key and verified the restored ACL before reboot. Both boot and runtime `RtlQueryFeatureConfiguration` queries confirmed that both flags were Disabled (priorities 8 and 15), yet `SoftLandingTask.exe` still launched 1.490 s after Explorer. After restoring the original priority 15 value and rebooting, both queries showed `SoftLandingV2` enabled again and the process launched after 1.528 s. These timings are for event correlation only and imply no performance gains. No tweak was added.

## 2026-12-14 repeat audit

On 2026-12-14 we repeated the audit with the 123-item catalog on a new offline 26300.9457 ARM64 guest. A new boot sample at 31 s recorded 85 live processes, 63 running services, 185 scheduled tasks outside `Disabled`, 18 provisioned packages and 152 Security 4688 starts, including Explorer and no OneDrive or Xbox.

Six candidate tasks were `Ready` with no recorded run in the initial sample. Paths below are relative to `\Microsoft\Windows\`.

- `WindowsAI\ClickToDo\ModelCachingIdle`, `WindowsAI\ClickToDo\ModelCachingLimit` and `WindowsAI\ClickToDo\ModelCachingUpdate` use idle, registration and WNF triggers respectively. The initial catalog omitted all three despite the `tasks-clean` description.
- `UsageAndQualityInsights\UsageAndQualityInsights-MaintenanceTask` (calendar trigger, 6 h repetition).
- `PerformanceTrace\ShowFeedbackToast` and `PerformanceTrace\WhesvcToast` (feedback and trace UI, not proof of data collection).

All six were disabled manually as LocalSystem in the VM, remained `Disabled` after reboot and were individually re-enabled to their original `Ready` state. An elevated administrator could toggle only the two PerformanceTrace tasks. The other four returned access denied. No memory saving was established. `PowerGridForecastTask` ran again, separate from `SustainabilityTelemetry`.

The first scan after reboot found 122/123 items compliant. System event 7040 recorded `PcaSvc` changing from disabled to automatic during the initial apply, 16 ms after FileSyncConfig.exe started. Timing alone cannot identify the caller. A second apply changed only the services item. The next scan found the service disabled but `PcaPatchDbTask` back in Ready state after Task Scheduler event 140. A third apply changed only the maintenance task item and the next reboot scan passed 123/123. Each run had a separate snapshot.

### Click to Do and Recall

With `all` applied, both HKLM and HKCU had `DisableClickToDo=1` and `DisableAIDataAnalysis=1`. HKLM also had `AllowRecallEnablement=0`. DISM reported `Recall` as `DisabledWithPayloadRemoved`. The [Windows AI policy reference](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsai) warns that disabling Recall can delete existing snapshots. Restoring registry values cannot recover them.

Keep `WindowsAI\Recall\PolicyConfiguration` available. In this build the public symbols for `ShellConfigTask.dll` show that `CRecallPolicyTaskHandler::Worker` checks `AIXPolicyHelper::ShouldRemoveComponent`. A run of the policy handler does not establish screen capture. The VM does not test interactive behavior on a physical Copilot+ PC.

### Verification of the 126-item catalog

During the longer idle period after we restored the test tasks, Task Scheduler recorded a start for `ModelCachingIdle`, then a disable event followed by completion about 106 ms after launch. Its state was already `Disabled` by the time Jettison took its snapshot. We did not observe a model download.

We tested the three additions with the published ARM64 executable. A signed-in administrator applied `tasks-clean`. Only the two PerformanceTrace tasks changed. The two LocalSystem items reported `SkippedIneligible`. In a separate LocalSystem run, we selected only `tasks.disable-click-to-do-caching` and `tasks.disable-usage-insights-maintenance`. All six tasks were then disabled. Rolling back both snapshots restored the five originally enabled tasks and preserved the one already disabled. Neither rollback reported conflicts.

We reapplied the two LocalSystem items and ran `all` as the signed-in administrator. After reboot all 126 items were compliant on this previously cleaned guest. The six tasks remained disabled, Recall remained `DisabledWithPayloadRemoved`, and Defender, WMI and AppXSvc were running. All 53 unit tests passed in the guest. We left `PowerGridForecastTask` alone because [Windows Update uses power grid forecasts](https://learn.microsoft.com/uwp/api/windows.devices.power.powergridforecast) and there was no observed persistent memory benefit from targeting it.

We then ran `tests\Invoke-ExeVmTest.ps1 -Profile all -CheckAllStartup` on a fresh offline overlay with no .NET installation. All six new task targets started in `Ready`. The harness applied the two LocalSystem items first and processed the other 124 as the signed-in administrator. All 11 checks passed. On the first reboot the scan showed 126/126 compliant, including `PcaSvc` and `PcaPatchDbTask`. The earlier timing issue did not recur in this run. Secure Boot and TPM were intact. Defender, WMI, CryptSvc and XtaCache were running. Among 331 process starts across 52 image names we saw one Explorer start and no OneDrive or Xbox launches.

## Further checks

- PowerGridForecastTask ran. ShowFeedbackToast and WhesvcToast were enabled without evidence of execution in the sampled boot. No persistent memory saving has been demonstrated for these tasks.
- Disabling the WindowsMediaPlayer optional feature left the Media.WindowsMediaPlayer capability installed. Report these states separately. Keep codecs, handwriting, OCR, Hello.Face and ARM translation support.
- Two BitLocker-Driver 24641 events appeared after each observed reboot. A separate unmodified overlay also reported two 24641 events and TPM-WMI 1040 after reboot. Protection was off in both guests. The control reproduced these events without Jettison.

## Reproduction

Use an isolated disposable overlay. Capture the baseline, apply `--apply --profile all` as the signed-in administrator, reboot and repeat `--scan --profile all`. Enable successful Process Creation auditing in the guest only, reboot again and read Security 4688 from the current boot. Require an Explorer start as a positive control. Compare executable names and parents with live processes, installed packages, per-user uninstall entries, Run entries, task actions and last-run times. Repeat after each candidate change. Keep raw logs local because they contain user identifiers, paths and command lines.
