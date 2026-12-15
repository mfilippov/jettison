<p align="center">
  <img src="icon.svg" width="96" height="96" alt="Jettison logo" />
</p>

<h1 align="center">Jettison</h1>

<p align="center">
  <strong>Reversible, offline-capable Windows 11 audit &amp; cleanup tool — single self-contained executable (WPF Fluent GUI + CLI) for Windows 11 ARM64 &amp; x64.</strong>
</p>

<p align="center">
  <a href="https://github.com/mfilippov/jettison/actions/workflows/ci.yml">
    <img src="https://github.com/mfilippov/jettison/actions/workflows/ci.yml/badge.svg" alt="Build &amp; Test Jettison" />
  </a>
  <a href="https://github.com/mfilippov/jettison/releases/latest">
    <img src="https://img.shields.io/github/v/release/mfilippov/jettison?color=0078D4" alt="Latest Release" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License" />
  </a>
  <img src="https://img.shields.io/badge/Windows%2011-ARM64%20%7C%20x64-0078D4.svg" alt="Windows 11 ARM64 and x64" />
</p>

---

Jettison applies curated Windows 11 UI, privacy, Microsoft Edge policy, scheduled-task, Windows Optional Feature (DISM), deprecated Windows Capability (FoD), battery/network/privacy hardening, power/developer, system service, and Appx cleanup settings — plus a built-in **Startup Apps manager**, **portable JSON presets**, and a live **EN / RU UI switcher** — with **exact pre-apply snapshots**, **external-edit conflict detection on rollback**, and **honest Appx/Capability reporting**, without ever disabling Windows Update, Microsoft Store, Windows Defender, or core OS services.

---

## Screenshots

| Dark Mode (EN) | Light Mode (EN) |
| :---: | :---: |
| ![Jettison Dark Mode](docs/screenshots/dark-catalog.png) | ![Jettison Light Mode](docs/screenshots/light-catalog.png) |

<details>
<summary><strong>Russian UI Preview (live EN / RU toggle in sidebar)</strong></summary>

![Jettison Russian Dark Mode](docs/screenshots/dark-catalog-ru.png)

</details>

---

## Key Guarantees

- **Single portable binary, zero prerequisites:** `Jettison.exe` embeds the trimmed .NET 10 runtime, Windows 11 Fluent WPF UI (Mica backdrop, Light/Dark/System themes, EN/RU switcher), headless CLI, 150-item catalog, 17 profiles, blank Start Menu layout template, and brand icon into one file (~36.4 MB `win-arm64`, ~38.9 MB `win-x64`). Runs offline on a fresh Windows 11 install with no .NET runtime installed.
- **Zero broken core OS features:** Never disables `wuauserv`, `UsoSvc`, `BITS`, `InstallService`, `CryptSvc`, or `WinDefend`. Preserves Edge WebView2 binaries and keeps the shared Microsoft Edge Update / WebView2 updater enabled (does not disable `edgeupdate`, its scheduled tasks, or automatic update checks). Verified against live Windows Update online search and Microsoft Store / WinGet package reinstallation.
- **Safe, conflict-aware registry, service, scheduled-task, Start Menu layout & DISM rollback:** Before changing any registry value, service start type (with automatic Windows Service Control Manager fallback for ACL-protected service keys such as `DPS`), scheduled task, Start Menu `start2.bin` layout (backed up with SHA-256 verification), or Windows Optional Feature, Jettison records exact pre-apply state under `C:\ProgramData\Jettison\runs\<run-id>\snapshot.json`. On rollback, external edits trigger a **Conflict** (CLI exit code `2`) unless `--force` is explicitly passed; newly created empty key hierarchies (including CLSID overrides, `Shell Extensions\Blocked`, and `Policies\NonEnum`) are pruned cleanly back to the pre-existing ancestor.
- **Native Windows Startup Apps manager:** Audits `HKCU\Run`, `HKLM\Run`, `HKLM\WOW6432Node\Run`, and user/common Startup folders and toggles entries via Windows Task Manager's native `StartupApproved` binary format — never deleting startup keys or shortcuts.
- **Portable Custom Presets:** Save your exact checkbox selection to a portable `.json` preset (`Save Preset` / `Load Preset` in GUI) and replay it on any PC via GUI or CLI (`--preset <file.json>`, `--export-preset <file.json>`).
- **Honest Appx & Capability handling:** Tracks `CurrentUser`, `Provisioned` (new users), and local `AppData` separately for Appx, and exact full FoD names for removed Windows Capabilities. Rollback never pretends to "undelete" them — it reports `ReinstallRequired` with exact verified Store/WinGet or `Add-WindowsCapability -Online` reinstall commands.
- **Verification after reboot.** The [full-profile audit](docs/all-profile-audit.md) compares installed components, scheduled tasks and process starts with the catalog scan.

