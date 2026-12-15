# Independent review of Jettison at 118be3e

GPT-6.3 Astra reviewed the project in a separate session without prior conversation history. The coordinating reviewer checked the ten findings against the source. The numbered findings below describe revision 118be3e. Paths are relative to the repository root.

## Follow-up

All ten findings were addressed in the working tree. Repeated independent reviews identified additional cases involving OneDrive cleanup, folder identity, unavailable inventories, force eligibility and plan totals. The last review found no remaining defect in the ten scenarios. This result is limited to the configurations and cases tested.

| Finding | Change and verification |
| --- | --- |
| 1 | Bind execution to the preview. Skip unapproved rows, verify concrete targets and guard writes at the recovery checkpoint. Tests cover a new capability, an uninstalled OneDrive client, partial inventory, cleanup scope changes, a new log and a replaced folder. |
| 2, 4 | Refuse unknown task state, preserve missing targets as conflicts and distinguish conflicts that cannot be forced. Synthetic task and feature tests cover preview, normal recovery and forced recovery. |
| 3 | Check audit, preset and screenshot paths before writing. Tests verify preset snapshot bytes and the common path validator, including hard links and junctions. |
| 5, 6 | Interrupted residue cleanup preserves uncertainty without offering installation. Both WinGet paths share bounded process and stream waits. Tests use temporary OneDrive fixtures and harmless children with long output, blocked execution and open inherited pipes. |
| 7 | Display unverified provisioning as unknown. Reject unprivileged DISM recovery previews. Tests cover CLI output and unavailable inventory. |
| 8, 9 | Check startup permissions for every match before writing. Match rollback presets against snapshot IDs. Tests use duplicate startup names, retired IDs and empty intersections. |
| 10 | Separate recovery method from risk and count irreversible cleanup independently. Rendered English and Russian risk cards, plus full and cleanup-only WPF plans at default and minimum sizes. The Russian full plan originally left about 5 logical pixels for its list. Scrolling the warnings with the list and shortening the footer provided 334 at the new default size. |

The host and disposable offline ARM64 guest each passed all 582 tests on the final build. The guest passed all 14 checks in `-CheckRecovery` with a private runtime. Repeating finding 4 on the published executable produced two conflicts, two explanations and exit 2. MDM and WinGet failure scenarios used isolated fixtures. Live MDM enrollment and Store or WinGet reinstallation were outside this run.

One intermediate run received empty output from the tester session during PcaSvc preparation. The harness now prepares and observes that service through the guest agent while Jettison runs as tester. The repeat verified startup mode 2 and Stopped before rollback, then Running afterward.

### Additional scheduled task failure in the integration run

In a clean offline ARM64 guest, `RetailDemo\CleanupOfflineContent` was initially Ready. Windows later returned 0x80070002 during Disable-ScheduledTask. The ordinary task batch threw out of Apply after earlier writes. The cause of the Windows lookup error remains unconfirmed.

Jettison now saves PendingVerification before the write. A failed batch retains the original states, reports a failed item and allows the remaining items to run. Only a lookup error with this specific code allows one retry of the individual operation after a fresh check of path, name and state. Tests simulate a transient error, an unknown state, a missing task and two partial rollback cases.

On the rebuilt executable the clean `recommended` guest passed 18 checks. All 48 items were compliant after restart. Reapplying preserved the snapshot. Two external edits produced two conflicts and exit 2. After forced recovery all 93 registry and 31 task operations matched baseline. Removed applications still required reinstallation.

The separate offline `all` run passed 15 checks. All 150 items remained compliant after restart. The guest recorded 150 process starts including Explorer and zero OneDrive, Xbox, SearchHost or SearchIndexer starts. XblGameSaveTask stayed disabled. Secure Boot and TPM checks passed. This run excludes the separate Edge browser uninstaller.

Both trimmed packages passed build, smoke and release hash checks. Full guest tests ran on Windows 11 Pro ARM64 26300.9457. There was no native x64 guest run.

## High priority

