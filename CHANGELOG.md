# Changelog

## Unreleased

- Check snapshot targets before rollback, protect shared settings during partial restores and report blocked shortcut batches accurately. Distinguish a disabled feature from a removed payload when restoring it.
- Warn about irreversible Recall data loss before applying policies and exclude that item from automatic selection. Preserve explicit selections across elevation, keep history available after scan errors and verify reinstall results for the current user.
- Preserve disabled or missing AI Fabric services and disable Legacy Media Player before removing its package in either selection order. Check release tags against the project version and limit VM conflict tests to changed targets. See the [review and verification results](docs/independent-review-6b048e2.md).

- Restrict changes to the approved desktop plan, including cleanup-only OneDrive operations. Protect recovery data when saving presets, audit reports and screenshots.
- Report missing recovery targets as conflicts and distinguish unverified Appx provisioning from absence. Preserve historical preset IDs for rollback.
- Keep rollback data after a partially completed task batch, report the failed item and continue with the remaining items.
- Check startup entry permissions before writing, bound WinGet waits and distinguish risk from recovery requirements in both UI languages. See the [second independent review](docs/independent-review-118be3e.md).

- Bind user changes to the snapshot owner and limit Explorer and app shutdown to the initiating account and session.
- Protect recovery files from CLI exports and select the latest valid run by its saved timestamp.
- Keep Appx removal within the confirmed scope. Report incomplete inventories and refuse policy changes when management ownership cannot be established.
- Allow interrupted Start layout restores and PcaSvc restarts to resume safely. See the [independent review and regression checks](docs/independent-review-8f96a3a.md).

- Apply uses the selection confirmed in the plan. Rollback previews stay paired with the selected run, even when switching runs quickly.
- The CLI now rejects bare `--apply`, conflicting actions and `--apply --dry-run`. Preview changes with `--plan`. Filters intersect and duplicate IDs run once.
- Save recovery data before changes and flag interrupted runs in history. Reusing a completed run ID is limited to a read-only check of the same selection.
- Preserve managed settings during rollback, distinguish failures from external edits, and report missing Appx provisioning separately from current-user installation.
- Retired the PowerShell prototype and its VM runner. Added release hash verification and version checks for historical Waves 4–7 VM tests.
- Added five options to `local-only` and `all`. Remote Desktop Connection can be disabled and restored offline. Removing HEIF, RAW, WebP or Application Compatibility Enhancements requires a Store reinstall to undo. Image previews and compatibility fixes for older apps may be lost.
- The OneDrive action also removes recognized setup logs after uninstall. Log deletion is irreversible.
- The `all` profile can hide the five built-in Accessibility shortcuts and restore their original attributes. The tools and their keyboard shortcuts remain available.
- Left-align Start and unpin Microsoft Store in `dev-tweaks` and `all`. Restoring the policy allows manual repinning.
- Preserve Explorer’s hidden-item preference. Hide only existing empty inetpub and PerfLogs folders with identity-checked rollback.
- Remove the Legacy Media Player payload in `all` with a reinstallation warning. Keep `features-clean` reversible.

- The 14-item `local-only` profile also includes five cloud sync tasks, six media extensions and the inbox OpenSSH client. A separate ssh-agent registration blocks client removal.
- Expanded `all` to 150 items. Administrators can include both protected task groups in the same run through the GUI or CLI (`--include-system`). Use the same flag for rollback.

## v0.8.0 — 2026-12-13

### Highlights
- **Real Reversible Start Menu Pins Cleaner (`StartMenuPinsEngine`, `kind: "start-pins"`):**
  - Upgrades `hardening.clear-start-menu-pins` from registry-only `ConfigureStartPins` (which only applied to brand-new profiles) to a real reversible layout cleaner: backs up the current user's `start2.bin` into the run snapshot (`start2.bin.bak`), stops `StartMenuExperienceHost`, writes the embedded 972-byte MIT blank layout (`debloat/start2.bin`), seeds `C:\Users\Default\...\start2.bin` for new accounts, and sets `ConfigureStartPins` + compliance marker.
  - Rollback stops `StartMenuExperienceHost`, restores the exact original `start2.bin` with **SHA-256 verification**, removes the seeded `Default` file if newly created, and cleanly prunes `ConfigureStartPins` and `HKCU\Software\Jettison\StartPinsCleared`.
  - Visually verified on Windows 11 Pro ARM64 `26300.9457` across a real reboot: the entire `Pinned` section (including promoted `XBOX`, `WhatsApp`, `Adobe Express`, `LinkedIn` stubs) is completely gone.