---

## Quick Start

### GUI Mode
Double-click `Jettison.exe` (or run it with no arguments) to open the Windows 11 Fluent interface:
- **Catalog & Audit:** Inspect live compliance across all **150 items**, use 16 filters (`All`, `UI`, `Privacy`, `Edge`, `Tasks`, `Features`, `Capabilities`, `Hardening`, `Dev`, `Apps`, `System`, `Optional`, `Xbox`, `Media`, `OneDrive`, `Local Only`) or search text, and expand **Details & targets** on any card.
- **Startup Apps:** Audit all user/machine Startup entries and enable/disable them in 1 click using Windows Task Manager's native `StartupApproved` mechanism.
- **Profiles & Custom Presets sidebar:** Click any of the **17 profiles** (`smoke`, `ui-safe`, `privacy-safe`, `edge-clean`, `tasks-clean`, `features-clean`, `capabilities-clean`, `hardening`, `dev-tweaks`, `apps-safe`, `no-xbox`, `no-media-apps`, `apps-optional`, `local-only`, `recommended`, `lean`, or **`all`** to apply all 150 tweaks at once), or use **Save Preset / Load Preset** to export and reuse your own `.json` selections.
- **Startup and elevation.** Jettison initially selects only pending low-risk items from `recommended`. Choosing the profile explicitly also selects the Recall policy, which can permanently delete saved snapshots. When administrator rights are needed, Jettison carries the selected item IDs across the UAC restart, scans under the elevated account and asks you to confirm a fresh plan. Check the account before confirming changes to user settings.
- **Export, Themes & Language:** Export a live audit report (Markdown or JSON) from the top bar, switch between `System`, `Light`, and `Dark` Windows 11 Fluent themes, and toggle **`EN / RU`** live in the sidebar.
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

# Export & reuse custom JSON presets across machines
.\Jettison.exe --export-preset .\my-preset.json --profile lean
.\Jettison.exe --plan --preset .\my-preset.json
.\Jettison.exe --apply --preset .\my-preset.json --run-id custom-01 --restart-explorer

# Audit current machine state (read-only)
.\Jettison.exe --scan --profile recommended --json-out .\scan.json

# Preview exact changes before applying
.\Jettison.exe --plan --profile recommended

# Apply safe HKCU-only UI tweaks (no Administrator elevation required)
.\Jettison.exe --apply --profile ui-safe --restart-explorer

# Apply recommended, lean, opt-in profiles, or EVERYTHING at once (elevated Administrator shell)
.\Jettison.exe --apply --profile recommended --run-id my-run-01 --restart-explorer
.\Jettison.exe --apply --profile lean --run-id my-lean-01 --restart-explorer
.\Jettison.exe --apply --profile local-only --run-id local-01
.\Jettison.exe --plan --profile all --include-system
.\Jettison.exe --apply --profile all --include-system --run-id my-all-01 --restart-explorer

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
- `2` — Rollback conflicts detected. Review each conflict before using `--force`. Protected or managed targets may remain blocked.

### Selection and interrupted runs

Run rollback from the account that made the change. Jettison checks the saved Windows SID before restoring user settings, even with `--force`. For older snapshots without a SID, the saved account name must match the current account and resolve to its SID. If ownership cannot be verified, select only machine-wide items. Without `--run-id`, rollback uses the latest valid snapshot timestamp, with the run ID breaking ties.

Jettison checks saved operations against the catalog and supported historical targets before restoring anything. If multiple items in the same run share a changed registry value, a partial rollback can report a conflict (exit code `2`). Repeat `--item` for every owner named in the message or roll back the entire run. Use `--dry-run` to preview conflicts. Even `--force` cannot bypass target validation or resolve shared ownership.

