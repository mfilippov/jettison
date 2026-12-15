using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Xunit;

namespace Jettison.Tests;

public sealed class RollbackSafetyTests : IDisposable
{
    private readonly string _regRoot;
    private readonly string _tempDir;
    private readonly string _stateDir;
    private readonly string _catalogPath;

    public RollbackSafetyTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _regRoot = $@"Software\JettisonUnitTests\RollbackSafety\{guid}";
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-rb-safety-{guid}");
        _stateDir = Path.Combine(_tempDir, "runs");
        _catalogPath = Path.Combine(_tempDir, "catalog.json");
        Directory.CreateDirectory(_tempDir);
        using var k = Registry.CurrentUser.CreateSubKey(_regRoot, writable: true);
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(_regRoot, throwOnMissingSubKey: false); } catch { }
        try
        {
            using var rbParent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests\RollbackSafety", writable: false);
            if (rbParent is not null && rbParent.SubKeyCount == 0 && rbParent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests\RollbackSafety", throwOnMissingSubKey: false);
        }
        catch { }
        try
        {
            using var rootParent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests", writable: false);
            if (rootParent is not null && rootParent.SubKeyCount == 0 && rootParent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests", throwOnMissingSubKey: false);
        }
        catch { }
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Rollback_MdmPolicyOwnershipAcquiredAfterApply_PreservesMatchingValuesEvenWithForce()
    {
        var pmRoot = $@"{_regRoot}\PolicyManager";
        var sid = "S-1-5-21-111-222-333-1001";
        var curSub = $@"{pmRoot}\current\{sid}\Connectivity";
        var providerGuid = "B5292708-1619-419B-9923-E5D9F3925E71";

        var json = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.mdm-policy-pair",
                  "title": "Simulated PolicyManager pair",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(curSub)}}, "valueName": "DisableCrossDeviceResume", "valueKind": "DWord", "desiredValue": 1 },
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(curSub)}}, "valueName": "DisableCrossDeviceResume_ProviderSet", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                }
              ]
            }
            """;
        File.WriteAllText(_catalogPath, json);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        string? LookupSimulatedMdm(string hive, string subKey, string valueName) =>
            RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, subKey, valueName, out var provider)
                ? provider
                : null;

        // 1. Apply before any MDM provider manages the policy
        var apply = engine.Apply(runId: "mdm-own-01");
        Assert.True(apply.AnyChanged);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet").ValueSerialized);

        // 2. User-scoped MDM provider acquires ownership AFTER Apply with exact matching values (1 / 1)
        var provUserSub = $@"{pmRoot}\providers\{providerGuid}\{sid}\Connectivity";
        RegistryEngine.WriteValue("HKCU", provUserSub, "DisableCrossDeviceResume", "DWord", "1");

        foreach (var (force, dryRun) in new[] { (false, true), (false, false), (true, true), (true, false) })
        {
            var rb = engine.Rollback(
                runId: "mdm-own-01",
                force: force,
                dryRun: dryRun,
                mdmProviderLookupOverride: LookupSimulatedMdm);

            Assert.Equal(2, rb.ConflictCount);
            var item = Assert.Single(rb.Items);
            Assert.False(item.CanForce);
            Assert.Equal("Conflict", item.Status);
            Assert.NotNull(item.Operations);
            Assert.Equal(2, item.Operations!.Count);
            Assert.All(item.Operations, op =>
            {
                Assert.Equal("Conflict", op.Status);
                Assert.False(op.ConflictOverridden);
                Assert.True(op.ActualExists);
                Assert.Equal("1", op.ActualValue);
                Assert.Contains(providerGuid, op.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains("--force", op.Message ?? "", StringComparison.OrdinalIgnoreCase);
            });

            // Managed values must remain intact
            Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume").ValueSerialized);
            Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet").ValueSerialized);
        }

        // 3. Default-scoped MDM provider with matching values is also preserved even on forced rollback
        Registry.CurrentUser.DeleteSubKeyTree($@"{pmRoot}\providers\{providerGuid}\{sid}", throwOnMissingSubKey: false);
        var provDefaultSub = $@"{pmRoot}\providers\{providerGuid}\default\Connectivity";
        RegistryEngine.WriteValue("HKCU", provDefaultSub, "DisableCrossDeviceResume", "DWord", "1");

        var rbDefault = engine.Rollback(
            runId: "mdm-own-01",
            force: true,
            dryRun: false,
            mdmProviderLookupOverride: LookupSimulatedMdm);
        Assert.Equal(2, rbDefault.ConflictCount);
        Assert.Equal("Conflict", Assert.Single(rbDefault.Items).Status);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet").ValueSerialized);

        // 4. _WinningProvider directly on current\<SID>\Connectivity with matching values is also preserved even on forced rollback
        Registry.CurrentUser.DeleteSubKeyTree($@"{pmRoot}\providers", throwOnMissingSubKey: false);
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume_WinningProvider", "String", "MDM-PROVIDER-2");

        var rbWinning = engine.Rollback(
            runId: "mdm-own-01",
            force: true,
            dryRun: false,
            mdmProviderLookupOverride: LookupSimulatedMdm);
        Assert.Equal(2, rbWinning.ConflictCount);
        var winItem = Assert.Single(rbWinning.Items);
        Assert.Equal("Conflict", winItem.Status);
        Assert.All(winItem.Operations!, op => Assert.Contains("MDM-PROVIDER-2", op.Message ?? "", StringComparison.Ordinal));
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet").ValueSerialized);

        // 5. Even if managed values were removed (matching pre-apply absent state), MDM-owned key must NOT be pruned
        using (var key = Registry.CurrentUser.OpenSubKey(curSub, writable: true)!)
        {
            key.DeleteValue("DisableCrossDeviceResume", throwOnMissingValue: false);
            key.DeleteValue("DisableCrossDeviceResume_ProviderSet", throwOnMissingValue: false);
        }
        var rbManagedAbsent = engine.Rollback(
            runId: "mdm-own-01",
            force: true,
            dryRun: false,
            mdmProviderLookupOverride: LookupSimulatedMdm);
        Assert.Equal(2, rbManagedAbsent.ConflictCount);
        Assert.Equal("Conflict", Assert.Single(rbManagedAbsent.Items).Status);
        Assert.True(RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume_WinningProvider").ValueExists);

        // 6. Once MDM ownership is gone and applied values are back, normal rollback restores and prunes cleanly
        using (var key = Registry.CurrentUser.OpenSubKey(curSub, writable: true)!)
            key.DeleteValue("DisableCrossDeviceResume_WinningProvider", throwOnMissingValue: false);
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet", "DWord", "1");

        var rbClean = engine.Rollback(
            runId: "mdm-own-01",
            force: false,
            dryRun: false,
            mdmProviderLookupOverride: LookupSimulatedMdm);
        Assert.Equal(0, rbClean.ConflictCount);
        Assert.Equal("Restored", Assert.Single(rbClean.Items).Status);
        Assert.False(RegistryEngine.ReadState("HKCU", curSub, "DisableCrossDeviceResume").KeyExists);
    }

    [Fact]
    public void Rollback_FailedOperations_ClassifiedSeparatelyFromConflicts_InPureAndMixedRuns()
    {
        var cleanKey = $@"{_regRoot}\Mixed\Clean";
        var conflictKey = $@"{_regRoot}\Mixed\Conflict";
        RegistryEngine.WriteValue("HKCU", conflictKey, "Setting", "DWord", "2");

        var json = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.reg-clean",
                  "title": "Clean HKCU value",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(cleanKey)}}, "valueName": "Flag", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.reg-conflict",
                  "title": "Conflicting HKCU value",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(conflictKey)}}, "valueName": "Setting", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                },
                {
                  "id": "dev.hide-inetpub",
                  "title": "Hide empty system-drive inetpub directory",
                  "category": "dev",
                  "kind": "system-folder",
                  "risk": "low",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreSystemFolderAttributes"
                },
                {
                  "id": "ui.hide-accessibility-shortcuts",
                  "title": "Hide Start menu Accessibility shortcuts",
                  "category": "ui",
                  "kind": "accessibility-shortcuts",
                  "risk": "medium",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreAccessibilityShortcuts"
                }
              ]
            }
            """;
        File.WriteAllText(_catalogPath, json);

        var applyEngine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath)
        {
            IsElevatedOverride = true,
            SystemFolderApplyOverride = () => new AppliedSystemFolderRecord
            {
                Changed = true,
                Status = "Applied",
                BeforeAttributes = (uint)FileAttributes.Directory,
                AfterAttributes = (uint)(FileAttributes.Directory | FileAttributes.Hidden),
                VolumeSerialNumber = "ABCD",
                FileId = "0001",
                CreationTimeUtcTicks = 100
            },
            AccessibilityShortcutsApplyOverride = () => new AppliedAccessibilityShortcutsRecord
            {
                Changed = true,
                Status = "Applied",
                HiddenCount = 1,
                Files =
                [
                    new AppliedAccessibilityShortcutEntry
                    {
                        FileName = "Narrator.lnk",
                        ExistedBefore = true,
                        Sha256 = new string('a', 64),
                        BeforeAttributes = 32,
                        AfterAttributes = 34,
                        Modified = true,
                        Status = "Hidden"
                    }
                ]
            }
        };

        var apply = applyEngine.Apply(runId: "mixed-01");
        Assert.True(apply.AnyChanged);
        Assert.False(apply.HasFailures);

        // External edit on test.reg-conflict only
        RegistryEngine.WriteValue("HKCU", conflictKey, "Setting", "DWord", "77");

        // 1. Mixed run: 1 restored, 1 real conflict, 2 I/O & access failures -> ConflictCount must be 1 (not 3)
        var mixedRbEngine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath)
        {
            IsElevatedOverride = true,
            SystemFolderRollbackOverride = (_, _, _) => throw new IOException("simulated folder IO error"),
            AccessibilityShortcutsRollbackOverride = (_, _, _) => throw new UnauthorizedAccessException("simulated shortcut access denied")
        };

        var mixedRb = mixedRbEngine.Rollback(runId: "mixed-01", force: false, dryRun: false);
        Assert.Equal(1, mixedRb.ConflictCount);
        Assert.Equal(2, CliCommandParser.CountRollbackFailures(mixedRb));
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(mixedRb));
        Assert.Equal("Restored", mixedRb.Items.Single(i => i.Id == "test.reg-clean").Status);
        Assert.Equal("Conflict", mixedRb.Items.Single(i => i.Id == "test.reg-conflict").Status);
        Assert.Equal("77", RegistryEngine.ReadState("HKCU", conflictKey, "Setting").ValueSerialized);
        Assert.False(RegistryEngine.ReadState("HKCU", cleanKey, "Flag").KeyExists);

        var folderItem = mixedRb.Items.Single(i => i.Id == "dev.hide-inetpub");
        Assert.Equal("Failed", folderItem.Status);
        Assert.Equal("simulated folder IO error", folderItem.Note);

        var shortcutItem = mixedRb.Items.Single(i => i.Id == "ui.hide-accessibility-shortcuts");
        Assert.Equal("Failed", shortcutItem.Status);
        Assert.Equal("simulated shortcut access denied", shortcutItem.Note);

        // 2. Pure failures with force=true: conflict is overridden (ConflictCount == 0), I/O failures stay Failed (exit 1)
        var forcedRb = mixedRbEngine.Rollback(runId: "mixed-01", force: true, dryRun: false);
        Assert.Equal(0, forcedRb.ConflictCount);
        Assert.Equal(2, CliCommandParser.CountRollbackFailures(forcedRb));
        Assert.Equal(1, CliCommandParser.GetRollbackExitCode(forcedRb));
        Assert.Equal("AlreadyRestored", forcedRb.Items.Single(i => i.Id == "test.reg-clean").Status);
        Assert.Equal("RestoredForced", forcedRb.Items.Single(i => i.Id == "test.reg-conflict").Status);
        Assert.Equal("2", RegistryEngine.ReadState("HKCU", conflictKey, "Setting").ValueSerialized);
        Assert.Equal("Failed", forcedRb.Items.Single(i => i.Id == "dev.hide-inetpub").Status);
        Assert.Equal("Failed", forcedRb.Items.Single(i => i.Id == "ui.hide-accessibility-shortcuts").Status);

        // 3. Conflict-only run (no failures) still reserves exit code 2
        RegistryEngine.WriteValue("HKCU", conflictKey, "Setting", "DWord", "88");
        var conflictOnlyEngine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath)
        {
            IsElevatedOverride = true,
            SystemFolderRollbackOverride = (rec, _, _) => new RollbackItemResult { Id = rec.Id, Kind = rec.Kind, Status = "AlreadyRestored" },
            AccessibilityShortcutsRollbackOverride = (rec, _, _) => new RollbackItemResult { Id = rec.Id, Kind = rec.Kind, Status = "AlreadyRestored" }
        };
        var conflictOnlyRb = conflictOnlyEngine.Rollback(runId: "mixed-01", force: false, dryRun: false);
        Assert.Equal(1, conflictOnlyRb.ConflictCount);
        Assert.Equal(0, CliCommandParser.CountRollbackFailures(conflictOnlyRb));
        Assert.Equal(2, CliCommandParser.GetRollbackExitCode(conflictOnlyRb));
    }

    [Fact]
    public void Rollback_Appx_DistinguishesMissingProvisioningAfterCurrentUserReinstallWithAccurateGuidance()
    {
        var runDir = Path.Combine(_stateDir, "appx-prov-01");
        Directory.CreateDirectory(runDir);
        var snapPath = Path.Combine(runDir, "snapshot.json");

        var snapshot = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            RunId = "appx-prov-01",
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = DebloatEngine.GetOsInfo(),
            AnyChanged = true,
            SnapshotPath = snapPath,
            SnapshotAction = "Created",
            Items =
            [
                new AppliedItemRecord
                {
                    Id = "appx.both",
                    Title = "Removed for current user and provisioned",
                    Category = "appx",
                    Kind = "appx",
                    Scope = "CurrentUser+Provisioned",
                    Status = "Applied",
                    Changed = true,
                    PackageName = "Contoso.BothRemoved",
                    StoreId = "9BOTH0000001",
                    WinGetId = "9BOTH0000001",
                    CurrentUserRemoved = true,
                    ProvisionedRemoved = true
                },
                new AppliedItemRecord
                {
                    Id = "appx.user-only",
                    Title = "Removed for current user only",
                    Category = "appx",
                    Kind = "appx",
                    Scope = "CurrentUser",
                    Status = "Applied",
                    Changed = true,
                    PackageName = "Contoso.UserOnly",
                    StoreId = "9USER0000002",
                    WinGetId = "9USER0000002",
                    CurrentUserRemoved = true,
                    ProvisionedRemoved = false
                },
                new AppliedItemRecord
                {
                    Id = "appx.prov-only",
                    Title = "Removed provisioning only",
                    Category = "appx",
                    Kind = "appx",
                    Scope = "CurrentUser+Provisioned",
                    Status = "Applied",
                    Changed = true,
                    PackageName = "Contoso.ProvOnly",
                    StoreId = "9PROV0000003",
                    WinGetId = "9PROV0000003",
                    CurrentUserRemoved = false,
                    ProvisionedRemoved = true
                },
                new AppliedItemRecord
                {
                    Id = "appx.unchanged",
                    Title = "Already absent Appx",
                    Category = "appx",
                    Kind = "appx",
                    Scope = "CurrentUser+Provisioned",
                    Status = "AlreadyCompliant",
                    Changed = false,
                    PackageName = "Contoso.Unchanged",
                    StoreId = "9SKIP0000004",
                    WinGetId = "9SKIP0000004",
                    CurrentUserRemoved = false,
                    ProvisionedRemoved = false
                }
            ]
        };
        var engine = new DebloatEngine(stateDir: _stateDir);
        foreach (var app in snapshot.Items)
            engine.Catalog.Items.Add(new CatalogItem { Id = app.Id, Kind = "appx", PackageName = app.PackageName,
                StoreId = app.StoreId, WinGetId = app.WinGetId });
        snapshot.Items[0].WinGetId = "IncorrectSnapshotId";
        File.WriteAllText(snapPath, DebloatEngine.SerializeJson(snapshot));

        Assert.Throws<InvalidOperationException>(() => engine.Rollback(
            runId: "appx-prov-01", dryRun: true, appxQueryOverride: (_, _) => new()));
        Assert.Throws<UnauthorizedAccessException>(() => engine.Rollback(
            runId: "appx-prov-01", dryRun: true, appxQueryOverride: (names, _) =>
                names.ToDictionary(name => name, name => new AppxItemState { PackageName = name, ProvisioningUnknown = true })));

        // Case 1: Current user reinstalled app, but machine provisioning is still missing
        var rbUserReinstalled = engine.Rollback(
            runId: "appx-prov-01",
            appxQueryOverride: (_, _) => new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase)
            {
                ["Contoso.BothRemoved"] = new() { PackageName = "Contoso.BothRemoved", CurrentUserInstalled = true, ProvisionedInstalled = false },
                ["Contoso.UserOnly"] = new() { PackageName = "Contoso.UserOnly", CurrentUserInstalled = true, ProvisionedInstalled = false },
                ["Contoso.ProvOnly"] = new() { PackageName = "Contoso.ProvOnly", CurrentUserInstalled = true, ProvisionedInstalled = false }
            });

        Assert.Equal(0, rbUserReinstalled.ConflictCount);

        var bothUserBack = rbUserReinstalled.Items.Single(i => i.Id == "appx.both");
        Assert.Equal("ProvisioningRequired", bothUserBack.Status);
        Assert.True(bothUserBack.CurrentUserInstalledNow);
        Assert.False(bothUserBack.ProvisionedInstalledNow);
        Assert.Null(bothUserBack.ReinstallCommand); // WinGet msstore does not restore machine provisioning
        Assert.Contains("current user", bothUserBack.Note ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Add-AppxProvisionedPackage", bothUserBack.Note ?? "", StringComparison.Ordinal);

        var userOnlyBack = rbUserReinstalled.Items.Single(i => i.Id == "appx.user-only");
        Assert.Equal("Reinstalled", userOnlyBack.Status);
        Assert.Null(userOnlyBack.ReinstallCommand);

        var provOnlyMissing = rbUserReinstalled.Items.Single(i => i.Id == "appx.prov-only");
        Assert.Equal("ProvisioningRequired", provOnlyMissing.Status);
        Assert.Null(provOnlyMissing.ReinstallCommand);
        Assert.Contains("Add-AppxProvisionedPackage", provOnlyMissing.Note ?? "", StringComparison.Ordinal);

        Assert.Equal("SkippedUnchanged", rbUserReinstalled.Items.Single(i => i.Id == "appx.unchanged").Status);

        // Case 2: Both current-user and provisioned are still absent
        var rbBothMissing = engine.Rollback(
            runId: "appx-prov-01",
            appxQueryOverride: (_, _) => new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase)
            {
                ["Contoso.BothRemoved"] = new() { PackageName = "Contoso.BothRemoved", CurrentUserInstalled = false, ProvisionedInstalled = false },
                ["Contoso.UserOnly"] = new() { PackageName = "Contoso.UserOnly", CurrentUserInstalled = false, ProvisionedInstalled = false },
                ["Contoso.ProvOnly"] = new() { PackageName = "Contoso.ProvOnly", CurrentUserInstalled = false, ProvisionedInstalled = false }
            });

        var bothAbsent = rbBothMissing.Items.Single(i => i.Id == "appx.both");
        Assert.Equal("ReinstallRequired", bothAbsent.Status);
        Assert.Contains("winget install --id 9BOTH0000001", bothAbsent.ReinstallCommand ?? "", StringComparison.Ordinal);
        Assert.Contains("Add-AppxProvisionedPackage", bothAbsent.Note ?? "", StringComparison.Ordinal);

        var userOnlyAbsent = rbBothMissing.Items.Single(i => i.Id == "appx.user-only");
        Assert.Equal("ReinstallRequired", userOnlyAbsent.Status);
        Assert.Contains("winget install --id 9USER0000002", userOnlyAbsent.ReinstallCommand ?? "", StringComparison.Ordinal);

        var provOnlyStillMissing = rbBothMissing.Items.Single(i => i.Id == "appx.prov-only");
        Assert.Equal("ProvisioningRequired", provOnlyStillMissing.Status);
        Assert.Null(provOnlyStillMissing.ReinstallCommand);

        // Case 3: Provisioning is present again, current user is still missing
        var rbProvPresent = engine.Rollback(
            runId: "appx-prov-01",
            appxQueryOverride: (_, _) => new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase)
            {
                ["Contoso.BothRemoved"] = new() { PackageName = "Contoso.BothRemoved", CurrentUserInstalled = false, ProvisionedInstalled = true },
                ["Contoso.UserOnly"] = new() { PackageName = "Contoso.UserOnly", CurrentUserInstalled = false, ProvisionedInstalled = true },
                ["Contoso.ProvOnly"] = new() { PackageName = "Contoso.ProvOnly", CurrentUserInstalled = false, ProvisionedInstalled = true }
            });

        var bothProvBack = rbProvPresent.Items.Single(i => i.Id == "appx.both");
        Assert.Equal("ReinstallRequired", bothProvBack.Status);
        Assert.False(bothProvBack.CurrentUserInstalledNow);
        Assert.True(bothProvBack.ProvisionedInstalledNow);
        Assert.Contains("winget install --id 9BOTH0000001", bothProvBack.ReinstallCommand ?? "", StringComparison.Ordinal);

        var provOnlyRestored = rbProvPresent.Items.Single(i => i.Id == "appx.prov-only");
        Assert.Equal("Reinstalled", provOnlyRestored.Status);

        // Case 4: Both current-user and provisioned are installed again
        var rbAllBack = engine.Rollback(
            runId: "appx-prov-01",
            appxQueryOverride: (_, _) => new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase)
            {
                ["Contoso.BothRemoved"] = new() { PackageName = "Contoso.BothRemoved", CurrentUserInstalled = true, ProvisionedInstalled = true },
                ["Contoso.UserOnly"] = new() { PackageName = "Contoso.UserOnly", CurrentUserInstalled = true, ProvisionedInstalled = true },
                ["Contoso.ProvOnly"] = new() { PackageName = "Contoso.ProvOnly", CurrentUserInstalled = true, ProvisionedInstalled = true }
            });

        Assert.Equal("Reinstalled", rbAllBack.Items.Single(i => i.Id == "appx.both").Status);
        Assert.Equal("Reinstalled", rbAllBack.Items.Single(i => i.Id == "appx.user-only").Status);
        Assert.Equal("Reinstalled", rbAllBack.Items.Single(i => i.Id == "appx.prov-only").Status);
        Assert.Equal("SkippedUnchanged", rbAllBack.Items.Single(i => i.Id == "appx.unchanged").Status);
    }

    [Fact]
    public void Rollback_AggregateStatuses_DistinguishSkippedUnchangedAlreadyRestoredAndForced()
    {
        var unchangedKey = $@"{_regRoot}\Agg\Unchanged";
        var cleanKey = $@"{_regRoot}\Agg\Clean";
        var driftedKey = $@"{_regRoot}\Agg\Drifted";

        RegistryEngine.WriteValue("HKCU", unchangedKey, "AlreadySet", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", cleanKey, "CleanVal", "DWord", "5");
        RegistryEngine.WriteValue("HKCU", driftedKey, "DriftedVal", "DWord", "10");

        var json = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.unchanged",
                  "title": "Already compliant registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(unchangedKey)}}, "valueName": "AlreadySet", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.ineligible",
                  "title": "Ineligible registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 999999,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(unchangedKey)}}, "valueName": "Future", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.clean",
                  "title": "Clean changed registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(cleanKey)}}, "valueName": "CleanVal", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                },
                {
                  "id": "test.drifted",
                  "title": "Externally modified registry item",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "operations": [
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(driftedKey)}}, "valueName": "DriftedVal", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                }
              ]
            }
            """;
        File.WriteAllText(_catalogPath, json);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        var apply = engine.Apply(runId: "agg-01");
        Assert.Equal("AlreadyCompliant", apply.Items.Single(i => i.Id == "test.unchanged").Status);
        Assert.Equal("SkippedIneligible", apply.Items.Single(i => i.Id == "test.ineligible").Status);
        Assert.Equal("Applied", apply.Items.Single(i => i.Id == "test.clean").Status);
        Assert.Equal("Applied", apply.Items.Single(i => i.Id == "test.drifted").Status);

        // External edit on test.drifted only
        RegistryEngine.WriteValue("HKCU", driftedKey, "DriftedVal", "DWord", "99");

        // 1. Safe dry-run: unchanged/ineligible -> SkippedUnchanged; clean -> WillRestore; drifted -> Conflict
        var drySafe = engine.Rollback(runId: "agg-01", force: false, dryRun: true);
        Assert.Equal(1, drySafe.ConflictCount);
        Assert.Equal("SkippedUnchanged", drySafe.Items.Single(i => i.Id == "test.unchanged").Status);
        Assert.Equal("SkippedUnchanged", drySafe.Items.Single(i => i.Id == "test.ineligible").Status);
        Assert.Equal("WillRestore", drySafe.Items.Single(i => i.Id == "test.clean").Status);
        Assert.Equal("Conflict", drySafe.Items.Single(i => i.Id == "test.drifted").Status);

        // 2. Forced dry-run: non-conflicted stays WillRestore, conflicted becomes WillRestoreForced
        var dryForced = engine.Rollback(runId: "agg-01", force: true, dryRun: true);
        Assert.Equal(0, dryForced.ConflictCount);
        Assert.Equal("SkippedUnchanged", dryForced.Items.Single(i => i.Id == "test.unchanged").Status);
        Assert.Equal("SkippedUnchanged", dryForced.Items.Single(i => i.Id == "test.ineligible").Status);
        Assert.Equal("WillRestore", dryForced.Items.Single(i => i.Id == "test.clean").Status);
        var dryDrifted = dryForced.Items.Single(i => i.Id == "test.drifted");
        Assert.Equal("WillRestoreForced", dryDrifted.Status);
        Assert.Equal("WillRestoreForced", dryDrifted.Operations![0].Status);
        Assert.True(dryDrifted.Operations[0].ConflictOverridden);

        // 3. Safe live rollback restores clean item and leaves drifted item conflicted
        var liveSafe = engine.Rollback(runId: "agg-01", force: false, dryRun: false);
        Assert.Equal(1, liveSafe.ConflictCount);
        Assert.Equal("SkippedUnchanged", liveSafe.Items.Single(i => i.Id == "test.unchanged").Status);
        Assert.Equal("SkippedUnchanged", liveSafe.Items.Single(i => i.Id == "test.ineligible").Status);
        Assert.Equal("Restored", liveSafe.Items.Single(i => i.Id == "test.clean").Status);
        Assert.Equal("Conflict", liveSafe.Items.Single(i => i.Id == "test.drifted").Status);
        Assert.Equal("5", RegistryEngine.ReadState("HKCU", cleanKey, "CleanVal").ValueSerialized);

        // 4. Forced live rollback: previously restored item reports AlreadyRestored, skipped items stay SkippedUnchanged,
        //    and conflict-overridden item reports RestoredForced
        var liveForced = engine.Rollback(runId: "agg-01", force: true, dryRun: false);
        Assert.Equal(0, liveForced.ConflictCount);
        Assert.Equal("SkippedUnchanged", liveForced.Items.Single(i => i.Id == "test.unchanged").Status);
        Assert.Equal("SkippedUnchanged", liveForced.Items.Single(i => i.Id == "test.ineligible").Status);
        Assert.Equal("AlreadyRestored", liveForced.Items.Single(i => i.Id == "test.clean").Status);
        var liveDrifted = liveForced.Items.Single(i => i.Id == "test.drifted");
        Assert.Equal("RestoredForced", liveDrifted.Status);
        Assert.Equal("RestoredForced", liveDrifted.Operations![0].Status);
        Assert.True(liveDrifted.Operations[0].ConflictOverridden);
        Assert.Equal("10", RegistryEngine.ReadState("HKCU", driftedKey, "DriftedVal").ValueSerialized);
    }

    [Fact]
    public void Rollback_UnchangedScheduledTaskAndOptionalFeature_ReportSkippedUnchanged()
    {
        var runDir = Path.Combine(_stateDir, "skip-task-feat-01");
        Directory.CreateDirectory(runDir);
        var snapPath = Path.Combine(runDir, "snapshot.json");

        var snapshot = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            RunId = "skip-task-feat-01",
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = new OsInfo { Build = 26300, Architecture = "Arm64", EditionId = "Professional" },
            AnyChanged = false,
            SnapshotPath = snapPath,
            SnapshotAction = "Created",
            Items =
            [
                new AppliedItemRecord
                {
                    Id = "tasks.already-disabled",
                    Title = "Already disabled task",
                    Category = "tasks",
                    Kind = "scheduled-task",
                    Scope = "Machine",
                    Status = "AlreadyCompliant",
                    Changed = false,
                    TaskOperations =
                    [
                        new AppliedTaskOpRecord
                        {
                            TaskPath = @"\Microsoft\Windows\Maps\",
                            TaskName = "MapsUpdateTask",
                            FullPath = @"\Microsoft\Windows\Maps\MapsUpdateTask",
                            Status = "AlreadyCompliant",
                            Changed = false,
                            ExistedBefore = true,
                            OriginalState = "Disabled",
                            AppliedState = "Disabled"
                        }
                    ]
                },
                new AppliedItemRecord
                {
                    Id = "features.already-disabled",
                    Title = "Already disabled optional feature",
                    Category = "features",
                    Kind = "optional-feature",
                    Scope = "Machine",
                    Status = "AlreadyCompliant",
                    Changed = false,
                    FeatureOperations =
                    [
                        new AppliedFeatureOpRecord
                        {
                            FeatureName = "Recall",
                            Status = "AlreadyCompliant",
                            Changed = false,
                            ExistedBefore = true,
                            OriginalState = "Disabled",
                            AppliedState = "Disabled"
                        }
                    ]
                }
            ]
        };
        File.WriteAllText(snapPath, DebloatEngine.SerializeJson(snapshot));

        var engine = new DebloatEngine(stateDir: _stateDir) { IsElevatedOverride = false };
        var rb = engine.Rollback(runId: "skip-task-feat-01", force: false, dryRun: false);

        Assert.Equal(0, rb.ConflictCount);
        Assert.Equal("SkippedUnchanged", rb.Items.Single(i => i.Id == "tasks.already-disabled").Status);
        Assert.Equal("SkippedUnchanged", rb.Items.Single(i => i.Id == "features.already-disabled").Status);
    }
}
