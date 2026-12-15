# Independent review of Jettison at 8f96a3a

GPT-6.3 Astra reviewed the source in a separate session without access to the earlier conversation or review. The coordinating reviewer checked the findings against the code. These are static findings and proposed regression cases. No system changes or VM tests were performed for this review. Locations refer to the reviewed revision under `src/`.

## Follow-up on the working tree

The review below describes the original revision. The follow-up used a Release build and a disposable, offline Windows 11 Pro ARM64 guest (26300.9457). All 535 tests passed on the host and again inside the guest. The guest used a private test runtime under C:\Tools. The published app ran as a self-contained executable. The x64 build received host smoke tests only.

| Finding | Correction | Evidence |
| --- | --- | --- |
| 1 | Check the snapshot SID before any user-scoped recovery. Legacy reports require a matching, resolvable name. | The guest rejected forced rollback by SYSTEM of a tester change. The owner restored it. Unit tests cover missing and incorrect ownership. |
| 2 | Check session, process name and token owner before stopping a process. Only consider the caller's Explorer for restart. | Real process token check plus simulated multiple sessions and access denial. No second interactive desktop was used. |
| 3 | Keep the confirmed per-package scopes. Retry only removals already attempted. | Injected Appx inventories in RecoveryBoundaryTests cover late installation, provisioning and a legitimate retry. |
| 4 | Refuse writes when policy provider ownership is unreadable, including forced restores. | ManagedPolicyTests use access-denied registry fixtures in a temporary tree. The guest was outside MDM. |
| 5 | Check CLI output destinations before dispatch. Validate saved Apply reports when reading history. | Targeting a guest snapshot with dry-run output failed with identical SHA-256 before and after. OutputSafetyTests also cover junctions and hard links. |
| 6 | Compare each Start layout and policy target with the original and applied states. Preserve unrelated changes. | StartPinsRecoveryTests interrupt apply and restore between writes using temporary files and simulated policy state, then repeat recovery. |
| 7 | Check each required inventory source and its response. Report unknown provisioning without elevation. | InventorySafetyTests inject missing, malformed and failed queries. RollbackSafetyTests cover missing and unverified provisioning data. |
| 8 | Save PcaSvc running state before stopping it. Check it separately when retrying rollback. | In the guest, restoring the startup mode alone left PcaSvc stopped. Rollback started it. PcaRecoveryTests inject transient start failures. |
| 9 | Order valid snapshots by their recorded timestamps and break ties by run ID. | The guest created two runs, retried the older one and selected the newer one for implicit rollback preview. |

Use `tests/Invoke-ExeVmTest.ps1 -Profile recommended -CheckRecovery` after a Release build on the ARM64 testbench. The test bundle stays in the ignored test output directory.

### Integration checks

An initial combined guest run passed all recovery probes, then found 47/48 recommended items compliant after reboot. The snapshot recorded PcaPatchDbTask as Disabled and the subsequent scan reported Ready. We cannot attribute the transition to a specific process. The recovery probes explicitly start and stop PcaSvc, so they now run separately from clean profile verification.

On a fresh overlay with only Jettison.exe, `recommended` passed 18/18 integration checks. The first post-reboot scan matched 48/48, including PcaPatchDbTask. Reapplying preserved the snapshot. Two deliberate registry edits caused exit 2 and two conflicts. Forced recovery and separate SYSTEM task recovery returned all 93 registry operations and 31 task operations to baseline. The baseline counts do not include reinstalling removed Appx packages.

On a separate clean overlay, `all --include-system` passed 15/15 checks. Jettison applied 147 items and found 3 already compliant. All 150 remained compliant on the first scan after reboot. The startup trace contained 152 process creation events, including Explorer and no OneDrive, Xbox, SearchHost or SearchIndexer launches. XblGameSaveTask was disabled. Secure Boot and TPM checks passed in both clean runs. This test covered the catalog, excluding the separate Edge browser uninstaller.

## High priority

