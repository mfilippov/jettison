# Jettison

**Reversible, offline-capable Windows 11 audit & cleanup tool — single self-contained executable (WPF Fluent GUI + CLI) for Windows 11 ARM64 & x64.**

Repository: https://github.com/mfilippov/jettison

Jettison applies curated Windows 11 UI, privacy, Microsoft Edge policy, scheduled-task, Windows Optional Feature (DISM), deprecated Windows Capability (FoD), battery/network/privacy hardening, power/developer, system service, and Appx cleanup settings — plus a built-in **Startup Apps manager** — with **exact pre-apply snapshots**, **external-edit conflict detection on rollback**, and **honest Appx/Capability reporting**, without ever disabling Windows Update, Microsoft Store, Windows Defender, or core OS services.

---

## Key Guarantees

- **Single portable binary, zero prerequisites:** `Jettison.exe` embeds the trimmed .NET 10 runtime, Windows 11 Fluent WPF UI (Mica backdrop, Light/Dark/System themes), headless CLI, catalog, profiles, and icon into one file (~36.4 MB `win-arm64`, ~38.9 MB `win-x64`). Runs offline on a fresh Windows 11 install with no .NET runtime installed.
- **Zero broken core OS features:** Never disables `wuauserv`, `UsoSvc`, `BITS`, `InstallService`, `CryptSvc`, or `WinDefend`. Never removes Microsoft Edge binaries or WebView2. Verified against live Windows Update online search and Microsoft Store / WinGet package reinstallation.
- **Safe, conflict-aware registry, service, scheduled-task & DISM rollback:** Before changing any registry value, service start type (with automatic Windows Service Control Manager fallback for ACL-protected service keys such as `DPS`), scheduled task, or Windows Optional Feature, Jettison records exact pre-apply state under `C:\ProgramData\Jettison\runs\<run-id>\snapshot.json`. On rollback, external edits trigger a **Conflict** (CLI exit code `2`) unless `--force` is explicitly passed; newly created empty key hierarchies (including CLSID overrides) are pruned cleanly back to the pre-existing ancestor.
- **Native Windows Startup Apps manager:** Audits `HKCU\Run`, `HKLM\Run`, `HKLM\WOW6432Node\Run`, and user/common Startup folders and toggles entries via Windows Task Manager's native `StartupApproved` binary format — never deleting startup keys or shortcuts.
- **Honest Appx & Capability handling:** Tracks `CurrentUser`, `Provisioned` (new users), and local `AppData` separately for Appx, and exact full FoD names for removed Windows Capabilities. Rollback never pretends to "undelete" them — it reports `ReinstallRequired` with exact verified Store/WinGet or `Add-WindowsCapability -Online` reinstall commands.
- **100% MIT-licensed ecosystem:** Every catalog entry is cross-checked against official Windows policies and MIT-licensed upstream projects (`debloat/THIRD-PARTY-NOTICES.md`).

---

## Quick Start

### GUI Mode
Double-click `Jettison.exe` (or run it with no arguments) to open the Windows 11 Fluent interface:
- **Catalog & Audit:** Inspect live compliance across all **101 items**, filter by category (`All`, `UI`, `Privacy`, `Edge`, `Tasks`, `Features`, `Capabilities`, `Hardening`, `Dev`, `Apps`, `System`, `Optional`, `Xbox`) or search text, and expand **Details & targets** on any card.
- **Startup Apps:** Audit all user/machine Startup entries and enable/disable them in 1 click using Windows Task Manager's native `StartupApproved` mechanism.
- **Profiles sidebar:** Click any of the **15 profiles** (`ui-safe`, `privacy-safe`, `edge-clean`, `tasks-clean`, `features-clean`, `capabilities-clean`, `hardening`, `dev-tweaks`, `apps-safe`, `no-xbox`, `recommended`, `lean`, or **`all`** to apply all 101 tweaks at once). On startup, only pending low-risk `recommended` items are pre-selected; opt-in categories stay unchecked until chosen. If selected tweaks require Administrator rights, Jettison offers a 1-click UAC restart.
- **Export & Themes:** Export a live audit report (Markdown or JSON) from the top bar, or switch between `System`, `Light`, and `Dark` Windows 11 Fluent themes.
- **Plan & Apply / History & Rollback:** Preview every exact target before applying, inspect live Expected-vs-Actual conflict previews on saved snapshots, restore cleanly (or Force Rollback conflicts), or trigger 1-click WinGet reinstall for removed Appx packages.