- **Wave 8 Background Service Cleanup — 121 Items & 16 Profiles** (`lean` updated `69 → 70`, `all` updated `120 → 121`):
  - **New `system.disable-health-and-insights-services`:** disables **`whesvc`** (*Windows Health and Optimized Experiences*, ~23 MB private / 38 MB WS), **`wuqisvc`** (*Microsoft Usage and Quality Insights / Personalized offers*), and **`PcaSvc`** (*Program Compatibility Assistant Service*) (`Start=4`), freeing ~30 MB idle RAM with 100% snapshot rollback.
  - **Upgraded `hardening.disable-llmnr-and-wpad`:** also disables **`lmhosts`** (*TCP/IP NetBIOS Helper*, `Start=4`) alongside LLMNR (`EnableMulticast=0`) and WPAD (`WpadOverride=1`).
- **Verification:**
  - **29/29 xUnit unit tests** passing (~122 ms), adding `StartMenuPinsEngine_ApplyAndRollback_RestoresOriginalBytesExact`.
  - **12/12 clean-VM Wave 8 offline E2E checks (`tests/Invoke-Wave8VmTest.ps1`, 169.3s)** on .NET-free Windows 11 ARM64 `26300.9457`: `start2.bin` backup + blank replacement (`8988 → 5596` bytes) + `Default` seed, `whesvc`/`wuqisvc`/`PcaSvc`/`lmhosts` → real Windows reboot (`3/3` Compliant, **0** disabled services running, `WinDefend=Running`, `Hello.Face=Installed`, Secure Boot & TPM intact, Start Menu screenshot confirmed zero `Pinned` tiles) → exact rollback (**0** conflicts, `start2.bin` SHA-256 verified restore to `8988` bytes, `Default` seed & policy/marker pruned, **6/6** registry/service ops restored).
  - Updated HiDPI EN & RU showcase screenshots (`docs/screenshots/`) showing `v0.8.0` / `CATALOG 121`.

## v0.7.0 — 2026-12-13

### Highlights
- **Wave 7 Full Post-`all` Deep Cleanup — 120 Items & 16 Profiles** (+10 verified MIT-traced items + 3 surgical upgrades to existing `system` items; `all` updated to **120 items**, **`Hello.Face` explicitly preserved** for Surface/IR-camera devices!):
  - **Upgraded `system` companion services (exact reversible snapshots):**
    - `system.disable-print-spooler` now also disables **`PrintDeviceConfigurationService`** (`Start=4`).
    - `system.disable-diagnostic-policy-service` now also disables **`WdiServiceHost`** and **`WdiSystemHost`** (`Start=4`).
    - `system.disable-clipboard-history` now also disables **`cbdhsvc`** (`Start=4`; standard Win32 `Ctrl+C`/`Ctrl+V` stays 100% intact).
  - **`hardening` (+3 → 12):**
    - `hardening.disable-wmi-and-wpd-services`: disables `WmiApSrv` (`WMIADAP.exe`) & `WPDBusEnum` (keeps core `Winmgmt` WMI and USB flash drives `USBSTOR` intact).
    - `hardening.clear-start-menu-pins`: clears promoted default Start Menu pinned stub tiles via official `HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer\ConfigureStartPins` (`{"pinnedList":[]}`).
    - `hardening.hide-security-health-tray`: disables `SecurityHealthSystray.exe` via native `StartupApproved\Run\SecurityHealth` binary while keeping **`WinDefend`** 100% active.
  - **`no-xbox` (+1 → 5):** `xbox.disable-xbox-services` disables all 4 Xbox background services (`XblAuthManager`, `XblGameSave`, `XboxGipSvc`, `XboxNetApiSvc`).
  - **`capabilities-clean` (+4 → 9):** removes `Microsoft.Wallpapers.Extended*`, `OneCoreUAP.OneSync*`, `Print.Management.Console*`, and `Microsoft.Windows.Notepad.System*` (explicitly preserving `Hello.Face` and `OpenSSH.Client`).
  - **`no-media-apps` (+2 → 5, opt-in only — excluded from `recommended` & `lean`):** adds `Microsoft.WindowsNotepad` (`9MSMLRH6LZF3`) and `Microsoft.Paint` (`9PCFS5B6T72H`).
