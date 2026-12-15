# Edge browser removal and recovery

This experiment targets a clean installation. Browser recovery means installing a Microsoft-signed browser again. It does not restore a profile, default application selection or a specific old build. The browser is separate from WebView2. No Jettison profile removes either package.

## Interactive assistant

Open the sidebar entry or run `Jettison.exe --edge`. Confirm removal of **Microsoft Edge** in Installed apps. Keep WebView2 and Edge Update. Prepare the matching signed Microsoft MSI first or use `winget install --id Microsoft.Edge -e` with network access to reinstall.

If the device region already appears in the Edge rule and uninstall is available, the assistant opens Settings directly. Otherwise, on native Windows 11 ARM64 and x64 it checks the local device region, the structure of the Edge rule, matching browser and registration versions, NoRemove=1, WebView2 and management restrictions. The check does not require a particular Windows revision, browser release or country. Unknown or conflicting states leave only the Settings path available. The experimental change requires administrator rights and explicit consent. Microsoft does not support it, and the browser installer may still refuse. It moves the original file aside without changing its owner or access rules, places a checked copy with the device region added only to the Edge rule, and clears the browser NoRemove flag. Other configurations can open Settings without any policy change.

**Keep Jettison open until removal finishes.** It restores the original file on detection of removal, cancellation, normal close or a ten-minute timeout. If the same browser remains registered, it restores the missing NoRemove flag. The recovery journal records the browser version and both file hashes for this operation. There is no background recovery task. After a crash, reopen the GUI as administrator and choose Restore Windows policy, or run `Jettison.exe --edge-recover`. A conflict can require manual review (exit 2). Restoring the policy does not reinstall Edge.

### Assistant verification in the offline US VM

On ARM64 26300.9457 with Edge 152.0.4191.66 we verified three paths. Closing the assistant restored NoRemove=1. After forced termination, launching the main GUI offered recovery and the restore button returned NoRemove=1. Finally, confirming uninstall in Windows Settings removed the browser executable and its registration. WebView2 152.0.4191.66 and Edge Update 1.3.265.7 remained installed, with updater tasks Running and Ready. In all three paths, the original SHA-256, owner, group, DACL and WinSxS hard link matched the baseline. No temporary policy files remained.

## Baseline in the US guest

On Windows 11 Pro ARM64 26300.9457 with device region 244, Edge Stable and WebView2 both started at 152.0.4191.66. The browser uninstall entry had `NoRemove=1`. The bundled browser setup returned 93 and logged that the product was sticky. The browser remained installed. Changing just the user location to Germany and a separate temporary AllowUninstall experiment failed with the same code. Windows denied writes to DeviceRegion. No ownership or permission changes were made.

