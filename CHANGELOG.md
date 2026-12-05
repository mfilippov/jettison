# Changelog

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
