# Jettison code review, 2026-12-15

Review of d75bb89. File and line references below identify the original findings in that revision. The implementation and validation notes describe the subsequent changes.

## Follow-up

- The GUI freezes the confirmed selection and discards obsolete previews. Core rejects empty filters. The CLI enforces one action and requires an explicit scope for apply.
- A per-run journal serializes writers and atomically replaces the snapshot at each checkpoint. Recovery compares pending operations with live state. Original snapshots remain available after read-only retries.
- Rollback rechecks policy ownership and separates errors, conflicts, user installation and machine provisioning. Removed the original PowerShell engine and its test runner. Historical Waves 4–7 runners now check their release before starting a VM.
- The Release suite covers CLI dispatch through fake backends, exclusive journal access, interruption after a registry mutation, run ID reuse, managed policies and partial Appx restoration. The interrupted-run test injects an exception. It does not simulate power loss. The GUI race fixes were reviewed in code without automated rapid-click testing.

## Validation on Windows 11 Pro ARM64 26300.9457

| Check | Result |
| --- | --- |
| Release unit tests | 428 passed, 0 skipped |
| Clean offline VM, recommended | 18 checks passed. All 48 items persisted. Reapplying preserved the snapshot. Two external edits produced exit 2. After forced rollback all 93 registry and 31 task operations matched baseline. Appx reinstallation remained manual. |
| Separate clean offline VM, all with --include-system | 15 checks passed. All 150 items persisted after reboot. Secure Boot and TPM checks passed. |
| Startup trace | 176 process starts, 50 distinct images, Explorer present. No OneDrive, Xbox, SearchHost or SearchIndexer launches. XblGameSaveTask was disabled. |

The all-profile run planned 148 changes and performed 147. Two controls shared DisableConsumerAccountStateContent. PublishUserActivities also appeared in two controls. The subsequent plan correction credits identical writes to the first eligible item and keeps each individual control usable. Recounting the saved plan with duplicate writes removed reproduced the exact 147 changed IDs. The final plan correction was unit-tested in both selection orders after the VM runs. The VM profiles do not remove the Edge browser, which has a separate workflow.

## Prevent unintended changes first

1. **Apply the exact selection shown in the plan.** MainWindow.xaml:343 leaves individual checkboxes enabled during planning. MainViewModel.cs:837–865 reads the selection twice across an await and a dialog. CatalogLoader.cs:38–80 treats an empty list like an omitted filter. With elevation, plan a pending change, deselect it while planning, then confirm. The second selection can resolve to all 150 items, including protected tasks because MainViewModel.cs:396 enables them. Capture IDs once, pass them through confirmation, reject explicit empty input in the engine and invalidate the plan on any selection change. Test with a delayed fake planner.
2. **Fail closed on CLI options.** CliRunner.cs:60–96, 287, 323 accepts --dry-run for apply but only passes it to rollback. Bare --apply resolves the whole catalog subject to eligibility. Multiple actions silently replace one another. Reject incompatible options and ambiguous actions before dispatch, require explicit scope for apply and retain --profile all as the deliberate full selection. Test dispatch with a fake engine.
3. **Make snapshot creation durable.** DebloatEngine.cs:432–436, 529, 1011–1037 performs writes before persisting snapshot.json. An Appx verification exception can strand earlier registry edits. Reusing an existing run ID with different items changes the machine while retaining only the first snapshot. Reserve a unique run, persist before-state before each mutation, record completion atomically and surface incomplete runs. Preserve the existing idempotent retry test in RegistryAndEngineTests.cs:128. Add fault injection after the first mutation and a retry with a different selection.
4. **Bind rollback previews to their run.** MainViewModel.cs:584–613, 889–934 and MainWindow.xaml:550, 641–644 allow overlapping previews. Select A then B, finish B then A. Rows can mix, while rollback acts on B. Clear stale preview state immediately, discard late results and require a matching completed preview before enabling rollback. Test errors and double clicks too.
5. **Recheck managed policy ownership.** DebloatEngine.cs:479 and 1850 check for MDM ownership. Rollback at 1131–1195 compares values alone. A policy acquired by a provider since apply can still match the applied value. Preserve managed entries and report the change in ownership even on forced rollback. Exercise the existing provider test fixture with matching values.

## Report actual outcomes

- DebloatEngine.cs:1538–1577 counts folder and shortcut exceptions as conflicts. CliRunner.cs:345 returns 2 and MainWindow.xaml.cs:369–397 suggests forcing rollback even for I/O failures. Track failures separately, return 1 for failures and reserve 2 for conflicts. Test mixed results.
- DebloatEngine.cs:1608 reports Appx as Reinstalled from current-user presence alone. When provisioning was removed, report outstanding provisioning separately even if the current user reinstalls the app. Verify both states independently.
- CatalogLoader.cs:68–78 resolves explicit IDs against the full catalog and keeps duplicates. CliRunner.cs:78–106 appends preset IDs to explicit ones. A repeated Appx ID can throw during dictionary construction in DebloatEngine.cs:970 after removals. Deduplicate case-insensitively in stable order and specify how filters combine. Rollback already intersects filters.
- debloat/profiles.json:118 describes recommended as reversible. Of its 48 items, 39 have snapshot rollback and nine require reinstallation. Show that distinction before selection. README.md:137 also says all UI items although the profile selects 12 by ID.

## Maintenance candidates

- Retire the original debloat/WinDebloat.ps1 and tests/Invoke-DebloatVmTest.ps1 together after checking external callers. The prototype handles only registry and Appx. Its default recommended scan includes scheduled tasks and hits the unsupported branch at line 330. The shipping executable and CI use the C# implementation.
- Preserve historical VM evidence. Mark Waves 4–7 as version-specific or migrate their scenarios to stable IDs. Invoke-Wave6VmTest.ps1:157 and Invoke-Wave7VmTest.ps1:166 expect 9 and 12 hardening entries respectively. The current profile has 15. Keep historical benchmark results labeled by release.
- No C# or XAML consumers found for Localization.cs:15,143–144 (LanguageCode, RunProfilePrefix, RunChangedPrefix) or MainViewModel.cs:148 (SourceText). Remove after a binding check. Retain underlying source metadata and license notices.
- README.md:245 names a 0.7.0 archive while the project version is 0.8.0. Remove stale 0.2.0 fallbacks in build-app.ps1:25 and CliRunner.cs:55. Replace the 46-item minimum in build-app.ps1:102 with a comparison to the expected profile. The CI checksum verification step only prints manifests. Recompute and compare every hash and test tamper detection.

## Regression coverage

The test project references Core alone. Add a testable CLI parser and selection/preview coordinator, with fake mutations for failure cases. Recheck apply, reboot, safe rollback and conflict handling in disposable VMs before release. Keep the existing Edge recovery journal, OneDrive version-specific file inventory and third-party notices until their separate runtime and licensing requirements change.