- **Verification:**
  - **28/28 xUnit unit tests** passing (~97 ms), updated for 120 items / 16 profiles.
  - **15/15 clean-VM Wave 7 offline E2E checks (`tests/Invoke-Wave7VmTest.ps1`, 407.3s)** on .NET-free Windows 11 ARM64 `26300.9457`: `hardening` (12/12) + `no-xbox` (5/5) + `no-media-apps` (5/5) + upgraded `system` (3/3) + 4 new Capabilities → real Windows reboot (**0** disabled services/tray processes running, `WinDefend=Running`, `Hello.Face=Installed`, Secure Boot & TPM intact) → exact rollback (**22/22** hardening ops, **8/8** system ops, **4/4** Xbox services, honest `ReinstallRequired` for Appx & Capabilities).
  - Updated HiDPI EN & RU showcase screenshots (`docs/screenshots/`) showing `v0.7.0` / `CATALOG 120`.

## v0.6.0 — 2026-12-13

### Highlights
- **Wave 6 Catalog Expansion — 110 Items & 16 Profiles** (+9 verified MIT-traced items, +1 opt-in `no-media-apps` profile, `all` updated to **110 items**):
  - **`hardening` (+2 → 9):** Network hardening (`EnableMulticast=0` disables LLMNR, `WpadOverride=1` disables WPAD without breaking `WinHttpAutoProxySvc`) and minor legacy services disabled (`TrkWks`, `PhoneSvc`, `RetailDemo`, `RemoteRegistry`).
  - **`dev` (+4 → 12):** Non-destructive Explorer context-menu clutter blocking via official `HKLM\...\Shell Extensions\Blocked` ("Give access to", "Include in library", "Share" — zero OS `HKCR` keys deleted), non-destructive duplicate removable drive hiding via `HKCU\...\Policies\NonEnum`, optional transparency/Mica off (`EnableTransparency=0`), and optional UI animations off (`UserPreferencesMask`, `MinAnimate`, `TaskbarAnimations`).
  - **`appx-media` (+3, dedicated opt-in `no-media-apps` profile — excluded from `recommended` & `lean`):** Windows Media Player (`Microsoft.ZuneMusic`), Windows Camera (`Microsoft.WindowsCamera`), and Microsoft Photos (`Microsoft.Windows.Photos`), all with verified Store/WinGet IDs.
- **Portable Custom Presets (GUI + CLI):**
  - Added `PresetDocument` (`DebloatEngine.SavePreset` / `LoadPreset`) with case-insensitive deduplication and tolerant unknown-ID reporting.
  - **GUI:** `Save Preset` and `Load Preset` buttons in the left sidebar.
  - **CLI:** `--preset <file.json>` (supported with `--scan`, `--plan`, `--apply`, `--list-items`) and `--export-preset <file.json>`.
- **Live EN / RU Localization Switcher (GUI):**
  - Added `AppStrings` (`Localization.cs`) and a live **`EN / RU`** toggle button in the sidebar (plus `--ui-lang en|ru` for automated UI screenshot verification), updating nav items, KPIs, filter pills, badges, dialogs, and status messages instantaneously.
- **Engine & Tooling Hardening:**
  - `ScheduledTaskEngine.SetTaskStatesBatch` now calls `Stop-ScheduledTask` when disabling a task so currently running logon tasks (such as `MicrosoftEdgeUpdateTaskMachineCore`) immediately transition from `Running` → `Disabled`.
  - Fixed HiDPI screenshot rendering in `MainWindow.RenderWindowToPng` (`VisualTreeHelper.GetDpi` + direct `RenderTargetBitmap.Render(root)`).
  - Upgraded `tests/Invoke-DebloatBenchmark.ps1` with symmetric NGEN/Defender warmup settling on both arms and committed HiDPI Dark/Light/RU showcase screenshots (`docs/screenshots/`) + `icon.svg` hero & badges to `README.md`.
