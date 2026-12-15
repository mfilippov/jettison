# Service, scheduled task and COM audit

## Follow-up on the 150-item catalog

On 2026-12-15 a separate offline Windows 11 Pro ARM64 26300.9457 overlay started with the Remote Desktop Connection client enabled and all four packages below registered for the user and provisioned for new accounts. The five new items belong to `local-only` and `all`. The default `recommended` profile keeps these components.

Jettison applied the five items with no errors. After reboot the scan reported 5/5 compliant. There were zero matching user registrations and zero provisioned entries. Store status was OK and Defender was running. Restore for the packages requires reinstallation. The Microsoft Store package manifests matched each package family and the following product IDs. The VM did not test online reinstallation or third-party app compatibility.

| Package | Store product | Possible impact |
|---|---|---|
| Microsoft.HEIFImageExtension | [9PMMSR1CGPWG](https://apps.microsoft.com/detail/9pmmsr1cgpwg) | HEIF and HEIC previews |
| Microsoft.RawImageExtension | [9NCTDW2W1BH8](https://apps.microsoft.com/detail/9nctdw2w1bh8) | Camera RAW previews |
| Microsoft.WebpImageExtension | [9PG2DK419DRG](https://apps.microsoft.com/detail/9pg2dk419drg) | WebP viewing in Windows apps |
| Microsoft.ApplicationCompatibilityEnhancements | [9PCSD6N03BKV](https://apps.microsoft.com/detail/9pcsd6n03bkv) | Older applications may lose automatic compatibility fixes |

Disabling `Microsoft-RemoteDesktopConnection` removed the Start entry and mstsc.exe. The 16,431,616-byte mstscax.dll stayed installed. TermService remained manual and stopped. Jettison rollback restored the enabled state and mstsc.exe offline. A separate DISM test with LimitAccess also restored the Start entry. Do not count the retained library as recovered disk space.

The [Edge hard-link check](edge-removal.md) found two paths shared with WebView2 and a separate PWA helper. The cleanup leaves these in place.

The OneDrive uninstall test preserved a deliberately unrelated log in the setup directory. A follow-up pass recognized six additional Uninstall-PerMachine and Update logs (97,163 bytes) on the guest with OneDrive already removed. It left the unrelated file in place, reported 6/6 compliant across the five new items and OneDrive, and marked log cleanup irreversible in rollback preview.

On the open 145-item demo we applied just those six items with run ID `demo-150`. The ARM64 build SHA-256 was `F753440254F3CA3DD1A210A96C0478054CF705D2A23030BA04BBDDA0C8EE671D`. It removed 22 recognized setup logs (914,315 bytes), disabled the Remote Desktop client and removed the four package registrations for the user and provisioning. The live `all` scan with `--include-system` reported 150 compliant and zero pending. WebView2 and its update services remained present. The reboot test above used the separate guest. The inventory below predates this change.

## Review of the 145-item demo

On 2026-12-15 the offline Windows 11 Pro ARM64 26300.9457 demo reported **145 compliant, 0 pending** with `--scan --profile all --include-system`. The original 144-item run and separate Edge uninstall preceded the reboot. The Accessibility shortcut change was applied later as a separate run. This was a live review of the open desktop, about 3 hours 22 minutes after boot. Neither Microsoft account restriction was present.

The [inventory by name](inventory-145.csv) uses [Measure-GuestInventory.ps1](../tests/Measure-GuestInventory.ps1), Get-StartApps and a subsequent Get-ScheduledTaskInfo pass. The ARM64 executable SHA-256 was `18364A5EE1807907E558AD69CC81662F128E557C771CDC43174E4FC9ACF9C64E`. Per-user task and service suffixes are normalized. Process memory is private bytes expressed in MiB.

| Area | Observation | Decision |
|---|---|---|
| Processes | 83 including QEMU guest agent and collection processes. A later sample also saw a COM host for MetadataPackageSource. | A point sample cannot rule out short-lived launches. No new persistent removal target identified. |
| Services | 63 running of 258, including the guest agent. 37 disabled. | Keep the security, Store, update and hardware services. Defender real-time protection was on. WSearch, PcaSvc, DiagTrack, SysMain, Spooler and the four Xbox services were disabled. |
| Tasks | 158 ready, 3 running and 80 disabled after excluding the temporary guest command task. | The running tasks were SystemSoundsService, Wininet CacheTask and Edge Update Core. Keep them. Protected Click to Do caching tasks, four backup tasks and XblGameSaveTask were disabled. |
| Apps | 67 distinct Appx names across users, including 12 provisioned names. Two uninstall display names, Edge Update and WebView2. | No non-OK Appx status observed. Keep Store, App Installer, runtimes, Windows Security, Hello.Face and XtaCache. |
| Start | 36 enumerated entries, including administrative tools. | Get Started, Windows Backup, Windows Security and Click to Do were enumerated. Enumeration alone does not establish visibility or launchability. DisableClickToDo was 1, Recall was disabled with payload removed. |
| Windows components | 8 enabled optional features and 8 installed capabilities. | The search component remains installed with indexing disabled. MediaPlayback remains without Legacy Player. The inbox OpenSSH client was absent. |

### Residue and trade-offs

After normalizing account-specific names, 159 enabled tasks matched the historical task table. The other two were the shared Edge Update Core and UA tasks. Of 63 running services, 56 matched the earlier running set. The additional seven were BITS, DsSvc, InstallService, SecurityHealthService, StorSvc, UsoSvc and wscsvc. This is a difference in running state between snapshots, not evidence of seven new installations.

A later 90-second sample compared CPU time for 84 matching non-idle process names and PIDs at both endpoints. The largest increase was System at 0.422 CPU seconds. MicrosoftEdgeUpdate, taskhostw and the MetadataPackageSource COM host had no measurable increase. This excludes processes that started or exited within the interval and says nothing about online update work.

- OneDrive had no user Run entry, executable in the user's installation directory or scheduled task. Only 22 setup logs (914,315 bytes) remained in the user's local OneDrive directory. Both the demo and clean control had OneDriveSetup Run entries for Local Service and Network Service. Keep the Windows installer and service profiles intact. The only Xbox package was the non-removable XboxGameCallableUI.
- Edge browser and its profile remained absent. The two pwahelper paths and manifest totalled 3,089,266 logical bytes. The Stable registration contained five files totalling 58,186 bytes. The shared updater used 6.54 MiB private memory and under one second of CPU time since sign-in. Preserve the [WebView2 servicing path](edge-removal.md).
- SecurityHealth remained registered with startup disabled. No tray process was observed. Both system-drive folders were hidden and Explorer retained its default hidden-file preference. The test VM's Tools folder included a 38,305,554-byte backup of the previous build. This is test material, outside the product catalog.
- The four opaque MicrosoftWindows.618… package names mapped to Voice Access, Live Captions, speech synthesis and input extensions in the application manifests. Windows marked all four non-removable. The Accessibility change only hides the five shortcuts. ClickToDoApp is still registered under the non-removable MicrosoftWindows.Client.CoreAI package.
- The remaining HEIF, RAW and WebP image extensions totalled about 26.2 MiB in their package directories. VLC video tests do not cover Explorer image previews. Application Compatibility Enhancements occupied about 3 MiB. Keep these by default. Remote Desktop Connection is a separate optional feature worth testing only for users who do not use the client. Directory lengths are not a forecast of recoverable disk space.

### Health checks

58 enabled tasks had a last-run timestamp since boot. Of those, 49 reported zero, three were running and six had other results. There was no complete process or task event history. Last-run metadata cannot count every launch.

- USO_UxBroker returned `0x80070002` and referenced a missing MusNotification.exe on both the demo and a newly booted, unmodified overlay. Both also logged TPM-WMI 1040 and Security-SPP 8198. These observations are insufficient to attribute the errors to Jettison.
- Secure-Boot-Update returned `0x800706D9` on the demo and `0x80070002` on the clean overlay. The TpmTasks.dll hashes matched. Secure Boot was enabled and the TPM reported ready on both. The differing results remain unexplained. Neither run verifies successful servicing.
- During automatic maintenance the clean overlay reproduced the demo's StorageSense `0x80040154`, SilentCleanup and VerifiedPublisherCertStoreCheck `0x800710E0`, and BgTaskRegistrationMaintenanceTask `0x10000000`. SilentCleanup later ran again on the control. These are sampled task results, not proof of permanent failure.
- The demo logged two BitLocker-Driver 24641 errors. Its volume reported fully encrypted with protection off. The clean control reported encryption in progress with protection off. A Defrag 264 retrim error on the virtual drive reported `0x80070017`. Read-only CHKDSK exited 0 with no file system problems or bad sectors reported. This does not validate the virtual discard path. No repair was run.

## Historical coverage

Windows 11 Pro ARM64 26300.9457, offline disposable VM, 2026-12-14. The [earlier audit](all-profile-audit.md) defined the original set at 31 seconds after boot. We joined by task path and service name, normalizing the per-user suffix. After the 126-item profile the sample at 32 seconds contained the same 63 running services and 179 of the 185 enabled tasks. The six absent tasks are marked Off. Task definitions and service metadata were checked again at 65 seconds.

## Decisions and verification

The five additions are independent, snapshot-backed scheduled task changes. None is part of recommended. Use the three maintenance switches only where the paired services are disabled. Selecting an individual task does not check or change its paired service. Keep the theme task if you rely on wallpaper sync.

| Catalog ID | Rows | Profiles |
|---|---|---|
| `system.disable-data-usage-task` | T64 | lean, all |
| `system.disable-indexer-maintenance` | T124 | lean, all |
| `system.disable-sysmain-maintenance` | T138, T139 | lean, all |
| `hardening.disable-sqm-inventory` | T104 | hardening, all |
| `hardening.disable-synced-theme-download` | T125 | hardening, all |

We used the two existing LocalSystem items separately, then applied the user profile in the elevated test account. In the baseline, Windows again changed PcaSvc and PcaPatchDbTask. We reapplied those two existing items before testing the new tasks. No permanent enforcement was added. The six targets were Ready before the trial, Disabled after reboot, Ready after rollback with zero conflicts, then Disabled again after reapplying and rebooting. The two 131-item checks both passed. Neither run was a first-pass installation of 131 items on an untouched machine.

The last sample at 38 seconds showed 171 enabled tasks. Six changes came from this trial and two critical NGEN tasks were also no longer enabled without a Jettison change. Of 60 running services, the three missing relative to the 63-service baseline were FrameServerMonitor, sppsvc and TrustedInstaller. Their start modes were not changed by these tweaks. These differences are not evidence of RAM savings. None of the six new targets ran in the short initial observation window.

Explorer and Start responded after reboot. Defender, WMI, CryptSvc, AppXSvc and XtaCache were running. Secure Boot and TPM readiness checked true. The separate Secure-Boot-Update and three TPM tasks stayed Ready. Application event 8198 from Security-SPP appeared both before and after the trial. No online activation, update, wallpaper sync, physical device or extended maintenance-cycle testing was performed.

### Independent clean VM

On a fresh offline ARM64 overlay, [Invoke-ExeVmTest.ps1](../tests/Invoke-ExeVmTest.ps1) with `-Profile all -CheckAllStartup` passed 11/11 checks in 339.5 seconds. Two items ran under LocalSystem and 129 in the elevated account. The first post-reboot scan found 131/131 compliant without reapplying. Secure Boot and TPM checks passed. Among 166 process creation events (51 unique images), Explorer launched once and no OneDrive or Xbox startup matches were recorded. XblGameSaveTask was disabled. The existing OneDrive residue cleanup reported 400 files removed (307,095,503 bytes), with no failures. This was a sign-in check, not an extended test of future servicing or PCA changes.

### Repeat audit of the 131-item profile

A fresh offline ARM64 guest on build 26300.9457 passed the original 11 startup checks. The two LocalSystem entries ran separately before the elevated user applied the profile. The first reboot produced 131 compliant items without reapplying, 263 process creation events, 51 distinct image names, one Explorer launch and no OneDrive or Xbox matches. Both PCA items were compliant. OneDrive cleanup reported 400 files (307,095,503 logical bytes).

We started the same overlay again without reapplying. The second scan still reported 131/131. We ran the updated startup audit function on this boot. All 133 events were accounted for across 45 image names. Explorer started once, SoftLandingTask.exe once and MicrosoftEdgeUpdate.exe four times. SearchHost.exe, SearchIndexer.exe and the checked OneDrive and Xbox images had zero matches. Counts include the test harness itself. A launch does not establish that a process remained resident.

Use [Invoke-ExeVmTest.ps1](../tests/Invoke-ExeVmTest.ps1) with `-Profile all -CheckAllStartup`. The expanded `03-startup-audit.json` includes sorted executable names and counts in `ImageCounts`, plus separate `SearchHostLaunches` and `SearchIndexerLaunches` fields. Search counts are observations. They do not determine whether other builds pass. The guest exports no command lines or executable paths.

In a separate offline run with process termination and task history enabled, the first scan after reboot found 130/131. PcaSvc had returned to automatic startup (Start=2). On the next boot, PcaPatchDbTask was also Ready, leaving 129/131. No profile was reapplied between boots. The audit function accounted for 138 events across 44 image names with no OneDrive, Xbox, SearchHost or SearchIndexer launches. The harness now captures startup results before asserting compliance so an unrelated change cannot suppress the launch report. System event 7040 recorded the service change before the first reboot. Task Scheduler event 140 recorded a task update about 131 seconds into the next session. Neither timestamp identifies the caller.

### Who reconfigured Program Compatibility Assistant?

We isolated the two settings on fresh offline Windows 11 Pro ARM64 26300.9457 overlays. Before OneDrive finished its first sign-in setup, we changed the running PcaSvc from Manual to Disabled and disabled the Application Experience task PcaPatchDbTask. No other catalog items were needed to reproduce the drift.

* **Service.** In two trials with the service still running, event 7040 reported Disabled to Automatic 25 and 32 ms after FileSyncConfig.exe started. In the second trial Microsoft-Windows-RPC event 5 showed PID 5752, the PcaSvc host, calling SCMR [RChangeServiceConfigW](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-scmr/61ea7ed0-c49d-4152-a164-b4830f16c8a4) (opnum 11) 1.927 ms before event 7040. Server event 6 followed on PID 760. FileSyncConfig.exe was PID 3400. The trace identifies the RPC client but omits the arguments. The upstream trigger remains uncertain. A separate launch of FileSyncConfig.exe during OneDrive removal did not reproduce the change.
* **Task.** On the following boot, Task Scheduler event 140 at 139.439 s coincided with [Security event 4702](https://learn.microsoft.com/en-us/windows/security/threat-protection/auditing/event-4702) at 139.440 s. The client was svchost.exe PID 4152, hosting only PcaSvc. The task was Ready.
* **Control.** With a graceful stop after disabling PcaSvc, FileSyncConfig.exe and OneDrive.exe still started at 184.757 and 186.005 s. PcaSvc remained stopped and disabled and the task remained disabled.

Run [Measure-PcaChanges.ps1](../tests/Measure-PcaChanges.ps1) elevated inside the QEMU guest on each boot. Enable successful Process Creation and Other Object Access Events auditing and Task Scheduler operational history in the disposable guest beforehand. The probe reads existing logs and matches task clients to process creation records and live service hosts. An empty match leaves attribution open. The service RPC evidence came from a separate guest-only ETW recording.

#### What triggers each change?

Further offline trials on the same build separated two actions. **Starting PcaSvc can restore the task. The first application monitoring request handled by a running instance can promote the service to Automatic.** The earlier correlation with OneDrive depends on which program first enters compatibility monitoring.

* With PcaSvc stopped and set to Manual, we disabled PcaPatchDbTask and started the service. Security 4702 identified the new service PID 2036 as the task update client 56 ms after the start request. Ten seconds later the task was Ready and the service was still Manual. In a separate trial, changing the running service to Automatic during monitoring left the disabled task untouched.
* In two first-sign-in traces the OneDriveSetup child requested monitoring of FileSyncConfig.exe. Application Experience event 32765 recorded the installer as the `RAiMonitorProcess` client and FileSyncConfig.exe as the monitored image. Both traces showed chain number 1. Neither trace showed FileSyncConfig.exe configuring the service.
* On another overlay we interrupted OneDriveSetup before the child installation and saw no subsequent FileSyncConfig.exe or OneDrive.exe launches during the trial. At 206 s uptime PID 6072 was still running with Disabled startup. Launching a test windowed x86 program via Shell.Application switched startup to Automatic by 212 s. The program only slept for 1.2 s and carried a Windows 10 supportedOS manifest. A separate trial also reproduced the switch without a manifest.
* After that first promotion, setting startup back to Disabled and launching either the same program or a fresh copy left the same service instance Disabled. ETW showed monitoring chains 2 and 3, including a FirstRun classification for the copy. Restarting PcaSvc made the next monitored launch promote startup again, even for a NotFirstRun image. Both Manual and Disabled changed to Automatic. This explains why a second test in the same instance can miss the effect. With PcaSvc disabled **and stopped**, the test program launched and both settings stayed disabled.

For a combined trace in the disposable guest, record Microsoft-Windows-RPC (keyword 0x4000000000000000, level 4) and Microsoft-Windows-Application-Experience (all keywords, level 5) together around the first shell launch. Compare RPC events 5 and 6 and Application Experience event 32765 to System 7040. The table shows one repeat launch after restarting the service, with times relative to the Disabled to Automatic event.

| Offset (ms) | PID / thread | Observation |
| ---: | --- | --- |
| −1.630 | 8968 / 1020 | Client calls interface 0767a036-0d22-48aa-ba69-b619480f38cb, opnum 0 |
| −1.192 | 8888 / 2872 | PcaSvc receives that call |
| −0.933 | 8888 / 2872 | Same thread calls SCMR opnum 11 |
| +1.256 | 8888 / 2872 | ChainStart for the test program, chain 1 |
| +6.504 | 8888 / 2872 | RAiMonitorProcess names client 8968 and the test program |
| +9.926 | 8968 / 1020 | PcaClient logs MonitorProcess for that image |

The trace establishes the observed call sequence. It does not establish how Windows selects every monitored image or guarantee the same behavior on other builds. Keep the fix scoped to the selected service. Waiting for OneDrive or excluding one executable would miss other clients.

#### Apply and rollback checks

The existing `system.disable-health-and-insights-services` item now uses the Service Control Manager for PcaSvc when changing Manual or Automatic to Disabled. It asks a running service to stop, without terminating the host or stopping dependencies. The snapshot records whether Jettison confirmed the stop. Rollback only requests a restart after restoring the original startup mode for a confirmed stop. Older snapshots keep the registry-only path. A refused stop can still leave the current instance running until reboot. The task remains a separate selection under `tasks.disable-ai-family-and-legacy-maintenance`.

To repeat the regression checks, use an elevated interactive administrator on a disposable offline guest. Apply the service item with a distinct run ID per row. Use the same ID for rollback. Inspect both Win32_Service.StartMode and State after each operation.

| Initial PcaSvc | After apply | Expected rollback | Observed on ARM64 |
| --- | --- | --- | --- |
| Manual, running | Disabled, stopped | Manual, running | Passed |
| Manual, stopped | Disabled, stopped | Manual, stopped | Passed |
| Automatic (delayed), running | Disabled, stopped | Automatic, running with DelayedAutoStart=1 | Passed |

For the first row, a dry run left the service disabled and stopped. Changing the startup mode externally to Automatic before rollback produced exit code 2 and left it Automatic and stopped. Returning the mode to Disabled allowed the same snapshot to restore Manual and running.

Finally we applied both items together with the published ARM64 executable, starting with PcaPatchDbTask Ready and PcaSvc running with delayed automatic startup. At 166 s after reboot the service was Disabled and stopped, the task was Disabled and the targeted scan passed 2/2. Rollback reported zero conflicts and restored Ready, Automatic, running and DelayedAutoStart=1. This check covered the two affected items on the existing test overlay. A fresh 131-item run and x64 runtime validation remain unverified for this change.

### Fresh all-profile run with the PCA fix

On 2026-12-14 we published commit `3bd17e0` for ARM64 and started a new offline Windows 11 Pro 26300.9457 overlay without a system .NET installation. The initial scan found 2/131 already compliant (Recall and XPS). The LocalSystem pass changed two task items. The administrator pass applied 126, found three already compliant and skipped the two LocalSystem entries as expected. The PcaSvc operation recorded Automatic to Disabled and a confirmed stop. OneDrive cleanup removed 400 files totalling 307,095,503 logical bytes.

All 12 startup checks passed after reboot, including **131/131 compliant** on the first scan with no reapplication. The startup audit classified 166 launches across 50 executable names, including one Explorer launch. No OneDrive, Xbox, SearchHost, SearchIndexer or CrossDeviceResume launches appeared. Secure Boot and TPM checks passed. PcaSvc and WSearch were stopped and disabled. PcaPatchDbTask and XblGameSaveTask were disabled.

We left the overlay running to take the following snapshots. The first scan includes the Edge browser because its removal uses a separate assistant. The second follows [browser removal and a reboot](edge-removal.md#residue-after-the-full-profile). These are observations at different uptimes, unsuitable for estimating net memory savings.

| Guest observation | After all | After Edge uninstall |
|---|---:|---:|
| Seconds since boot at inventory start | 102 | 172 |
| Live processes, including test tools | 82 | 82 |
| Running services, including qemu-ga | 61 | 61 |
| Ready or running tasks excluding the temporary QgaRun task | 172 | 172 |
| Distinct tasks started excluding QgaRun | 20 | 19 |
| AppX names across users / provisioned names | 73 / 18 | 73 / 18 |
| Enabled optional features / installed capabilities | 8 / 10 | 8 / 10 |
| SoftLandingTask.exe lifetime (ms) | 179 | 154 |
| mobsync.exe lifetime (ms) | 10,295 | 10,195 |
| upfc.exe lifetime (ms) | 88 | 60 |

Both boots showed two MicrosoftEdgeUpdate.exe starts. One process was still present at each sample. The updater also maintains WebView2. The four Xbox services were disabled. The non-removable XboxGameCallableUI package remained registered. Recall PolicyConfiguration ran while Recall was disabled. Keep the policy task and shared infrastructure. Neither the short-lived processes nor the unchanged service count demonstrated a further persistent saving from disabling a service.

For reproduction, enable successful process creation and termination auditing and Task Scheduler operational history before reboot in the disposable guest. Run [Measure-GuestInventory.ps1](../tests/Measure-GuestInventory.ps1) and [Measure-UpdaterStartup.ps1](../tests/Measure-UpdaterStartup.ps1) as the elevated interactive tester. Serialize each result with `ConvertTo-Json -Depth 7`. Check the Errors map and the Explorer positive control. The inventory captures later audit events than the first scan, including its own instrumentation. Keep raw inventories local.

### Which tasks actually keep a process running?

Across the three post-profile inventories, 19 distinct non-test tasks started on every observed boot. WwanSvc/OobeDiscovery appeared twice. AppID/PolicyConverter and UpdateOrchestrator/Schedule Work appeared once each. Only four non-test tasks were still running at all three samples. The recurring groups were the shared Edge updater, Wininet/CacheTask, Multimedia/SystemSoundsService and WlanSvc/CDSSync. Registration of the SoftLanding task did not translate into an observed task start.

We followed up on a separate clean offline ARM64 overlay of the same build. [Measure-GuestTaskHosts.ps1](../tests/Measure-GuestTaskHosts.ps1) runs in the elevated interactive guest account. It groups live Task Scheduler instances by EnginePID and reads process memory and selected loaded modules. A task can start or exit between these calls. A module name alone does not attribute the memory to that module.

* CacheTask and SystemSoundsService shared PID 4340. On a later boot they again shared one taskhostw.exe, with 2,932,736 private bytes for the process. Keep both. A singleton host also ran the Edge Update Core task, which maintains WebView2 after browser removal.
* CDSSync was the only reported task in PID 2760. The task XML showed an interactive WNF trigger with a one-minute delay. Its registered handler was WiFiCloudStore.dll, also loaded in PID 2760. Windows identifies this DLL as the WiFi Sync Provider. WlanSvc was stopped with Manual startup. At 155 and 343 seconds the host had 2,011,136 and 1,847,296 private bytes respectively. Its CPU counter read zero. Stopping and disabling only this task ended that process. After applying all and rebooting, the task was disabled, WlanSvc was still Manual and stopped and the scan passed 131/131.
* No physical Wi-Fi or cellular adapter was present. This experiment did not test network provisioning, credential sync, roaming or real connectivity. Keep both CDSSync and OobeDiscovery enabled in the catalog defaults. A future opt-in for machines without wireless hardware would need a separate connectivity test. Process private bytes are not a measured system-wide RAM saving.

After re-enabling CDSSync and rebooting with the same profile, the scan again passed 131/131. At 125 seconds the probe reported PID 4152 hosting CDSSync alone, with WiFiCloudStore.dll loaded, 2,007,040 private bytes and 0.016 s CPU. CacheTask and SystemSoundsService shared PID 2072. Both trials kept WlanSvc at Manual and stopped. The component cleanup below also ran between boots, so use the task-to-process mapping for attribution rather than comparing total process counts.

### Component store maintenance trial

The fresh guest's System32 OneDriveSetup.exe was 83,903,832 bytes. Its NTFS hard links included a WinSxS path. Deleting the System32 name alone cannot release the shared content. The file remained after the all profile and normal servicing.

DISM reported two reclaimable packages before and after applying all. In the disposable guest, after the profile reboot, we ran `DISM /Online /Cleanup-Image /StartComponentCleanup` once without ResetBase. It returned 0. The same `/AnalyzeComponentStore` query produced the following measurements.

| Stage | Actual store size | Backups and disabled features | Reclaimable packages | C drive available bytes |
|---|---:|---:|---:|---:|
| Before cleanup | 7.08 GB | 2.36 GB | 2 | 46,317,322,240 |
| After cleanup | 7.04 GB | 2.32 GB | 2 | 46,320,078,848 |
| After reboot | 7.04 GB | 2.32 GB | 2 | 46,360,010,752 |

The recommendation stayed Yes throughout. The first free-space delta was 2.63 MiB and the post-reboot delta was about 41 MiB. Background writes and the reboot affect free space. These deltas do not establish a guaranteed saving. The backup category is not an estimate of removable files. Keep normal Windows servicing and leave cleanup out of automatic profiles.

### Optional app payloads

On the clean follow-up guest, the main installed package directories for Calculator, Snipping Tool and Terminal contained about 19.53, 10.99 and 19.42 MiB of logical file data respectively. None of these applications appeared in the three launch inventories. The nine image and video extensions together accounted for about 64 MiB. Removing them can cost format support in other applications. These measurements exclude separate dependencies and do not estimate recoverable disk space. Keep these applications and codecs in the current profile.

### Local account, VLC and standalone OpenSSH

A separate clean offline Windows 11 Pro ARM64 26300.9457 VM used an interactive administrator with PrincipalSource Local. This trial did not apply the all profile. The following operations were isolated experiments. None was added to the automatic profiles.

#### Account tasks

CloudRestore/Backup ran without a Microsoft account. Task Scheduler events 100 and 102 were 515 ms apart and LastTaskResult was zero. The guest had no network. A successful task result does not establish any upload. CloudRestore/Restore and AppListBackup's Backup and BackupNonMaintenance had no recorded run. We disabled those four tasks and WlanSvc/CDSSync, rebooted, confirmed all five were disabled and restored all five to Ready. The Store package reported OK. We left wlidsvc, VaultSvc, TokenBroker and Windows Hello unchanged. The trial did not exercise physical Wi-Fi, biometric login or online Store operations. See [Windows Backup settings](https://support.microsoft.com/en-us/privacy/your-microsoft-account-your-data-your-choices).

#### VLC software decode

We staged the [VideoLAN x64 ZIP](https://get.videolan.org/vlc/3.0.24/win64/) for VLC 3.0.24 and FFmpeg 9.0.2 from the imageio-ffmpeg 0.8.2 Windows x64 wheel. The ZIP and wheel SHA-256 hashes matched their respective publisher indexes. [Test-VlcGuest.ps1](../tests/Test-VlcGuest.ps1) generates short local Matroska clips and captures PNG frames in the guest. An initial cold H.264 run hit a 30-second timeout. The final test allowed 90 seconds per process and used the same clips and options for both measurements.

We removed the current-user and provisioned copies of Microsoft.AV1VideoExtension, Microsoft.HEVCVideoExtension, Microsoft.VP9VideoExtensions, Microsoft.MPEG2VideoExtension, Microsoft.AVCEncoderVideoExtension and Microsoft.WebMediaExtensions. Their main package directories in the earlier sample totalled about 37.6 MiB of logical data. After reboot no matching registrations, provisioned entries or package directories were found. HEIF, RAW and WebP remained registered.

VLC decoded H.264, HEVC, VP9, AV1 and MPEG-2 before and after removal. For each codec the four distinct PNG hashes matched in order. Compare FrameHashes with Select-Object -Unique per codec because the scene filter repeats frames. This only tests software video decoding in VLC. It does not test audio, encoding, hardware acceleration, thumbnails or other players. In particular, keeping the HEIF extension alone does not guarantee [HEIC photo support](https://support.microsoft.com/en-gb/windows/apps/photos/photos-app-video-editor-error-can-t-view-this-file-type). There was no local reinstall payload in WindowsApps. Keep the extensions by default.

#### OpenSSH installation order

The guest started with OpenSSH.Client~~~~0.0.1.0 (9.5p2) and the inbox ssh-agent service disabled. We verified the release digest and signature of the [10.4p1 ARM64 MSI](https://github.com/PowerShell/Win32-OpenSSH/releases/tag/10.4.0.0p1-Preview) and installed only the Client feature. No server was installed. In a refreshed PATH the separate copies of ssh, scp and sftp took precedence. The agent service was now Automatic and running from Program Files.

Removing the [inbox capability](https://learn.microsoft.com/en-us/windows-server/administration/openssh/openssh_install_firstuse) left all three separate executables on PATH and ssh -V returned 10.4p1. **It also deleted the ssh-agent service registration** (SCM error 1060) even though the separate agent executable remained. Repairing the same client MSI with msiexec /fa returned 0 and restored the separate agent service. After reboot the agent was still Automatic and running. We did not connect to a remote server or load any keys.

An offline Add-WindowsCapability attempt with LimitAccess failed for lack of source files. The separate client and agent remained intact. The earlier inbox folder total was only 5,702,302 logical bytes. Do not automatically remove the inbox client on machines with a separate installation. Version precedence alone is insufficient to establish that removal is safe.

#### Full catalog and separate client checks

The opt-in `local-only` profile adds nine items. Only `all` also selects them. On a clean offline ARM64 overlay, an elevated local user ran `Jettison.exe --apply --profile all --include-system --run-id full`. The report recorded 137 applied and three already compliant, with no failures or skips. Both protected task groups and all nine new items were applied. OneDrive cleanup removed 400 files (307,095,503 bytes).

On another overlay with the standalone OpenSSH client installed, the same plan marked 139 items eligible. Only the inbox SSH client was blocked. An explicit attempt to remove it reported `SkippedIneligible` and returned exit code 1. The capability stayed installed and the standalone agent kept running. All 210 unit tests passed in the ARM64 guest.

After reboot, `--scan --profile all --include-system` reported 140 compliant and zero pending. Windows reported all nine targeted tasks disabled, no remaining current-user or provisioned entries for the six media extensions, and OpenSSH.Client absent. The Store, HEIF, RAW and WebP packages reported OK and Defender was running.

Selective rollback of the two protected items and all nine local-only items from that run with `--include-system` restored the nine tasks to Ready without conflicts. No temporary Jettison tasks remained before or after rollback. The six media extensions and SSH client returned `ReinstallRequired` with individual commands. This test did not reinstall them or roll back the other 129 items.

### Interactive review after applying all 140 items

On the interactive Windows 11 Pro ARM64 26300.9457 demo overlay, a CLI apply and a GUI apply overlapped. After reboot the scan reported 140 compliant, and none of the 35 Appx names in the catalog remained registered for the user or provisioned for new users. An Installed apps view opened during apply still showed entries labelled 8 KB. Use a new inventory after completion and sign-in to verify removal. ScreenSketch, the non-removable XboxGameCallableUI, WebView2 and its shared updater remained.

The two snapshots each had 140 records. They marked 111 and 82 as changed, with 56 IDs in both sets. Neither snapshot alone represents the original state. This is a concurrency issue. A future release should serialize apply and rollback across GUI and CLI sessions and show the running operation when another instance opens. Use a single run on a fresh overlay for rollback tests.

#### Accessibility and Start entries

An independent offline overlay accepted removal of `Language.Speech~~~en-US~0.0.1.0` and `Language.TextToSpeech~~~en-US~0.0.1.0`. After reboot both were NotPresent. Narrator, Magnifier, On-Screen Keyboard, Live captions and Voice access **still appeared in Start**. NarratorQuickStart was non-removable. The [language features](https://learn.microsoft.com/windows-hardware/manufacture/desktop/features-on-demand-language-fod?view=windows-11) provide shared speech functionality. Keep them out of cosmetic cleanup.

On a clean ARM64 26300.9457 VM, setting the Hidden attribute on `LiveCaptions.lnk`, `Magnify.lnk`, `Narrator.lnk`, `On-Screen Keyboard.lnk` and `VoiceAccess.lnk` in the current user's Programs/Accessibility folder removed all five entries from Get-StartApps across reboot. The Accessibility category disappeared from Start in Category view. Clearing Hidden brought all five entries back with matching SHA-256 hashes.

`ui.hide-accessibility-shortcuts` is included only in `all`. It checks the target and arguments before changing each shortcut and records its attributes and hash for rollback. Custom shortcuts may keep the category visible. The tools, their [keyboard shortcuts](https://support.microsoft.com/en-us/accessibility/windows/windows-keyboard-shortcuts-for-accessibility) and sign-in accessibility remain available.

Get Started and Windows Backup persisted throughout. Their application IDs end in `!WebExperienceHost` and `!WindowsBackup` respectively, both in the non-removable MicrosoftWindows.Client.CBS package. There are no equivalent user shortcuts to move. Disabling the backup tasks leaves the launcher visible. Preserve the package. Microsoft describes [Windows Backup as a system component](https://support.microsoft.com/en-us/servicing/os/windows-11/2023/09/kb5032038-overview-of-windows-backup-as-installed-in-windows-10-and-windows-11).

#### Start menu policy trials on Pro

The local tester on build 26300.9457 retained both Get Started and Windows Backup in Get-StartApps after setting the machine policies CloudContent/DisableGetStarted to 1 and SettingSync/EnableWindowsBackup to 0 and rebooting. The guest ADMX files included both policies. Microsoft lists [DisableGetStarted](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-experience#disablegetstarted) for Enterprise, Education and IoT Enterprise. The [backup policy](https://learn.microsoft.com/en-us/windows/configuration/windows-backup) governs scheduled backup. After clearing those test values, neither NoConnectedUser=1 nor NoConnectedUser=3 removed these entries in separate boots on the same disposable offline guest. We cleared the restriction. Jettison does not restrict Microsoft account sign-in or modify Client.CBS registration, manifests or StateRepository.

Windows Security remained a Start application registered by Microsoft.SecHealthUI. The tray process was absent in the demo guest and Defender was running. Settings still offered Open Windows Security in the test overlay. The tray setting does not remove the Start entry.

#### Per-app Start visibility on Pro ARM64 26300.9457

On a separate offline VM with a local account, the three app manifest entries had no explicit [AppListEntry](https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-uap-visualelements) override. The following shell experiments left all three original entries visible.

- Added the three exact AppUserModelIDs as string value names under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FileAssociation\NoStartPageAppUserModelIDs`. All three values survived reboot. So did all three entries in Get-StartApps. This [pinning and frequent-list setting](https://learn.microsoft.com/en-us/windows/win32/shell/appids) did not filter All apps. Removed the test values and the newly created empty key.
- Created three user shortcuts with the same explicit System.AppUserModel.ID values as the packaged apps. Validated target, arguments and IDs by reading the links back. Get-StartApps listed 74 entries instead of 71, including both sets. Marking the shortcuts Hidden restored the count to 71. The original three remained after reboot. Removed the test shortcuts after hash verification.
- With only the device PolicyManager Experience value and provider flag set for DisableGetStarted, NamedPolicy reported managed with effective value 0. Adding `HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent\DisableGetStarted=1` (DWORD) yielded 1 after reboot. Start's Other category still showed Get Started. Clicking it did not open a window. Removing both settings restored launch. Repeated with the CloudContent value alone, which also changed NamedPolicy to 1 and prevented launch from Start. Clearing it restored 0 and the same icon opened the offline Get Started window without reboot. This build-specific behavior leaves an unresponsive entry, so omit it from the cleanup profile.

#### Windows Backup visibility in Start's Category view

On 2026-12-15 a second disposable offline Windows 11 Pro ARM64 26300.9457 guest with a local tester account showed a difference between app enumeration and the actual menu. After restarting StartMenuExperienceHost, a Microsoft-Windows-Kernel-Registry trace captured 48,062 read operations from the new process. It opened the MicrosoftAccount policy key and queried EnterpriseDeviceAuthOnly. The trace identifies the process, without establishing which DLL made the requests.

We tested each machine policy separately, rebooted and inspected Start → All → Category → Other. Get-StartApps continued to report 71 entries including all three target IDs in each trial.

| Test | Visible result |
| --- | --- |
| [DisableUserAuth](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-msapolicy) = 1 | [Windows Backup disappeared](screenshots/start-backup-hidden.png) from all four pages of Other. Get Started and Windows Security remained. |
| Removed the test value and its previously absent empty key, then restarted StartMenuExperienceHost | [Windows Backup returned](screenshots/start-backup-restored.png), confirmed by its tooltip. |
| [EnterpriseDeviceAuthOnly](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-accounts#restricttoenterprisedeviceauthenticationonly) = 1 alone | All three entries remained visible. Removed the value and verified both policies were absent. |

Keep both policies out of cleanup profiles. DisableUserAuth blocks consumer Microsoft account authentication across apps and services. An offline Store package status of OK does not verify online account access. The trial covered Category view only. No package registration, manifest or StateRepository changes were made.

Microsoft.ApplicationCompatibilityEnhancements 1.2511.9.0 ARM64 was removable and provisioned. The manifest specifies AppListEntry=none. The package held 140 files totalling 3,144,089 logical bytes, including two SDBs and compatibility DLLs. No process was observed running from its install directory. That observation cannot establish that other programs never use its files. Keep the package in the recommended profile.

#### Taskbar

On the test overlay, TaskbarAl=0 and [NoPinningStoreToTaskbar](https://learn.microsoft.com/en-us/windows/configuration/supported-csp-taskbar-windows) set to 1 in the current user's Explorer policy moved Start left and removed the Store icon after reboot. The Store package reported OK. Clearing the two values and rebooting restored centered alignment and allowed pinning again. Windows did not automatically recreate the Store pin. No Taskband blobs were written by Jettison.

#### System drive folders

Both PerfLogs and inetpub had zero children including hidden entries in the demo guest. Removing them would reclaim no file payload. Keep inetpub even when IIS is disabled, as instructed by [KB5055523](https://support.microsoft.com/en-us/servicing/os/windows-11/2025/04/april-8-2025-kb5055523-os-build-26100-3775). The earlier 140-item profile enabled `dev.show-hidden-files`.

On a separate overlay we set only the Hidden attribute on PerfLogs, set Explorer's Hidden value to 1 and rebooted. A generic Shell.Application namespace listing omitted PerfLogs. The actual Explorer window still displayed PerfLogs and ProgramData, confirmed by both the screen and the open window's Document.Folder.Items collection. Do not report a successful hide based on the namespace listing alone. That first experiment left inetpub untouched.

#### Follow-up on the 144-item catalog

A separate elevated ARM64 Pro run applied the two folder items, two taskbar items, Legacy Player feature disable and capability removal together. After reboot all six scanned compliant. A real Explorer window on the Windows drive omitted both folders. Both still existed with Hidden and Directory attributes. The inetpub security descriptor matched its pre-apply value. The Legacy Player capability reported NotPresent. Rollback restored both folder attributes and both registry values, leaving the original Explorer Hidden preference at 2. The Store icon requires manual repinning. Restoring the player requires a capability source. This focused check was separate from the earlier 140-item run.

### Edge Update process lifetimes

On two offline ARM64 overlays from the same base we enabled successful process creation and termination auditing plus Task Scheduler operational history before reboot. [Measure-UpdaterStartup.ps1](../tests/Measure-UpdaterStartup.ps1) reads the current boot in the elevated guest. It pairs Security 4688 and 4689 by image, PID and record order up to the next use of that PID. Compare Task Scheduler event 129 ProcessID with the launch PID and timestamp. A missing exit and no live match is inconclusive.

For the longer sample we also read the retained events between consecutive Kernel-General boot markers. With `all`, the Core task started PID 3528 at sign-in. It ran for 825 seconds and its child ran for 1.094 seconds. A separate services.exe child ran for 222 ms and its own child for 60 ms. The clean guest also ran the Core task (813 seconds), two service-parented pairs and a UA task (722 ms). The long lifetimes include the end of the observation window and may reflect guest shutdown. Do not interpret them as updater timeouts.

On another boot, at about 51 seconds with `all` and 55 seconds on the control, each guest had one live Core process with 7.45 and 7.23 MiB of private bytes respectively. These are single observations, not evidence of a memory regression. SoftLandingTask and mobsync exited in both samples. Keep the shared Edge and WebView2 updater enabled. The offline test does not establish online update behavior.

### Legacy Windows Media Player payload

Running [Measure-LegacyPlayer.ps1](../tests/Measure-LegacyPlayer.ps1) as the elevated tester in the disposable guest distinguished the optional feature, capability and modern player. The probe only reads state. Directory totals exclude reparse points and do not measure component-store savings.

| Observation | After all and two boots | After separate capability removal |
|---|---|---|
| WindowsMediaPlayer optional feature | Disabled | Absent |
| `Media.WindowsMediaPlayer~~~~0.0.12.0` | Installed | NotPresent |
| Installed MediaPlayer servicing packages | 4 | 0 |
| Files in both Windows Media Player program directories | 0 | 0 |
| Microsoft.ZuneMusic | Absent | Absent |
| MediaPlayback | Enabled | Enabled |
| Media Foundation startup and shutdown | Both succeeded | Both succeeded |

The nine codec and image extension names and the four sampled library checks were unchanged. We did not test decoding or measure freed disk space. The removal reported no restart required. An offline `Add-WindowsCapability -Online -Name Media.WindowsMediaPlayer~~~~0.0.12.0 -LimitAccess` attempt failed because the local source files were unavailable. The capability remained absent. Removing it would prevent the existing feature snapshot from re-enabling the player without first reacquiring the payload. The `features-clean` profile retains the reversible feature action. The 144-item `all` profile also removes the payload with a reinstallation warning. For installation with a source available see [Microsoft’s Windows Media Player Legacy instructions](https://support.microsoft.com/en-us/windows/apps/windowsmediaplayer/troubleshoot-windows-media-player-errors?id=8163).

### Windows Search after reboot

Both `lean` and `all` include `system.disable-windows-search-indexing` and `system.disable-indexer-maintenance`. The clean post-reboot scan confirmed `WSearch\Start = 4` and `Shell\IndexerAutomaticMaintenance = Disabled`. In the separate 38-second sample, WSearch was absent from running services. Neither the startup list nor the process snapshot contained SearchIndexer.exe, SearchProtocolHost.exe or SearchFilterHost.exe.

SearchHost.exe remained present as the search UI (PID 4664, 87.6 MiB private bytes, 205.7 MiB working set). These counters overlap and do not predict reclaimable RAM. The UI process alone does not indicate that indexing is enabled.

### Search UI follow-up on a separate ARM64 overlay

In the earlier boot trace, COM chain `5ff0913c-7d57-4e3c-8cbd-d36aae56d26f` connected Explorer (4348) to sihost (3708) and then sihost to SearchHost (2660). The latter received method 6 on IID `92696c00-7578-48e1-ac1a-2ca909e2c8cf`. This identifies the shell client in that trace. The parent process in a fresh VM was a shared svchost running DcomLaunch and other services. We left the broker and the CBS package intact.

We isolated six existing controls on a fresh guest (indexing, index maintenance, taskbar icon, Bing suggestions, highlights/web and WebView2). SearchHost still launched at sign-in. After a separate reboot with `Get-MMAgent` confirming `ApplicationPreLaunch=False`, process creation auditing recorded Explorer at 05:58:16 and SearchHost at 05:58:17 guest time. We restored the global setting and excluded it from the new item.

The [DisableSearch policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-search#disablesearch) disables the search UI for every user, including Win+S and typing in Start. It does not change WSearch. The new `hardening.disable-search-ui` item is limited to `hardening` and `all` on eligible Windows 11 editions from build 22621. Use `lean` to disable indexing while retaining Start search.

With the 132-item ARM64 executable we applied just the new item over the six controls and rebooted. Start opened without a search field. Typing C and pressing Win+S in separate checks did not open Search. Of 289 security events 4688 since boot, Explorer and StartMenuExperienceHost were present and SearchHost was absent. Snapshot rollback returned Restored and removed the previously absent DisableSearch value. After reboot, SearchHost appeared in the first 136 events, typing C found Control Panel and Win+S opened Search. WSearch stayed disabled throughout. This check covers sign-in and interactive search on this build. We did not measure a net memory delta.

## Running services

Decision for all 63 rows is **keep**. Each reason describes the dependency or tradeoff that rules out a general-purpose change. Auto and Manual come from Win32_Service. The later column indicates presence at 65 seconds in the same boot. A service can stop when idle. The VM agent is specific to this testbench.

| ID | Service | Start | Later | Reason to keep |
|---|---|---|---|---|
| S1 | `AppIDSvc` | Manual | yes | Core Application Identity service that verifies application signatures for AppLocker and security policies. |
| S2 | `Appinfo` | Manual | yes | Required for UAC elevation and running administrative applications cleanly. |
| S3 | `AppXSvc` | Auto | yes | Core AppX deployment infrastructure required for Microsoft Store and inbox UWP apps. |
| S4 | `AudioEndpointBuilder` | Auto | yes | Manages audio device endpoints so playback and recording devices remain functional. |
| S5 | `Audiosrv` | Auto | yes | Core Windows Audio service required for system and application sound output. |
| S6 | `BDESVC` | Manual | yes | BitLocker Drive Encryption service protecting encrypted volumes and unlock workflows. |
| S7 | `BFE` | Auto | yes | Base Filtering Engine required by Windows Firewall, IPsec, and network filtering. |
| S8 | `BrokerInfrastructure` | Auto | yes | Core background task infrastructure coordinating system and app activation. |
| S9 | `camsvc` | Auto | yes | Capability Access Manager enforcing privacy permissions for camera, microphone, and sensors. |
| S10 | `ClipSVC` | Manual | yes | Client License Service required for Microsoft Store app licensing and activation. |
| S11 | `CoreMessagingRegistrar` | Auto | yes | Core system messaging broker required for shell and UWP inter-process communication. |
| S12 | `CryptSvc` | Auto | yes | Cryptographic Services required for Windows Update, catalog signatures, and certificates. |
| S13 | `DcomLaunch` | Auto | yes | Fundamental DCOM Server Process Launcher required for COM and DCOM service activation. |
| S14 | `Dhcp` | Auto | yes | Essential network service managing IPv4 and IPv6 DHCP leases and DNS registration. |
| S15 | `DispBrokerDesktopSvc` | Auto | yes | Display Policy Service managing monitor topology, scaling, and multi-display connections. |
| S16 | `Dnscache` | Auto | yes | Core DNS Client service required for host name resolution and network connectivity. |
| S17 | `DsmSvc` | Manual | yes | Device Setup Manager required for plug-and-play device driver and metadata installation. |
| S18 | `EventLog` | Auto | yes | Core Windows Event Log service essential for troubleshooting, security auditing, and diagnostics. |
| S19 | `EventSystem` | Auto | yes | COM+ Event System distributing system notifications across core Windows components. |
| S20 | `FontCache` | Auto | yes | Windows Font Cache service maintaining reliable typography rendering for shell and apps. |
| S21 | `FrameServerMonitor` | Manual | no | Keep the camera monitor for camera apps and Windows Hello hardware absent from the VM. |
| S22 | `gpsvc` | Auto | yes | Group Policy Client required to apply local security, administrative, and Jettison policy settings. |
| S23 | `iphlpsvc` | Auto | yes | IP Helper providing IPv6 transition, tunnel connectivity, and network interface notifications. |
| S24 | `KeyIso` | Manual | yes | CNG Key Isolation security service protecting private keys, certificates, and Windows Hello credentials. |
| S25 | `LanmanWorkstation` | Auto | yes | Workstation service required for SMB file shares, mapped network drives, and UNC paths. |
| S26 | `LicenseManager` | Manual | yes | Windows License Manager supporting Store app license validation and digital entitlements. |
| S27 | `LSM` | Auto | yes | Local Session Manager core OS service managing user logon sessions and Fast User Switching. |
| S28 | `MDCoreSvc` | Auto | yes | Microsoft Defender Core Service protecting endpoint security operations. |
| S29 | `mpssvc` | Auto | yes | Windows Defender Firewall service enforcing inbound and outbound network protection rules. |
| S30 | `NcbService` | Manual | yes | Network Connection Broker maintaining network connectivity state for modern apps and shell. |
| S31 | `netprofm` | Manual | yes | Network List Service identifying connected networks and applying firewall network profiles. |
| S32 | `nsi` | Auto | yes | Network Store Interface Service delivering network routing and interface state to the OS stack. |
| S33 | `Power` | Auto | yes | Core Power service managing sleep states, power plans, battery policies, and hardware transitions. |
| S34 | `ProfSvc` | Auto | yes | User Profile Service essential for loading, unloading, and maintaining Windows user profiles. |
| S35 | `qemu-ga` | Auto | yes | Guest control and inventory transport. Exclude from estimates for physical Windows installations. |
| S36 | `RmSvc` | Manual | yes | Radio Management Service controlling Wi-Fi, Bluetooth, cellular, and Airplane Mode toggles. |
| S37 | `RpcEptMapper` | Auto | yes | RPC Endpoint Mapper fundamental to resolving RPC interfaces across Windows services. |
| S38 | `RpcSs` | Auto | yes | Remote Procedure Call service foundational to nearly all Windows subsystem communications. |
| S39 | `SamSs` | Auto | yes | Security Accounts Manager storing local account credentials and supporting authentication. |
| S40 | `Schedule` | Auto | yes | Task Scheduler core service required for OS maintenance, security, and servicing tasks. |
| S41 | `SENS` | Auto | yes | System Event Notification Service tracking logon, network, and power state events for services. |
| S42 | `ShellHWDetection` | Auto | yes | AutoPlay device arrival notifications. Avoid changing removable-media behavior. |
| S43 | `sppsvc` | Auto | no | Software Protection service protecting Windows OS activation and digital license state. |
| S44 | `StateRepository` | Auto | yes | State Repository Service required by Start Menu, Shell, Store, and AppX package state. |
| S45 | `SystemEventsBroker` | Auto | yes | System Events Broker coordinating background triggers for system and modern apps. |
| S46 | `TextInputManagementService` | Auto | yes | Text input service required for IMEs, touch keyboard, and typing. |
| S47 | `Themes` | Auto | yes | Keep desktop themes, accessibility and the shell appearance selected by the user. |
| S48 | `TimeBrokerSvc` | Manual | yes | Time Broker coordinating timer-based background work for Windows components and apps. |
| S49 | `TokenBroker` | Manual | yes | Web Account Manager supporting Microsoft Store, Windows Hello, and app authentication tokens. |
| S50 | `TrustedInstaller` | Manual | yes | Windows Modules Installer required for CBS servicing and OS updates. |
| S51 | `UserManager` | Auto | yes | User Manager service orchestrating user session runtime components and shell startup. |
| S52 | `Wcmsvc` | Auto | yes | Windows Connection Manager managing automatic switching across Ethernet, Wi-Fi, and cellular links. |
| S53 | `WdNisSvc` | Manual | yes | Microsoft Defender Network Inspection Service providing real-time network threat protection. |
| S54 | `webthreatdefsvc` | Manual | yes | Web Threat Defense security service protecting against phishing and malicious credential reuse. |
| S55 | `WinDefend` | Auto | yes | Microsoft Defender Antivirus service providing core malware protection. |
| S56 | `WinHttpAutoProxySvc` | Manual | yes | WinHTTP Web Proxy Auto-Discovery supporting proxy resolution for system and Store traffic. |
| S57 | `winmgmt` | Auto | yes | Windows Management Instrumentation core service required by OS and Jettison tooling. |
| S58 | `wlidsvc` | Manual | yes | Microsoft Account Sign-in Assistant needed for Store, license sync, and MSA authentication. |
| S59 | `WpnService` | Auto | yes | Windows Push Notifications System Service delivering local system alerts and action center toasts. |
| S60 | `XtaCache` | Auto | yes | ARM64 Prism x86 and x64 translation cache service essential for emulated app compatibility. |
| S61 | `UdkUserSvc_*` | Manual | yes | Coordinates shell components for the signed-in user. This service received COM calls. |
| S62 | `webthreatdefusersvc_*` | Auto | yes | Per-user Web Threat Defense service supporting SmartScreen and credential protection. |
| S63 | `WpnUserService_*` | Auto | yes | Per-user Windows Push Notifications host delivering desktop toast notifications. |

## Scheduled tasks

Paths are relative to `\Microsoft\Windows\` except where an absolute path is shown. The Action column lists the configured executable or the COM handler DLL from the guest registry. For 8 of the 122 COM tasks the in-process DLL was not resolved, so the table retains the class ID. Registration alone does not establish execution. Started means Task Scheduler Operational event 100 since boot in the 65-second sample. A dash means no event observed. The rationale is a risk assessment, not a claim that the underlying feature was exercised.

| ID | Task | Action | Started | Decision | Rationale |
|---|---|---|---|---|---|
| T1 | `.NET Framework\.NET Framework NGEN v4.0.30319` | `mscoree.dll` | - | Keep | Compiles 32-bit .NET Framework assemblies into native images during maintenance for app reliability. |
| T2 | `.NET Framework\.NET Framework NGEN v4.0.30319 64` | `mscoree.dll` | - | Keep | Compiles 64-bit .NET Framework assemblies into native images during idle OS servicing. |
| T3 | `.NET Framework\.NET Framework NGEN v4.0.30319 64 Critical` | `mscoree.dll` | yes | Keep | Compiles priority 64-bit .NET Framework native images after security or runtime updates. |
| T4 | `.NET Framework\.NET Framework NGEN v4.0.30319 Arm64` | `mscoree.dll` | - | Keep | Compiles ARM64 .NET Framework assemblies into native images for native compatibility. |
| T5 | `.NET Framework\.NET Framework NGEN v4.0.30319 Arm64 Critical` | `mscoree.dll` | - | Keep | Compiles critical ARM64 .NET Framework native images promptly after runtime servicing. |
| T6 | `.NET Framework\.NET Framework NGEN v4.0.30319 Critical` | `mscoree.dll` | yes | Keep | Compiles critical 32-bit .NET Framework native images promptly after updates. |
| T7 | `AccountHealth\RecoverabilityToastTask` | `AccountHealth.dll` | - | Keep | Alerts the user when Microsoft account recovery or sign-in attention is needed. |
| T8 | `Active Directory Rights Management Services Client\AD RMS Rights Policy Template Management (Manual)` | `msdrm.dll` | - | Keep | Manual-only AD RMS rights template task that stays dormant unless enterprise RMS is used. |
| T9 | `AppID\EDP Policy Manager` | `AppLockerCsp.dll` | - | Keep | Refreshes AppID Enterprise Data Protection policy rules for application security boundaries. |
| T10 | `AppID\PolicyConverter` | `appidpolicyconverter.exe` | - | Keep | Converts AppLocker XML policy definitions into binary format enforced by AppIDSvc. |
| T11 | `AppID\VerifiedPublisherCertStoreCheck` | `appidcertstorecheck.exe` | - | Keep | Updates the AppLocker verified publisher certificate store for trusted app enforcement. |
| T12 | `Application Experience\SdbinstMergeDbTask` | `sdbinst.exe` | - | Keep | Merges custom shim compatibility databases installed via sdbinst for legacy app support. |
| T13 | `applicationdata\appuriverifierdaily` | `AppHostRegistrationVerifier.exe` | - | Keep | Performs daily verification of app-to-website URI handler associations for Store apps. |
| T14 | `applicationdata\appuriverifierinstall` | `AppHostRegistrationVerifier.exe` | - | Keep | Validates app URI handler registrations when new packaged apps are installed. |
| T15 | `applicationdata\CleanupTemporaryState` | `rundll32.exe` | - | Keep | Removes orphaned temporary AppData state left behind by packaged apps. |
| T16 | `applicationdata\DsSvcCleanup` | `dstokenclean.exe` | - | Keep | Cleans up expired Data Sharing Service broker files to keep app data tidy. |
| T17 | `AppListBackup\Backup` | `AppListBackupLauncher.dll` | - | Keep | Backs up the user's installed app list metadata to protect recovery workflows. |
| T18 | `AppListBackup\BackupNonMaintenance` | `AppListBackupLauncher.dll` | - | Keep | Runs out-of-band app list backup when installed package inventory changes. |
| T19 | `AppxDeploymentClient\Pre-staged app cleanup` | `rundll32.exe` | - | Keep | Removes superseded pre-staged AppX packages to keep Store deployment state consistent. |
| T20 | `AppxDeploymentClient\UCPD velocity` | `UCPDMgr.exe` | - | Keep | Maintains User Choice Protection Driver configuration for default app association integrity. |
| T21 | `BitLocker\BitLocker Encrypt All Drives` | `edptask.dll` | - | Keep | Supports scheduled BitLocker volume encryption protection policies. |
| T22 | `BitLocker\BitLocker MDM policy Refresh` | `edptask.dll` | - | Keep | Refreshes BitLocker encryption compliance state for managed or policy-configured devices. |
| T23 | `Bluetooth\UninstallDeviceTask` | `BthUdTask.exe` | - | Keep | Completes background cleanup when a paired Bluetooth peripheral is uninstalled. |
| T24 | `BrokerInfrastructure\BgTaskRegistrationMaintenanceTask` | `{E984D939-0E00-4DD9-AC3A-7ACA04745521}` | - | Keep | Maintains background task registrations so core UWP and system brokers stay healthy. |
| T25 | `capabilityaccessmanager\maintenancetasks` | `rundll32.exe` | - | Keep | Maintains privacy capability access state for microphone, camera, and location controls. |
| T26 | `CertificateServicesClient\AikCertEnrollTask` | `ngctasks.dll` | - | Keep | Enrolls TPM Attestation Identity Key certificates supporting device security and Windows Hello. |
| T27 | `CertificateServicesClient\CryptoPolicyTask` | `ngctasks.dll` | - | Keep | Applies cryptographic policy updates and root certificate configurations from Windows. |
| T28 | `CertificateServicesClient\KeyPreGenTask` | `ngctasks.dll` | yes | Keep | Pre-generates cryptographic key pairs for smooth certificate enrollment and authentication. |
| T29 | `CertificateServicesClient\SystemTask` | `dimsjob.dll` | - | Keep | Manages machine-level certificate auto-enrollment and renewal for network and security trust. |
| T30 | `CertificateServicesClient\UserTask` | `dimsjob.dll` | - | Keep | Handles user-level certificate enrollment and renewal for authentication and encryption. |
| T31 | `CertificateServicesClient\UserTask-Roam` | `dimsjob.dll` | - | Keep | Synchronizes roaming user certificates and credential material when configured. |
| T32 | `Chkdsk\ProactiveScan` | `pstask.dll` | - | Keep | Runs online NTFS health checks during maintenance to catch file system corruption early. |
| T33 | `Chkdsk\SyspartRepair` | `bcdboot.exe` | - | Keep | Repairs system partition metadata issues to safeguard OS boot reliability. |
| T34 | `CloudExperienceHost\CreateObjectTask` | `{E4544ABA-62BF-4C54-AAB2-EC246342626C}` | - | Keep | Initializes CloudExperienceHost COM objects needed by OOBE, account setup, and sign-in dialogs. |
| T35 | `CloudRestore\Backup` | `CloudRestoreLauncher.dll` | - | Keep | Preserve cloud backup of user settings. |
| T36 | `CloudRestore\Restore` | `CloudRestoreLauncher.dll` | - | Keep | Preserve restoration of backed-up settings. |
| T37 | `ConsentUX\UnifiedConsent\UnifiedConsentSyncTask` | `unifiedconsent.dll` | - | Keep | Synchronizes user privacy consent choices across Windows settings experiences. |
| T38 | `Containers\CmCleanup` | `cmcleanup.dll` | - | Keep | Cleans up obsolete Windows container and sandbox metadata safely. |
| T39 | `Data Integrity Scan\Data Integrity Check And Scan` | `discan.dll` | - | Keep | Verifies ReFS and storage data integrity metadata to protect stored files from corruption. |
| T40 | `Data Integrity Scan\Data Integrity Scan` | `discan.dll` | - | Keep | Scans resilient storage volumes during maintenance to detect silent data corruption. |
| T41 | `Data Integrity Scan\Data Integrity Scan for Crash Recovery` | `discan.dll` | - | Keep | Runs post-crash volume integrity verification to protect file system recovery. |
| T42 | `Defrag\ScheduledDefrag` | `defrag.exe` | - | Keep | Performs routine SSD TRIM and volume optimization to maintain storage health. |
| T43 | `Device Information\Device` | `devicecensus.exe` | - | Keep | System-context Device Census. This offline test cannot rule out effects on compatibility assessment. |
| T44 | `Device Information\Device User` | `devicecensus.exe` | - | Keep | User-context Device Census. Preserve compatibility assessment pending an online update test. |
| T45 | `Device Setup\Metadata Refresh` | `DeviceSetupManagerAPI.dll` | - | Keep | Refreshes hardware device metadata and icons for connected peripherals. |
| T46 | `DeviceDirectoryClient\HandleCommand` | `DeviceDirectoryClient.dll` | - | Keep | Processes Device Directory commands supporting Windows account and device management. |
| T47 | `DeviceDirectoryClient\HandleWnsCommand` | `DeviceDirectoryClient.dll` | - | Keep | Handles WNS-triggered Device Directory actions for Find My Device and account security. |
| T48 | `DeviceDirectoryClient\IntegrityCheck` | `DeviceDirectoryClient.dll` | - | Keep | Verifies integrity of local device registration records used by Microsoft account features. |
| T49 | `DeviceDirectoryClient\LocateCommandUserSession` | `DeviceDirectoryClient.dll` | - | Keep | Supports authorized Find My Device location requests in the active user session. |
| T50 | `DeviceDirectoryClient\RegisterDeviceAccountChange` | `DeviceDirectoryClient.dll` | - | Keep | Updates device registration when user account associations change. |
| T51 | `DeviceDirectoryClient\RegisterDeviceLocationRightsChange` | `DeviceDirectoryClient.dll` | - | Keep | Updates device directory state when location access permissions are changed. |
| T52 | `DeviceDirectoryClient\RegisterDevicePeriodic24` | `DeviceDirectoryClient.dll` | - | Keep | Periodically refreshes device registration for Store, licensing, and account services. |
| T53 | `DeviceDirectoryClient\RegisterDevicePolicyChange` | `DeviceDirectoryClient.dll` | - | Keep | Synchronizes device registration state after relevant security or MDM policy changes. |
| T54 | `DeviceDirectoryClient\RegisterDeviceProtectionStateChanged` | `DeviceDirectoryClient.dll` | - | Keep | Reports BitLocker and device protection state changes to account recovery services. |
| T55 | `DeviceDirectoryClient\RegisterDeviceSettingChange` | `DeviceDirectoryClient.dll` | - | Keep | Updates device registration records when key system settings change. |
| T56 | `DeviceDirectoryClient\RegisterUserDevice` | `DeviceDirectoryClient.dll` | - | Keep | Registers the user's device association for Store, licenses, and account continuity. |
| T57 | `Diagnosis\RecommendedTroubleshootingScanner` | `MitigationClient.dll` | - | Keep | Keep recommended troubleshooting and automatic repair available. |
| T58 | `Diagnosis\UnexpectedCodepath` | `UCConfigTask.exe` | - | Keep | UCConfigTask runs on a system event. No independent benefit demonstrated for suppressing it. |
| T59 | `DirectX\DirectXDatabaseUpdater` | `directxdatabaseupdater.exe` | - | Keep | Updates the DirectX graphics compatibility database for GPU drivers and apps. |
| T60 | `DirectX\DXGIAdapterCache` | `dxgiadaptercache.exe` | yes | Keep | Refreshes the DXGI display adapter cache to prevent graphics enumeration glitches. |
| T61 | `DiskCleanup\SilentCleanup` | `cleanmgr.exe` | - | Keep | Performs safe automatic cleanup of stale Windows temporary and servicing files. |
| T62 | `DiskFootprint\Diagnostics` | `disksnapshot.exe` | - | Keep | Maintains disk usage diagnostic metadata used by Windows Storage settings. |
| T63 | `DiskFootprint\StorageSense` | `StorageUsage.dll` | - | Keep | Powers user-configured Storage Sense cleanup of temporary files and Recycle Bin. |
| T64 | `DUSM\dusmtask` | `dusmtask.exe` | - | **Opt-in** | Pair with disabled DusmSvc only. Per-app traffic accounting can become stale. |
| T65 | `EDP\EDP App Launch Task` | `edptask.dll` | - | Keep | Handles Enterprise Data Protection launch checks for protected corporate apps. |
| T66 | `EDP\EDP Auth Task` | `edptask.dll` | - | Keep | Refreshes authentication context for Enterprise Data Protection policies. |
| T67 | `EDP\EDP Inaccessible Credentials Task` | `edptask.dll` | - | Keep | Notifies and recovers access when EDP-protected credentials become unavailable. |
| T68 | `EDP\StorageCardEncryption Task` | `edptask.dll` | - | Keep | Manages removable storage card encryption when Enterprise Data Protection is active. |
| T69 | `ExploitGuard\ExploitGuard MDM policy Refresh` | `MitigationConfiguration.dll` | yes | Keep | Refreshes Microsoft Defender Exploit Guard mitigation policies for endpoint security. |
| T70 | `Flighting\FeatureConfig\ReconcileConfigs` | `fcon.dll` | - | Keep | Reconciles Windows servicing feature configurations delivered with cumulative updates. |
| T71 | `Flighting\FeatureConfig\ReconcileFeatures` | `fcon.dll` | - | Keep | Maintains feature rollout states tied to Windows servicing and OS stability. |
| T72 | `Flighting\FeatureConfig\SafeguardsReconciliation` | `fcon.dll` | - | Keep | Applies Windows Update compatibility safeguard holds to prevent broken upgrades. |
| T73 | `Flighting\OneSettings\RefreshCache` | `wosc.dll` | - | Keep | Refreshes servicing configuration cache used by Windows Update and core OS components. |
| T74 | `Hotpatch\Monitoring` | `cmd.exe` | - | Keep | Monitors Windows hotpatch security update health and compliance state. |
| T75 | `input\InputSettingsRestoreDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task restoring saved keyboard, pen, and touch preferences. |
| T76 | `input\LocalUserSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task synchronizing local user typing and input settings. |
| T77 | `input\MouseSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task applying mouse pointer and button preference sync data. |
| T78 | `input\PenSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task applying stylus and pen input preference sync data. |
| T79 | `input\RemoteMouseSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task synchronizing mouse settings across remote sessions. |
| T80 | `input\RemotePenSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task synchronizing pen input settings across remote sessions. |
| T81 | `input\RemoteTouchpadSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task synchronizing touchpad settings across remote sessions. |
| T82 | `input\syncpensettings` | `SettingsHandlers_Pen.dll` | - | Keep | Input task preserving Surface and stylus pen configuration settings. |
| T83 | `input\TouchpadSyncDataAvailable` | `InputCloudStore.dll` | - | Keep | Input task applying precision touchpad gesture and sensitivity settings. |
| T84 | `InstallService\RestoreDevice` | `InstallServiceTasks.dll` | - | Keep | Store InstallService task supporting app restore on device recovery. |
| T85 | `InstallService\ScanForUpdates` | `InstallServiceTasks.dll` | - | Keep | Microsoft Store task checking for inbox and Store app security updates. |
| T86 | `InstallService\ScanForUpdatesAsUser` | `InstallServiceTasks.dll` | - | Keep | Per-user Store task scanning installed user apps for updates. |
| T87 | `InstallService\SmartRetry` | `InstallServiceTasks.dll` | - | Keep | Store task retrying interrupted app installs and updates cleanly. |
| T88 | `International\Synchronize Language Settings` | `CoreGlobConfig.dll` | yes | Keep | Keeps system UI, welcome screen, and user regional language settings aligned. |
| T89 | `LanguageComponentsInstaller\Installation` | `LanguageComponentsInstaller.dll` | - | Keep | Installs requested language packs, keyboards, and OCR components reliably. |
| T90 | `LanguageComponentsInstaller\ReconcileLanguageResources` | `{D0582E3B-3126-4CAA-9155-AC37C912A489}` | - | Keep | Repairs and aligns installed language resources after Windows servicing updates. |
| T91 | `LanguageComponentsInstaller\Uninstallation` | `LanguageComponentsInstaller.dll` | - | Keep | Cleanly removes unused language components when languages are removed by the user. |
| T92 | `License Manager\TempSignedLicenseExchange` | `TempSignedLicenseExchangeTask.dll` | - | Keep | Protects Store and OS licensing by exchanging temporary signed app licenses. |
| T93 | `Location\WindowsActionDialog` | `WindowsActionDialog.exe` | - | Keep | Displays standard Windows location permission prompt dialogs when apps request access. |
| T94 | `Management\Provisioning\Cellular` | `ProvTool.exe` | - | Keep | Applies carrier and cellular provisioning profiles on tablets and WWAN devices. |
| T95 | `Management\Provisioning\Logon` | `ProvTool.exe` | - | Keep | Executes configured provisioning package tasks during user logon. |
| T96 | `MUI\LPRemove` | `lpremove.exe` | - | Keep | Removes orphaned Multilingual User Interface language packs during OS servicing. |
| T97 | `Multimedia\SystemSoundsService` | `PlaySndSrv.dll` | yes | Keep | Launches the per-session system sounds host for Windows audio notifications. |
| T98 | `Network Connectivity Status Indicator\NcsiIdentifyUserProxies` | `netprofm.dll` | yes | Keep | Detects user proxy settings so Windows NCSI accurately reports internet connectivity. |
| T99 | `NlaSvc\WiFiTask` | `WiFiTask.exe` | - | Keep | Updates Network Location Awareness state on Wi-Fi transitions to keep network profiles accurate. |
| T100 | `PCRPF\PCR Prediction Framework Firmware Update Task` | `rundll32.exe` | - | Keep | Maintains TPM Platform Configuration Register predictions for BitLocker stability across firmware updates. |
| T101 | `PerformanceTrace\ShowFeedbackToast` | `PerformanceTraceHandler.dll` | - | Off | Performance feedback popup. |
| T102 | `PerformanceTrace\WhesvcToast` | `PerformanceTraceHandler.dll` | - | Off | Hotkey trace notification. This switch concerns the UI only. |
| T103 | `PI\Secure-Boot-Update` | `TpmTasks.dll` | - | Keep | Security servicing task updating UEFI Secure Boot DB and DBX revocation databases. |
| T104 | `PI\Sqm-Tasks` | `TpmTasks.dll` | - | **Opt-in** | Collects TPM and boot configuration information. The separate Secure Boot update and TPM maintenance tasks stay enabled. |
| T105 | `Plug and Play\Device Install Group Policy` | `pnppolicy.dll` | - | Keep | Applies device installation restriction policies during hardware setup. |
| T106 | `Plug and Play\Device Install Reboot Required` | `pnpui.dll` | yes | Keep | Notifies the user when newly installed hardware drivers require a restart. |
| T107 | `Plug and Play\Sysprep Generalize Drivers` | `drvinst.exe` | - | Keep | Supports clean driver generalization during Windows imaging and Sysprep workflows. |
| T108 | `Pluton\Pluton-Ksp-Provisioning` | `PlutonTasks.dll` | yes | Keep | Provisions Microsoft Pluton hardware security key storage provider for credentials and Hello. |
| T109 | `Printing\EduPrintProv` | `eduprintprov.exe` | - | Keep | School printer provisioning. The VM has no managed printers to validate this change. |
| T110 | `Printing\PrinterCleanupTask` | `PrinterCleanupTask.dll` | - | Keep | Keep cleanup for stale printer objects even when printing is currently off. |
| T111 | `Printing\PrintJobCleanupTask` | `PrinterCleanupTask.dll` | - | Keep | Preserve print job cleanup if the spooler is restored. |
| T112 | `PushToInstall\LoginCheck` | `sc.exe` | - | Keep | Checks pending Microsoft Store remote app installations on sign-in for Store continuity. |
| T113 | `PushToInstall\Registration` | `sc.exe` | - | Keep | Maintains Microsoft Store push-to-install device registration for user-initiated Store installs. |
| T114 | `Ras\MobilityManager` | `rasmbmgr.dll` | - | Keep | Manages VPN and MOBIKE connection continuity across network transitions. |
| T115 | `RecoveryEnvironment\VerifyWinRE` | `ReAgentTask.dll` | - | Keep | Verifies Windows Recovery Environment health to protect boot repair and rollback capability. |
| T116 | `ReFsDedupSvc\Initialization` | `{DCFF735B-64F7-45F3-B39C-6C66BBE2120F}` | - | Keep | Initializes ReFS data deduplication state safely when ReFS volumes are present. |
| T117 | `Registry\RegIdleBackup` | `regidle.dll` | - | Keep | Protects local registry hive backup capability during idle system maintenance. |
| T118 | `RemoteAssistance\RemoteAssistanceTask` | `RAServer.exe` | - | Keep | Rechecks Remote Assistance policy. Disabling policy processing could leave stale settings. |
| T119 | `Sense\InstallSenseClient` | `SenseTask.exe` | - | Keep | Supports Microsoft Defender for Endpoint security client servicing when enabled. |
| T120 | `Servicing\StartComponentCleanup` | `{752073A1-23F2-4396-85F0-8FDB879ED0ED}` | - | Keep | CBS servicing task cleaning superseded WinSxS components after updates. |
| T121 | `Setup\PITRTask` | `PITRTask.dll` | - | Keep | Supports Windows Setup point-in-time rollback and upgrade recovery metadata. |
| T122 | `Setup\SetupRecoveryDataTask` | `SetupRecoveryDataTask.dll` | - | Keep | Maintains Windows Setup recovery data to protect OS upgrade rollback paths. |
| T123 | `Shell\CreateObjectTask` | `shell32.dll` | - | Keep | Initializes core Windows Shell COM objects required for desktop and explorer stability. |
| T124 | `Shell\IndexerAutomaticMaintenance` | `srchadmin.dll` | - | **Opt-in** | Pair with WSearch disabled. Otherwise the search index loses scheduled maintenance. |
| T125 | `Shell\ThemesSyncedImageDownload` | `Themes.SsfDownload.ScheduledTask.dll` | - | **Opt-in** | Skip automatic downloads of synced theme images if local wallpaper is sufficient. |
| T126 | `Shell\UpdateUserPictureTask` | `Windows.UI.Immersive.dll` | - | Keep | Refreshes the user's account profile picture shown in Start and Settings. |
| T127 | `Shell\UpdateUserPictureTaskContained` | `Windows.UI.Immersive.dll` | - | Keep | Updates contained user profile avatar metadata for local and Microsoft accounts. |
| T128 | `SoftwareProtectionPlatform\SvcRestartTask` | `sppcext.dll` | - | Keep | Protects Windows activation by scheduling Software Protection license renewal checks. |
| T129 | `SoftwareProtectionPlatform\SvcRestartTaskLogon` | `sppcext.dll` | yes | Keep | Verifies Windows digital license state at logon to prevent false activation warnings. |
| T130 | `SoftwareProtectionPlatform\SvcRestartTaskNetwork` | `sppcext.dll` | - | Keep | Completes pending Windows activation checks once network connectivity becomes available. |
| T131 | `SpacePort\SpaceAgentTask` | `SpaceAgent.exe` | - | Keep | Monitors Storage Spaces pools and virtual disks to protect stored data. |
| T132 | `SpacePort\SpaceManagerTask` | `spaceman.exe` | - | Keep | Performs Storage Spaces pool maintenance and resilience health updates. |
| T133 | `Speech\SpeechModelDownloadTask` | `SpeechModelDownload.exe` | - | Keep | Preserve speech model updates and voice input for users who depend on them. |
| T134 | `StateRepository\MaintenanceTasks` | `rundll32.exe` | - | Keep | Maintenance task keeping the AppX and Shell StateRepository database healthy. |
| T135 | `Storage Tiers Management\Storage Tiers Management Initialization` | `{5C9AB547-345D-4175-9AF6-65133463A100}` | - | Keep | Initializes Storage Spaces tiering metadata when tiered storage volumes are configured. |
| T136 | `Subscription\EnableLicenseAcquisition` | `ClipRenew.exe` | yes | Keep | Protects Windows Enterprise and Pro subscription license acquisition and activation continuity. |
| T137 | `Sustainability\PowerGridForecastTask` | `PowerGridForecastTask.dll` | yes | Keep | Provides grid carbon-intensity hints used by Windows Update scheduling when enabled. |
| T138 | `Sysmain\ResPriStaticDbSync` | `sysmain.dll` | - | **Opt-in** | Pair with disabled SysMain. Skips the reserved priority database sync. |
| T139 | `Sysmain\WsSwapAssessmentTask` | `rundll32 / sysmain.dll` | - | **Opt-in** | Pair with disabled SysMain. Skips the working set swap assessment. |
| T140 | `SystemRestore\SR` | `srtasks.exe` | - | Keep | Protects scheduled System Restore checkpoints for OS recovery and rollback safety. |
| T141 | `Task Manager\Interactive` | `wdc.dll` | - | Keep | Supports interactive Task Manager launch and startup diagnostics integration. |
| T142 | `TextServicesFramework\MsCtfMonitor` | `MsCtfMonitor.dll` | yes | Keep | Text Services Framework host required for keyboard layouts, IMEs, and touch input. |
| T143 | `Time Synchronization\ForceSynchronizeTime` | `TimeSyncTask.dll` | - | Keep | Forces NTP clock synchronization to protect TLS certificates, Kerberos, and security tokens. |
| T144 | `Time Synchronization\SynchronizeTime` | `sc.exe` | - | Keep | Keeps the system clock accurate for network authentication, Store, and Windows Update. |
| T145 | `Time Zone\SynchronizeTimeZone` | `tzsync.exe` | - | Keep | Updates automatic time zone state accurately when traveling across regions. |
| T146 | `TPM\Tpm-HASCertRetr` | `TpmTasks.dll` | - | Keep | Retrieves TPM Health Attestation certificates supporting device security and Windows Hello. |
| T147 | `TPM\Tpm-Maintenance` | `TpmTasks.dll` | yes | Keep | Performs routine TPM initialization and health checks protecting BitLocker and Hello credentials. |
| T148 | `TPM\Tpm-PreAttestationHealthCheck` | `TpmTasks.dll` | yes | Keep | Checks TPM attestation readiness prior to hardware-backed security operations. |
| T149 | `UpdateOrchestrator\Report policies` | `usoclient.exe` | - | Keep | Windows Update task reporting active update policy compliance. |
| T150 | `UpdateOrchestrator\Schedule Scan` | `usoclient.exe` | - | Keep | Windows Update Orchestrator task scheduling security and cumulative update scans. |
| T151 | `UpdateOrchestrator\Schedule Scan Static Task` | `usoclient.exe` | - | Keep | Fallback task ensuring Windows Update scans still run if dynamic schedules reset. |
| T152 | `UpdateOrchestrator\Schedule Work` | `usoclient.exe` | - | Keep | Windows Update Orchestrator task coordinating download and install stages. |
| T153 | `UpdateOrchestrator\Start Oobe Expedite Work` | `usoclient.exe` | - | Keep | Servicing task applying critical security patches after OOBE. |
| T154 | `UpdateOrchestrator\StartOobeAppsScanAfterUpdate` | `usoclient.exe` | - | Keep | Store and update servicing task updating inbox apps after feature upgrades. |
| T155 | `UpdateOrchestrator\StartOobeAppsScan_LicenseAccepted` | `usoclient.exe` | - | Keep | Post-setup task scanning inbox apps for updates after license acceptance. |
| T156 | `UpdateOrchestrator\UIEOrchestrator` | `UIEOrchestratorStub.exe` | - | Keep | Windows Update servicing orchestrator coordinating update install UX. |
| T157 | `UpdateOrchestrator\USO_UxBroker` | `MusNotification.exe` | - | Keep | Update Session Orchestrator broker displaying restart and update notifications. |
| T158 | `UpdateOrchestrator\UUS Failover Task` | `MLEngineStub.exe` | - | Keep | Unified Update Stack failover task ensuring Windows Update remains recoverable. |
| T159 | `UPnP\UPnPHostConfig` | `sc.exe` | - | Keep | Configures UPnP Device Host network discovery settings when local media or device hosting is used. |
| T160 | `UsageAndQualityInsights\UsageAndQualityInsights-MaintenanceTask` | `Microsoft.Data.UsageAndQualityInsights.MaintenanceTask.exe` | - | Off | Usage and Quality Insights maintenance. Requires LocalSystem. |
| T161 | `USB\Usb-Notifications` | `UsbTask.dll` | - | Keep | Notifies the user about USB power, charging, or speed issues on USB-C and Thunderbolt ports. |
| T162 | `WaaSMedic\PerformRemediation` | `{72566E27-1ABB-4EB3-B4F0-EB431CB1CB32}` | - | Keep | Windows Update Medic task repairing broken update components automatically. |
| T163 | `WCM\WiFiTask` | `WiFiTask.exe` | - | Keep | Manages Wi-Fi connection switching and Windows Connection Manager wireless state. |
| T164 | `WDI\ResolutionHost` | `wdi.dll` | - | Keep | Hosts Windows Diagnostic Infrastructure local fault resolution for disk and system issues. |
| T165 | `Windows Defender\Windows Defender Cache Maintenance` | `MpCmdRun.exe` | - | Keep | Defender task maintaining malware scan and signature caches. |
| T166 | `Windows Defender\Windows Defender Cleanup` | `MpCmdRun.exe` | - | Keep | Defender task removing expired threat quarantine and scan artifacts. |
| T167 | `Windows Defender\Windows Defender Scheduled Scan` | `MpCmdRun.exe` | - | Keep | Defender task performing scheduled background antimalware scans. |
| T168 | `Windows Defender\Windows Defender Verification` | `MpCmdRun.exe` | - | Keep | Defender task verifying security engine and definition integrity. |
| T169 | `Windows Filtering Platform\BfeOnServiceStartTypeChange` | `rundll32.exe` | - | Keep | Restores Windows Firewall and WFP filter state if Base Filtering Engine start type changes. |
| T170 | `WindowsAI\ClickToDo\ModelCachingIdle` | `ShellConfigTask.dll` | - | Off | Click to Do model caching on idle. Requires LocalSystem. |
| T171 | `WindowsAI\ClickToDo\ModelCachingLimit` | `ShellConfigTask.dll` | - | Off | Click to Do model task triggered by registration. Requires LocalSystem. |
| T172 | `WindowsAI\ClickToDo\ModelCachingUpdate` | `ShellConfigTask.dll` | - | Off | Click to Do model task triggered by a notification. Requires LocalSystem. |
| T173 | `WindowsAI\Recall\PolicyConfiguration` | `ShellConfigTask.dll` | yes | Keep | Applies Recall policy configuration so user or Jettison disable policies are enforced cleanly. |
| T174 | `WindowsAI\Settings\InitialConfiguration` | `SettingsConfigTask.dll` | - | Keep | Runs initial Windows AI settings configuration and honors configured policy restrictions. |
| T175 | `WindowsColorSystem\Calibration Loader` | `mscms.dll` | yes | Keep | Loads ICC display color profiles and calibration curves at logon for accurate colors. |
| T176 | `WindowsUpdate\Refresh Group Policy Cache` | `UpdatePolicy.dll` | - | Keep | Windows Update task refreshing configured Windows Update policy settings. |
| T177 | `WindowsUpdate\Scheduled Start` | `sc.exe` | - | Keep | Windows Update task starting the update service for scheduled security patching. |
| T178 | `Wininet\CacheTask` | `wininet.dll` | yes | Keep | Maintains WinINet HTTP cache hygiene for legacy Win32 apps and system web requests. |
| T179 | `WlanSvc\CDSSync` | `WiFiCloudStore.dll` | - | Keep | Keep Wireless LAN synchronization. No wireless hardware was available for testing. |
| T180 | `WlanSvc\MoProfileManagement` | `WlanMediaManager.dll` | - | Keep | Manages mobile operator Wi-Fi offload and Passpoint profiles for seamless connectivity. |
| T181 | `WOF\WIM-Hash-Management` | `WofTasks.dll` | - | Keep | Servicing task maintaining Windows Overlay Filter WIMBoot and CompactOS hashes. |
| T182 | `WOF\WIM-Hash-Validation` | `WofTasks.dll` | - | Keep | Servicing task validating CompactOS and WIM-backed system file integrity. |
| T183 | `WwanSvc\NotificationTask` | `WiFiTask.exe` | - | Keep | Handles cellular WWAN modem status notifications on LTE and 5G tablets and laptops. |
| T184 | `WwanSvc\OobeDiscovery` | `MBMediaManager.dll` | yes | Keep | Detects cellular WWAN hardware and SIM profiles during initial setup and hardware changes. |
| T185 | `\SoftLanding\[user]\SoftLandingCreativeManagementTask` | `{F576B2F9-7850-4226-ADB0-E5993FED4F02}` | - | Keep | Disabling this user task did not prevent the separate sign-in COM activation. See the SoftLanding trace. |

## Background COM traffic

The [interface and process pairs](com-interfaces.csv) contain 550 rows grouped by IID, caller and server, counting each observed restart of a PID as a separate process. Of 190 distinct IIDs, 109 had names under `HKCR\Interface\{IID}` in the guest. The remaining 81 have blank names. An interface name alone cannot identify the implementing module.

We used a guest boot ETW autologger with Microsoft-Windows-Kernel-Process (keyword 0x10) and Microsoft-Windows-COM-Perf, level 5. The trace stopped before the first inventory. [Measure-GuestCom.ps1](../tests/Measure-GuestCom.ps1) reads the ETL locally. Kernel process starts provided image names. Service names were joined by PID in the same boot. Multiple names denote a shared host, not proof that each service received a call. A COM destination may be a transient worker or a callback. There is no evidence here for disabling an entire broker.

Client events 39/41 and server events 43/45 describe different sides of a call. Do not add the counts. We observed 4,267 client events and 4,222 receives with positive, distinct PIDs, across 52 destination processes. We excluded 3,250 records with missing or same-process endpoints. This does not enumerate in-process objects or unused COM registrations. IDs are local to this boot. All listed destinations were retained.

| PID | Image | Hosted service or interpretation | Clients | IIDs | Client events | Receives |
|---|---|---|---:|---:|---:|---:|
| 2688 | `svchost.exe` | StateRepository | 11 | 53 | 2214 | 2409 |
| 1580 | `svchost.exe` | netprofm | 14 | 7 | 306 | 344 |
| 2132 | `svchost.exe` | UserManager | 9 | 8 | 220 | 307 |
| 3708 | `sihost.exe` | Shell infrastructure | 10 | 24 | 220 | 263 |
| 4348 | `explorer.exe` | Desktop and file manager | 7 | 25 | 107 | 143 |
| 4832 | `RuntimeBroker.exe` | Packaged app broker | 4 | 26 | 136 | 138 |
| 2528 | `svchost.exe` | TokenBroker | 6 | 8 | 99 | 121 |
| 1764 | `svchost.exe` | EventSystem | 4 | 7 | 80 | 90 |
| 4460 | `svchost.exe` | UdkUserSvc_* | 3 | 9 | 42 | 46 |
| 3432 | `svchost.exe` | camsvc | 4 | 6 | 38 | 45 |
| 3980 | `svchost.exe` | WpnUserService_* | 4 | 11 | 30 | 42 |
| 2432 | `TiWorker.exe` | Windows servicing | 2 | 4 | 19 | 18 |
| 2808 | `svchost.exe` | ShellHWDetection | 2 | 5 | 13 | 15 |
| 3724 | `svchost.exe` | RmSvc | 3 | 5 | 12 | 14 |
| 5912 | `dllhost.exe` | IWebPlatStorageBroker called by SearchHost and a surrogate | 3 | 3 | 8 | 12 |
| 2660 | `SearchHost.exe` | Search UI, separate from the indexer | 4 | 4 | 10 | 11 |
| 4104 | `StartMenuExperienceHost.exe` | Start menu | 3 | 5 | 10 | 11 |
| 1008 | `svchost.exe` | webthreatdefsvc | 2 | 3 | 6 | 10 |
| 5956 | `dllhost.exe` | WebPlatformStorageServer, IWebPlatStorageCom from SearchHost | 3 | 3 | 6 | 10 |
| 1132 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3092 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3776 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3828 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3852 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3932 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 3964 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 4032 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 4088 | `mscorsvw.exe` | Transient .NET optimization | 1 | 5 | 9 | 9 |
| 2116 | `svchost.exe` | DispBrokerDesktopSvc | 2 | 5 | 8 | 9 |
| 1160 | `LogonUI.exe` | Sign-in interface | 2 | 2 | 8 | 8 |
| 556 | `svchost.exe` | BrokerInfrastructure, DcomLaunch, Power, SystemEventsBroker | 1 | 2 | 6 | 6 |
| 4580 | `smartscreen.exe` | Windows reputation protection | 2 | 4 | 5 | 6 |
| 4752 | `SppExtComObj.Exe` | Licensing broker | 2 | 4 | 5 | 6 |
| 3048 | `svchost.exe` | WpnService | 2 | 4 | 4 | 6 |
| 2452 | `svchost.exe` | iphlpsvc | 1 | 1 | 5 | 5 |
| 4844 | `slui.exe` | Activation UI | 2 | 4 | 4 | 5 |
| 1948 | `svchost.exe` | SENS | 1 | 1 | 4 | 4 |
| 3904 | `svchost.exe` | webthreatdefusersvc_* | 1 | 1 | 4 | 4 |
| 4228 | `dllhost.exe` | Explorer client, specific surrogate class unresolved | 2 | 2 | 2 | 4 |
| 6044 | `mobsync.exe` | Sync Center, preserve offline files | 2 | 3 | 2 | 4 |
| 3612 | `ngen.exe` | Native image generation | 3 | 1 | 3 | 3 |
| 3620 | `ngen.exe` | Native image generation | 3 | 1 | 3 | 3 |
| 3628 | `ngen.exe` | Native image generation | 3 | 1 | 3 | 3 |
| 2288 | `svchost.exe` | Audiosrv | 2 | 3 | 2 | 3 |
| 4912 | `svchost.exe` | LicenseManager | 2 | 3 | 2 | 3 |
| 5276 | `SoftLandingTask.exe` | Shell refresh registration, see linked investigation | 2 | 3 | 2 | 3 |
| 1236 | `svchost.exe` | DsmSvc | 1 | 1 | 2 | 2 |
| 2772 | `svchost.exe` | Wcmsvc | 1 | 1 | 2 | 2 |
| 1276 | `svchost.exe` | CryptSvc | 1 | 1 | 1 | 1 |
| 1808 | `TrustedInstaller.exe` | TrustedInstaller | 1 | 1 | 1 | 1 |
| 2868 | `svchost.exe` | BFE, mpssvc | 1 | 1 | 1 | 1 |
| 884 | `svchost.exe` | RpcEptMapper, RpcSs | 38 | 1 | 531 | 0 |

The two storage interfaces were identified by matching captured IIDs against the guest registry. The session for PID 4228 showed only COM infrastructure traffic. No application class was inferred. See [SoftLanding](all-profile-audit.md#boot-etw-activation-trace) for the separate shell activation analysis.

### Separate 65-second idle trace

No kernel provider was active in this short capture. We matched process names only where PID and nonzero start time agreed before and after. PID 5844 disappeared and was not attributed. In particular a PID seen earlier in the boot cannot safely identify a later process. No independent persistent optional server was established.

| PID | Image | Service or limitation | Client events | Receives |
|---|---|---|---:|---:|
| 1580 | svchost | netprofm | 5 | 7 |
| 2204 | svchost | winmgmt | 5 | 5 |
| 5844 | unresolved | PID absent at end of sample | 4 | 4 |
| 1296 | svchost | wscsvc (later service query) | 1 | 1 |
| 884 | svchost | RpcEptMapper, RpcSs | 2 | 0 |

## Sources and limits

The guest task XML, service configuration, process events and traces are the primary evidence. Microsoft describes [SQM inventory](https://learn.microsoft.com/windows-server/remote/remote-desktop-services/remote-desktop-services-vdi-optimize-configuration), [power grid forecasts](https://learn.microsoft.com/uwp/api/windows.devices.power.powergridforecast) and [service responsibilities for IoT](https://learn.microsoft.com/windows/iot/iot-enterprise/optimize/services). VDI and IoT recommendations do not establish safety on a general-purpose Pro installation. Raw traces, account identifiers and command lines stay outside source control.