Save reports and presets outside the default runs folder and any custom `--state-dir`. Jettison rejects output paths that collide with recovery data before starting an operation, including a dry run.

The desktop app skips rows marked NoOp in the confirmed plan. If a target changes or a new package appears, review a fresh plan. OneDrive cleanup without an installed client is irreversible and does not require reinstalling the client.

Run as administrator to check provisioning for new users or preview recovery of Windows features and capabilities. If a required package or task query fails, resolve the error and repeat the scan. Jettison refuses to change a task with an unknown original state.

Rollback matches preset IDs against the saved run, including retired catalog entries. An empty filter result is an error. A missing task or optional feature previously changed by Jettison causes a conflict (exit code `2`). Force can overwrite external edits. It cannot recreate missing targets, replace damaged backups or override managed policies.

Use `--plan` to preview an apply. Choose one action per invocation. Apply requires an explicit selection, including `--profile all` for the entire catalog. Profile, category and item filters intersect. Duplicate IDs run once. The `--dry-run` flag previews rollback only.

Each new run saves a recovery snapshot before changing a target. Keep Jettison open until it finishes. An interrupted run appears as **incomplete** in history. Its last pending operation may have reached Windows. Inspect the live state with `--rollback --run-id <id> --dry-run` before restoring. App removals can require reinstallation and deleted setup logs cannot be restored.

Reuse a run ID only for a read-only check of the same completed selection. If changes are needed, choose a new ID. Retain the original run directory with its layout backups.

---

## Profiles & Catalog (150 Items, 17 Profiles)