- **Verification:**
  - **28/28 xUnit unit tests** passing (~98 ms), including 110 items / 16 profiles and `SavePreset`/`LoadPreset` round-trip & unknown-ID tests.
  - **14/14 clean-VM Wave 6 offline E2E checks (`tests/Invoke-Wave6VmTest.ps1`, 324.4s)** on .NET-free Windows 11 ARM64 `26300.9457`: `hardening` (9/9) + `dev-tweaks` (12/12) + `no-media-apps` (3/3) → real Windows reboot (`9/9`, `12/12`, `3/3` Compliant, **0** disabled services running, Secure Boot & TPM intact) → exact rollback (**18/18** hardening ops + `HomeCLSID=PRUNED`, **18/18** dev ops + `Blocked=PRUNED NonEnum=PRUNED`, honest **3/3 `ReinstallRequired`**).
  - **Fresh `v0.6.0` Cold-Boot VM Benchmark (`bench-lean-v06-clean`, `lean` 69 items, NGEN-settled, median of 2 cold boots):** **-23 processes (-20.7%)**, **-431 threads (-24.7%)**, **-9,052 handles (-22.1%)**, **-10 running services (-13.2%)**, **Idle CPU `1.18% → 0.22%` (-81.4%)**, **-700 MB Top-10 process working set** (`msedgewebview2` -339 MB → 0, `svchost` -250 MB, `OneDrive` -124 MB → 0), **-275.7 MB disk**, **-21/-19 Appx (-41.3% provisioned)**.

## v0.5.0 — 2026-12-12

### Highlights
- **Windows Capabilities Engine (`WindowsCapabilityEngine`, Features on Demand)**:
  - Full `Scan`, `Plan`, `Apply`, and honest `Rollback` support for `kind: "windows-capability"` items with wildcard pattern matching (`App.StepsRecorder*`, `Browser.InternetExplorer*`, `VBSCRIPT*`, `Microsoft.Windows.PowerShell.ISE*`, `MathRecognizer*`).
  - Graceful non-admin fallback (`Needs Admin` badge when launched as Standard User) and honest `ReinstallRequired` rollback reporting exact `Add-WindowsCapability -Online -Name '<fullName>'` commands.
- **Wave 5 Catalog Expansion — 101 Items & 15 Profiles** (+16 items, +2 opt-in profiles `capabilities-clean` & `hardening`, `all` updated to **101 items**):
  - **`capabilities` (+5, new `capabilities-clean` profile):** Remove deprecated Steps Recorder, legacy Internet Explorer 11 mode, legacy VBScript engine, legacy PowerShell 5.1 ISE (keeps `powershell.exe`), and Math Input Recognizer.
  - **`features` (+4 → 8 in `features-clean`, 100% offline-reversible DISM):** Disable `SmbDirect` (RDMA), `Printing-Foundation-InternetPrinting-Client` (legacy IPP 1.0), `MSRDC-Infrastructure`, and `WCF-TCP-PortSharing45`.
  - **`hardening` (+7, new `hardening` profile, 100% reversible):** Disable Modern Standby Networking (saves laptop battery), Location policy & `lfsvc`, OEM Device Auto-App download, BitLocker Auto-Encryption (preserves existing BitLocker), SMB file-sharing Server (`LanmanServer`, port 445) / `SSDPSRV` / `wisvc` (keeps outgoing SMB `LanmanWorkstation`), Hide Explorer `Home` pin (prunes CLSID key on rollback), and Hibernation (`hiberfil.sys`) off.
- **UI**: Added `Capabilities` and `Hardening` category filter pills, glyphs, and Plan/Rollback summaries (verified in Dark & Light modes via `tests/Capture-UiScreenshots.ps1`).
- **Verification**:
  - **26/26 xUnit unit tests** passing (~153 ms), adding `WindowsCapabilityEngine` wildcard & non-admin fallback coverage.
  - **13/13 clean-VM Wave 5 offline E2E checks (`tests/Invoke-Wave5VmTest.ps1`, 320.9s)** on .NET-free Windows 11 ARM64 `26300.9457`: `hardening` 7/7 apply + 12/12 exact rollback & `HomeCLSID=PRUNED`, 8 DISM features + 5 capabilities apply → real Windows reboot (`8/8` features + `5/5` capabilities Compliant, Secure Boot & TPM intact) → DISM rollback (`0 mismatches`) + `5/5` honest `ReinstallRequired`.

## v0.4.0 — 2026-12-12

### Highlights
- **Windows Optional Features Engine (`OptionalFeatureEngine`, DISM)**:
  - Full `Scan`, `Plan`, `Apply`, and conflict-aware `Rollback` support for `kind: "optional-feature"` items using batched `Get-WindowsOptionalFeature`, `Disable-WindowsOptionalFeature`, and `Enable-WindowsOptionalFeature` (`-NoRestart`).
  - Graceful non-admin fallback: when launched as a Standard User, scanning never errors and clearly badges DISM items as `Needs Admin`.
