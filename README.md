# Jettison

**Reversible, offline-capable Windows 11 audit & cleanup tool — single self-contained executable (WPF Fluent GUI + CLI) for Windows 11 ARM64 & x64.**

Repository: https://github.com/mfilippov/jettison

Jettison applies curated, MIT-traced Windows 11 UI, privacy, Microsoft Edge policy, and Appx cleanup settings with **exact pre-apply registry snapshots**, **external-edit conflict detection on rollback**, and **honest Appx reporting** — without ever disabling Windows Update, Microsoft Store, Windows Defender, or core OS services.

---

## Key Guarantees

- **Single portable binary, zero prerequisites:** `Jettison.exe` embeds the trimmed .NET 10 runtime, Windows 11 Fluent WPF UI, headless CLI, catalog, profiles, and MIT notices into one file (~36 MB `win-arm64`, ~39 MB `win-x64`). Runs offline on a fresh Windows 11 install with no .NET runtime installed.
- **Zero broken core OS features:** Never disables `wuauserv`, `UsoSvc`, `BITS`, `InstallService`, `CryptSvc`, or `WinDefend`. Never removes Microsoft Edge binaries or WebView2. Verified against live Windows Update online search and Microsoft Store / WinGet package reinstallation.
- **Safe, conflict-aware registry rollback:** Before changing any registry value, Jettison records key/value existence, the deepest pre-existing ancestor key, exact `RegistryValueKind`, original value, and written value under `C:\ProgramData\Jettison\runs\<run-id>\snapshot.json`. On rollback, if a value was modified externally after Apply, Jettison flags a **Conflict** (CLI exit code `2`) and refuses to overwrite it unless `--force` is explicitly passed. Newly created empty policy keys are pruned cleanly back to the pre-existing ancestor.
- **Honest Appx handling:** Tracks `CurrentUser`, `Provisioned` (new users), and local `AppData` separately. Rollback never pretends to "undelete" a removed Appx package — it reports `ReinstallRequired` with the exact verified Microsoft Store / WinGet ID and a 1-click reinstall command (`winget install --id <ID> --source msstore`).
- **100% MIT-traced catalog:** Every catalog entry carries upstream repository, commit SHA, file path, and MIT license provenance (`debloat/THIRD-PARTY-NOTICES.md`).

---

## Quick Start

### GUI Mode
Double-click `Jettison.exe` (or run it with no arguments) to open the Windows 11 Fluent interface:
- **Catalog & Live Scan:** Inspect live compliance state for every item, filter by category (`All`, `UI`, `Privacy`, `Edge`, `Apps`, `System`, `Optional Apps`) or search text, and expand any item to view exact registry/Appx targets, rollback notes, and MIT source provenance.
- **Profiles sidebar:** Click any profile (`ui-safe`, `privacy-safe`, `edge-clean`, `apps-safe`, `recommended`, `lean`, etc.) to select its items. On startup, only pending low-risk `recommended` items are pre-selected; `system` and `appx-optional` items stay opt-in.
- **Plan & Apply:** Preview every exact target and action in a confirmation dialog before writing anything.
- **History & Rollback:** Select any saved run to see a live Expected-vs-Actual conflict preview, restore cleanly (or Force Restore conflicts), or trigger 1-click WinGet reinstall for removed Appx packages.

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

## Profiles & Catalog (41 Items, 8 Profiles)

