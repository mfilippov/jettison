using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Xunit;

namespace Jettison.Tests;

public sealed class RegistryAndEngineTests : IDisposable
{
    private readonly string _regRoot;
    private readonly string _tempDir;
    private readonly string _stateDir;
    private readonly string _catalogPath;

    public RegistryAndEngineTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _regRoot = $@"Software\JettisonUnitTests\{guid}";
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-tests-{guid}");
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
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests", writable: false);
            if (parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests", throwOnMissingSubKey: false);
        }
        catch { }
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void RegistryEngine_RoundTripsAllSupportedValueKinds()
    {
        string sub = $@"{_regRoot}\Types";
        RegistryEngine.WriteValue("HKCU", sub, "V_DWord", "DWord", "42");
        RegistryEngine.WriteValue("HKCU", sub, "V_QWord", "QWord", "9876543210");
        RegistryEngine.WriteValue("HKCU", sub, "V_String", "String", "hello-jettison");
        RegistryEngine.WriteValue("HKCU", sub, "V_Expand", "ExpandString", @"%WINDIR%\System32");
        RegistryEngine.WriteValue("HKCU", sub, "V_Multi", "MultiString", "one\0two\0three");
        RegistryEngine.WriteValue("HKCU", sub, "V_Bin", "Binary", Convert.ToBase64String(new byte[] { 1, 2, 3, 255 }));

        var sDw = RegistryEngine.ReadState("HKCU", sub, "V_DWord");
        var sQw = RegistryEngine.ReadState("HKCU", sub, "V_QWord");
        var sSt = RegistryEngine.ReadState("HKCU", sub, "V_String");
        var sEx = RegistryEngine.ReadState("HKCU", sub, "V_Expand");
        var sMu = RegistryEngine.ReadState("HKCU", sub, "V_Multi");
        var sBi = RegistryEngine.ReadState("HKCU", sub, "V_Bin");

        Assert.Equal("DWord", sDw.Kind);
        Assert.Equal("42", sDw.ValueSerialized);
        Assert.Equal("QWord", sQw.Kind);
        Assert.Equal("9876543210", sQw.ValueSerialized);
        Assert.Equal("String", sSt.Kind);
        Assert.Equal("hello-jettison", sSt.ValueSerialized);
        Assert.Equal("ExpandString", sEx.Kind);
        Assert.Equal(@"%WINDIR%\System32", sEx.ValueSerialized); // Must NOT expand %WINDIR%
        Assert.Equal("MultiString", sMu.Kind);
        Assert.Equal("one\0two\0three", sMu.ValueSerialized);
        Assert.Equal("Binary", sBi.Kind);
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3, 255 }), sBi.ValueSerialized);
    }

    [Fact]
    public void RegistryEngine_PrunesCreatedEmptyAncestorsAndPreservesNonEmptyParent()
    {
        string deep = $@"{_regRoot}\L1\L2\L3";
        var before = RegistryEngine.ReadState("HKCU", deep, "Val");
        Assert.False(before.KeyExists);
        Assert.Equal(_regRoot, before.ExistingAncestorSubKey);

        RegistryEngine.WriteValue("HKCU", deep, "Val", "DWord", "1");
        // Place a sibling value in L1 so L1 must NOT be deleted when pruning L3 -> L2
        RegistryEngine.WriteValue("HKCU", $@"{_regRoot}\L1", "Sibling", "String", "keep");

        var deleted = RegistryEngine.RemoveValueAndPruneEmptyKeys("HKCU", deep, "Val", pruneCreatedKeys: true, stopAtAncestor: before.ExistingAncestorSubKey);
        Assert.Equal(2, deleted.Count);
        Assert.Contains($@"HKCU:\{_regRoot}\L1\L2\L3", deleted);
        Assert.Contains($@"HKCU:\{_regRoot}\L1\L2", deleted);

        Assert.False(RegistryEngine.ReadState("HKCU", deep, "Val").KeyExists);
        Assert.False(RegistryEngine.ReadState("HKCU", $@"{_regRoot}\L1\L2", "Val").KeyExists);
        var sib = RegistryEngine.ReadState("HKCU", $@"{_regRoot}\L1", "Sibling");
        Assert.True(sib.KeyExists);
        Assert.True(sib.ValueExists);
        Assert.Equal("keep", sib.ValueSerialized);
    }

    [Fact]
    public void Plan_SharedRegistryTargetCountsOnce_AndCanStillBeSelectedSeparately()
    {
        WriteTestCatalog($@"{_regRoot}\Existing", $@"{_regRoot}\Absent");
        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        var first = engine.Catalog.Items.Single(i => i.Id == "test.existing");
        var second = engine.Catalog.Items.Single(i => i.Id == "test.absent");
        second.Operations = first.Operations;
        foreach (var order in new[] { new[] { first.Id, second.Id }, new[] { second.Id, first.Id } })
        {
            var plan = engine.Plan(itemIds: order);
            Assert.Equal(1, plan.WillChangeItems);
            Assert.True(plan.Items[0].WillChange);
            Assert.False(plan.Items[1].WillChange);
            Assert.Contains(order[0], Assert.Single(plan.Items[1].Targets).Action);
            Assert.Equal(1, engine.Plan(itemIds: [order[1]]).WillChangeItems);
        }
    }

    [Fact]
    public void InterruptedApply_RestoresFirstWriteFromDisk_AndRejectsRetry()
    {
        var key = $@"{_regRoot}\Existing";
        RegistryEngine.WriteValue("HKCU", key, "Mode", "DWord", "2");
        WriteTestCatalog(key, $@"{_regRoot}\Absent");
        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        Assert.Throws<OperationCanceledException>(() => engine.Apply(runId: "interrupted",
            progress: (_, index, _) => { if (index == 2) throw new OperationCanceledException(); }));
        Assert.Equal("0", RegistryEngine.ReadState("HKCU", key, "Mode").ValueSerialized);
        var restarted = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        Assert.True(Assert.Single(restarted.ListRuns()).Incomplete);
        Assert.Throws<InvalidOperationException>(() => restarted.Apply(runId: "interrupted"));
        Assert.Equal(0, restarted.Rollback("interrupted").ConflictCount);
        Assert.Equal("2", RegistryEngine.ReadState("HKCU", key, "Mode").ValueSerialized);
    }

    [Fact]
    public void ExistingSnapshot_RejectsAdditionalChangesAndExternalDrift()
    {
        var key = $@"{_regRoot}\Existing";
        var absent = $@"{_regRoot}\Absent";
        WriteTestCatalog(key, absent);
        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        var original = engine.Apply(itemIds: ["test.existing"], runId: "saved");
        var bytes = File.ReadAllBytes(original.SnapshotPath);
        Assert.Throws<InvalidOperationException>(() => engine.Apply(itemIds: ["test.absent"], runId: "saved"));
        Assert.False(RegistryEngine.ReadState("HKCU", absent, "Flag").ValueExists);
        RegistryEngine.WriteValue("HKCU", key, "Mode", "DWord", "3");
        Assert.Throws<InvalidOperationException>(() => engine.Apply(itemIds: ["test.existing"], runId: "saved"));
        Assert.Equal("3", RegistryEngine.ReadState("HKCU", key, "Mode").ValueSerialized);
        Assert.Equal(bytes, File.ReadAllBytes(original.SnapshotPath));
    }

    [Fact]
    public void FullLifecycle_Apply_ReApply_ConflictRollback_DryRun_ForcedRollback_AndIneligible()
    {
        // Seed existing value for item 1; item 2 starts absent (multi-level); item 3 is ineligible (minBuild 999999)
        string existingKey = $@"{_regRoot}\Existing";
        string absentKey = $@"{_regRoot}\Created\Nested\Leaf";
        RegistryEngine.WriteValue("HKCU", existingKey, "Mode", "DWord", "2");

        WriteTestCatalog(existingKey, absentKey);
        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);

        // 1. Scan & Plan
        var scan1 = engine.Scan();
        Assert.Equal(3, scan1.TotalItems);
        Assert.Equal(0, scan1.CompliantItems);
        var plan = engine.Plan();
        Assert.Equal(2, plan.WillChangeItems);
        Assert.False(plan.Items.Single(i => i.Id == "test.future").Eligible);

        // 2. Apply
        var apply1 = engine.Apply(runId: "unit-01");
        Assert.True(apply1.AnyChanged);
        Assert.Equal("Created", apply1.SnapshotAction);
        Assert.Equal("Applied", apply1.Items.Single(i => i.Id == "test.existing").Status);
        Assert.Equal("Applied", apply1.Items.Single(i => i.Id == "test.absent").Status);
        Assert.Equal("SkippedIneligible", apply1.Items.Single(i => i.Id == "test.future").Status);
        Assert.Equal("0", RegistryEngine.ReadState("HKCU", existingKey, "Mode").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", absentKey, "Flag").ValueSerialized);

        // 3. Idempotent Re-Apply must preserve original snapshot
        var apply2 = engine.Apply(runId: "unit-01");
        Assert.False(apply2.AnyChanged);
        Assert.Equal("PreservedExisting", apply2.SnapshotAction);
        Assert.Equal("AlreadyCompliant", apply2.Items.Single(i => i.Id == "test.existing").Status);
        Assert.Equal("AlreadyCompliant", apply2.Items.Single(i => i.Id == "test.absent").Status);

        // 4. External edit on test.existing -> DryRun detects conflict without mutating
        RegistryEngine.WriteValue("HKCU", existingKey, "Mode", "DWord", "99");
        var dry = engine.Rollback(runId: "unit-01", force: false, dryRun: true);
        Assert.Equal(1, dry.ConflictCount);
        Assert.Equal("Conflict", dry.Items.Single(i => i.Id == "test.existing").Status);
        Assert.Equal("WillRestore", dry.Items.Single(i => i.Id == "test.absent").Status);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", absentKey, "Flag").ValueSerialized); // DryRun touched nothing

        // 5. Safe Rollback (force=false) skips conflicted item and cleans absent item + multi-level keys
        var rbSafe = engine.Rollback(runId: "unit-01", force: false, dryRun: false);
        Assert.Equal(1, rbSafe.ConflictCount);
        Assert.Equal("Conflict", rbSafe.Items.Single(i => i.Id == "test.existing").Status);
        Assert.Equal("99", RegistryEngine.ReadState("HKCU", existingKey, "Mode").ValueSerialized); // Preserved!

        var absentRb = rbSafe.Items.Single(i => i.Id == "test.absent");
        Assert.Equal("Restored", absentRb.Status);
        Assert.True(absentRb.Operations![0].DeletedEmptyKey);
        Assert.Equal(3, absentRb.Operations[0].DeletedKeys.Count); // Leaf, Nested, Created
        Assert.False(RegistryEngine.ReadState("HKCU", $@"{_regRoot}\Created", "Flag").KeyExists);

        // 6. Forced Rollback overrides conflict and leaves already-restored item idempotent
        var rbForce = engine.Rollback(runId: "unit-01", force: true, dryRun: false);
        Assert.Equal(0, rbForce.ConflictCount);
        Assert.Equal("RestoredForced", rbForce.Items.Single(i => i.Id == "test.existing").Status);
        Assert.Equal("RestoredForced", rbForce.Items.Single(i => i.Id == "test.existing").Operations![0].Status);
        Assert.Equal("AlreadyRestored", rbForce.Items.Single(i => i.Id == "test.absent").Status);
        Assert.Equal("2", RegistryEngine.ReadState("HKCU", existingKey, "Mode").ValueSerialized);

        // 7. ListRuns finds saved run
        var runs = engine.ListRuns();
        Assert.Single(runs);
        Assert.Equal("unit-01", runs[0].RunId);
        Assert.Equal(2, runs[0].ChangedItems);
    }

    [Fact]
    public void RegistryEngine_ResolveSubKey_ExpandsUserSidToken()
    {
        var liveSid = RegistryEngine.GetCurrentUserSid();
        Assert.StartsWith("S-1-", liveSid, StringComparison.Ordinal);

        Assert.Equal(
            $@"SOFTWARE\Microsoft\PolicyManager\current\{liveSid}\Connectivity",
            RegistryEngine.ResolveSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\{USER_SID}\Connectivity"));

        Assert.Equal(
            @"SOFTWARE\Microsoft\PolicyManager\current\S-1-5-21-1-2-3-1001\Connectivity",
            RegistryEngine.ResolveSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\{user_sid}\Connectivity", "S-1-5-21-1-2-3-1001"));

        Assert.Equal(
            @"SOFTWARE\Policies\Microsoft\Windows\System",
            RegistryEngine.ResolveSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System"));
    }

    [Fact]
    public void RegistryEngine_PolicyManagerMdmGuard_DetectsProvidersAndWinningProvider()
    {
        var pmRoot = $@"{_regRoot}\PolicyManager";
        var sid = "S-1-5-21-111-222-333-1001";
        var curSub = $@"{pmRoot}\current\{sid}\Connectivity";

        // 1. Unmanaged local PolicyManager write (no provider entry, no _WinningProvider)
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume_ProviderSet", "DWord", "1");
        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume", out var prov));
        Assert.Null(prov);
        Assert.False(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume_ProviderSet", out prov));

        // 2. Real MDM provider under providers\<GUID>\<SID>\Connectivity
        var providerGuid = "B5292708-1619-419B-9923-E5D9F3925E71";
        var provUserSub = $@"{pmRoot}\providers\{providerGuid}\{sid}\Connectivity";
        RegistryEngine.WriteValue("HKCU", provUserSub, "DisableCrossDeviceResume", "DWord", "0");
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume", out prov));
        Assert.Equal(providerGuid, prov);
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume_ProviderSet", out prov));
        Assert.Equal(providerGuid, prov);

        // 3. Remove user-scoped provider, add default-scoped provider
        Registry.CurrentUser.DeleteSubKeyTree($@"{pmRoot}\providers\{providerGuid}\{sid}", throwOnMissingSubKey: false);
        var provDefaultSub = $@"{pmRoot}\providers\{providerGuid}\default\Connectivity";
        RegistryEngine.WriteValue("HKCU", provDefaultSub, "DisableCrossDeviceResume", "DWord", "0");
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume", out prov));
        Assert.Equal(providerGuid, prov);

        // 4. Remove providers tree, add _WinningProvider directly on current\<SID>\Connectivity
        Registry.CurrentUser.DeleteSubKeyTree($@"{pmRoot}\providers", throwOnMissingSubKey: false);
        RegistryEngine.WriteValue("HKCU", curSub, "DisableCrossDeviceResume_WinningProvider", "String", "MDM-PROVIDER-2");
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume", out prov));
        Assert.Equal("MDM-PROVIDER-2", prov);
        Assert.True(RegistryEngine.TryGetMdmPolicyManagerProvider(Registry.CurrentUser, pmRoot, curSub, "DisableCrossDeviceResume_ProviderSet", out prov));
        Assert.Equal("MDM-PROVIDER-2", prov);
    }

    [Fact]
    public void UserSidTemplate_ApplyAndRollback_ResolvesConcreteSidAndPrunesCreatedKey()
    {
        var liveSid = RegistryEngine.GetCurrentUserSid();
        var templateSubKey = $@"{_regRoot}\SimPM\current\{{USER_SID}}\Connectivity";
        var resolvedSubKey = $@"{_regRoot}\SimPM\current\{liveSid}\Connectivity";

        var json = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.user-sid-pair",
                  "title": "Simulated user-scoped PolicyManager pair",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(templateSubKey)}}, "valueName": "DisableCrossDeviceResume", "valueKind": "DWord", "desiredValue": 1 },
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(templateSubKey)}}, "valueName": "DisableCrossDeviceResume_ProviderSet", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                }
              ]
            }
            """;
        File.WriteAllText(_catalogPath, json);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: _catalogPath);
        var scan = engine.Scan();
        Assert.Equal(0, scan.CompliantItems);
        Assert.All(scan.Items[0].Operations!, op => Assert.Contains(liveSid, op.Path, StringComparison.Ordinal));

        var apply = engine.Apply(runId: "sid-01");
        Assert.True(apply.AnyChanged);
        Assert.Equal(resolvedSubKey, apply.Items[0].Operations![0].SubKey);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", resolvedSubKey, "DisableCrossDeviceResume").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", resolvedSubKey, "DisableCrossDeviceResume_ProviderSet").ValueSerialized);

        var scanAfter = engine.Scan();
        Assert.Equal(1, scanAfter.CompliantItems);

        var rb = engine.Rollback(runId: "sid-01", force: false, dryRun: false);
        Assert.Equal(0, rb.ConflictCount);
        Assert.Equal("Restored", rb.Items[0].Status);
        Assert.False(RegistryEngine.ReadState("HKCU", $@"{_regRoot}\SimPM", "DisableCrossDeviceResume").KeyExists);
    }

    private void WriteTestCatalog(string existingKey, string absentKey)
    {
        var json = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.existing",
                  "title": "Modify existing HKCU value",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(existingKey)}}, "valueName": "Mode", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                },
                {
                  "id": "test.absent",
                  "title": "Create multi-level absent HKCU key and value",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(absentKey)}}, "valueName": "Flag", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.future",
                  "title": "Ineligible future Windows build",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(existingKey)}}, "valueName": "Future", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                }
              ]
            }
            """;
        File.WriteAllText(_catalogPath, json);
    }
}
