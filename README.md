# Jettison

**Reversible, offline-capable Windows 11 audit & cleanup tool — single self-contained executable (WPF Fluent GUI + CLI) for Windows 11 ARM64 & x64.**

Repository: https://github.com/mfilippov/jettison

Jettison applies curated Windows 11 UI, privacy, Microsoft Edge policy, scheduled-task, system, and Appx cleanup settings with **exact pre-apply snapshots**, **external-edit conflict detection on rollback**, and **honest Appx reporting** — without ever disabling Windows Update, Microsoft Store, Windows Defender, or core OS services.

---

## Key Guarantees

- **Single portable binary, zero prerequisites:** `Jettison.exe` embeds the trimmed .NET 10 runtime, Windows 11 Fluent WPF UI (Mica backdrop, Light/Dark/System themes), headless CLI, catalog, profiles, and icon into one file (~36 MB `win-arm64`, ~39 MB `win-x64`). Runs offline on a fresh Windows 11 install with no .NET runtime installed.
- **Zero broken core OS features:** Never disables `wuauserv`, `UsoSvc`, `BITS`, `InstallService`, `CryptSvc`, or `WinDefend`. Never removes Microsoft Edge binaries or WebView2. Verified against live Windows Update online search and Microsoft Store / WinGet package reinstallation.
- **Safe, conflict-aware registry & scheduled-task rollback:** Before changing any registry value or scheduled task state, Jettison records key/value existence, the deepest pre-existing ancestor key, exact `RegistryValueKind`, original value/state, and applied value/state under `C:\ProgramData\Jettison\runs\<run-id>\snapshot.json`. On rollback, if a value was modified externally after Apply, Jettison flags a **Conflict** (CLI exit code `2`) and refuses to overwrite it unless `--force` is explicitly passed. Newly created empty policy keys are pruned cleanly back to the pre-existing ancestor.
- **Honest Appx handling:** Tracks `CurrentUser`, `Provisioned` (new users), and local `AppData` separately. Rollback never pretends to "undelete" a removed Appx package — it reports `ReinstallRequired` with the exact verified Microsoft Store / WinGet ID and a 1-click reinstall command (`winget install --id <ID> --source msstore`).
- **100% MIT-licensed ecosystem:** Every catalog entry is cross-checked against official Windows policies and MIT-licensed upstream projects (`debloat/THIRD-PARTY-NOTICES.md`).

---

## Quick Start

### GUI Mode
Double-click `Jettison.exe` (or run it with no arguments) to open the Windows 11 Fluent interface:
- **Catalog & Audit:** Inspect live compliance state across all 60 items, filter by category (`All`, `UI`, `Privacy`, `Edge`, `Tasks`, `Apps`, `System`, `Optional`, `Xbox`) or search text, and expand **Details & targets** on any card to inspect exact registry paths, scheduled tasks, or Appx packages.
- **Profiles sidebar:** Click any profile (`ui-safe`, `privacy-safe`, `edge-clean`, `tasks-clean`, `apps-safe`, `no-xbox`, `recommended`, `lean`, etc.) to select its items. On startup, only pending low-risk `recommended` items are pre-selected; `system`, `appx-optional`, and `appx-xbox` items stay opt-in.
- **Export & Themes:** Export a live audit report (Markdown or JSON) from the top bar, or switch between `System`, `Light`, and `Dark` Windows 11 Fluent themes.
- **Plan & Apply:** Preview every exact target and action in a confirmation dialog before writing anything.
- **History & Rollback:** Select any saved run to see a live Expected-vs-Actual conflict preview, restore cleanly (or Force Rollback conflicts), or trigger 1-click WinGet reinstall for removed Appx packages.

### CLI Mode
Pass any CLI flag to run headless without initializing WPF (ideal for automation and scripting):

