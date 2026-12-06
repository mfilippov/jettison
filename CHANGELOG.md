# Changelog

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