- **Native Startup Apps Manager (`StartupAppsEngine` + GUI tab + CLI)**:
  - Instant pure-.NET audit across `HKCU\Run`, `HKLM\Run`, `HKLM\WOW6432Node\Run`, and user/common Startup folders.
  - Non-destructive 1-click Disable/Enable using Windows Task Manager's native 12-byte `StartupApproved` binary format (never deletes keys or shortcuts), plus `System` badges for security/tray components.
  - Dedicated **Startup Apps** section in the left Fluent navigation rail + CLI `--list-startup`, `--disable-startup <name>`, and `--enable-startup <name>`.
- **SCM Fallback for Protected Service Keys (`RegistryEngine`)**:
  - Automatically falls back to Windows Service Control Manager (`sc.exe config <service> start= <mode>`) when a service registry key denies direct `RegSetValueEx` writes (such as `DPS`), preserving exact snapshot-backed apply and rollback.
- **Apply Everything at Once (`all` profile) & Smart UAC Prompt**:
  - Added the **`all`** profile (all **85** items at once: `lean` + `features-clean` + `dev-tweaks` + `no-xbox`) in both GUI sidebar and CLI (`--apply --profile all`).
  - Clicking **Plan & Apply** as a Standard User when selected tweaks require elevation now offers a 1-click UAC restart prompt.
- **Wave 4 Catalog Expansion — 85 Items & 13 Profiles** (+25 items, +3 profiles `features-clean`, `dev-tweaks`, `all`):
  - **`features` (+4, `features-clean`):** Recall (`24H2+`), Work Folders Client, Microsoft XPS Document Writer, Legacy Windows Media Player 12.
  - **`dev` (+8, `dev-tweaks`):** Classic right-click context menu (with full CLSID hierarchy pruning on rollback), show hidden files, taskbar clock seconds, hide Edge tabs from `Alt+Tab`, disable mouse acceleration, Win32 long paths (`>260`), verbose boot/shutdown status, disable Fast Startup (`HiberbootEnabled=0`).
  - **`privacy` (+1 → 15):** Disable Microsoft 365 & OneDrive account banners in Settings (`DisableConsumerAccountStateContent=1`).
  - **`tasks` (+2 → 5, +15 tasks):** Feedback SIUF (`DmClient*`), Flighting `UsageData*` & `GovernedFeatureUsageProcessing`, `SustainabilityTelemetry`, `Autochk\Proxy`, `Power Efficiency Diagnostics\AnalyzeSystem`, `FamilySafetyMonitor/RefreshTask`, `Diagnosis\Scheduled`, `WinSAT`, `RetailDemo`, and `PcaPatchDbTask`.
  - **`system` (+5 → 12):** `DiagTrack` + `WerSvc` disabled, Cross-Device Resume (`IsResumeAllowed=0`, `IsOneDriveResumeAllowed=0`) + `EnableCdp`/`Activity` + `CDPSvc`/`CDPUserSvc` disabled, `DPS` disabled, `DusmSvc` disabled, `Spooler` disabled (opt-in for PCs without a printer), plus `OneDriveSetup` disabled via native `StartupApproved\Run` binary in `system.disable-onedrive-sync-policy`.
  - **`appx-optional` (+5 → 11):** `Microsoft.WidgetsPlatformRuntime`, `Microsoft.GetHelp`, `Microsoft.MicrosoftStickyNotes`, `Microsoft.WindowsAlarms`, and `Microsoft.WindowsSoundRecorder`.
- **Verification**:
  - **23/23 xUnit unit tests** passing (~92 ms), covering 85 items / 13 profiles, `OptionalFeatureEngine`, `StartupAppsEngine`, and default unnamed registry values with CLSID key pruning.
  - **13/13 clean-VM offline E2E checks — `lean` (69 items, `tests/Invoke-ExeVmTest.ps1`, 293.0s)** on .NET-free Windows 11 ARM64 `26300.9457`: `69/69` applied & persisted across reboot, **0** disabled services (`DiagTrack`, `WerSvc`, `CDPSvc`, `DPS`, `DusmSvc`, `Spooler`, `WSearch`, `SysMain`) and **0** bloat processes (`msedgewebview2`, `OneDrive`, `OneDriveSetup`, `spoolsv`) running post-reboot, HKCU+HKLM conflict rollback exit `2`, forced rollback restored **119/119 registry ops** and **27/27 scheduled-task ops** to exact baseline.
  - **12/12 clean-VM Wave 4 offline E2E checks (`tests/Invoke-Wave4VmTest.ps1`, 422.0s):** Startup Apps CLI toggle, `dev-tweaks` 8/8 apply + 10/10 exact rollback & `CLSID=PRUNED`, and `features-clean` DISM disable → real reboot (`4/4 Compliant`, Secure Boot & TPM intact) → clean DISM rollback (`0 conflicts`, `0 mismatches`).
  - Visually verified all 4 Fluent UI renders (`dark-catalog`, `light-catalog`, `dark-startup`, `dark-about`) via `tests/Capture-UiScreenshots.ps1`.