| Profile | Items | Elevation | Description |
|---|---:|---|---|
| `smoke` | 3 | Admin | Minimal 3-item regression test set (2 UI + 1 Appx) |
| `ui-safe` | 12 | **None (`HKCU` only)** | Taskbar Search/TaskView/End Task, Start Bing/Recommended/Phone Link, Explorer extensions/This PC/Gallery, desktop Spotlight icon, zero startup delay, Sticky Keys shortcut off |
| `privacy-safe` | 15 | Admin | Advertising ID, suggestions, lock screen tips, Required diagnostic data, Copilot/Recall (saved Recall snapshots can be permanently deleted), Widgets policy (`AllowNewsAndInterests=0`), `DisableWindowsConsumerFeatures=1`, Click to Do (`24H2+`), Search Highlights & Web Search off, Notepad/Paint AI off, Settings Home hidden, Microsoft 365 Settings banners off, Delivery Optimization P2P off, prevent forced WU auto-reboot with logged-on users |
| `edge-clean` | 5 | Admin | Official Edge Enterprise policies (ads/shopping/rewards, AI/Sidebar, Startup Boost/Background Mode, telemetry; keeps the shared WebView2 updater enabled) + disable Start/Search Chromium WebView2 (~339 MB RAM) without uninstalling Edge or WebView2 |
| `tasks-clean` | 7 | Admin / LocalSystem | Scheduled tasks for telemetry, diagnostics, Maps, Click to Do model caching, usage insights and trace notifications (keeps the shared Edge/WebView2 updater enabled). See the identity requirements below. |
| `features-clean` | 8 | Admin | Reversible DISM Windows Optional Features cleanup (opt-in): Recall (`24H2+`), Work Folders Client, Microsoft XPS Document Writer, Legacy Windows Media Player 12, SMB Direct RDMA, Internet Printing Client (IPP 1.0), Remote Differential Compression (MSRDC), and .NET 4.5 WCF Port Sharing |
| `capabilities-clean` | 9 | Admin | Opt-in removal of optional/deprecated Windows Capabilities (FoD): Steps Recorder, Internet Explorer 11 mode, VBScript, PowerShell 5.1 ISE (keeps `powershell.exe`), Math Input Recognizer, **Extended Wallpapers**, **OneSync**, **Print Management Console**, and **legacy Notepad System stub** *(keeps `Hello.Face` & OpenSSH intact)* |
| `hardening` | 15 | Mixed | Includes synced theme download and platform inventory tasks, plus high-risk Windows Search UI disable policy (`DisableSearch=1`, disables Start search and `Win+S`; reboot required). Other opt-in settings include Modern Standby Networking off, Location policy & `lfsvc` off, OEM Device Auto-App off, BitLocker Auto-Encryption off, SMB Server (`LanmanServer`, port 445) / `SSDPSRV` / `wisvc` off, Hide Explorer `Home`, Hibernation (`hiberfil.sys`) off, LLMNR / WPAD / **`lmhosts`** (NetBIOS Helper) hardening, minor legacy services (`TrkWks`, `PhoneSvc`, `RetailDemo`, `RemoteRegistry`), `WmiApSrv` & `WPDBusEnum` off (keeps `Winmgmt` & USB flash drives intact), **clear all Start Menu pinned tiles** (replaces `start2.bin` with SHA-256 backup + `Default` profile + `ConfigureStartPins`), and hide `SecurityHealthSystray` (keeps `WinDefend` active) |
| `dev-tweaks` | 15 | Mixed | Opt-in Power User & Developer tweaks: classic right-click context menu, hide empty inetpub and PerfLogs folders, left-align the taskbar, unpin Store, taskbar clock seconds, hide Edge tabs from Alt+Tab, disable mouse acceleration, Win32 long paths (>260 chars), verbose boot/shutdown status, disable Fast Startup, non-destructive context-menu clutter removal (`Shell Extensions\Blocked`), hide duplicate removable drives (`Policies\NonEnum`), optional transparency/Mica off, and optional UI animations off |
| `apps-safe` | 9 | Admin | Safe consumer Appx (`CurrentUser` + `Provisioned`): Bing News, Weather, Solitaire, Clipchamp, Feedback Hub, Microsoft 365 Hub, Dev Home, To Do, Quick Assist |
| `apps-optional` | 11 | Admin | Opt-in Appx removal: Teams consumer (`MSTeams`), New Outlook, Bing Search, Widgets Web Experience Pack & Widgets Platform Runtime, Phone Link (`Microsoft.YourPhone`), Cross-Device Experience Host, Get Help, Sticky Notes, Clock & Alarms, Sound Recorder |
| `no-xbox` | 6 | Admin | Removes four optional Xbox apps and disables four Xbox services and `XblGameSaveTask`. Windows retains its non-removable XboxGameCallableUI component. |
| `no-media-apps` | 5 | Admin | Dedicated opt-in Media & Inbox Apps removal (never included in `recommended` or `lean`): Windows Media Player (`ZuneMusic`), Windows Camera (`WindowsCamera`), Microsoft Photos (`Windows.Photos`), **Windows Notepad (`WindowsNotepad`)**, and **Microsoft Paint (`Paint`)** |
| `recommended` | **48** | Admin | `ui-safe` (12 UI items selected by ID; excludes `ui.hide-accessibility-shortcuts`) + `privacy-safe` + `edge-clean` + `tasks-clean` (**38 reversible settings and one policy that can permanently delete Recall snapshots**) + `apps-safe` (**9 Appx removals requiring Store/WinGet reinstallation**). Keeps OneDrive, Search Indexer, Print Spooler, DiagTrack, SysMain, Xbox, Media/Inbox apps, Hello.Face, Store, Defender, shared WebView2 updates, and Windows Update intact |
| `lean` | **75** | Admin | `recommended` + opt-in `system` (Game DVR, OneDrive policy + `OneDriveSetup` StartupApproved, `DiagTrack`/`WerSvc`, Cross-Device Resume & `CDPSvc`/`CDPUserSvc`, `WSearch`, `SysMain`, `DPS` + `WdiServiceHost`/`WdiSystemHost`, `DusmSvc`, `Spooler` + `PrintDeviceConfigurationService`, **`whesvc`/`wuqisvc`/`PcaSvc`**, `WSAIFabricSvc`/`MapsBroker`/`InventorySvc` Manual, Clipboard History + `cbdhsvc`) + paired indexer, data usage and SysMain maintenance tasks + `apps-optional` |
| `local-only` | 14 | Admin | Disables five app list, cloud restore and Wi-Fi sync tasks plus the Remote Desktop Connection client (`mstsc`) optional feature. Removes nine media/image extensions (incl. HEIF, RAW, WebP), Application Compatibility Enhancements (`Microsoft.ApplicationCompatibilityEnhancements`), and the inbox OpenSSH client. |
| `all` | **150** | Admin with `--include-system` | Selects all items, including `ui.hide-accessibility-shortcuts`, `local-only`, `hardening` (with the high-risk Search UI disable policy), `no-xbox`, and current-user OneDrive removal. The `lean` profile retains the OneDrive client, Accessibility shortcuts, and Start search UI. |