The [official Edge for Business installer](https://www.microsoft.com/edge/business/download) for Windows ARM64 Stable upgraded the browser to 159.0.4402.55 (MSI exit 0). Uninstalling that MSI returned 1603 with the underlying browser installer reporting 93. This upgrade is not evidence of recovery after removal. The [Microsoft Edge Update policy reference](https://learn.microsoft.com/deployedge/microsoft-edge-update-policies#uninstall) describes the regional restrictions and management requirements. We do not recommend changing region, editing Windows policy files or deleting the application directory.

## How the regional check behaves

On a fresh US offline overlay (Edge 152.0.4191.66), removing only the browser's NoRemove flag enabled the Uninstall menu in Settings. After UAC confirmation, setup.exe logged the sticky-product decision in `shell_util.cc` and exited with 93. The browser remained installed. We restored NoRemove. This distinguishes the UI restriction from the installer's own decision.

* Microsoft-Windows-Kernel-Registry event 7 recorded five successful reads of `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion\DeviceRegion` in each of two direct setup runs (PIDs 748 and 460, with and without NoRemove). Neither run queried NoRemove. Both returned 93.
* Microsoft-Windows-Kernel-File event 12 showed both setup processes in a second pair (9848 and 532) opening `Windows\System32\IntegratedServicesRegionPolicySet.json`. Direct removal returned 93 both normally and with the Stable Uninstall policy set to 1 temporarily. This was a workgroup guest. It did not exercise [domain-managed automatic removal](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-update-policies#uninstall), which Microsoft limits to Active Directory domain members in the EEA.
* The file's “Edge is uninstallable” rule, `{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}`, defaults to disabled. On 26300.9457 the 36 listed codes were `AT BE BG CH CY CZ DE DK EE ES FI FR GF GP GR HR HU IE IS IT LI LT LU LV MT MQ NL NO PL PT RE RO SE SI SK YT`. File SHA-256 was `689CD45C25CD336102EFD6E5A2C864AA9E54BEA996D4E8EC0249302F525F6208`.

[Microsoft describes the initial setup region](https://blogs.windows.com/windows-insider/2023/11/16/previewing-changes-in-windows-to-comply-with-the-digital-markets-act-in-the-european-economic-area/) as the DMA region. The guest probe reports the installed rule, user location, device GeoID and domain status separately. It mapped 244 to US (absent), 68 to IE (listed), 94 to DE (listed) and an unknown GeoID to null. Only US and IE were tested as actual device regions. List membership alone does not guarantee successful removal. These traces establish file and registry access, not the exact internal algorithm. In particular 532 was a separate process-context rejection on the Irish guest, not proof of a specific parent-process check.

## US isolation experiment with a temporary rule

This is a lab result on a disposable offline VM, not a supported Microsoft configuration or a Jettison catalog item. DeviceRegion and the user GeoID stayed 244 (US). We used Edge Stable 152.0.4191.66 on Windows 11 Pro ARM64 26300.9457.

| Regional rule | Browser NoRemove | Observed outcome |
|---|---|---|
| Stock US | 1 | Direct setup refused with 93. |
| Stock US | Absent | Settings offered Uninstall. After UAC, setup still refused with 93. |
| US listed for Edge only | 1 | Direct setup refused with 532. Settings still greyed out Uninstall. |
| US listed for Edge only | Absent | Settings opened the browser confirmation after UAC and the Edge uninstaller removed the browser. |

The original file was catalog-signed, owned by TrustedInstaller and hard-linked from System32 into WinSxS. Editing it in place would change both views. The experiment temporarily changed ownership and access to move the original directory entry aside and used a separate file at the System32 path. Only the country list for the Edge uninstall rule differed. The probe's SHA-256 of all other parsed policies matched before and during the experiment. No browser binaries were deleted manually. The interactive assistant below uses a separate temporary copy.

We restored the original file before reboot. A first ACL restore added the auto-inherited flag even though the access entries matched. A separate owner restore corrected this. Verification compared the owner, group and DACL in SDDL form, the original file SHA-256, catalog signature and hard-link paths. This is why a registry-only undo would be insufficient. Changes to Windows servicing, other builds and long-term persistence remain untested.

After restoring the original rule and rebooting, the browser executable and registration were still absent. All original file checks above passed again. WebView2 152.0.4191.66 processes were running, Store launched, Windows Update Agent's offline search returned 2 (success), and the two updater tasks were Running and Ready. The pre-staged signed MSI then reinstalled Edge 159.0.4402.55 offline (exit 0). A responding browser window rendered a new tab. The US restriction returned with NoRemove=1, and WebView2 stayed at 152.0.4191.66. The later MSI test below used the same OS in a separate clean overlay.

## Testing the version-independent assistant

On the US ARM64 guest we upgraded the bundled browser with the signed MSI to 159.0.4402.55. The uninstall registration moved from the Microsoft Edge key to a product GUID. The assistant now checks both registry views and requires a unique match by display name, publisher and installed version. MSI registrations must also match Windows Installer metadata. The version is read at runtime and recorded with the exact registration for recovery.

After explicit consent, Windows Settings and the Microsoft Edge Setup UAC prompt completed the uninstall. There was no second browser prompt for this MSI. The executable and MSI entry disappeared. WebView2 152.0.4191.66 remained, Edge Update 1.3.327.23 retained both Ready tasks and both services, and the policy hash, owner, group, DACL and hard links matched the baseline. No temporary files remained.

On a second clean US overlay, the same build recognized the traditional Edge 152 registration. After forced termination with the temporary rule active, `--edge-recover` returned 0, restored NoRemove=1 and the original file hash, ACL and links, and cleared the journal.

The x64 executable detected the installed browser under ARM64 emulation and declined the temporary change as intended. Native x64 removal and other Windows builds remain unverified. Synthetic region tests exercise JSON selection and preservation, not installer behavior in every country.

## Clean installation with Ireland as the region

A second copy of Windows 11 Pro ARM64 26300.9457 was installed from the same ISO with en-US UI and en-IE system and user locales during Setup. Both the device and user GeoIDs were 68. The browser had no NoRemove flag. The WebView2 entry retained NoRemove=1. Rerunning OOBE on an existing US installation had left its device region at 244.

Running the registered browser setup command directly from an elevated guest PowerShell session returned 532, both with and without the force flag. The installer reported that the process could not uninstall Stable. **Settings → Apps → Installed apps → Microsoft Edge → Uninstall** succeeded after the UAC and browser confirmations. Select Microsoft Edge only. Windows warns that dependent apps and widgets can become unavailable.

We applied all five Edge controls and the five administrator-eligible task items. Two LocalSystem-only items were skipped. After reboot, neither Program Files root contained the browser executable, its uninstall registration was gone, and WebView2 152.0.4191.66 was still installed. Edge Update Core was running, UA was ready, edgeupdate retained automatic startup, and no periodic-check override was set. Store status was OK and WinStore.App launched. Windows Update Agent completed an offline search with result 2 (succeeded). This guest had no network adapter. No live downloads or Store transactions were tested on it.

### Recovery result

With the guest still offline, RestoreBrowser installed Edge Stable 159.0.4402.55 from the pre-staged MSI (exit 0). The signed browser executable and uninstall entry were present, and a new tab rendered in a responding browser window. WebView2 remained at 152.0.4191.66. Both shared update tasks were ready, edgeupdate was running with automatic startup, and Store registration remained OK. The test covers reinstallation from a newer release, not an exact rollback. The 131-item catalog without the shared update task passed 56/56 ARM64 unit tests. The full all profile and x64 runtime were not tested in this experiment.

## Residue after the full profile

On the [clean ARM64 all-profile run](component-audit.md#fresh-all-profile-run-with-the-pca-fix) we used Jettison's `--edge` assistant and Windows Settings to uninstall Edge Stable 152.0.4191.66. The US policy file hash matched its original value afterwards. Browser shortcuts on the public desktop, machine Start menu and current user's taskbar disappeared. The browser uninstall entry and MicrosoftEdgeElevationService were gone after reboot.

| Location | Before uninstall | After reboot | Decision |
|---|---:|---:|---|
| Program Files (x86) / Microsoft / Edge | 1,403 files | 3 files, 3,089,266 bytes | Keep the two pwahelper.exe paths and version manifest |
| LocalAppData / Microsoft / Edge / User Data | 83 files, 5,327,381 bytes | 181 files, 13,497,936 bytes | Tested deletion on the disposable, unused profile only |
| Microsoft.MicrosoftEdge.Stable | Registered | 5 files, 58,186 bytes in WindowsApps | Keep the web app host registration |
| EdgeWebView | 1,398 files | 1,398 files, 1,058,602,220 bytes | Keep runtime and shared updates |

All sizes are logical. `fsutil hardlink list` on WebView2's msedge.dll returned both the EdgeWebView and EdgeCore paths. Counting both trees would double-count shared data. The remaining Stable package contained manifest, signature, block map and two logos. Its manifest declared msedge_proxy.exe and a windows.hostRuntime extension using pwahelper.exe. Its presence alone does not prove an installed browser. We found no msedge.exe launch on the next boot.

On 2026-12-15 we checked all three remaining paths individually on the ARM64 demo after browser removal. Both the versioned pwahelper.exe and the version manifest had hard links in EdgeWebView and EdgeCore. Removing those two Edge paths would leave the underlying files allocated. The top-level Application/pwahelper.exe had a separate file ID, one link and the same SHA-256 as the versioned helper. Its 1,544,520 logical bytes are the only independent file content among these three paths. The Stable package still declared the PWA host. Leave that registration, the helper and all WebView2 paths intact.

Run [Measure-EdgeResidue.ps1](../tests/Measure-EdgeResidue.ps1) in the elevated guest before removal and again after reboot. Save the result locally with `ConvertTo-Json -Depth 10`. Compare with [Measure-EdgeVm.ps1](../tests/Measure-EdgeVm.ps1) for the browser binary, regional policy and updater state.

**Disposable guest only.** [Invoke-EdgeProfileVmCleanup.ps1](../tests/Invoke-EdgeProfileVmCleanup.ps1) previews the fixed tester profile after uninstall. Its explicit `-Apply` switch permanently deletes the entire test browser profile. This cannot be reversed by reinstalling Edge. The script rejects reparse points, active browser or setup processes and detected nonempty Web Applications folders. Use only on an isolated, unused tester account. The regular assistant never deletes user data.

### Cleanup trial and third boot

The preview found 181 files including two 4 MiB browser metrics files. The guest-only cleanup removed the unused tester profile. Separately we removed 22 verified OneDrive installer logs (914,295 bytes) from the tester's Microsoft/OneDrive/setup/logs directory. The 25-byte machine refcount.ini stayed in place. Both local trees contained zero files after another reboot. The total removed in these two trials was 14,412,231 logical bytes. This is separate from the earlier OneDrive payload cleanup. Neither trial is automatic in the shipped executable.

At 172 seconds the third inventory showed 85 processes, 65 running services including qemu-ga and 172 enabled tasks excluding the temporary test task. Compared with the previous boot, StorSvc, UsoSvc, WaaSMedicSvc and wscsvc were active. WaaSMedicSvc had already stopped by 251 seconds. Four MicrosoftEdgeUpdate.exe launches left one process at 6.64 MiB private memory. Keep the shared updater. No browser launch was recorded.

The final scan passed **131/131** without reapplication. WebView2 was still 152.0.4191.66, both update tasks were enabled, the policy file hash still matched the pre-uninstall hash, Store package status was OK, and PcaSvc and WSearch remained disabled and stopped. This was an offline registration and persistence check. It did not exercise online delivery of updates, installed web apps or x64.

## Reproducing the experiment

Use a disposable guest with a separate checkpoint. Use [Measure-EdgeVm.ps1](../tests/Measure-EdgeVm.ps1) before and after each operation. Obtain the matching Stable MSI for the guest architecture and its SHA-256 from the [Microsoft enterprise release feed](https://edgeupdates.microsoft.com/api/products?view=enterprise). Stage the MSI before removing the browser so reinstalling does not depend on having another browser or a working network. The ARM64 MSI used here was 285,007,872 bytes with SHA-256 `4597C9C10596B91470530592111C2310E8CC5C603FF4CCA857C8A1FA548D19AB`. A new release needs its own hash.

The [guest cycle script](../tests/Invoke-EdgeVmCycle.ps1) requires an elevated tester session in the QEMU lab. Run only on a clean guest where losing browser data is acceptable. Use `-Action OpenUninstallSettings` with `-MsiPath` and `-Sha256` to check the recovery file and open Settings. Complete the Windows confirmations and verify absence after reboot. Run `-Action RestoreBrowser` with the same MSI and hash. Check browser startup, WebView2, the shared updater, Store and Windows Update separately.

## Shared updates

Earlier Jettison profiles disabled both Edge Update scheduled tasks, changed the edgeupdate service to Manual and set [AutoUpdateCheckPeriodMinutes](https://learn.microsoft.com/deployedge/microsoft-edge-update-policies#autoupdatecheckperiodminutes) to zero. These settings can suppress maintenance of the shared updater. The new catalog leaves all three controls alone. It retains the legacy Edge telemetry ID for saved selections. Existing installations do not automatically regain updates. Roll back the earlier changes with the original snapshot before reapplying, reviewing other changes in that snapshot first.
