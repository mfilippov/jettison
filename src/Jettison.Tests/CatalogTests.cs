using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class CatalogTests
{
    [Fact]
    public void EmbeddedCatalogAndProfiles_LoadCleanly()
    {
        var cat = CatalogLoader.LoadCatalog();
        var profs = CatalogLoader.LoadProfiles();
        var notices = CatalogLoader.LoadThirdPartyNotices();

        Assert.Equal(1, cat.SchemaVersion);
        Assert.Equal(122, cat.Items.Count);
        Assert.Equal(16, profs.Profiles.Count);
        Assert.Contains("Win11Debloat", notices);
        Assert.Contains("Sophia Script", notices);
        Assert.Contains("WinUtil", notices);
    }

    [Fact]
    public void EveryCatalogItem_HasValidSchemaAndMitProvenance()
    {
        var cat = CatalogLoader.LoadCatalog();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in cat.Items)
        {
            Assert.True(seenIds.Add(item.Id), $"Duplicate item id: {item.Id}");
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.Contains(item.Category, new[] { "ui", "privacy", "edge", "tasks", "features", "capabilities", "hardening", "dev", "system", "appx", "appx-optional", "appx-xbox", "appx-media" });
            Assert.Contains(item.Kind, new[] { "registry", "scheduled-task", "optional-feature", "windows-capability", "start-pins", "appx" });
            Assert.False(string.IsNullOrWhiteSpace(item.Scope));
            Assert.False(string.IsNullOrWhiteSpace(item.RollbackMethod));
            if (item.Source is not null)
            {
                Assert.Equal("MIT", item.Source.License);
                Assert.False(string.IsNullOrWhiteSpace(item.Source.Repo));
                if (!string.IsNullOrWhiteSpace(item.Source.Commit))
                    Assert.Equal(40, item.Source.Commit.Length);
            }

            if (item.Category == "ui")
            {
                Assert.False(item.RequiresElevation, $"UI item {item.Id} must not require elevation");
                Assert.All(item.Operations!, op => Assert.Equal("HKCU", op.Hive));
            }

            if (item.Kind == "registry")
            {
                Assert.Equal("RestoreRegistrySnapshot", item.RollbackMethod);
                Assert.NotNull(item.Operations);
                Assert.NotEmpty(item.Operations!);
                foreach (var op in item.Operations!)
                {
                    Assert.Contains(op.Hive, new[] { "HKCU", "HKLM" });
                    Assert.False(string.IsNullOrWhiteSpace(op.SubKey));
                    bool allowDefaultUnnamed = op.SubKey.EndsWith("\\InprocServer32", StringComparison.OrdinalIgnoreCase);
                    if (!allowDefaultUnnamed)
                        Assert.False(string.IsNullOrWhiteSpace(op.ValueName));
                    _ = RegistryEngine.ParseKind(op.ValueKind);
                    _ = RegistryEngine.SerializeDesiredValue(op);
                }
            }
            else if (item.Kind == "scheduled-task")
            {
                Assert.Equal("RestoreScheduledTaskSnapshot", item.RollbackMethod);
                Assert.NotNull(item.TaskOperations);
                Assert.NotEmpty(item.TaskOperations!);
                foreach (var t in item.TaskOperations!)
                {
                    Assert.False(string.IsNullOrWhiteSpace(t.TaskPath));
                    Assert.False(string.IsNullOrWhiteSpace(t.TaskName));
                    Assert.Contains(t.DesiredState, new[] { "Disabled", "Enabled" });
                }
            }
            else if (item.Kind == "optional-feature")
            {
                Assert.Equal("RestoreOptionalFeature", item.RollbackMethod);
                Assert.True(item.RequiresElevation, $"Optional feature {item.Id} must require elevation");
                Assert.NotNull(item.FeatureOperations);
                Assert.NotEmpty(item.FeatureOperations!);
                foreach (var f in item.FeatureOperations!)
                {
                    Assert.False(string.IsNullOrWhiteSpace(f.FeatureName));
                    Assert.Contains(f.DesiredState, new[] { "Disabled", "Enabled" });
                }
            }
            else if (item.Kind == "windows-capability")
            {
                Assert.Equal("ReinstallCapability", item.RollbackMethod);
                Assert.True(item.RequiresElevation, $"Capability {item.Id} must require elevation");
                Assert.NotNull(item.CapabilityOperations);
                Assert.NotEmpty(item.CapabilityOperations!);
                foreach (var c in item.CapabilityOperations!)
                {
                    Assert.False(string.IsNullOrWhiteSpace(c.CapabilityPattern));
                    Assert.Contains(c.DesiredState, new[] { "NotPresent", "Installed" });
                }
            }
            else if (item.Kind == "start-pins")
            {
                Assert.Equal("RestoreStartPinsBackup", item.RollbackMethod);
                Assert.True(item.RequiresElevation, $"Start pins item {item.Id} must require elevation");
            }
            else
            {
                Assert.Equal("ReinstallRequired", item.RollbackMethod);
                Assert.False(string.IsNullOrWhiteSpace(item.PackageName));
                Assert.False(string.IsNullOrWhiteSpace(item.StoreId));
                Assert.False(string.IsNullOrWhiteSpace(item.WinGetId));
            }
        }
    }

    [Theory]
    [InlineData("smoke", 3)]
    [InlineData("ui-safe", 12)]
    [InlineData("privacy-safe", 15)]
    [InlineData("edge-clean", 5)]
    [InlineData("tasks-clean", 5)]
    [InlineData("features-clean", 8)]
    [InlineData("capabilities-clean", 9)]
    [InlineData("hardening", 12)]
    [InlineData("dev-tweaks", 12)]
    [InlineData("apps-safe", 9)]
    [InlineData("apps-optional", 11)]
    [InlineData("no-xbox", 6)]
    [InlineData("no-media-apps", 5)]
    [InlineData("recommended", 46)]
    [InlineData("lean", 70)]
    [InlineData("all", 122)]
    public void Profiles_ResolveToExpectedItemCounts(string profileId, int expectedCount)
    {
        var engine = new DebloatEngine();
        var resolved = engine.ResolveItems(profileId: profileId);
        Assert.Equal(expectedCount, resolved.Count);
        Assert.Equal(expectedCount, resolved.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ScheduledTaskEngine_WildcardAndStateEvaluation_WorksCleanly()
    {
        var live = new List<ScheduledTaskLiveInfo>
        {
            new() { TaskPath = "\\", TaskName = "MicrosoftEdgeUpdateTaskMachineCore{1234}", State = "Ready" },
            new() { TaskPath = "\\", TaskName = "MicrosoftEdgeUpdateTaskMachineUA{5678}", State = "Disabled" },
            new() { TaskPath = "\\Microsoft\\Windows\\Maps\\", TaskName = "MapsUpdateTask", State = "Running" }
        };

        var specs = new List<ScheduledTaskOperationSpec>
        {
            new() { TaskPath = "\\", TaskName = "MicrosoftEdgeUpdateTaskMachine*", DesiredState = "Disabled" },
            new() { TaskPath = "\\Microsoft\\Windows\\Maps", TaskName = "MapsUpdateTask", DesiredState = "Disabled" },
            new() { TaskPath = "\\Microsoft\\Windows\\Maps\\", TaskName = "NonExistentTask", DesiredState = "Disabled" }
        };

        var res = ScheduledTaskEngine.EvaluateOperations(specs, live);
        Assert.Equal(4, res.Count);
        Assert.False(res[0].Compliant); // Core Ready -> Disabled
        Assert.True(res[1].Compliant);  // UA already Disabled
        Assert.False(res[2].Compliant); // MapsUpdateTask Running -> Disabled
        Assert.True(res[3].Compliant);  // Missing task is compliant when desired Disabled
        Assert.False(res[3].Exists);
    }

    [Fact]
    public void OptionalFeatureEngine_StateEvaluationAndAdminFallback_WorksCleanly()
    {
        var live = new List<OptionalFeatureLiveInfo>
        {
            new() { FeatureName = "WorkFolders-Client", State = "Enabled" },
            new() { FeatureName = "Recall", State = "DisabledWithPayloadRemoved" },
            new() { FeatureName = "Printing-XPSServices-Features", State = "Disabled" }
        };

        var specs = new List<OptionalFeatureOperationSpec>
        {
            new() { FeatureName = "WorkFolders-Client", DesiredState = "Disabled" },
            new() { FeatureName = "Recall", DesiredState = "Disabled" },
            new() { FeatureName = "Printing-XPSServices-Features", DesiredState = "Disabled" },
            new() { FeatureName = "NotInstalledOnEdition", DesiredState = "Disabled" }
        };

        var eval = OptionalFeatureEngine.EvaluateOperations(specs, live);
        Assert.Equal(4, eval.Count);
        Assert.False(eval[0].Compliant);
        Assert.True(eval[1].Compliant);
        Assert.True(eval[2].Compliant);
        Assert.True(eval[3].Compliant);
        Assert.False(eval[3].Exists);

        var unavail = OptionalFeatureEngine.EvaluateOperations(specs, [], queryUnavailable: true);
        Assert.All(unavail, r =>
        {
            Assert.Equal("RequiresAdmin", r.CurrentState);
            Assert.False(r.Compliant);
        });
    }

    [Fact]
    public void StartupAppsEngine_ApprovedBinaryFormatAndTempRegistryToggle_WorksCleanly()
    {
        Assert.True(StartupAppsEngine.IsApprovedEnabled(null));
        Assert.True(StartupAppsEngine.IsApprovedEnabled(StartupAppsEngine.BuildApprovedBytes(true)));
        Assert.False(StartupAppsEngine.IsApprovedEnabled(StartupAppsEngine.BuildApprovedBytes(false)));

        var disabledBytes = StartupAppsEngine.BuildApprovedBytes(false, new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(12, disabledBytes.Length);
        Assert.Equal(0x03, disabledBytes[0]);
        Assert.NotEqual(0L, BitConverter.ToInt64(disabledBytes, 4));

        var tempKey = $@"Software\JettisonTest\{Guid.NewGuid():N}\StartupApproved";
        try
        {
            StartupAppsEngine.SetEnabled("HKCU", tempKey, "TestApp", false);
            var st1 = RegistryEngine.ReadState("HKCU", tempKey, "TestApp");
            Assert.True(st1.ValueExists);
            Assert.Equal("Binary", st1.Kind);
            Assert.False(StartupAppsEngine.IsApprovedEnabled(Convert.FromBase64String(st1.ValueSerialized!)));

            StartupAppsEngine.SetEnabled("HKCU", tempKey, "TestApp", true);
            var st2 = RegistryEngine.ReadState("HKCU", tempKey, "TestApp");
            Assert.True(StartupAppsEngine.IsApprovedEnabled(Convert.FromBase64String(st2.ValueSerialized!)));
        }
        finally
        {
            RegistryEngine.RemoveValueAndPruneEmptyKeys("HKCU", tempKey, "TestApp", true, @"Software\JettisonTest");
        }
    }

    [Fact]
    public void RegistryEngine_DefaultUnnamedValue_RoundTripsAndPrunesClsidHierarchy()
    {
        var baseKey = $@"Software\JettisonTest\{Guid.NewGuid():N}";
        var clsidKey = $@"{baseKey}\{{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}}\InprocServer32";
        try
        {
            var before = RegistryEngine.ReadState("HKCU", clsidKey, "");
            Assert.False(before.KeyExists);
            Assert.False(before.ValueExists);

            RegistryEngine.WriteValue("HKCU", clsidKey, "", "String", "");
            var after = RegistryEngine.ReadState("HKCU", clsidKey, "");
            Assert.True(after.KeyExists);
            Assert.True(after.ValueExists);
            Assert.Equal("String", after.Kind);
            Assert.Equal("", after.ValueSerialized);

            var deleted = RegistryEngine.RemoveValueAndPruneEmptyKeys("HKCU", clsidKey, "", true, before.ExistingAncestorSubKey);
            Assert.True(deleted.Count >= 2);
            Assert.False(RegistryEngine.ReadState("HKCU", clsidKey, "").KeyExists);
        }
        finally
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { root?.DeleteSubKeyTree(Path.GetFileName(baseKey), throwOnMissingSubKey: false); } catch { }
        }
    }

    [Fact]
    public void WindowsCapabilityEngine_WildcardAndAdminFallback_WorksCleanly()
    {
        var live = new List<WindowsCapabilityLiveInfo>
        {
            new() { Name = "App.StepsRecorder~~~~0.0.1.0", State = "Installed" },
            new() { Name = "Browser.InternetExplorer~~~~0.0.11.0", State = "NotPresent" }
        };

        var specs = new List<WindowsCapabilityOperationSpec>
        {
            new() { CapabilityPattern = "App.StepsRecorder*", DesiredState = "NotPresent" },
            new() { CapabilityPattern = "Browser.InternetExplorer*", DesiredState = "NotPresent" },
            new() { CapabilityPattern = "VBSCRIPT*", DesiredState = "NotPresent" }
        };

        var eval = WindowsCapabilityEngine.EvaluateOperations(specs, live);
        Assert.Equal(3, eval.Count);
        Assert.False(eval[0].Compliant);
        Assert.Equal("App.StepsRecorder~~~~0.0.1.0", eval[0].FullName);
        Assert.True(eval[1].Compliant);
        Assert.True(eval[2].Compliant);
        Assert.False(eval[2].Exists);

        var unavail = WindowsCapabilityEngine.EvaluateOperations(specs, [], queryUnavailable: true);
        Assert.All(unavail, r =>
        {
            Assert.Equal("RequiresAdmin", r.CurrentState);
            Assert.False(r.Compliant);
        });
    }

    [Fact]
    public void SaveAndLoadPreset_RoundTripsAndFlagsUnknownIds()
    {
        var engine = new DebloatEngine();
        var tmpFile = Path.Combine(Path.GetTempPath(), $"jettison-preset-{Guid.NewGuid():N}.json");
        try
        {
            var saved = engine.SavePreset(tmpFile, "My Custom Build", ["ui.hide-taskbar-search", "dev.enable-long-paths", "ui.hide-taskbar-search", "unknown.fake.item"], "Test preset");
            Assert.Equal(2, saved.ItemIds.Count);
            Assert.Equal("My Custom Build", saved.Name);

            // Inject an unknown item ID directly into JSON to verify tolerant LoadPreset reporting
            var json = File.ReadAllText(tmpFile).Replace("\"dev.enable-long-paths\"", "\"dev.enable-long-paths\", \"future.unknown.tweak\"");
            File.WriteAllText(tmpFile, json);

            var (preset, valid, unknown) = engine.LoadPreset(tmpFile);
            Assert.Equal("My Custom Build", preset.Name);
            Assert.Equal(2, valid.Count);
            Assert.Single(unknown);
            Assert.Equal("future.unknown.tweak", unknown[0]);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public void StartMenuPinsEngine_ApplyAndRollback_RestoresOriginalBytesExact()
    {
        var blank = StartMenuPinsEngine.LoadBlankTemplateBytes();
        Assert.Equal(972, blank.Length);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"jettison-startpins-test-{Guid.NewGuid():N}");
        try
        {
            var runDir = Path.Combine(tempRoot, "run");
            var userBin = Path.Combine(tempRoot, "user", "start2.bin");
            var defaultBin = Path.Combine(tempRoot, "default", "start2.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(userBin)!);

            var originalBytes = new byte[1234];
            for (int i = 0; i < originalBytes.Length; i++) originalBytes[i] = (byte)((i * 37 + 13) & 0xFF);
            File.WriteAllBytes(userBin, originalBytes);
            var origSha = StartMenuPinsEngine.ComputeSha256(originalBytes);

            var before = StartMenuPinsEngine.Scan(userBin, defaultBin, skipRegistry: true);
            Assert.True(before.UserStartBinExists);
            Assert.False(before.Compliant);
            Assert.Equal(origSha, before.UserStartBinSha256);

            var applied = StartMenuPinsEngine.Apply(runDir, isElevated: true, userBinOverride: userBin, defaultBinOverride: defaultBin, skipProcessRestart: true, skipRegistry: true);
            Assert.True(applied.Changed);
            Assert.Equal("Applied", applied.Status);
            Assert.True(applied.DefaultBinWritten);
            Assert.True(File.Exists(applied.BackupFilePath));
            Assert.Equal(blank, File.ReadAllBytes(userBin));
            Assert.Equal(blank, File.ReadAllBytes(defaultBin));

            var afterApply = StartMenuPinsEngine.Scan(userBin, defaultBin, skipRegistry: true);
            Assert.True(afterApply.Compliant);

            var rec = new AppliedItemRecord
            {
                Id = "hardening.clear-start-menu-pins",
                Title = "Clear Start Menu pins",
                Category = "hardening",
                Kind = "start-pins",
                Scope = "CurrentUser+Machine",
                Status = "Applied",
                Changed = true,
                StartPinsRecord = applied
            };

            var dry = StartMenuPinsEngine.Rollback(rec, dryRun: true, skipRegistry: true, skipProcessRestart: true);
            Assert.Equal("WillRestore", dry.Status);

            var rb = StartMenuPinsEngine.Rollback(rec, dryRun: false, skipRegistry: true, skipProcessRestart: true);
            Assert.Equal("Restored", rb.Status);
            Assert.Equal(origSha, StartMenuPinsEngine.ComputeFileSha256(userBin));
            Assert.False(File.Exists(defaultBin));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StartPins_DefaultWriteFailureLeavesUserLayoutIntact()
    {
        var root = Directory.CreateTempSubdirectory("jettison-pins-");
        try
        {
            var user = Path.Combine(root.FullName, "user.bin");
            var seed = Path.Combine(root.FullName, "default.bin");
            File.WriteAllText(user, "user");
            Directory.CreateDirectory(seed);
            Assert.ThrowsAny<IOException>(() => StartMenuPinsEngine.Apply(root.FullName, true, user, seed, true, true));
            Assert.Equal("user", File.ReadAllText(user));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("default")]
    [InlineData("backup")]
    [InlineData("default-backup")]
    public void StartPins_ProtectsBothProfilesAndValidatesBackups(string edit)
    {
        var root = Directory.CreateTempSubdirectory("jettison-pins-");
        try
        {
            var user = Path.Combine(root.FullName, "user.bin");
            var seed = Path.Combine(root.FullName, "default.bin");
            File.WriteAllText(user, "user");
            File.WriteAllText(seed, "seed");
            var state = StartMenuPinsEngine.Apply(root.FullName, true, user, seed, true, true);
            var record = new AppliedItemRecord { StartPinsRecord = state };
            var target = edit switch
            {
                "user" => user,
                "default" => seed,
                "backup" => state.BackupFilePath!,
                _ => state.DefaultBackupFilePath!
            };
            File.WriteAllText(target, "external");
            var userAfter = File.ReadAllBytes(user);
            var seedAfter = File.ReadAllBytes(seed);
            foreach (bool preview in new[] { true, false })
            {
                Assert.Equal("Conflict", StartMenuPinsEngine.Rollback(record, preview, true, true).Status);
                Assert.Equal(userAfter, File.ReadAllBytes(user));
                Assert.Equal(seedAfter, File.ReadAllBytes(seed));
            }
            if (edit.EndsWith("backup", StringComparison.Ordinal))
            {
                Assert.Equal("Conflict", StartMenuPinsEngine.Rollback(record, false, true, true, force: true).Status);
                Assert.Equal(userAfter, File.ReadAllBytes(user));
                Assert.Equal(seedAfter, File.ReadAllBytes(seed));
                File.WriteAllText(target, edit == "backup" ? "user" : "seed");
            }
            Assert.Equal("Restored", StartMenuPinsEngine.Rollback(record, false, true, true, force: true).Status);
            Assert.Equal("user", File.ReadAllText(user));
            Assert.Equal("seed", File.ReadAllText(seed));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void XboxGameSaveTask_HasExpectedCatalogAndProfilePlacement()
    {
        var engine = new DebloatEngine();
        var byId = engine.Catalog.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        var xboxTask = byId["xbox.disable-gamesave-task"];
        Assert.Equal("scheduled-task", xboxTask.Kind);
        Assert.Equal("appx-xbox", xboxTask.Category);
        Assert.Null(xboxTask.Source);
        Assert.NotNull(xboxTask.TaskOperations);
        var taskOp = Assert.Single(xboxTask.TaskOperations!);
        Assert.Equal(@"\Microsoft\XblGameSave\", taskOp.TaskPath);
        Assert.Equal("XblGameSaveTask", taskOp.TaskName);
        Assert.Equal("Disabled", taskOp.DesiredState);

        var noXboxIds = engine.ResolveItems("no-xbox").Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allIds = engine.ResolveItems("all").Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leanIds = engine.ResolveItems("lean").Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recIds = engine.ResolveItems("recommended").Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("xbox.disable-gamesave-task", noXboxIds);
        Assert.Contains("xbox.disable-gamesave-task", allIds);
        Assert.DoesNotContain("xbox.disable-gamesave-task", leanIds);
        Assert.DoesNotContain("xbox.disable-gamesave-task", recIds);
    }

    [Fact]
    public void UnknownProfileOrItem_ThrowsArgumentException()
    {
        var engine = new DebloatEngine();
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(profileId: "does-not-exist"));
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(itemIds: ["no.such.item"]));
    }
}