### CLI Mode
Pass any CLI flag to run headless without initializing WPF (ideal for automation and scripting):

```powershell
# Show version, profiles, items, and live startup apps
.\Jettison.exe --version
.\Jettison.exe --list-profiles
.\Jettison.exe --list-items --profile recommended
.\Jettison.exe --list-startup

# Toggle a startup app non-destructively (native Task Manager StartupApproved)
.\Jettison.exe --disable-startup OneDriveSetup
.\Jettison.exe --enable-startup OneDriveSetup

# Audit current machine state (read-only)
.\Jettison.exe --scan --profile recommended --json-out .\scan.json

# Preview exact changes before applying
.\Jettison.exe --plan --profile recommended

# Apply safe HKCU-only UI tweaks (no Administrator elevation required)
.\Jettison.exe --apply --profile ui-safe --restart-explorer

# Apply recommended, lean, opt-in profiles, or EVERYTHING at once (elevated Administrator shell)
.\Jettison.exe --apply --profile recommended --run-id my-run-01 --restart-explorer
.\Jettison.exe --apply --profile lean --run-id my-lean-01 --restart-explorer
.\Jettison.exe --apply --profile all --run-id my-all-01 --restart-explorer

# Preview rollback & check for external-edit conflicts (dry run)
.\Jettison.exe --rollback --run-id my-run-01 --dry-run

# Roll back cleanly (exits 2 if external edits conflict; add --force to override)
.\Jettison.exe --rollback --run-id my-run-01 --restart-explorer
.\Jettison.exe --rollback --run-id my-run-01 --force --restart-explorer

# List saved snapshots
.\Jettison.exe --list-runs
```

**CLI Exit Codes:**
- `0` — Success
- `1` — Error (invalid arguments, missing elevation, failed operation)
- `2` — Rollback conflicts detected (external edits found; re-run with `--force` to override)

---

## Profiles & Catalog (101 Items, 15 Profiles)