1. **A confirmed plan can expand beyond Appx.** `src/Jettison.App/MainViewModel.cs:1094,1114–1127` retains every selected ID. `src/Jettison.Core/DebloatEngine.cs:482–495,788–831,905–911` restricts only Appx operations to the confirmed scopes. In a mixed plan, OneDrive can be absent at preview, then installed before confirmation. A fresh scan in `OneDriveEngine.cs:309,417–421` can trigger uninstall even though the preview said NoOp. Newly installed capabilities can likewise be removed. Compare typed actions and targets before mutation and require a fresh plan for expansion. Test both NoOp and cleanup-only changing to uninstall, and a newly present capability. Assert zero unapproved calls.

2. **Unknown task state can turn into an enable request.** `src/Jettison.Core/ScheduledTaskEngine.cs:309–338` accepts Unknown but never treats it as compliant. `DebloatEngine.cs:669–700,1599` can disable the task and later translate any original state other than Disabled into enable. Refuse to change a task whose original state is unknown. For old snapshots, report the uncertainty even with force. Test that neither path calls the task writer.

## Medium priority

3. **WPF exports can destroy recovery data.** `src/Jettison.App/MainViewModel.cs:820–849,1010–1020` and `src/Jettison.Core/DebloatEngine.cs:2167–2186` write reports and presets outside the CLI path check. A user accepting the file dialog overwrite prompt for snapshot.json loses that run. Share output validation across both entry points before directory creation or writes. Test the snapshot, a hard link and Start backups. Compare original bytes.

4. **Missing rollback targets produce a successful result.** `src/Jettison.Core/DebloatEngine.cs:1553–1562,1720–1729` reports SkippedUnchanged for a previously changed task or optional feature which has since disappeared. Report a conflict with exit 2, including an explicit explanation when force cannot recreate a target. Keep the specific legacy player reinstall guidance.

   Reproduced in a disposable offline Windows 11 ARM64 VM. A synthetic Apply snapshot contained a task and an optional feature with nonexistent names, both Changed and ExistedBefore, originally Ready and Enabled respectively, both recorded as Disabled. Running `--rollback --run-id missing --state-dir C:\Tools\state --dry-run` with JSON output returned exit 0, zero conflicts, zero failures and SkippedUnchanged for both entries. No real task or feature was removed.

5. **Interrupted residue cleanup can suggest installing OneDrive.** `src/Jettison.Core/OneDriveEngine.cs:378,557–612` saves PendingVerification with Before.Installed false before cleanup. An interruption can leave the deletion counters unset and route rollback into ReinstallRequired. Test this checkpoint with the client absent. Report unknown cleanup progress without offering WinGet.

6. **WinGet can block the UI operation indefinitely.** `src/Jettison.Core/AppxEngine.cs:779–794` reads redirected output streams sequentially before waiting for exit. A full error pipe can prevent either side from finishing. Drain both streams concurrently and enforce the timeout while the child is running. Test a large error stream and a child that never exits.

7. **Unverified provisioning is shown as absent.** `src/Jettison.Core/CliCommandParser.cs:1610` and `src/Jettison.App/MainViewModel.cs:234` display the Boolean even when ProvisioningUnknown is true. Show unknown and explain how to check it. Test standard-user CLI output and WPF details against the plan.

8. **An unauthorised startup operation can partially succeed.** `src/Jettison.Core/CliCommandParser.cs:1457–1473` checks elevation inside the write loop. With identically named, enabled HKCU and HKLM entries, `StartupAppsEngine.cs:37–49` can return HKCU first. A standard user can change it before receiving an error for HKLM. Validate all matches before writing. Assert zero writes with this pair.

9. **Preset rollback can drop historical items.** `src/Jettison.Core/CliCommandParser.cs:1485–1496` filters preset IDs against the current catalog before rollback. A preset containing only a retired ID fails, while a mixed preset can skip that item with a warning. `DebloatEngine.cs:1191–1204` permits an empty filtered selection. Resolve rollback filters against the saved run. Test dev.show-hidden-files alone, mixed with a current item, and an empty intersection.

10. **Risk badges overpromise reversibility.** `src/Jettison.App/MainWindow.xaml:361–365`, `MainViewModel.cs:54` and `Localization.cs:95` label medium-impact items fully reversible. OneDrive setup log cleanup is irreversible according to `debloat/catalog.json:4431–4432`. High-risk OpenSSH removal lacks this caution badge. Show risk independently from recovery requirements. Check both cards in English and Russian.
