# Independent review of Jettison at 6b048e2

GPT-6.3 Astra reviewed the repository without the preceding conversation. The coordinating reviewer checked the findings against commit `6b048e2f5ac2ae71276e5aaaef6f267f85f3bc2d`. The numbered findings below describe that commit. Their line numbers and proposed tests refer to the original code.

## Follow-up

All twelve findings have fixes in the working tree. A fresh GPT-6.3 Astra review and follow-up static checks found no remaining confirmed defects in these twelve areas. The coordinating reviewer ran the checks separately.

| Findings | Changes |
| --- | --- |
| 1, 4, 5, 12 | Validate rollback targets and supported historical records before writing. Report blocked shortcut groups accurately, detect removed feature payloads and require joint rollback for a changed value shared by several items in one run. |
| 2 | Flag both relevant Recall policies in the CLI and the English and Russian desktop plans. Automatic selection skips this high-risk item. Explicit profile selection still includes it in `recommended` and `all`. |
| 3, 6, 11 | Load recovery history independently, check the specific installed package or OneDrive client after WinGet, and transfer selection IDs across elevation for a new scan and confirmation. |
| 7, 10 | Preserve absent and disabled services. Disable the legacy player feature before removing its capability regardless of selection order. A separate clean-guest probe showed the feature disappeared immediately after capability removal. |
| 8, 9 | Reject mismatched release tags before packaging. Inject test conflicts only on known targets changed by the current run. |

### Verification

- The offline ARM64 guest ran 610 Release tests with no skips or failures. The runner was staged privately in the disposable guest.
- Guest recovery checks rejected a mismatched feature even with force, flagged a missing task, protected the snapshot and its owner, and restarted a previously stopped service on retry. The combined run then failed to retrieve the player report. An isolated capability-first rerun passed all 8 checks and confirmed both player states by rescanning.
- Windows 11 Pro ARM64 26300.9457 passed 19/19 full-profile checks. The plan reported 95 snapshot rollbacks, 51 reinstalls and one irreversible data effect. Apply changed 147 items with 3 already compliant and no failures. Both plan and apply warned about Recall. The full profile exercised feature-first player removal.
- After reboot all 150 items were compliant, Secure Boot and TPM remained active, and the 154 process creation events included Explorer and zero matching OneDrive or Xbox launches. Forced partial rollback previews for each owner of `DisableConsumerAccountStateContent` returned conflict code 2.
- Filtered replay of a previous guest report generated one registry conflict for `ui-safe`, zero for `apps-safe` and two for `recommended`. This check recorded the proposed commands without executing them.
- Release packaging and CLI smoke checks passed for ARM64 and x64 with the matching tag. A simulated `v999.123.987` tag failed before the build.
- Inspected English and Russian desktop renders. A desktop harness simulated inventory failure with valid history and cancelled elevation. Interactive elevation using another account, live Store reinstalls and an x64 guest were outside this run.

## High priority

1. **Validate snapshot operations before rollback.** `src/Jettison.Core/DebloatEngine.cs:2178–2211` checks the snapshot envelope, run identity and user ownership. It does not establish that every stored operation belongs to its item. For example, `StartMenuPinsEngine.cs:269–305,375–409` checks backup content but uses saved destination paths for file operations. A damaged snapshot or a changed profile path can direct restoration to an unrelated location, particularly with force. Resolve the current destinations independently, check backup locations and all selected operations before the first write, and retain explicit compatibility rules for historical IDs. Test a valid first item followed by an inconsistent second one. Verify that neither item writes, including with force.