## v0.3.0 — 2026-12-06

### Highlights
- **Reversible Scheduled-Task Engine (`ScheduledTaskEngine`)**:
  - Full `Scan`, `Plan`, `Apply`, and snapshot-backed `Rollback` support for `kind: "scheduled-task"` items with wildcard matching (`\MicrosoftEdgeUpdateTaskMachine*`), batched `Get-ScheduledTask` / `Enable-ScheduledTask` / `Disable-ScheduledTask`, and external-edit awareness.
- **Wave 3 Catalog Expansion — 60 Items & 10 Profiles** (+19 items, +2 profiles `tasks-clean` and `no-xbox`):
  - **`ui` (+2 → 12, HKCU-only):** Zero startup app delay (`StartupDelayInMSec=0`) and Sticky Keys 5× Shift shortcut off.
  - **`privacy` (+5 → 14):** Notepad AI (`DisableAIFeatures=1`), Paint AI (`DisableCocreator/DisableGenerativeFill/DisableImageCreator=1`), hide Settings Home (`SettingsPageVisibility=hide:home`), Delivery Optimization LAN/Internet P2P off (`DODownloadMode=0`), and prevent forced WU auto-reboot with logged-on users (`NoAutoRebootWithLoggedOnUsers=1`).
  - **`tasks` (+3 → 3, new `tasks-clean` profile):** Telemetry/CEIP tasks (8 tasks), Maps update/toast tasks (2 tasks), and Edge background update tasks (`\MicrosoftEdgeUpdateTaskMachine*`).
  - **`system` (+3 → 7, opt-in):** Set `WSAIFabricSvc`, `MapsBroker`, and `InventorySvc` to `Manual` (`Start=3`), plus opt-in `SysMain` disabled (`Start=4`).
  - **`appx-optional` (+2 → 6, opt-in):** Phone Link (`Microsoft.YourPhone`, `9NMPJ99VJBWV`) and Cross-Device Experience Host (`MicrosoftWindows.CrossDevice`, `9NTXGKQ8P7N0`).
  - **`appx-xbox` (+4 → 4, dedicated `no-xbox` profile — excluded from `recommended` and `lean`):** Xbox Game Bar, Xbox TCUI, Xbox Speech-to-Text Overlay, and Xbox Identity Provider.
- **Modernized Windows 11 Settings-Style Fluent UI + Brand Icon** (still ONE single self-contained trimmed `.exe`, ~36.3 MB ARM64 / ~38.7 MB x64):
  - Custom multi-resolution **`Jettison.ico` / `Jettison.png`** embedded across the `.exe`, taskbar, window title bars (`MainWindow` & `PlanDialog`), sidebar header, and `About` tab.
  - Native Windows 11 **Mica** backdrop, rounded window corners, and synced Dark/Light title bar (`WindowBackdropHelper`).
  - Left Win11 Settings-style navigation rail with accent indicator pill, **Segoe Fluent Icons**, 4-card KPI strip, category filter pills (`All`, `UI`, `Privacy`, `Edge`, `Tasks`, `Apps`, `System`, `Optional`, `Xbox`), enhanced search bar with clear button, **Export Audit Report** (Markdown/JSON), and live **Theme switcher (`System / Light / Dark`)**.
  - Verified full Dark Mode & Light Mode contrast (`tests/Capture-UiScreenshots.ps1`), cleaner user-facing card labels (`Details & targets`, `Current user · Reversible snapshot`), and third-party license notices consolidated under **About**.