| Profile | Items | Elevation | Description |
|---|---:|---|---|
| `smoke` | 3 | Admin | Minimal 3-item regression test set (2 UI + 1 Appx) |
| `ui-safe` | 10 | **None (`HKCU` only)** | Taskbar Search/TaskView/End Task, Start Bing/Recommended/Phone Link, Explorer file extensions/This PC/Gallery, desktop Spotlight icon |
| `privacy-safe` | 9 | Admin | Advertising ID, suggestions, lock screen tips, Required diagnostic data, Copilot/Recall, Widgets policy (`AllowNewsAndInterests=0`), `DisableWindowsConsumerFeatures=1`, Click to Do (`24H2+`), Search Highlights & Web Search off |
| `edge-clean` | 5 | Admin | Official Edge Enterprise policies (ads/shopping/rewards, AI/Sidebar, Startup Boost/Background Mode, telemetry & `edgeupdate` Manual) + disable Start/Search Chromium WebView2 (~338 MB RAM) without uninstalling Edge or WebView2 |
| `apps-safe` | 9 | Admin | Safe consumer Appx (`CurrentUser` + `Provisioned`): Bing News, Weather, Solitaire, Clipchamp, Feedback Hub, Microsoft 365 Hub, Dev Home, To Do, Quick Assist |
| `apps-optional` | 4 | Admin | Opt-in Appx removal: Teams consumer (`MSTeams`), New Outlook, Bing Search, Widgets Web Experience Pack |
| `recommended` | **33** | Admin | All `ui` + `privacy` + `edge` + `apps-safe` (low-risk, keeps OneDrive, Search Indexer, Teams, Outlook, Store, Defender, and Windows Update intact) |
| `lean` | **41** | Admin | `recommended` + opt-in `system` (Game DVR off, reversible OneDrive Group Policy keeping local files untouched, `WSearch` indexer off, Clipboard History `Win+V` off) + `apps-optional` |

---

## Verified Test & Benchmark Results

All checks are automated against a reproducible frozen Windows 11 Pro ARM64 (`26300.9457`) VM (QEMU + WHPX + TCG TPM 2.0 + EDK2 Secure Boot):

- **Fast Unit Tests (`dotnet test Jettison.sln`):** **14/14 PASS (~81 ms)** — validates embedded catalog/profile schema (41 items, 8 profiles), MIT provenance, `ui` HKCU-only invariant, all 6 `RegistryValueKind` round-trips, multi-level empty-key pruning, and full `Scan → Plan → Apply → Conflict Rollback → Forced Rollback` on an isolated temporary registry hive.
- **Clean-VM Offline E2E (`tests/Invoke-ExeVmTest.ps1 -Profile lean`):** **11/11 PASS (445.4s)** on a VM with **no .NET runtime installed** — live WPF Fluent GUI verified, `41/41` items applied and persisted across real Windows reboot, HKCU+HKLM conflict rollback exited `2`, forced rollback restored **89/89 registry ops** to exact baseline.
- **Networked Store + Windows Update Health (`tests/Invoke-StoreUpdateHealthTest.ps1 -Profile lean -TestReinstall`):** **9/9 PASS (350.7s)** — Update/Store/Defender services healthy, live Windows Update online search `ResultCode=2`, live `winget install --id 9WZDNCRFHVFW --source msstore` cleanly reinstalled `Microsoft.BingNews` with `DisableWindowsConsumerFeatures=1` active, Secure Boot & TPM intact.
- **VM Cold-Boot Benchmark (`tests/Invoke-DebloatBenchmark.ps1 -Profile lean -Iterations 2`, 41 items, median across 2 cold boots on `26300.9457`):**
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
# run CLI smoke tests, and generate dist\SHA256SUMS.txt + dist\release-v0.2.0\ archives:
.\build-app.ps1 -Rid all -PackageRelease

# Or run fast unit tests only:
dotnet test .\Jettison.sln -c Release
```

Output binaries:
- `dist\win-arm64\Jettison.exe`
- `dist\win-x64\Jettison.exe`
- `dist\SHA256SUMS.txt`
- `dist\release-v0.2.0\Jettison-v0.2.0-{win-arm64,win-x64}.zip`

---

## License & Third-Party Notices

- Jettison is licensed under the **MIT License** (see `LICENSE`).
- Catalog definitions reference MIT-licensed upstream projects (`Raphire/Win11Debloat`, `farag2/Sophia-Script-for-Windows`, `ChrisTitusTech/winutil`); see `debloat/THIRD-PARTY-NOTICES.md` for pinned commits and full attribution.