```powershell
# Show version and available profiles
.\Jettison.exe --version
.\Jettison.exe --list-profiles
.\Jettison.exe --list-items --profile recommended

# Audit current machine state (read-only)
.\Jettison.exe --scan --profile recommended --json-out .\scan.json

# Preview exact changes before applying
.\Jettison.exe --plan --profile recommended

# Apply safe HKCU-only UI tweaks (no Administrator elevation required)
.\Jettison.exe --apply --profile ui-safe --restart-explorer

# Apply full recommended profile (run in elevated Administrator shell)
.\Jettison.exe --apply --profile recommended --run-id my-run-01 --restart-explorer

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

## Profiles & Catalog (60 Items, 10 Profiles)

| Profile | Items | Elevation | Description |
|---|---:|---|---|
| `smoke` | 3 | Admin | Minimal 3-item regression test set (2 UI + 1 Appx) |
| `ui-safe` | 12 | **None (`HKCU` only)** | Taskbar Search/TaskView/End Task, Start Bing/Recommended/Phone Link, Explorer extensions/This PC/Gallery, desktop Spotlight icon, zero startup delay, Sticky Keys shortcut off |
| `privacy-safe` | 14 | Admin | Advertising ID, suggestions, lock screen tips, Required diagnostic data, Copilot/Recall, Widgets policy (`AllowNewsAndInterests=0`), `DisableWindowsConsumerFeatures=1`, Click to Do (`24H2+`), Search Highlights & Web Search off, Notepad/Paint AI off, Settings Home hidden, Delivery Optimization P2P off, prevent forced WU auto-reboot with logged-on users |
| `edge-clean` | 5 | Admin | Official Edge Enterprise policies (ads/shopping/rewards, AI/Sidebar, Startup Boost/Background Mode, telemetry & `edgeupdate` Manual) + disable Start/Search Chromium WebView2 (~338 MB RAM) without uninstalling Edge or WebView2 |
| `tasks-clean` | 3 | Admin | Reversible scheduled-task cleanup: telemetry/CEIP tasks (8 tasks), Maps update/toast tasks (2 tasks), and Edge background update tasks (`\MicrosoftEdgeUpdateTaskMachine*`) |
| `apps-safe` | 9 | Admin | Safe consumer Appx (`CurrentUser` + `Provisioned`): Bing News, Weather, Solitaire, Clipchamp, Feedback Hub, Microsoft 365 Hub, Dev Home, To Do, Quick Assist |
| `apps-optional` | 6 | Admin | Opt-in Appx removal: Teams consumer (`MSTeams`), New Outlook, Bing Search, Widgets Web Experience Pack, Phone Link (`Microsoft.YourPhone`), Cross-Device Experience Host |
| `no-xbox` | 4 | Admin | Dedicated opt-in Xbox removal (never included in `recommended` or `lean`): Xbox Game Bar, Xbox TCUI, Xbox Speech-to-Text Overlay, Xbox Identity Provider |
| `recommended` | **43** | Admin | All `ui` + `privacy` + `edge` + `tasks` + `apps-safe` (low-risk, keeps OneDrive, Search Indexer, Teams, Outlook, Xbox, Store, Defender, and Windows Update intact) |
| `lean` | **56** | Admin | `recommended` + opt-in `system` (Game DVR, reversible OneDrive policy keeping local files untouched, `WSearch` off, Clipboard History off, `WSAIFabricSvc` / `MapsBroker` / `InventorySvc` Manual, `SysMain` off) + `apps-optional` |

---

## Verified Test & Benchmark Results

All checks are automated against a reproducible frozen Windows 11 Pro ARM64 (`26300.9457`) VM (QEMU + WHPX + TCG TPM 2.0 + EDK2 Secure Boot):

- **Fast Unit Tests (`dotnet test Jettison.sln`):** **17/17 PASS (~58 ms)** — validates embedded catalog/profile schema (60 items, 10 profiles), `ui` HKCU-only invariant, `ScheduledTaskEngine` wildcard & state evaluation, all 6 `RegistryValueKind` round-trips, multi-level empty-key pruning, and full `Scan → Plan → Apply → Conflict Rollback → Forced Rollback` on an isolated temporary registry hive.
- **Clean-VM Offline E2E (`tests/Invoke-ExeVmTest.ps1 -Profile lean`):** **12/12 PASS (620.5s)** on a VM with **no .NET runtime installed** — live WPF Fluent GUI verified, **56/56** items applied and persisted across real Windows reboot, HKCU+HKLM conflict rollback exited `2`, forced rollback restored **105/105 registry ops** and **12/12 scheduled-task ops** to exact baseline.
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
# run CLI smoke tests, and generate dist\SHA256SUMS.txt + dist\release-v0.3.0\ archives:
.\build-app.ps1 -Rid all -PackageRelease

# Or run fast unit tests only:
dotnet test .\Jettison.sln -c Release
```

Output binaries:
- `dist\win-arm64\Jettison.exe`
- `dist\win-x64\Jettison.exe`
- `dist\SHA256SUMS.txt`
- `dist\release-v0.3.0\Jettison-v0.3.0-{win-arm64,win-x64}.zip`

---

## License & Third-Party Notices

- Jettison is licensed under the **MIT License** (see `LICENSE`).
- Catalog definitions reference MIT-licensed upstream projects (`Raphire/Win11Debloat`, `farag2/Sophia-Script-for-Windows`, `ChrisTitusTech/winutil`); see `debloat/THIRD-PARTY-NOTICES.md` for pinned commits and full attribution.