- **Verification**:
  - **17/17 xUnit unit tests** passing in ~58 ms (including 60-item / 10-profile schema checks and `ScheduledTaskEngine` wildcard/state tests).
  - **12/12 clean-VM offline E2E checks** (`tests/Invoke-ExeVmTest.ps1 -Profile lean`) on .NET-free Windows 11 ARM64 `26300.9457`: **56/56** items applied and persisted across reboot, HKCU+HKLM conflict rollback exit `2`, forced rollback restored **105/105 registry ops** and **12/12 scheduled-task ops** to exact baseline.

## v0.2.0 — 2026-12-05

### Highlights
- **Single-File Trimmed WPF Fluent App + Unified CLI (`Jettison.exe`)** for both **Windows 11 ARM64 (`win-arm64`)** and **Windows 11 x64 (`win-x64`)** — self-contained (.NET 10 runtime, catalog, profiles, and MIT notices embedded; zero loose DLLs, runs on a clean Windows 11 PC with no .NET installed).
- **41 MIT-traced catalog items & 8 profiles** (`smoke` 3, `ui-safe` 10, `privacy-safe` 9, `edge-clean` 5, `apps-safe` 9, `apps-optional` 4, `recommended` 33, `lean` 41):
  - **10 `ui` items** (strictly `HKCU` only, zero elevation required).
  - **9 `privacy` items** (includes Widgets policy `AllowNewsAndInterests=0`, `DisableWindowsConsumerFeatures=1`, Copilot/Recall, Click to Do `minBuild: 26100`, Search Highlights & Web Search policies; zero services disabled).
  - **5 `edge` items** (official `HKLM\SOFTWARE\Policies\Microsoft\Edge` & `EdgeUpdate` policies for ads/suggestions, AI/sidebar, Startup Boost & Background Mode, diagnostic/personalization telemetry + `edgeupdate` Manual, and disabling Start/Search Chromium WebView2 `FeatureManagement\Overrides\8\1694661260` freeing **~338 MB** idle RAM — keeps Edge & WebView2 binaries intact).
  - **9 `appx` safe items** + **4 `appx-optional` opt-in items** (`MSTeams`, `OutlookForWindows`, `BingSearch`, `MicrosoftWindows.Client.WebExperience`), all verified present on Windows 11 Pro ARM64 `26300.9457` with verified Microsoft Store / WinGet IDs.
  - **4 `system` opt-in items** (`GameDVR`, reversible OneDrive Group Policy `DisableFileSyncNGSC=1` keeping local user files untouched, `WSearch` background indexer disabled, and Clipboard History `Win+V` policy off).
- **Online Appx resilience (`AppxEngine` + `DebloatEngine`)**: stops locking UI processes (`Widgets`, `WidgetService`, `ms-teams`, `olk`), removes Provisioned packages before CurrentUser with live `PackageFullName` re-lookup and backoff retry, batches post-apply verification into a single query, and retries once if Microsoft Store auto-update races mid-batch.
- **CLI `--version` / `-v`** flag and **`build-app.ps1 -Rid all -PackageRelease`** generating `SHA256SUMS.txt` and per-architecture release archives.
- **Verification**:
  - **14/14 xUnit unit tests** (`src/Jettison.Tests`) passing in ~81 ms without a VM.
  - **11/11 clean-VM offline E2E checks** (`tests/Invoke-ExeVmTest.ps1 -Profile lean`) on .NET-free Windows 11 ARM64 (`41/41` applied, persisted across reboot, HKCU+HKLM conflict detection exit `2`, **89/89** registry ops restored to exact baseline).
  - **9/9 networked Store + Windows Update + WinGet reinstall checks** (`tests/Invoke-StoreUpdateHealthTest.ps1 -Profile lean -TestReinstall`): Windows Update online search `ResultCode=2`, Store & AppInstaller `Ok`, Defender & Update services intact, live `winget install --id 9WZDNCRFHVFW --source msstore` succeeding with `DisableWindowsConsumerFeatures=1` active.
  - **Automated VM benchmark harness (`tests/Invoke-DebloatBenchmark.ps1`)** measuring cold boot time, idle RAM, processes, CPU, disk usage, and Appx footprint.

## v0.1.0 — 2026-12-03
- Initial PowerShell prototype (`debloat/WinDebloat.ps1`), 18-item MIT-attributed catalog, pre-apply registry snapshot & conflict-detection rollback, and reproducible QEMU + WHPX + TCG TPM 2.0 + EDK2 Secure Boot unattended Windows 11 ARM64 testbench.