2. **Recall policy can delete data without a warning in the plan.** The recommended privacy item in `debloat/catalog.json:640–652,681–705` is low risk and describes registry rollback. It sets AllowRecallEnablement to 0. [Microsoft's policy documentation](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-windowsai#allowrecallenablement) describes removal of existing Recall snapshots on supported systems. README.md:205 already notes this limitation. Restoring registry values cannot recover those snapshots. Warn before applying in both UI languages and in the CLI, distinguish the irreversible effect in plan totals and reconsider automatic selection. Test `recommended` on a supported build with a pending policy without deleting real user data.

## Medium priority

3. **A failed inventory prevents access to recovery history.** `src/Jettison.App/MainViewModel.cs:893–963,1165–1169` runs Scan, ListRuns and startup enumeration in one operation. A scan exception stops history loading even when a valid snapshot contains only unrelated registry changes. Load history independently and preserve its error state separately. Test opening the app and refreshing after interrupted apply with a failed inventory and a valid registry snapshot.

4. **A blocked shortcut batch can report successful restores.** `src/Jettison.Core/AccessibilityShortcutsEngine.cs:466–509` sets Restored or WillRestore before deciding whether the group can run. A missing second shortcut prevents all writes while the first operation still claims success. Set final statuses only after group validation and verification. Test two shortcuts with one missing, checking both the JSON and live attributes in preview, ordinary and forced rollback.

5. **Optional feature rollback overlooks removed payloads.** `src/Jettison.Core/OptionalFeatureEngine.cs:102–119` groups Disabled and DisabledWithPayloadRemoved for compliance. `DebloatEngine.cs:1768–1795` reuses this comparison during rollback. External payload removal after an Enabled to Disabled change can lead to an unplanned enable attempt requiring installation media. Use a dedicated rollback comparison. Test the changed payload via QueryFeatures, expecting a conflict before DISM writes.

6. **WinGet success does not confirm package recovery.** `src/Jettison.App/MainViewModel.cs:1314–1325` and `MainWindow.xaml.cs:523–530` announce reinstallation based on the process exit code. The subsequent scan does not affect that verdict. Xbox TCUI and Xbox Speech use the same Store product in `debloat/catalog.json:2752–2800`. Test exit 0 with the specific package still absent. Verify the current user's package or OneDrive client before reporting success, and separately indicate unverified provisioning.

7. **The AI Fabric service can become startable again.** `debloat/catalog.json:1775–1801` describes an Automatic to Manual transition. `DebloatEngine.cs:642–681` and `RegistryEngine.cs:368–369` can set Start to 3 even if previously disabled (4) or the key is absent. Both `lean` and `all` include this item. Skip missing services and preserve disabled ones. Test absent, automatic, manual and disabled states.

## Release and test checks

8. **A release tag can disagree with its packages.** `.github/workflows/ci.yml:53–61` publishes on a v-prefixed tag. `build-app.ps1:24–27,124–127,176` checks executable and package versions against the project, without comparing the tag. Fail before publishing if the tag differs from the intended release version. Test matching and mismatched tags.

9. **The VM conflict test assumes two specific registry targets.** `tests/Invoke-ExeVmTest.ps1:671–675` changes SearchboxTaskbarMode and MaxTelemetryAllowed unconditionally. Only the first belongs to ui-safe. Neither belongs to apps-safe. Select changed targets from the saved run or run this test separately. Verify each profile without editing unrelated settings.

## Needs VM confirmation

10. **Legacy Media Player removal may depend on selection order.** `src/Jettison.Core/CatalogLoader.cs:91–113` preserves explicit item order. `DebloatEngine.cs:504,791–831,884–890` uses an initial inventory for both DISM changes. Removing the capability first may leave a stale feature operation. Existing all-profile reports show WindowsMediaPlayer enabled before apply and absent after reboot. They do not establish when the feature disappeared. Test both permutations in clean guests and check the intermediate state before deciding whether to reorder or rescan.

## Additional observations by the coordinating reviewer

11. **Elevation discards the selection.** `src/Jettison.App/MainWindow.xaml.cs:348–367` offers elevation for selected items. `MainViewModel.cs:1330–1336` starts a fresh process without selection state and closes the original. Lines 912–922 select eligible pending recommended items on first scan. A custom selection or the all profile is lost. Transfer only selected IDs, rescan under the elevated identity and request confirmation of a fresh plan. Check cancellation and a different administrator account. No changes are applied automatically.

12. **Partial rollback has ambiguous ownership of two shared settings.** `debloat/catalog.json:438,1967` share PublishUserActivities. Lines 559 and 1075 share DisableConsumerAccountStateContent. The existing `loop-all01/02-apply.json` guest report records each first writer as Applied and each second as AlreadyCompliant. Filtering by the first item can undo a setting still used by another item. Filtering by the second skips the unchanged operation in `src/Jettison.Core/DebloatEngine.cs:1251–1267,1354–1358`. Define whether partial rollback should preserve shared settings or warn about affected items. Test both orders and full rollback. This is an ambiguity in user expectations, not evidence of a failed full rollback.
