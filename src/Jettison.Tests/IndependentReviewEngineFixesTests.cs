using System.Runtime.InteropServices;
using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Xunit;

namespace Jettison.Tests;

public sealed class IndependentReviewEngineFixesTests : IDisposable
{
    private readonly string _regRoot;
    private readonly string _tempDir;
    private readonly string _stateDir;

    public IndependentReviewEngineFixesTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _regRoot = $@"Software\JettisonUnitTests\IndependentReviewFixes\{guid}";
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-rev-fixes-{guid}");
        _stateDir = Path.Combine(_tempDir, "runs");
        Directory.CreateDirectory(_tempDir);
        using var _ = Registry.CurrentUser.CreateSubKey(_regRoot, writable: true);
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(_regRoot, throwOnMissingSubKey: false); } catch { }
        try
        {
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests\IndependentReviewFixes", writable: false);
            if (parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests\IndependentReviewFixes", throwOnMissingSubKey: false);
        }
        catch { }
        try
        {
            using var rootParent = Registry.CurrentUser.OpenSubKey(@"Software\JettisonUnitTests", writable: false);
            if (rootParent is not null && rootParent.SubKeyCount == 0 && rootParent.ValueCount == 0)
                Registry.CurrentUser.DeleteSubKey(@"Software\JettisonUnitTests", throwOnMissingSubKey: false);
        }
        catch { }
        try
        {
            if (Directory.Exists(_tempDir))
            {
                foreach (var entry in new DirectoryInfo(_tempDir).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                {
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                            entry.Attributes &= ~FileAttributes.ReadOnly;
                    }
                    catch { }
                }
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public void Finding4_AccessibilityShortcuts_MissingSecondShortcut_NeverReportsRestoredOrWillRestore()
    {
        var accDir = Path.Combine(_tempDir, "Programs", "Accessibility");
        Directory.CreateDirectory(accDir);

        var magnifyPath = Path.Combine(accDir, "Magnify.lnk");
        var narratorPath = Path.Combine(accDir, "Narrator.lnk");
        CreateShortcutFile(magnifyPath, Path.Combine(Environment.SystemDirectory, "magnify.exe"));
        CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"));

        var catalogPath = Path.Combine(_tempDir, "finding4-catalog.json");
        File.WriteAllText(catalogPath, """
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "ui.hide-accessibility-shortcuts",
                  "title": "Hide current-user Start menu Accessibility shortcuts",
                  "category": "ui",
                  "kind": "accessibility-shortcuts",
                  "risk": "medium",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "SignOutOrReboot",
                  "rollbackMethod": "RestoreAccessibilityShortcuts",
                  "rollbackNotes": "Test"
                }
              ]
            }
            """);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: catalogPath)
        {
            AccessibilityShortcutsDirOverride = accDir,
            IsElevatedOverride = false
        };

        var apply = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "f4-missing");
        Assert.False(apply.HasFailures);
        Assert.True(apply.AnyChanged);
        Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);
        Assert.True((File.GetAttributes(narratorPath) & FileAttributes.Hidden) != 0);

        // Delete the second modified shortcut while the first remains hidden.
        File.Delete(narratorPath);

        foreach (var (dryRun, force) in new[] { (true, false), (false, false), (false, true), (true, true) })
        {
            var rb = engine.Rollback(runId: "f4-missing", dryRun: dryRun, force: force);
            Assert.Equal(1, rb.ConflictCount);
            Assert.Equal(2, CliCommandParser.GetRollbackExitCode(rb));

            var item = Assert.Single(rb.Items);
            Assert.Equal("Conflict", item.Status);
            Assert.False(item.CanForce);
            Assert.NotNull(item.Operations);

            var magnifyOp = Assert.Single(item.Operations!, o => o.FullPath.EndsWith("Magnify.lnk", StringComparison.OrdinalIgnoreCase));
            var narratorOp = Assert.Single(item.Operations!, o => o.FullPath.EndsWith("Narrator.lnk", StringComparison.OrdinalIgnoreCase));

            Assert.Equal("Blocked", magnifyOp.Status);
            Assert.False(magnifyOp.ConflictOverridden);
            Assert.False(magnifyOp.RestoredExisted);
            Assert.Null(magnifyOp.RestoredKind);
            Assert.Null(magnifyOp.RestoredValue);
            Assert.False(string.IsNullOrWhiteSpace(magnifyOp.Message));

            Assert.Equal("Conflict", narratorOp.Status);
            Assert.True(narratorOp.ForceBlocked);
            Assert.False(narratorOp.ActualExists);

            // Verify serialized JSON never claims Restored / WillRestore for the blocked shortcut.
            var json = DebloatEngine.SerializeJson(rb);
            using var doc = JsonDocument.Parse(json);
            var opsJson = doc.RootElement.GetProperty("Items")[0].GetProperty("Operations");
            foreach (var opEl in opsJson.EnumerateArray())
            {
                var status = opEl.GetProperty("Status").GetString();
                Assert.DoesNotContain("Restored", status ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("WillRestore", status ?? "", StringComparison.OrdinalIgnoreCase);
            }

            // Live attributes on disk remain unchanged (Magnify stays Hidden, Narrator stays absent).
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);
            Assert.False(File.Exists(narratorPath));
        }

        // Also check overridable attribute drift on second shortcut blocks first shortcut without --force,
        // and reports final statuses accurately once --force succeeds.
        CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"));
        var clearedAttrs = File.GetAttributes(magnifyPath) & ~FileAttributes.Hidden;
        File.SetAttributes(magnifyPath, clearedAttrs == 0 ? FileAttributes.Normal : clearedAttrs);
        var apply2 = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "f4-drift");
        Assert.True(apply2.AnyChanged);

        File.SetAttributes(narratorPath, File.GetAttributes(narratorPath) | FileAttributes.ReadOnly);

        foreach (bool dryRun in new[] { true, false })
        {
            var rbBlocked = engine.Rollback(runId: "f4-drift", dryRun: dryRun, force: false);
            Assert.Equal(1, rbBlocked.ConflictCount);
            var itemBlocked = Assert.Single(rbBlocked.Items);
            Assert.Equal("Conflict", itemBlocked.Status);
            Assert.True(itemBlocked.CanForce);
            var magOp = Assert.Single(itemBlocked.Operations!, o => o.FullPath.EndsWith("Magnify.lnk", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Blocked", magOp.Status);
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);
        }

        var rbPreviewForced = engine.Rollback(runId: "f4-drift", dryRun: true, force: true);
        Assert.Equal(0, rbPreviewForced.ConflictCount);
        var previewItem = Assert.Single(rbPreviewForced.Items);
        Assert.Equal("WillRestoreForced", previewItem.Status);
        Assert.Equal("WillRestore", Assert.Single(previewItem.Operations!, o => o.FullPath.EndsWith("Magnify.lnk", StringComparison.OrdinalIgnoreCase)).Status);
        Assert.Equal("WillRestoreForced", Assert.Single(previewItem.Operations!, o => o.FullPath.EndsWith("Narrator.lnk", StringComparison.OrdinalIgnoreCase)).Status);
        Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);

        var rbLiveForced = engine.Rollback(runId: "f4-drift", dryRun: false, force: true);
        Assert.Equal(0, rbLiveForced.ConflictCount);
        var liveItem = Assert.Single(rbLiveForced.Items);
        Assert.Equal("RestoredForced", liveItem.Status);
        Assert.Equal("Restored", Assert.Single(liveItem.Operations!, o => o.FullPath.EndsWith("Magnify.lnk", StringComparison.OrdinalIgnoreCase)).Status);
        Assert.Equal("RestoredForced", Assert.Single(liveItem.Operations!, o => o.FullPath.EndsWith("Narrator.lnk", StringComparison.OrdinalIgnoreCase)).Status);
        Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) == 0);
        Assert.True((File.GetAttributes(narratorPath) & FileAttributes.Hidden) == 0);
    }

    [Fact]
    public void Finding5_OptionalFeatureEngine_StatesMatchForRollback_DistinguishesRemovedPayload()
    {
        // Forward compliance still treats DisabledWithPayloadRemoved as disabled.
        Assert.True(OptionalFeatureEngine.StatesEquivalent("DisabledWithPayloadRemoved", "Disabled"));

        // Rollback comparison must distinguish DisabledWithPayloadRemoved from Disabled.
        Assert.True(OptionalFeatureEngine.StatesMatchForRollback("Disabled", "Disabled"));
        Assert.True(OptionalFeatureEngine.StatesMatchForRollback("DisablePending", "Disabled"));
        Assert.False(OptionalFeatureEngine.StatesMatchForRollback("DisabledWithPayloadRemoved", "Disabled"));
        Assert.False(OptionalFeatureEngine.StatesMatchForRollback("Disabled", "DisabledWithPayloadRemoved"));
        Assert.True(OptionalFeatureEngine.StatesMatchForRollback("DisabledWithPayloadRemoved", "DisabledWithPayloadRemoved"));
        Assert.False(OptionalFeatureEngine.StatesMatchForRollback("NotPresent", "Disabled"));
        Assert.True(OptionalFeatureEngine.StatesMatchForRollback("Enabled", "Enabled"));
        Assert.True(OptionalFeatureEngine.StatesMatchForRollback("EnablePending", "Enabled"));
        Assert.False(OptionalFeatureEngine.StatesMatchForRollback("RequiresAdmin", "Disabled"));
    }

    [Fact]
    public void Finding5_OptionalFeatureRollback_RemovedPayload_ConflictsBeforeDismWrites()
    {
        var runId = "f5-payload-removed";
        var runDir = Path.Combine(_stateDir, runId);
        Directory.CreateDirectory(runDir);
        var snapPath = Path.Combine(runDir, "snapshot.json");

        var snapshot = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            RunId = runId,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = DebloatEngine.GetOsInfo(),
            AnyChanged = true,
            SnapshotPath = snapPath,
            SnapshotAction = "Created",
            Items =
            [
                new AppliedItemRecord
                {
                    Id = "features.disable-work-folders",
                    Title = "Disable Work Folders Client",
                    Category = "features",
                    Kind = "optional-feature",
                    Scope = "Machine",
                    Status = "Applied",
                    Changed = true,
                    FeatureOperations =
                    [
                        new AppliedFeatureOpRecord
                        {
                            FeatureName = "WorkFolders-Client",
                            Status = "Applied",
                            Changed = true,
                            ExistedBefore = true,
                            OriginalState = "Enabled",
                            AppliedState = "Disabled"
                        }
                    ]
                }
            ]
        };
        File.WriteAllText(snapPath, DebloatEngine.SerializeJson(snapshot));

        var dismWrites = new List<(string FeatureName, bool Enable)>();
        var engineRemovedPayload = new DebloatEngine(stateDir: _stateDir)
        {
            IsElevatedOverride = true,
            QueryFeatures = () =>
            [
                new OptionalFeatureLiveInfo { FeatureName = "WorkFolders-Client", State = "DisabledWithPayloadRemoved" }
            ],
            SetFeatures = changes => dismWrites.AddRange(changes)
        };

        // Both preview and ordinary live rollback must report Conflict BEFORE any DISM write.
        foreach (bool dryRun in new[] { true, false })
        {
            var rb = engineRemovedPayload.Rollback(runId: runId, force: false, dryRun: dryRun);
            Assert.Empty(dismWrites);
            Assert.Equal(1, rb.ConflictCount);
            Assert.Equal(2, CliCommandParser.GetRollbackExitCode(rb));

            var item = Assert.Single(rb.Items);
            Assert.Equal("Conflict", item.Status);
            Assert.True(item.CanForce);

            var op = Assert.Single(item.Operations!);
            Assert.Equal("Conflict", op.Status);
            Assert.False(op.ForceBlocked);
            Assert.Equal("Disabled", op.ExpectedValue);
            Assert.Equal("DisabledWithPayloadRemoved", op.ActualValue);
            Assert.Contains("DisabledWithPayloadRemoved", op.Message ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("--force", op.Message ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // Forced rollback overrides the payload-removed conflict when explicitly requested.
        var rbForced = engineRemovedPayload.Rollback(runId: runId, force: true, dryRun: false);
        Assert.Equal(0, rbForced.ConflictCount);
        Assert.Equal("RestoredForced", Assert.Single(rbForced.Items).Status);
        var forcedCall = Assert.Single(dismWrites);
        Assert.Equal(("WorkFolders-Client", true), forcedCall);

        // Ordinary rollback still succeeds when payload remains staged (Disabled).
        dismWrites.Clear();
        var engineStagedPayload = new DebloatEngine(stateDir: _stateDir)
        {
            IsElevatedOverride = true,
            QueryFeatures = () =>
            [
                new OptionalFeatureLiveInfo { FeatureName = "WorkFolders-Client", State = "Disabled" }
            ],
            SetFeatures = changes => dismWrites.AddRange(changes)
        };
        var rbNormal = engineStagedPayload.Rollback(runId: runId, force: false, dryRun: false);
        Assert.Equal(0, rbNormal.ConflictCount);
        Assert.Equal("Restored", Assert.Single(rbNormal.Items).Status);
        Assert.Equal(("WorkFolders-Client", true), Assert.Single(dismWrites));
    }

    [Fact]
    public void Finding7_AiFabricService_SkipsMissingAndPreservesDisabled_UpdatesOnlyAutomatic()
    {
        // Confirm embedded catalog metadata matches the expected WSAIFabricSvc Manual target.
        var defaultEngine = new DebloatEngine();
        var catalogItem = Assert.Single(defaultEngine.Catalog.Items, i => i.Id == "system.manual-ai-fabric-service");
        var catalogOp = Assert.Single(catalogItem.Operations!);
        Assert.Equal("HKLM", catalogOp.Hive);
        Assert.Equal(@"SYSTEM\CurrentControlSet\Services\WSAIFabricSvc", catalogOp.SubKey);
        Assert.Equal("Start", catalogOp.ValueName);
        Assert.Equal("DWord", catalogOp.ValueKind);
        Assert.Equal(3, catalogOp.DesiredValue.GetInt32());

        const string serviceSubKey = @"SYSTEM\CurrentControlSet\Services\WSAIFabricSvc";
        var catalogPath = Path.Combine(_tempDir, "finding7-catalog.json");
        File.WriteAllText(catalogPath, """
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "system.manual-ai-fabric-service",
                  "title": "Switch Windows AI Fabric Service (WSAIFabricSvc) from Automatic to Manual",
                  "category": "system",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "RebootRecommended",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "rollbackNotes": "Test",
                  "operations": [
                    {
                      "hive": "HKLM",
                      "subKey": "SYSTEM\\CurrentControlSet\\Services\\WSAIFabricSvc",
                      "valueName": "Start",
                      "valueKind": "DWord",
                      "desiredValue": 3
                    }
                  ]
                }
              ]
            }
            """);

        bool keyExists = false;
        bool valueExists = false;
        string? startValue = null;
        int writeCount = 0;

        DebloatEngine CreateMockEngine() => new(stateDir: _stateDir, catalogPath: catalogPath)
        {
            IsElevatedOverride = true,
            ReadRegistry = (hive, subKey, valueName) =>
            {
                Assert.Equal("HKLM", hive);
                Assert.Equal(serviceSubKey, subKey);
                Assert.Equal("Start", valueName);
                return new RegistryValueSnapshot
                {
                    Hive = hive,
                    SubKey = subKey,
                    FullPath = $"{hive}:\\{subKey}",
                    ValueName = valueName,
                    KeyExists = keyExists,
                    ExistingAncestorSubKey = keyExists ? subKey : @"SYSTEM\CurrentControlSet\Services",
                    ValueExists = keyExists && valueExists,
                    Kind = keyExists && valueExists ? "DWord" : "None",
                    ValueSerialized = keyExists && valueExists ? startValue : null,
                    IntValue = keyExists && valueExists && long.TryParse(startValue, out var parsed) ? parsed : null
                };
            },
            WriteRegistry = (hive, subKey, valueName, kind, serialized) =>
            {
                Assert.Equal("HKLM", hive);
                Assert.Equal(serviceSubKey, subKey);
                Assert.Equal("Start", valueName);
                Assert.Equal("DWord", kind);
                writeCount++;
                keyExists = true;
                valueExists = true;
                startValue = serialized;
            }
        };

        var engine = CreateMockEngine();

        // 1. Absent service key -> compliant no-op, never creates the missing service key.
        keyExists = false;
        valueExists = false;
        startValue = null;
        writeCount = 0;

        var scanAbsent = Assert.Single(engine.Scan(itemIds: ["system.manual-ai-fabric-service"]).Items);
        Assert.True(scanAbsent.Compliant);
        var planAbsent = Assert.Single(engine.Plan(itemIds: ["system.manual-ai-fabric-service"]).Items);
        Assert.False(planAbsent.WillChange);
        Assert.Contains("not present", Assert.Single(planAbsent.Targets).Action, StringComparison.OrdinalIgnoreCase);

        var applyAbsent = engine.Apply(itemIds: ["system.manual-ai-fabric-service"], runId: "f7-absent");
        Assert.False(applyAbsent.AnyChanged);
        Assert.Equal(0, writeCount);
        Assert.False(keyExists);
        Assert.Equal("NotPresent", Assert.Single(Assert.Single(applyAbsent.Items).Operations!).Status);

        // 1b. Key exists without Start value -> still treated as absent and never written.
        keyExists = true;
        valueExists = false;
        startValue = null;
        var applyNoStart = engine.Apply(itemIds: ["system.manual-ai-fabric-service"], runId: "f7-no-start");
        Assert.False(applyNoStart.AnyChanged);
        Assert.Equal(0, writeCount);
        Assert.False(valueExists);
        Assert.Equal("NotPresent", Assert.Single(Assert.Single(applyNoStart.Items).Operations!).Status);

        // 2. Disabled (Start = 4) -> preserved as disabled, never changed back to Manual (3).
        keyExists = true;
        valueExists = true;
        startValue = "4";
        writeCount = 0;

        var scanDisabled = Assert.Single(engine.Scan(itemIds: ["system.manual-ai-fabric-service"]).Items);
        Assert.True(scanDisabled.Compliant);
        var planDisabled = Assert.Single(engine.Plan(itemIds: ["system.manual-ai-fabric-service"]).Items);
        Assert.False(planDisabled.WillChange);
        Assert.Contains("disabled", Assert.Single(planDisabled.Targets).Action, StringComparison.OrdinalIgnoreCase);

        var applyDisabled = engine.Apply(itemIds: ["system.manual-ai-fabric-service"], runId: "f7-disabled");
        Assert.False(applyDisabled.AnyChanged);
        Assert.Equal(0, writeCount);
        Assert.Equal("4", startValue);
        Assert.Equal("AlreadyCompliant", Assert.Single(Assert.Single(applyDisabled.Items).Operations!).Status);

        // 3. Manual (Start = 3) -> already compliant, no write.
        startValue = "3";
        writeCount = 0;

        Assert.True(Assert.Single(engine.Scan(itemIds: ["system.manual-ai-fabric-service"]).Items).Compliant);
        Assert.False(Assert.Single(engine.Plan(itemIds: ["system.manual-ai-fabric-service"]).Items).WillChange);
        var applyManual = engine.Apply(itemIds: ["system.manual-ai-fabric-service"], runId: "f7-manual");
        Assert.False(applyManual.AnyChanged);
        Assert.Equal(0, writeCount);
        Assert.Equal("3", startValue);
        Assert.Equal("AlreadyCompliant", Assert.Single(Assert.Single(applyManual.Items).Operations!).Status);

        // 4. Automatic (Start = 2) -> switched to Manual (3) and rolls back cleanly to Automatic (2).
        startValue = "2";
        writeCount = 0;

        Assert.False(Assert.Single(engine.Scan(itemIds: ["system.manual-ai-fabric-service"]).Items).Compliant);
        var planAuto = Assert.Single(engine.Plan(itemIds: ["system.manual-ai-fabric-service"]).Items);
        Assert.True(planAuto.WillChange);
        Assert.Equal("Set DWord=3", Assert.Single(planAuto.Targets).Action);

        var applyAuto = engine.Apply(itemIds: ["system.manual-ai-fabric-service"], runId: "f7-auto");
        Assert.True(applyAuto.AnyChanged);
        Assert.Equal(1, writeCount);
        Assert.Equal("3", startValue);
        var autoOp = Assert.Single(Assert.Single(applyAuto.Items).Operations!);
        Assert.True(autoOp.Changed);
        Assert.Equal("Applied", autoOp.Status);
        Assert.Equal("2", autoOp.OriginalValue);
        Assert.Equal("3", autoOp.AppliedValue);

        var rbAuto = engine.Rollback(runId: "f7-auto", force: false, dryRun: false);
        Assert.Equal(0, rbAuto.ConflictCount);
        Assert.Equal("Restored", Assert.Single(rbAuto.Items).Status);
        Assert.Equal("2", startValue);
    }

    [Fact]
    public void Finding10_LegacyMediaPlayer_ResolvesAndAppliesDeterministically_InBothOrders()
    {
        var defaultEngine = new DebloatEngine();
        const string featId = "features.disable-windows-media-player-legacy";
        const string capId = "capabilities.remove-legacy-player";

        var forward = defaultEngine.ResolveItems(itemIds: [featId, capId]).Select(i => i.Id).ToArray();
        var reversed = defaultEngine.ResolveItems(itemIds: [capId, featId]).Select(i => i.Id).ToArray();

        Assert.Equal(new[] { featId, capId }, forward);
        Assert.Equal(new[] { featId, capId }, reversed);

        // Only this pair has a dependency. Other DISM operations keep their order.
        var allResolved = defaultEngine.ResolveItems(profileId: "all");
        int featureIndex = allResolved.FindIndex(i => i.Id == featId);
        Assert.True(featureIndex >= 0 && featureIndex < allResolved.FindIndex(i => i.Id == capId));
        string[] independent = [capId, "features.disable-recall"];
        Assert.Equal(independent, defaultEngine.ResolveItems(itemIds: independent).Select(item => item.Id));

        // Non-DISM explicit item order remains stable.
        var uiCustom = defaultEngine.ResolveItems(itemIds: ["ui.hide-taskview-button", "ui.hide-taskbar-search"]).Select(i => i.Id).ToArray();
        Assert.Equal(new[] { "ui.hide-taskview-button", "ui.hide-taskbar-search" }, uiCustom);

        // End-to-end Plan + Apply execution order for both permutations.
        var catalogPath = Path.Combine(_tempDir, "finding10-catalog.json");
        File.WriteAllText(catalogPath, """
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "capabilities.remove-legacy-player",
                  "title": "Remove Windows Media Player Legacy installation files",
                  "category": "capabilities",
                  "kind": "windows-capability",
                  "risk": "high",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "RebootRecommended",
                  "rollbackMethod": "ReinstallCapability",
                  "capabilityOperations": [
                    { "capabilityPattern": "Media.WindowsMediaPlayer~~~~0.0.12.0", "desiredState": "NotPresent" }
                  ]
                },
                {
                  "id": "features.disable-windows-media-player-legacy",
                  "title": "Disable legacy Windows Media Player 12 optional feature",
                  "category": "features",
                  "kind": "optional-feature",
                  "risk": "low",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 10000,
                  "rebootRequirement": "RebootRecommended",
                  "rollbackMethod": "RestoreOptionalFeature",
                  "featureOperations": [
                    { "featureName": "WindowsMediaPlayer", "desiredState": "Disabled" }
                  ]
                }
              ]
            }
            """);

        foreach (var (runName, selection) in new[]
        {
            ("f10-cap-first", new[] { capId, featId }),
            ("f10-feat-first", new[] { featId, capId })
        })
        {
            var dismSequence = new List<string>();
            var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: catalogPath)
            {
                IsElevatedOverride = true,
                QueryFeatures = () => [new OptionalFeatureLiveInfo { FeatureName = "WindowsMediaPlayer", State = "Enabled" }],
                SetFeatures = changes =>
                {
                    foreach (var (name, enable) in changes)
                        dismSequence.Add($"Feature:{name}:{enable}");
                },
                QueryCapabilities = () => [new WindowsCapabilityLiveInfo { Name = "Media.WindowsMediaPlayer~~~~0.0.12.0", State = "Installed" }],
                RemoveCapabilities = caps =>
                {
                    foreach (var name in caps)
                        dismSequence.Add($"Capability:{name}");
                }
            };

            var plan = engine.Plan(itemIds: selection);
            Assert.Equal(new[] { featId, capId }, plan.Items.Select(p => p.Id).ToArray());

            var apply = engine.Apply(itemIds: selection, runId: runName, confirmedPlan: plan);
            Assert.False(apply.HasFailures);
            Assert.Equal(new[] { featId, capId }, apply.Items.Select(i => i.Id).ToArray());
            Assert.Equal(
                new[]
                {
                    "Feature:WindowsMediaPlayer:False",
                    "Capability:Media.WindowsMediaPlayer~~~~0.0.12.0"
                },
                dismSequence.ToArray());
        }
    }

    [Fact]
    public void Finding12_SharedChangedTarget_RefusesPartialRollbackInBothOrders_AndAllowsFullRollback()
    {
        var sharedSubKey = $@"{_regRoot}\SharedPolicies\System";
        var uniqueASubKey = $@"{_regRoot}\SharedPolicies\ItemA";
        var uniqueBSubKey = $@"{_regRoot}\SharedPolicies\ItemB";
        var cloudSubKey = $@"{_regRoot}\SharedPolicies\CloudContent";

        var catalogPath = Path.Combine(_tempDir, "finding12-catalog.json");
        File.WriteAllText(catalogPath, $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.shared-first",
                  "title": "Shared writer A",
                  "category": "privacy",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(uniqueASubKey)}}, "valueName": "UniqueA", "valueKind": "DWord", "desiredValue": 0 },
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(sharedSubKey)}}, "valueName": "PublishUserActivities", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                },
                {
                  "id": "test.shared-second",
                  "title": "Shared writer B",
                  "category": "system",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(uniqueBSubKey)}}, "valueName": "UniqueB", "valueKind": "DWord", "desiredValue": 0 },
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(sharedSubKey)}}, "valueName": "PublishUserActivities", "valueKind": "DWord", "desiredValue": 0 }
                  ]
                },
                {
                  "id": "test.cloud-multi",
                  "title": "Cloud multi-op item",
                  "category": "privacy",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(cloudSubKey)}}, "valueName": "OtherFlag", "valueKind": "DWord", "desiredValue": 0 },
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(cloudSubKey)}}, "valueName": "DisableConsumerAccountStateContent", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                },
                {
                  "id": "test.cloud-single",
                  "title": "Cloud single-op item",
                  "category": "privacy",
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
                    { "hive": "HKCU", "subKey": {{JsonSerializer.Serialize(cloudSubKey)}}, "valueName": "DisableConsumerAccountStateContent", "valueKind": "DWord", "desiredValue": 1 }
                  ]
                }
              ]
            }
            """);

        var engine = new DebloatEngine(stateDir: _stateDir, catalogPath: catalogPath);

        // Test BOTH apply orders: [first, second] and [second, first].
        foreach (var (runId, applyOrder) in new[]
        {
            ("f12-order-ab", new[] { "test.shared-first", "test.shared-second" }),
            ("f12-order-ba", new[] { "test.shared-second", "test.shared-first" })
        })
        {
            RegistryEngine.WriteValue("HKCU", sharedSubKey, "PublishUserActivities", "DWord", "1");
            RegistryEngine.WriteValue("HKCU", uniqueASubKey, "UniqueA", "DWord", "1");
            RegistryEngine.WriteValue("HKCU", uniqueBSubKey, "UniqueB", "DWord", "1");

            var apply = engine.Apply(itemIds: applyOrder, runId: runId);
            Assert.False(apply.HasFailures);
            Assert.Equal("0", RegistryEngine.ReadState("HKCU", sharedSubKey, "PublishUserActivities").ValueSerialized);

            var writerId = applyOrder[0];
            var secondId = applyOrder[1];

            // Confirm snapshot recorded first writer as Changed=true and second as AlreadyCompliant.
            var writerOp = Assert.Single(apply.Items.Single(i => i.Id == writerId).Operations!, o => o.ValueName == "PublishUserActivities");
            var secondOp = Assert.Single(apply.Items.Single(i => i.Id == secondId).Operations!, o => o.ValueName == "PublishUserActivities");
            Assert.True(writerOp.Changed);
            Assert.Equal("Applied", writerOp.Status);
            Assert.False(secondOp.Changed);
            Assert.Equal("AlreadyCompliant", secondOp.Status);

            // 1. Partial rollback of the FIRST WRITER alone -> refused with actionable conflict guidance (preview, normal, forced).
            foreach (var (dryRun, force) in new[] { (true, false), (false, false), (false, true) })
            {
                var rbWriter = engine.Rollback(runId: runId, dryRun: dryRun, force: force, itemIds: [writerId]);
                Assert.Equal(1, rbWriter.ConflictCount);
                Assert.Equal(2, CliCommandParser.GetRollbackExitCode(rbWriter));
                var rbItem = Assert.Single(rbWriter.Items);
                Assert.Equal("Conflict", rbItem.Status);
                Assert.False(rbItem.CanForce);
                var conflictOp = Assert.Single(rbItem.Operations!, o => o.FullPath.EndsWith("PublishUserActivities", StringComparison.OrdinalIgnoreCase));
                Assert.Equal("Conflict", conflictOp.Status);
                Assert.True(conflictOp.ForceBlocked);
                Assert.Null(conflictOp.ExpectedKind);
                Assert.Contains(secondId, conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains(runId, conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"--item {writerId}", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"--item {secondId}", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains("full rollback", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);

                // Shared target MUST remain untouched at applied value ("0").
                Assert.Equal("0", RegistryEngine.ReadState("HKCU", sharedSubKey, "PublishUserActivities").ValueSerialized);
            }

            // 2. Partial rollback of the SECOND (AlreadyCompliant) item alone -> ALSO refused with actionable conflict guidance.
            foreach (var (dryRun, force) in new[] { (true, false), (false, false), (false, true) })
            {
                var rbSecond = engine.Rollback(runId: runId, dryRun: dryRun, force: force, itemIds: [secondId]);
                Assert.Equal(1, rbSecond.ConflictCount);
                Assert.Equal(2, CliCommandParser.GetRollbackExitCode(rbSecond));
                var rbItem = Assert.Single(rbSecond.Items);
                Assert.Equal("Conflict", rbItem.Status);
                Assert.False(rbItem.CanForce);
                var conflictOp = Assert.Single(rbItem.Operations!, o => o.FullPath.EndsWith("PublishUserActivities", StringComparison.OrdinalIgnoreCase));
                Assert.Equal("Conflict", conflictOp.Status);
                Assert.True(conflictOp.ForceBlocked);
                Assert.Null(conflictOp.ExpectedKind);
                Assert.Contains(writerId, conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains(runId, conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"--item {writerId}", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"--item {secondId}", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.Contains("full rollback", conflictOp.Message ?? "", StringComparison.OrdinalIgnoreCase);

                // Shared target MUST remain untouched at applied value ("0").
                Assert.Equal("0", RegistryEngine.ReadState("HKCU", sharedSubKey, "PublishUserActivities").ValueSerialized);
            }

            // 3. Full rollback succeeds cleanly with 0 conflicts and restores shared + unique targets.
            var rbFull = engine.Rollback(runId: runId, dryRun: false, force: false);
            Assert.Equal(0, rbFull.ConflictCount);
            Assert.Equal(0, CliCommandParser.GetRollbackExitCode(rbFull));
            foreach (var id in applyOrder)
                Assert.Equal(0, engine.Rollback(runId: runId, itemIds: [id]).ConflictCount);
            Assert.Equal("1", RegistryEngine.ReadState("HKCU", sharedSubKey, "PublishUserActivities").ValueSerialized);
            Assert.Equal("1", RegistryEngine.ReadState("HKCU", uniqueASubKey, "UniqueA").ValueSerialized);
            Assert.Equal("1", RegistryEngine.ReadState("HKCU", uniqueBSubKey, "UniqueB").ValueSerialized);
        }

        // 4. Confirmed-plan GUI flow where second single-op item is SkippedByPlan ("Covered by ..."):
        //    partial rollback of EITHER item is refused, while rolling back both items together succeeds.
        RegistryEngine.WriteValue("HKCU", cloudSubKey, "OtherFlag", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", cloudSubKey, "DisableConsumerAccountStateContent", "DWord", "0");

        var cloudPlan = engine.Plan(itemIds: ["test.cloud-multi", "test.cloud-single"]);
        Assert.False(cloudPlan.Items.Single(i => i.Id == "test.cloud-single").WillChange);
        var cloudApply = engine.Apply(itemIds: ["test.cloud-multi", "test.cloud-single"], runId: "f12-covered", confirmedPlan: cloudPlan);
        Assert.Equal("SkippedByPlan", cloudApply.Items.Single(i => i.Id == "test.cloud-single").Status);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", cloudSubKey, "DisableConsumerAccountStateContent").ValueSerialized);

        var rbMultiOnly = engine.Rollback(runId: "f12-covered", dryRun: false, force: true, itemIds: ["test.cloud-multi"]);
        Assert.Equal(1, rbMultiOnly.ConflictCount);
        Assert.Equal("Conflict", Assert.Single(rbMultiOnly.Items).Status);
        Assert.Contains("test.cloud-single", Assert.Single(rbMultiOnly.Items).Note ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", cloudSubKey, "DisableConsumerAccountStateContent").ValueSerialized);

        var rbSingleOnly = engine.Rollback(runId: "f12-covered", dryRun: false, force: true, itemIds: ["test.cloud-single"]);
        Assert.Equal(1, rbSingleOnly.ConflictCount);
        Assert.Equal("Conflict", Assert.Single(rbSingleOnly.Items).Status);
        Assert.Contains("test.cloud-multi", Assert.Single(rbSingleOnly.Items).Note ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", cloudSubKey, "DisableConsumerAccountStateContent").ValueSerialized);

        var rbBoth = engine.Rollback(runId: "f12-covered", dryRun: false, force: false, itemIds: ["test.cloud-multi", "test.cloud-single"]);
        Assert.Equal(0, rbBoth.ConflictCount);
        Assert.Equal("0", RegistryEngine.ReadState("HKCU", cloudSubKey, "DisableConsumerAccountStateContent").ValueSerialized);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", cloudSubKey, "OtherFlag").ValueSerialized);

        // 5. Shared target that was ALREADY compliant before Apply (never changed) does NOT conflict on partial rollback.
        RegistryEngine.WriteValue("HKCU", sharedSubKey, "PublishUserActivities", "DWord", "0");
        RegistryEngine.WriteValue("HKCU", uniqueASubKey, "UniqueA", "DWord", "1");
        RegistryEngine.WriteValue("HKCU", uniqueBSubKey, "UniqueB", "DWord", "1");

        var unchangedApply = engine.Apply(itemIds: ["test.shared-first", "test.shared-second"], runId: "f12-unchanged-shared");
        Assert.All(unchangedApply.Items, item =>
            Assert.False(item.Operations!.Single(o => o.ValueName == "PublishUserActivities").Changed));

        var rbUnchangedPartial = engine.Rollback(runId: "f12-unchanged-shared", dryRun: false, force: false, itemIds: ["test.shared-first"]);
        Assert.Equal(0, rbUnchangedPartial.ConflictCount);
        Assert.Equal("Restored", Assert.Single(rbUnchangedPartial.Items).Status);
        Assert.Equal("1", RegistryEngine.ReadState("HKCU", uniqueASubKey, "UniqueA").ValueSerialized);
        Assert.Equal("0", RegistryEngine.ReadState("HKCU", sharedSubKey, "PublishUserActivities").ValueSerialized);
    }

    private static void CreateShortcutFile(string lnkPath, string targetPath)
    {
        object? linkObj = null;
        try
        {
            linkObj = new TestShellLinkComObject();
            var link = (ITestShellLinkW)linkObj;
            link.SetPath(targetPath);
            ((ITestPersistFile)linkObj).Save(lnkPath, true);
        }
        finally
        {
            if (linkObj is not null) Marshal.ReleaseComObject(linkObj);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class TestShellLinkComObject { }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITestPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITestShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