**Before applying `all`**, let OneDrive finish syncing and make sure any files you need offline are available locally. Jettison runs the Windows OneDrive uninstaller for the signed-in user. Rollback reports `ReinstallRequired` and provides `winget install --id Microsoft.OneDrive -e`. Reinstalling requires a network connection. The Xbox task uses snapshot-backed rollback.

The OneDrive item also checks for [leftover application files](docs/all-profile-audit.md#onedrive-cleanup-after-uninstall) from version `25.087.0506.0001` and known OneDrive setup logs after uninstall or on a later run. For leftover binaries, only files matching the embedded path, size and SHA-256 list qualify. Deletion of leftover binaries and known setup logs is **irreversible**. Unrecognized versions, sync folders, settings and other files are outside its scope. Reported byte counts are logical file sizes and may exceed the disk space recovered.

### Optional maintenance tasks

The [component audit](docs/component-audit.md) lists all 63 observed services, 185 scheduled tasks and the COM destinations seen during boot and idle sampling. Five independent tweaks disable six tasks. They are excluded from `recommended`.

- `lean` and `all` disable scheduled maintenance for the search index, data usage and SysMain alongside the corresponding services. When selecting individual items, leave their maintenance tasks enabled if you use the services.
- `hardening` and `all` skip automatic download of backed-up theme images and the SQM configuration inventory. Keep the download task for wallpaper sync. The separate Secure Boot update and TPM maintenance tasks remain unchanged.

### Edge browser and WebView2

Open the Microsoft Edge assistant from the sidebar or run `Jettison.exe --edge`. You confirm browser removal in Windows Settings. No profile removes Edge. Native Windows 11 ARM64 and x64 builds check the local device region and the actual Edge uninstall rule. The optional temporary change is experimental. Installer behavior can vary by region and release. Keep Jettison open until it restores the original Windows policy. If interrupted, reopen it as administrator or run `Jettison.exe --edge-recover`. On eligible devices, prepare a matching Microsoft Edge installer before removing the browser. [The ARM64 experiment](docs/edge-removal.md) covers regional restrictions, recovery and shared updates. Existing users who disabled Microsoft Edge Update with an earlier catalog should review their original rollback snapshot. Applying the new catalog alone will not undo older settings.

### Disabling Windows Search UI (`hardening` and `all`)

The high-risk `hardening.disable-search-ui` item disables **Start type-to-search, taskbar search and Win+S for every user**. Start still opens. Choose `lean` to keep Start search while disabling indexing.

On supported Pro, Enterprise, Education and IoT Enterprise editions of Windows 11 22H2 or later, Jettison sets [Microsoft's DisableSearch policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-search#disablesearch) at `HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search\DisableSearch=1`. Reboot after applying or rolling back. Rollback checks for conflicts and restores the snapshot, removing the value if it was previously absent.

### Windows AI and scheduled tasks

The `tasks-clean`, `recommended`, `lean` and `all` profiles include three independently reversible items identified in the [Jettison VM audit](docs/all-profile-audit.md).

| Item | Effect | Required identity |
|---|---|---|
| `tasks.disable-performance-trace-toasts` | Suppresses performance feedback and hotkey trace notifications. Trace collection is unchanged. | Administrator |
| `tasks.disable-click-to-do-caching` | Disables three model caching tasks. Existing model files remain. | LocalSystem |
| `tasks.disable-usage-insights-maintenance` | Disables the scheduled Usage and Quality Insights maintenance executable. | LocalSystem |

### Applying the full catalog

In the GUI, select the **`all`** profile or **Select All**, review the plan and apply as Administrator. In the CLI, use `--include-system` as shown above. Without it, an administrator session skips the two LocalSystem items. For those items Jettison creates a temporary on-demand task that runs Windows schtasks.exe as LocalSystem for four fixed task names. It removes the temporary task and checks the resulting states. Use `.\Jettison.exe --rollback --run-id my-all-01 --include-system` for the same run. Browser removal is separate from the catalog.

**Accessibility shortcuts.** Only `all` includes `ui.hide-accessibility-shortcuts`. It toggles `Hidden` only on the five built-in current-user Start menu Accessibility `.lnk` files (`LiveCaptions.lnk`, `Magnify.lnk`, `Narrator.lnk`, `On-Screen Keyboard.lnk`, `VoiceAccess.lnk`) whose targets match their System32 tools with no arguments, skipping absent, already-hidden, and custom user links and refusing reparse points or hardlinks. OS tools, keyboard shortcuts, sign-in accessibility, and file contents remain untouched; rollback verifies SHA-256 and clears `Hidden` back to the recorded attributes with conflict detection.

**Taskbar and folders.** `dev-tweaks` and `all` align Start to the left and apply the Store pinning policy. Rollback restores the policy and alignment, but you must pin Store again manually. Store and its updates remain available. Jettison adds Hidden only to empty inetpub and PerfLogs folders on the Windows drive. Missing folders, links and non-empty folders are left alone. If Explorer already shows hidden items, the folders remain visible. Earlier snapshots can still restore the old `dev.show-hidden-files` setting.

**Windows Media Player Legacy.** Only `all` includes removal of the installation payload. To reinstall it, use `Add-WindowsCapability -Online -Name Media.WindowsMediaPlayer~~~~0.0.12.0` with Windows Update or a matching source, then check the optional feature state. Use `features-clean` for the reversible feature switch alone. The modern Media Player app has its own separate removal item.

**Local Only** is intended for local accounts with a separate media player/image viewer. It leaves sign-in services, OpenSSH Server, and incoming Remote Desktop services alone (`local.disable-remote-desktop-connection` disables only the `mstsc` client optional feature via DISM without removing its payload). Removing media and image extensions (including HEIF, RAW, and WebP) can affect playback, encoding, image viewing, and Explorer thumbnail support in Windows apps. Removing Application Compatibility Enhancements (`Microsoft.ApplicationCompatibilityEnhancements`, Store/WinGet ID `9PCSD6N03BKV`) is high-risk: older apps may lose automatic compatibility fixes, and restoring it requires reinstalling from the Microsoft Store. Rollback restores task and optional-feature settings with conflict detection and reports Microsoft Store or `Add-WindowsCapability` reinstallation instructions for removed packages and the SSH client. Store access or installation media may be needed. The OEM HEVC extension may require a device entitlement.

Apply on a clean system before installing standalone OpenSSH. Removing the inbox client can deregister an existing standalone ssh-agent. Jettison skips this item if the service points outside the inbox location or its registration cannot be verified. Review any skipped items before relying on a full run.

Run user profiles such as `all` in the intended user's session because they write HKCU. The `privacy-safe`, `recommended`, `lean` and `all` profiles set Click to Do and Recall policies. The `features-clean` and `all` profiles also disable the Recall optional feature. Keep the Recall policy handler available to enforce settings. [Microsoft's Windows AI policies](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsai) can delete saved Recall snapshots. Rollback cannot recover those snapshots.

---

## Verified Test & Benchmark Results

Historical VM checks below were automated against a reproducible frozen Windows 11 Pro ARM64 (`26300.9457`) VM (QEMU + WHPX + TCG TPM 2.0 + EDK2 Secure Boot) on earlier catalog revisions:

- **Historical 132-item catalog VM run (prior to removing `tasks.disable-edge-update-tasks`).** The ARM64 VM passed 55 unit tests. We tested the [Search UI item](docs/component-audit.md#search-ui-follow-up-on-a-separate-arm64-overlay) separately from the earlier 131-item full-profile run.
- **Historical earlier 131-item catalog VM run.** The ARM64 VM passed 54 unit tests. We checked the five new items after reboot, rolled them back without conflicts and verified the full catalog again after reapplying. [The process audit](docs/all-profile-audit.md) covers startup events and intermittent resets of compatibility settings.

### Automated Test Suites
- **Fast Unit Tests (`dotnet test Jettison.sln`):** Validate embedded catalog/profile schema (150 items, 17 profiles incl. `all`), `ui` non-elevated CurrentUser invariant, shared Edge/WebView2 updater preservation, `StartMenuPinsEngine` apply & exact SHA-256 rollback, `AccessibilityShortcutsEngine` Hidden-only System32-validated toggle & reparse/hardlink-safe rollback, `PresetDocument` save/load + unknown-ID tolerance, `ScheduledTaskEngine` wildcard evaluation, `OptionalFeatureEngine` DISM state & non-admin fallback, `WindowsCapabilityEngine` wildcard & non-admin fallback, `StartupAppsEngine` native 12-byte `StartupApproved` toggle, default unnamed registry values + CLSID hierarchy pruning, all 6 `RegistryValueKind` round-trips, and full `Scan → Plan → Apply → Conflict Rollback → Forced Rollback`.
- **Clean-VM Offline E2E — Wave 8 (`v0.8.0`, `tests/Invoke-Wave8VmTest.ps1`):** **12/12 PASS (169.3s)** on a VM with **no .NET runtime installed** — verified `StartMenuPinsEngine` (`hardening.clear-start-menu-pins` replaces live `start2.bin` + seeds `Default` + `ConfigureStartPins`), `lmhosts` in `hardening.disable-llmnr-and-wpad`, and `system.disable-health-and-insights-services` (`whesvc`, `wuqisvc`, `PcaSvc`) → real Windows reboot (**3/3** Compliant, **0** Wave 8 services running, **`WinDefend=Running`**, **`Hello.Face=Installed`**, Secure Boot & TPM intact, visually verified post-reboot Start Menu screenshot with zero `Pinned` tiles) → exact rollback (**0** conflicts, `start2.bin` restored with SHA-256 verification, `Default` seed & policy/marker pruned, **6/6** registry/service ops restored).
- **Clean-VM Offline E2E — Wave 7 (`v0.7.0` release-specific, `tests/Invoke-Wave7VmTest.ps1`, guarded against newer catalogs):** **15/15 PASS (407.3s)** on a VM with **no .NET runtime installed** — verified `hardening` (12/12), `no-xbox` (5/5 incl. 4 Xbox services), `no-media-apps` (5/5 incl. Notepad & Paint), upgraded `system` items (`PrintDeviceConfigurationService`, `WdiServiceHost`/`WdiSystemHost`, `cbdhsvc`), and 4 new Windows Capabilities → real Windows reboot (`12/12` + `5/5` + `5/5` + `3/3` + `4/4` Compliant, **0** disabled services/tray processes running incl. `SecurityHealthSystray` & `WMIADAP`, **`WinDefend=Running`**, **`Hello.Face=Installed`**, Secure Boot & TPM intact) → exact rollback (**22/22** hardening ops, **8/8** upgraded system ops, **4/4** Xbox services, and honest `ReinstallRequired` for Appx & Capabilities).
- **Clean-VM Offline E2E — Wave 6 (`v0.6.0` release-specific, `tests/Invoke-Wave6VmTest.ps1`, guarded against newer catalogs):** **14/14 PASS (324.4s)** on a VM with **no .NET runtime installed** — verified `hardening` (9/9), `dev-tweaks` (12/12), and `no-media-apps` (3/3) → real Windows reboot → exact rollback (`HomeCLSID`, `Shell Extensions\Blocked`, and `Policies\NonEnum` pruned cleanly).
- **Clean-VM Offline E2E — `lean` (`v0.4.0`–`v0.7.0` 69-item profile, `tests/Invoke-ExeVmTest.ps1 -Profile lean`):** **13/13 PASS (293.0s)** — live WPF Fluent GUI verified, **69/69** items applied and persisted across reboot, **0** disabled services (`DiagTrack`, `WerSvc`, `CDPSvc`, `DPS`, `DusmSvc`, `Spooler`, `WSearch`, `SysMain`) and **0** bloat processes (`msedgewebview2`, `OneDrive`, `OneDriveSetup`, `spoolsv`) running post-reboot, HKCU+HKLM conflict rollback exit `2`, forced rollback restored **119/119 registry ops** (incl. `DPS` via SCM and Binary `OneDriveSetup` StartupApproved) and **27/27 scheduled-task ops** to exact baseline.
- **Clean-VM Offline E2E — Wave 4 & Wave 5 (`v0.4.0` & `v0.5.0`, `Invoke-Wave4VmTest.ps1`, `Invoke-Wave5VmTest.ps1`):** **12/12 PASS (422.0s)** & **13/13 PASS (320.9s)** — Startup Apps CLI toggle, 8 DISM Optional Features apply → reboot → DISM rollback (`0 mismatches`), and 5 Windows Capabilities removal → reboot → honest `5/5 ReinstallRequired`.
- **Networked Store + Windows Update Health (`tests/Invoke-StoreUpdateHealthTest.ps1 -Profile lean -TestReinstall`):** **9/9 PASS (350.7s)** — Update/Store/Defender services healthy, live Windows Update online search `ResultCode=2`, live `winget install --id 9WZDNCRFHVFW --source msstore` cleanly reinstalled `Microsoft.BingNews` with `DisableWindowsConsumerFeatures=1` active, Secure Boot & TPM intact.

### Cold-Boot VM Benchmark (`v0.6.0`, `lean` 69 items vs Baseline)
Historical measurements on Windows 11 Pro ARM64 (`26300.9457`, 6 vCPU, 6 GB RAM, offline, two cold boots per arm). The original script selected the maximum of three samples per boot for RAM, processes, threads, handles and services, then averaged the two boots. It did not verify warmup completion. These figures predate the corrected benchmark and subsequent `lean` profile expansions (70 items in `v0.8.0`; 75 items currently).

| Metric | Baseline | Jettison `lean` (`v0.6.0`) | Delta |
|---|---:|---:|---:|
| **Background Processes** | `111` | `88` | **-23 (-20.7%)** |
| **OS Threads** | `1,742` | `1,311` | **-431 (-24.7%)** |
| **OS Handles** | `41,027.5` | `31,975.5` | **-9,052 (-22.1%)** |
| **Running Services** | `76` | `66` | **-10 (-13.2%)** |
| **Physical RAM in use** | `2,744.06 MB` | `3,273.75 MB` | **+529.69 MB** |
| **Committed memory** | `1,966.41 MB` | `2,903.70 MB` | **+937.29 MB** |
| **Idle CPU (10s avg)** | `1.18%` | `0.22%` | **-0.96% (-81.4%)** |
| **Top-10 Process Working Set** | `2,752 MB` | `2,052 MB` | **-700 MB** (`msedgewebview2` **-339 MB → 0**, `svchost` **-250 MB**, `OneDrive` **-124 MB → 0**) |
| **Disk Used (`C:`)** | `20,988.8 MB` | `20,713.1 MB` | **-275.7 MB** |
| **Appx Packages (User / Prov)** | `104 / 46` | `83 / 27` | **-21 User / -19 Prov (-41.3%)** |
| **Secure Boot / TPM 2.0** | `True / True` | `True / True` | **100% Intact** |

> **Memory usage.** The ten largest process groups can share pages. Their working sets cannot establish a system-wide RAM saving. On this build, disabling `SysMain` and rebooting changed `Get-MMAgent`'s `MemoryCompression` from true to false. The profile benchmark did not isolate how much this contributed to the memory increase.

---

## Building from Source

Requires the **.NET 10+ SDK** (`net10.0-windows`, WPF desktop workload).

```powershell
# Run unit tests, build both win-arm64 and win-x64 single-file trimmed binaries,
# run CLI smoke tests, and generate dist\SHA256SUMS.txt + dist\release-v0.8.0\ archives:
.\build-app.ps1 -Rid all -PackageRelease

# Or run fast unit tests only:
dotnet test .\Jettison.sln -c Release
```

Output binaries:
- `dist\win-arm64\Jettison.exe`
- `dist\win-x64\Jettison.exe`
- `dist\SHA256SUMS.txt`
- `dist\release-v0.8.0\Jettison-v0.8.0-{win-arm64,win-x64}.zip`
- `dist\release-v0.8.0\SHA256SUMS.txt`

---

## License & Third-Party Notices

- Jettison is licensed under the **MIT License** (see [LICENSE](LICENSE)).
- Jettison develops its own Windows configuration and rollback logic. See [references and third-party notices](debloat/THIRD-PARTY-NOTICES.md) for comparison sources and the bundled Start layout.