| Profile | Items | Elevation | Description |
|---|---:|---|---|
| `smoke` | 3 | Admin | Minimal 3-item regression test set (2 UI + 1 Appx) |
| `ui-safe` | 12 | **None (`HKCU` only)** | Taskbar Search/TaskView/End Task, Start Bing/Recommended/Phone Link, Explorer extensions/This PC/Gallery, desktop Spotlight icon, zero startup delay, Sticky Keys shortcut off |
| `privacy-safe` | 15 | Admin | Advertising ID, suggestions, lock screen tips, Required diagnostic data, Copilot/Recall, Widgets policy (`AllowNewsAndInterests=0`), `DisableWindowsConsumerFeatures=1`, Click to Do (`24H2+`), Search Highlights & Web Search off, Notepad/Paint AI off, Settings Home hidden, Microsoft 365 Settings banners off, Delivery Optimization P2P off, prevent forced WU auto-reboot with logged-on users |
| `edge-clean` | 5 | Admin | Official Edge Enterprise policies (ads/shopping/rewards, AI/Sidebar, Startup Boost/Background Mode, telemetry & `edgeupdate` Manual) + disable Start/Search Chromium WebView2 (~338 MB RAM) without uninstalling Edge or WebView2 |
| `tasks-clean` | 5 | Admin | Reversible scheduled-task cleanup: telemetry/CEIP (8), Maps (2), EdgeUpdate (`\MicrosoftEdgeUpdateTaskMachine*`), Feedback SIUF / Flighting UsageData / Sustainability / Autochk / Power Diagnostics (9), and FamilySafety / Scheduled Diagnostics / WinSAT / RetailDemo / PCA (6) |
| `features-clean` | 8 | Admin | Reversible DISM Windows Optional Features cleanup (opt-in): Recall (`24H2+`), Work Folders Client, Microsoft XPS Document Writer, Legacy Windows Media Player 12, SMB Direct RDMA, Internet Printing Client (IPP 1.0), Remote Differential Compression (MSRDC), and .NET 4.5 WCF Port Sharing |
| `capabilities-clean` | 5 | Admin | Opt-in removal of deprecated Windows Capabilities (FoD): Steps Recorder, Internet Explorer 11 mode, VBScript, PowerShell 5.1 ISE (keeps `powershell.exe`), and Math Input Recognizer |
| `hardening` | 7 | Mixed (`1 HKCU + 6 HKLM`) | Opt-in Battery, Network & Privacy Hardening: Modern Standby Networking off, Location policy & `lfsvc` off, OEM Device Auto-App off, BitLocker Auto-Encryption off, SMB Server (`LanmanServer`, port 445) / `SSDPSRV` / `wisvc` off, Hide Explorer `Home`, and Hibernation (`hiberfil.sys`) off |
| `dev-tweaks` | 8 | Mixed (`5 HKCU + 3 HKLM`) | Opt-in Power User & Developer tweaks: classic right-click context menu, show hidden files, taskbar clock seconds, hide Edge tabs from Alt+Tab, disable mouse acceleration, Win32 long paths (>260 chars), verbose boot/shutdown status, disable Fast Startup |
| `apps-safe` | 9 | Admin | Safe consumer Appx (`CurrentUser` + `Provisioned`): Bing News, Weather, Solitaire, Clipchamp, Feedback Hub, Microsoft 365 Hub, Dev Home, To Do, Quick Assist |
| `apps-optional` | 11 | Admin | Opt-in Appx removal: Teams consumer (`MSTeams`), New Outlook, Bing Search, Widgets Web Experience Pack & Widgets Platform Runtime, Phone Link (`Microsoft.YourPhone`), Cross-Device Experience Host, Get Help, Sticky Notes, Clock & Alarms, Sound Recorder |
| `no-xbox` | 4 | Admin | Dedicated opt-in Xbox removal (never included in `recommended` or `lean`): Xbox Game Bar, Xbox TCUI, Xbox Speech-to-Text Overlay, Xbox Identity Provider |
| `recommended` | **46** | Admin | All `ui` + `privacy` + `edge` + `tasks` + `apps-safe` (low-risk, keeps OneDrive, Search Indexer, Print Spooler, DiagTrack, SysMain, Xbox, Store, Defender, and Windows Update intact) |
| `lean` | **69** | Admin | `recommended` + opt-in `system` (Game DVR, OneDrive policy + `OneDriveSetup` StartupApproved, `DiagTrack`/`WerSvc`, Cross-Device Resume & `CDPSvc`/`CDPUserSvc`, `WSearch`, `SysMain`, `DPS`, `DusmSvc`, `Spooler`, `WSAIFabricSvc`/`MapsBroker`/`InventorySvc` Manual, Clipboard History) + `apps-optional` |
| `all` | **101** | Admin | Applies the entire 101-item catalog at once: `lean` + `features-clean` + `capabilities-clean` + `hardening` + `dev-tweaks` + `no-xbox` (keeps Store, Defender, and Windows Update intact) |

---

## Verified Test & Benchmark Results

All checks are automated against a reproducible frozen Windows 11 Pro ARM64 (`26300.9457`) VM (QEMU + WHPX + TCG TPM 2.0 + EDK2 Secure Boot):