1. **Rollback can affect a different user's profile.** `Jettison.Core/DebloatEngine.cs:13,67,1169–1199,1276,1419–1422` and `RegistryEngine.cs:17`. Runs are shared in ProgramData. A snapshot records a name, but rollback does not enforce the original SID. If A created a value that B already had, B can roll back A's snapshot and delete B's value without a conflict. Record the owning SID and check it before modifying any user-scoped state. Test with two local accounts that have identical live values and different original states. Treat old snapshots with unknown ownership explicitly.

2. **Process shutdown crosses session boundaries.** `Jettison.Core/DebloatEngine.cs:2088–2097` and `AppxEngine.cs:109–126`. Elevated cleanup can terminate Explorer, Teams, Outlook or Widgets in other accessible sessions. A surviving Explorer elsewhere can also suppress restart in the caller's session. Restrict shutdown and restart checks to the initiating session. Test with two interactive sessions, including a process the caller cannot stop. See the session filter in `StartMenuPinsEngine.cs:357`.

3. **An Appx removal can exceed the displayed plan.** `Jettison.App/MainViewModel.cs:1094,1114–1126` and `Jettison.Core/DebloatEngine.cs:1050–1088`. The UI retains selected IDs, including no-op rows. Final verification considers packages that were absent when apply started. If a package appears during the batch, the retry can remove it, even in a scope that required no action originally. Retain confirmed removal scopes and restrict retries to attempted removals. Test a newly installed package, newly added provisioning and a genuine update of an attempted removal separately.

4. **Unreadable policy ownership is treated as unmanaged.** `Jettison.Core/RegistryEngine.cs:87–109` and `DebloatEngine.cs:548,608,1306–1309`. Access denied while enumerating policy providers returns the same result as no provider. Where the target value is writable, apply or rollback can change a managed setting. Distinguish unknown ownership and skip writes, including forced rollback. Test a readable and writable target with a denied provider lookup.

5. **An export can overwrite a recovery snapshot.** `Jettison.Core/CliCommandParser.cs:735,837,871,921–931`. A JSON output path pointing at a saved snapshot replaces it directly, including on dry-run. A retry can replace the original operations with a read-only result. Reject collisions with journal files before dispatch and validate the document type when loading a snapshot. Test with a temporary state directory and verify the original bytes remain unchanged.

## Recovery and reporting

6. **Partial Start layout changes can block safe recovery.** `Jettison.Core/StartMenuPinsEngine.cs:175–197,234–244`. Interrupt after file replacement and before the marker write. Even with valid backups the normal rollback can report an external edit. A second rollback after successful restoration can do the same. Compare each layout, policy and marker against both original and applied state. Skip originals and flag only unexpected states. Inject interruptions between each pair of writes and repeat rollback.

7. **A failed inventory can look like an absent target.** `Jettison.Core/AppxEngine.cs:19–58`, `ScheduledTaskEngine.cs:13–25`, `DebloatEngine.cs:1516–1524`. Suppressed enumeration errors can produce an empty package or task list. Verification may report successful removal or skip restoration. Report unknown state per query and test failure of each inventory source separately during scan, verification and rollback.

8. **Retrying a failed PcaSvc restart can report success while the service is stopped.** `Jettison.Core/DebloatEngine.cs:604–620,1330–1373,1414–1429`. The first rollback can restore the startup type and fail to start the service. On retry the registry comparison alone can return AlreadyRestored. Record service state before stopping it and check it independently of the startup type. Test a transient start failure and interruption after the stop but before the next checkpoint.

## Additional checks by the coordinating reviewer

9. **Implicit rollback can choose an older run.** `Jettison.Core/DebloatEngine.cs:448–464,2043,2071–2078` and `ApplyJournal.cs:61,322–328`. The latest run is selected using directory modification time. Opening an old run creates and deletes a lock file, which can change that ordering. Create A then B, retry A without changes and verify which run a dry-run without an ID chooses. Sort by a persisted creation time with a deterministic tie-breaker.