- **Fast Unit Tests (`dotnet test Jettison.sln`):** **26/26 PASS (~153 ms)** — validates embedded catalog/profile schema (101 items, 15 profiles incl. `all`), `ui` HKCU-only invariant, `ScheduledTaskEngine` wildcard evaluation, `OptionalFeatureEngine` DISM state & non-admin fallback, `WindowsCapabilityEngine` wildcard & non-admin fallback, `StartupAppsEngine` native 12-byte `StartupApproved` toggle, default unnamed registry values + CLSID hierarchy pruning, all 6 `RegistryValueKind` round-trips, and full `Scan → Plan → Apply → Conflict Rollback → Forced Rollback`.
- **Clean-VM Offline E2E — `lean` (`tests/Invoke-ExeVmTest.ps1 -Profile lean`):** **13/13 PASS (293.0s)** on a VM with **no .NET runtime installed** — live WPF Fluent GUI verified, **69/69** items applied and persisted across real Windows reboot, **0** disabled services (`DiagTrack`, `WerSvc`, `CDPSvc`, `DPS`, `DusmSvc`, `Spooler`, `WSearch`, `SysMain`) and **0** bloat processes (`msedgewebview2`, `OneDrive`, `OneDriveSetup`, `spoolsv`) running post-reboot, HKCU+HKLM conflict rollback exited `2`, forced rollback restored **119/119 registry ops** (including `DPS` via SCM and Binary `OneDriveSetup` StartupApproved) and **27/27 scheduled-task ops** to exact baseline.
- **Clean-VM Offline E2E — Wave 4 (`tests/Invoke-Wave4VmTest.ps1`):** **12/12 PASS (422.0s)** — verified Startup Apps CLI disable/enable via `StartupApproved`, `dev-tweaks` 8/8 apply + 10/10 exact rollback & `CLSID=PRUNED`, and `features-clean` DISM disable → reboot → DISM rollback.
- **Clean-VM Offline E2E — Wave 5 (`tests/Invoke-Wave5VmTest.ps1`):** **13/13 PASS (320.9s)** on a VM with **no .NET runtime installed** — verified `hardening` 7/7 apply + 12/12 exact rollback & `HomeCLSID=PRUNED`, expanded `features-clean` (8 DISM features) + `capabilities-clean` (5 FoD capabilities) → real Windows reboot (`8/8` features + `5/5` capabilities Compliant, Secure Boot & TPM intact) → DISM rollback (`0 mismatches`) + honest `5/5 ReinstallRequired` with exact `Add-WindowsCapability` commands.
- **Networked Store + Windows Update Health (`tests/Invoke-StoreUpdateHealthTest.ps1 -Profile lean -TestReinstall`):** **9/9 PASS (350.7s)** — Update/Store/Defender services healthy, live Windows Update online search `ResultCode=2`, live `winget install --id 9WZDNCRFHVFW --source msstore` cleanly reinstalled `Microsoft.BingNews` with `DisableWindowsConsumerFeatures=1` active, Secure Boot & TPM intact.
- **VM Cold-Boot Benchmark (`tests/Invoke-DebloatBenchmark.ps1 -Profile lean -Iterations 2`, median across 2 cold boots on `26300.9457`):**
  - **Idle RAM In-Use:** `2637.62 MB → 2146.24 MB` (**-491.38 MB / -18.63%**)
  - **Idle RAM Committed:** `2114.56 MB → 1806.67 MB` (**-307.89 MB / -14.56%**)
  - **Top RAM hogs eliminated:** `msedgewebview2` (**341.52 MB, 6 processes → 0**) and `OneDrive` (**124.36 MB → 0**), plus `StartMenuExperienceHost` (**-24.8 MB**) and `explorer` (**-8.8 MB**).
  - **OS Threads / Handles / Processes:** **-213 threads (-12.2%)**, **-4,629.5 handles (-10.4%)**, **-6.5 processes**.
  - **Disk Used (`C:`):** **-244.16 MB**; **Appx:** **-14 CurrentUser / -13 Provisioned**.
  - **Event Log verification:** A/B reboot testing confirmed **zero** DCOM/SCM timeout errors (`Event ID 10010`/`7009`/`7022`) with `WSearch` disabled (`149.97s` vs `149.10s` OS→Explorer back-to-back).

---

## Building from Source

Requires the **.NET 10+ SDK** (`net10.0-windows`, WPF desktop workload).

```powershell
# Run unit tests, build both win-arm64 and win-x64 single-file trimmed binaries,
# run CLI smoke tests, and generate dist\SHA256SUMS.txt + dist\release-v0.5.0\ archives:
.\build-app.ps1 -Rid all -PackageRelease

# Or run fast unit tests only:
dotnet test .\Jettison.sln -c Release
```

Output binaries:
- `dist\win-arm64\Jettison.exe`
- `dist\win-x64\Jettison.exe`
- `dist\SHA256SUMS.txt`
- `dist\release-v0.5.0\Jettison-v0.5.0-{win-arm64,win-x64}.zip`

---

## License & Third-Party Notices

- Jettison is licensed under the **MIT License** (see `LICENSE`).
- Catalog definitions reference MIT-licensed upstream projects (`Raphire/Win11Debloat`, `farag2/Sophia-Script-for-Windows`, `ChrisTitusTech/winutil`); see `debloat/THIRD-PARTY-NOTICES.md` for pinned commits and full attribution.
