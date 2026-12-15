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
        Assert.Equal(150, cat.Items.Count);
        Assert.Equal(17, profs.Profiles.Count);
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
            Assert.Contains(item.Category, new[] { "ui", "privacy", "edge", "tasks", "features", "capabilities", "hardening", "dev", "system", "appx", "appx-optional", "appx-xbox", "appx-media", "onedrive", "local-only" });
            Assert.Contains(item.Kind, new[] { "registry", "scheduled-task", "optional-feature", "windows-capability", "start-pins", "onedrive-uninstall", "system-folder", "accessibility-shortcuts", "appx" });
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
                Assert.Equal("CurrentUser", item.Scope);
                if (item.Kind == "registry")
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
            else if (item.Kind == "onedrive-uninstall")
            {
                Assert.Equal("ReinstallRequired", item.RollbackMethod);
                Assert.Equal("onedrive", item.Category);
                Assert.Equal("CurrentUser", item.Scope);
                Assert.False(item.RequiresElevation);
                Assert.Equal("Microsoft.OneDrive", item.WinGetId);
            }
            else if (item.Kind == "system-folder")
            {
                Assert.Equal("RestoreSystemFolderAttributes", item.RollbackMethod);
                Assert.Equal("Machine", item.Scope);
                Assert.True(item.RequiresElevation, $"SystemFolder item {item.Id} must require elevation");
                Assert.Null(item.Operations);
                Assert.Null(item.TaskOperations);
                Assert.Null(item.FeatureOperations);
                Assert.Null(item.CapabilityOperations);
                Assert.Null(item.PackageName);
            }
            else if (item.Kind == "accessibility-shortcuts")
            {
                Assert.Equal("RestoreAccessibilityShortcuts", item.RollbackMethod);
                Assert.Equal("ui", item.Category);
                Assert.Equal("CurrentUser", item.Scope);
                Assert.False(item.RequiresElevation, $"Accessibility shortcuts item {item.Id} must not require elevation");
                Assert.Null(item.Operations);
                Assert.Null(item.TaskOperations);
                Assert.Null(item.FeatureOperations);
                Assert.Null(item.CapabilityOperations);
                Assert.Null(item.PackageName);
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
    [InlineData("tasks-clean", 7)]
    [InlineData("features-clean", 8)]
    [InlineData("capabilities-clean", 9)]
    [InlineData("hardening", 15)]
    [InlineData("dev-tweaks", 15)]
    [InlineData("apps-safe", 9)]
    [InlineData("apps-optional", 11)]
    [InlineData("no-xbox", 6)]
    [InlineData("no-media-apps", 5)]
    [InlineData("local-only", 14)]
    [InlineData("recommended", 48)]
    [InlineData("lean", 75)]
    [InlineData("all", 150)]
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

            using var journal = new ApplyJournal(tempRoot, "run");
            journal.Save(new ApplyReport { RunId = "run", SnapshotAction = "Incomplete" });
            bool saved = false;
            var applied = StartMenuPinsEngine.Apply(runDir, isElevated: true, userBinOverride: userBin,
                defaultBinOverride: defaultBin, skipProcessRestart: true, skipRegistry: true,
                beforeChange: pending =>
                {
                    Assert.Equal(originalBytes, File.ReadAllBytes(userBin));
                    Assert.Equal(originalBytes, File.ReadAllBytes(pending.BackupFilePath!));
                    Assert.True(pending.Changed);
                    saved = true;
                });
            Assert.True(saved);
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
    public void XboxGameSaveTask_And_OneDriveUninstall_HaveExpectedCatalogAndProfilePlacement()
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

        var oneDrive = byId["onedrive.uninstall-onedrive"];
        Assert.Equal("onedrive-uninstall", oneDrive.Kind);
        Assert.Equal("onedrive", oneDrive.Category);
        Assert.Equal("ReinstallRequired", oneDrive.RollbackMethod);
        Assert.Equal("Microsoft.OneDrive", oneDrive.WinGetId);
        Assert.Contains("setup logs", oneDrive.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("irreversible", oneDrive.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(oneDrive.Source);
        Assert.Equal("ChrisTitusTech/winutil", oneDrive.Source!.Repo);
        Assert.Equal("70c23c80641d7370532af2f619b2842658600842", oneDrive.Source.Commit);
        Assert.Equal("config/tweaks.json", oneDrive.Source.Path);
        Assert.Equal("MIT", oneDrive.Source.License);

        // Opt-in exclusively in 'all' via dedicated category
        foreach (var profile in engine.Profiles.Profiles)
        {
            var ids = engine.ResolveItems(profile.Id).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (profile.Id.Equals("all", StringComparison.OrdinalIgnoreCase))
                Assert.Contains("onedrive.uninstall-onedrive", ids);
            else
                Assert.DoesNotContain("onedrive.uninstall-onedrive", ids);
        }

        // Existing lean OneDrive sync policy stays intact and reversible
        var leanPolicy = byId["system.disable-onedrive-sync-policy"];
        Assert.Equal("registry", leanPolicy.Kind);
        Assert.Equal("RestoreRegistrySnapshot", leanPolicy.RollbackMethod);
        Assert.Contains("system.disable-onedrive-sync-policy", leanIds);
    }

    [Fact]
    public void OneDriveEngine_TrustedSystem32PathValidation_RejectsUserDirectories()
    {
        var fakeSys32 = Path.Combine(Path.GetTempPath(), $"jettison-sys32-{Guid.NewGuid():N}");
        var trusted = Path.Combine(fakeSys32, "OneDriveSetup.exe");
        var userDirExe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "OneDrive", "OneDriveSetup.exe");
        var traversal = Path.Combine(fakeSys32, "..", "OneDriveSetup.exe");
        var nested = Path.Combine(fakeSys32, "sub", "OneDriveSetup.exe");

        Assert.True(OneDriveEngine.IsTrustedSystem32SetupPath(trusted, fakeSys32));
        Assert.False(OneDriveEngine.IsTrustedSystem32SetupPath(userDirExe, fakeSys32));
        Assert.False(OneDriveEngine.IsTrustedSystem32SetupPath(traversal, fakeSys32));
        Assert.False(OneDriveEngine.IsTrustedSystem32SetupPath(nested, fakeSys32));
        Assert.False(OneDriveEngine.IsTrustedSystem32SetupPath(Path.Combine(fakeSys32, "cmd.exe"), fakeSys32));
        Assert.False(OneDriveEngine.IsTrustedSystem32SetupPath("", fakeSys32));
    }

    [Fact]
    public void OneDriveEngine_ScanApplyVerifyAndRollback_WorksWithoutTouchingUserData()
    {
        var root = Directory.CreateTempSubdirectory("jettison-onedrive-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var userDataDir = Path.Combine(root.FullName, "UserProfile", "OneDrive");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive"));
            Directory.CreateDirectory(userDataDir);

            var fakeSetupExe = Path.Combine(fakeSys32, "OneDriveSetup.exe");
            var fakeOneDriveExe = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", "OneDrive.exe");
            var userDoc = Path.Combine(userDataDir, "important.txt");
            File.WriteAllText(userDoc, "keep-my-data");

            // 1. Absent state -> AlreadyCompliant and does not execute setup (even when System32 OneDriveSetup.exe is absent)
            var absent = OneDriveEngine.Scan(fakeOneDriveExe, fakeSys32, uninstallSubKeyOverride: testUninstallBase, isSetupRunningOverride: () => false);
            Assert.False(absent.Installed);
            Assert.False(absent.SetupRunning);
            Assert.True(absent.Compliant);

            bool setupCalled = false;
            var noOp = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => { setupCalled = true; return 0; },
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10);
            Assert.False(noOp.Changed);
            Assert.Equal("AlreadyCompliant", noOp.Status);
            Assert.False(setupCalled);

            // 2. Installed via HKCU uninstall key + OneDrive.exe, missing System32 OneDriveSetup.exe -> SkippedIneligible without executing user-dir setup
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testUninstallBase}\OneDriveSetup.exe", writable: true)!)
            {
                k.SetValue("DisplayName", "Microsoft OneDrive", Microsoft.Win32.RegistryValueKind.String);
                k.SetValue("DisplayVersion", "24.200.0.1", Microsoft.Win32.RegistryValueKind.String);
                k.SetValue("UninstallString", $@"""{fakeLocalAppData}\Microsoft\OneDrive\24.200.0.1\OneDriveSetup.exe"" /uninstall", Microsoft.Win32.RegistryValueKind.String);
            }
            File.WriteAllText(fakeOneDriveExe, "stub");

            var detected = OneDriveEngine.Scan(fakeOneDriveExe, fakeSys32, uninstallSubKeyOverride: testUninstallBase, isSetupRunningOverride: () => false);
            Assert.True(detected.Installed);
            Assert.False(detected.SetupRunning);
            Assert.False(detected.Compliant);
            Assert.True(detected.UninstallKeyPresent);
            Assert.True(detected.OneDriveExeExists);
            Assert.Equal("24.200.0.1", detected.InstalledVersion);
            Assert.False(detected.SetupExeExists);

            bool ineligibleSetupCalled = false;
            var ineligible = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => { ineligibleSetupCalled = true; return 0; },
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10);
            Assert.False(ineligible.Changed);
            Assert.Equal("SkippedIneligible", ineligible.Status);
            Assert.False(ineligibleSetupCalled);
            Assert.Contains("OneDriveSetup.exe", ineligible.Reason ?? "");

            // 3. Present System32 OneDriveSetup.exe, but uninstall does not remove state -> verification throws
            File.WriteAllText(fakeSetupExe, "trusted-stub");
            Assert.Throws<InvalidOperationException>(() => OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => 0,
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 100,
                pollIntervalMs: 10));

            // 4. Successful uninstall via trusted System32 OneDriveSetup.exe /uninstall with async wait + verification
            string? invokedExe = null;
            string? invokedArg = null;
            bool uninstallInvoked = false;
            int postUninstallRunningChecks = 0;
            var applied = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (exe, arg) =>
                {
                    invokedExe = exe;
                    invokedArg = arg;
                    uninstallInvoked = true;
                    return 0;
                },
                isSetupRunningOverride: () =>
                {
                    if (!uninstallInvoked)
                        return false;
                    postUninstallRunningChecks++;
                    if (postUninstallRunningChecks == 1)
                        return true; // Simulate async child OneDriveSetup still finishing
                    using var u = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testUninstallBase, writable: true);
                    u?.DeleteSubKeyTree("OneDriveSetup.exe", throwOnMissingSubKey: false);
                    if (File.Exists(fakeOneDriveExe)) File.Delete(fakeOneDriveExe);
                    return false;
                },
                verifyTimeoutMs: 2000,
                pollIntervalMs: 10);

            Assert.True(applied.Changed);
            Assert.Equal("Applied", applied.Status);
            Assert.Equal(Path.GetFullPath(fakeSetupExe), invokedExe);
            Assert.Equal("/uninstall", invokedArg);
            Assert.True(postUninstallRunningChecks >= 2);
            Assert.NotNull(applied.After);
            Assert.False(applied.After!.Installed);
            Assert.False(applied.After.SetupRunning);
            Assert.True(applied.After.Compliant);
            Assert.Equal("winget install --id Microsoft.OneDrive -e", applied.ReinstallCommand);
            Assert.Equal("keep-my-data", File.ReadAllText(userDoc)); // User data untouched

            // 5. Rollback reporting: ReinstallRequired when absent, Reinstalled when present again, SkippedUnchanged when !Changed
            var rec = new AppliedItemRecord
            {
                Id = "onedrive.uninstall-onedrive",
                Title = "Uninstall Microsoft OneDrive",
                Category = "onedrive",
                Kind = "onedrive-uninstall",
                Scope = "CurrentUser",
                Status = "Applied",
                Changed = true,
                WinGetId = "Microsoft.OneDrive",
                OneDriveRecord = applied
            };

            var rbMissing = OneDriveEngine.Rollback(rec, fakeOneDriveExe, fakeSys32, uninstallSubKeyOverride: testUninstallBase, isSetupRunningOverride: () => false);
            Assert.Equal("ReinstallRequired", rbMissing.Status);
            Assert.Equal("ReinstallRequired", rbMissing.RollbackMethod);
            Assert.Equal("Microsoft.OneDrive", rbMissing.WinGetId);
            Assert.Equal("winget install --id Microsoft.OneDrive -e", rbMissing.ReinstallCommand);
            Assert.False(rbMissing.CurrentUserInstalledNow);

            // Re-present via OneDrive.exe alone -> detected as Reinstalled
            File.WriteAllText(fakeOneDriveExe, "reinstalled");
            var rbBack = OneDriveEngine.Rollback(rec, fakeOneDriveExe, fakeSys32, uninstallSubKeyOverride: testUninstallBase, isSetupRunningOverride: () => false);
            Assert.Equal("Reinstalled", rbBack.Status);
            Assert.True(rbBack.CurrentUserInstalledNow);

            var unchangedRec = new AppliedItemRecord
            {
                Id = "onedrive.uninstall-onedrive",
                Title = "Uninstall Microsoft OneDrive",
                Category = "onedrive",
                Kind = "onedrive-uninstall",
                Status = "AlreadyCompliant",
                Changed = false
            };
            var rbSkip = OneDriveEngine.Rollback(unchangedRec, fakeOneDriveExe, fakeSys32, uninstallSubKeyOverride: testUninstallBase, isSetupRunningOverride: () => false);
            Assert.Equal("SkippedUnchanged", rbSkip.Status);
        }
        finally
        {
            using var rootKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            var guidSegment = testUninstallBase.Split('\\')[2];
            try { rootKey?.DeleteSubKeyTree(guidSegment, throwOnMissingSubKey: false); } catch { }
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Fact]
    public void OneDriveEngine_FirstSignInSetupRunning_NeverReportsCompliantAndWaitsBeforeUninstall()
    {
        var root = Directory.CreateTempSubdirectory("jettison-onedrive-signin-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive"));

            var fakeSetupExe = Path.Combine(fakeSys32, "OneDriveSetup.exe");
            var fakeOneDriveExe = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", "OneDrive.exe");

            // A. First sign-in: OneDriveSetup is running while HKCU key and OneDrive.exe are absent -> NOT compliant
            var runningScan = OneDriveEngine.Scan(
                fakeOneDriveExe,
                fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => true);
            Assert.False(runningScan.Installed);
            Assert.True(runningScan.SetupRunning);
            Assert.False(runningScan.Compliant);

            // B. Apply waits for running setup; if setup finishes without installing -> AlreadyCompliant
            int waitChecksNoInstall = 0;
            bool calledNoInstall = false;
            var resNoInstall = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => { calledNoInstall = true; return 0; },
                isSetupRunningOverride: () => ++waitChecksNoInstall == 1,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10);
            Assert.Equal("AlreadyCompliant", resNoInstall.Status);
            Assert.False(resNoInstall.Changed);
            Assert.False(calledNoInstall);
            Assert.True(waitChecksNoInstall >= 2);

            // C. Apply throws TimeoutException if pre-existing setup never finishes within timeout
            Assert.Throws<TimeoutException>(() => OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => 0,
                isSetupRunningOverride: () => true,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10,
                setupWaitTimeoutMs: 50));

            // D. Setup finishes installing OneDrive, but System32 OneDriveSetup.exe is unavailable -> SkippedIneligible
            int waitChecksIneligible = 0;
            bool calledIneligible = false;
            var resIneligible = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => { calledIneligible = true; return 0; },
                isSetupRunningOverride: () =>
                {
                    waitChecksIneligible++;
                    if (waitChecksIneligible == 1)
                        return true;
                    File.WriteAllText(fakeOneDriveExe, "installed-by-first-signin");
                    return false;
                },
                verifyTimeoutMs: 500,
                pollIntervalMs: 10);
            Assert.Equal("SkippedIneligible", resIneligible.Status);
            Assert.False(resIneligible.Changed);
            Assert.False(calledIneligible);
            Assert.True(resIneligible.Before?.Installed);

            // E. Setup finishes installing OneDrive and System32 OneDriveSetup.exe IS present -> waits, re-scans, uninstalls
            File.Delete(fakeOneDriveExe);
            File.WriteAllText(fakeSetupExe, "trusted-stub");
            int preChecks = 0;
            bool uninstallRan = false;
            var resInstalled = OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, arg) =>
                {
                    Assert.Equal("/uninstall", arg);
                    uninstallRan = true;
                    if (File.Exists(fakeOneDriveExe)) File.Delete(fakeOneDriveExe);
                    return 0;
                },
                isSetupRunningOverride: () =>
                {
                    if (uninstallRan)
                        return false;
                    preChecks++;
                    if (preChecks == 1)
                        return true;
                    File.WriteAllText(fakeOneDriveExe, "installed-by-first-signin");
                    return false;
                },
                verifyTimeoutMs: 500,
                pollIntervalMs: 10);
            Assert.True(uninstallRan);
            Assert.True(resInstalled.Changed);
            Assert.Equal("Applied", resInstalled.Status);
            Assert.True(resInstalled.After?.Compliant);

            // F. Post-uninstall verification never reports compliant while setup process stays running
            File.WriteAllText(fakeOneDriveExe, "installed");
            bool startedUninstall = false;
            Assert.Throws<InvalidOperationException>(() => OneDriveEngine.Apply(
                oneDriveExePathOverride: fakeOneDriveExe,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) =>
                {
                    startedUninstall = true;
                    if (File.Exists(fakeOneDriveExe)) File.Delete(fakeOneDriveExe);
                    return 0;
                },
                isSetupRunningOverride: () => startedUninstall,
                verifyTimeoutMs: 60,
                pollIntervalMs: 10));
        }
        finally
        {
            using var rootKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            var guidSegment = testUninstallBase.Split('\\')[2];
            try { rootKey?.DeleteSubKeyTree(guidSegment, throwOnMissingSubKey: false); } catch { }
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Fact]
    public void DebloatEngine_OneDriveEligibilityAndApplyFailure_PreservesPriorSnapshot()
    {
        var engine = new DebloatEngine();

        // 1. Installed + missing System32 OneDriveSetup.exe -> Ineligible in Scan & Plan
        var installedNoSetup = new OneDriveState
        {
            Installed = true,
            OneDriveExeExists = true,
            OneDriveExePath = @"C:\Users\Test\AppData\Local\Microsoft\OneDrive\OneDrive.exe",
            SetupExePath = @"C:\Windows\System32\OneDriveSetup.exe",
            SetupExeExists = false,
            SetupRunning = false,
            Compliant = false
        };
        var scanIneligible = engine.Scan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => installedNoSetup);
        var scanItemIneligible = Assert.Single(scanIneligible.Items);
        Assert.False(scanItemIneligible.Eligible);
        Assert.False(scanItemIneligible.Compliant);
        Assert.NotEmpty(scanItemIneligible.EligibilityNotes);

        var planIneligible = engine.Plan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => installedNoSetup);
        var planItemIneligible = Assert.Single(planIneligible.Items);
        Assert.Equal("onedrive-uninstall", planItemIneligible.Kind);
        Assert.False(planItemIneligible.Eligible);
        Assert.False(planItemIneligible.WillChange);
        Assert.Equal(0, planIneligible.WillChangeItems);

        // 2. Absent + missing System32 OneDriveSetup.exe -> still Eligible & Compliant (ineligible only if installed)
        var absentNoSetup = new OneDriveState
        {
            Installed = false,
            SetupExePath = @"C:\Windows\System32\OneDriveSetup.exe",
            SetupExeExists = false,
            SetupRunning = false,
            Compliant = true
        };
        var scanAbsent = engine.Scan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => absentNoSetup);
        var scanItemAbsent = Assert.Single(scanAbsent.Items);
        Assert.True(scanItemAbsent.Eligible);
        Assert.True(scanItemAbsent.Compliant);

        var planAbsent = engine.Plan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => absentNoSetup);
        var planItemAbsent = Assert.Single(planAbsent.Items);
        Assert.True(planItemAbsent.Eligible);
        Assert.False(planItemAbsent.WillChange);

        // 3. First sign-in running setup while absent -> NOT compliant, WillChange in Plan
        var firstSignIn = new OneDriveState
        {
            Installed = false,
            SetupExePath = @"C:\Windows\System32\OneDriveSetup.exe",
            SetupExeExists = true,
            SetupRunning = true,
            Compliant = false
        };
        var scanRunning = engine.Scan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => firstSignIn);
        var scanItemRunning = Assert.Single(scanRunning.Items);
        Assert.True(scanItemRunning.Eligible);
        Assert.False(scanItemRunning.Compliant);

        var planRunning = engine.Plan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: () => firstSignIn);
        var planItemRunning = Assert.Single(planRunning.Items);
        Assert.True(planItemRunning.Eligible);
        Assert.True(planItemRunning.WillChange);
        Assert.Equal("onedrive-uninstall", planItemRunning.Kind);
        Assert.Equal("ReinstallRequired", planItemRunning.RollbackMethod);

        // 4. Failure in OneDrive apply at end of run must preserve prior snapshot & report failure cleanly
        var root = Directory.CreateTempSubdirectory("jettison-od-fail-");
        var regGuid = Guid.NewGuid().ToString("N");
        var regSubKey = $@"Software\JettisonTest\{regGuid}";
        var regSubKeyJson = regSubKey.Replace("\\", "\\\\");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var catalogPath = Path.Combine(root.FullName, "catalog.json");
            var catalogJson = $$"""
            {
              "schemaVersion": 1,
              "items": [
                {
                  "id": "test.hkcu-value",
                  "title": "Test HKCU value",
                  "category": "ui",
                  "kind": "registry",
                  "risk": "low",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreRegistrySnapshot",
                  "rollbackNotes": "Test",
                  "operations": [
                    {
                      "hive": "HKCU",
                      "subKey": "{{regSubKeyJson}}",
                      "valueName": "Marker",
                      "valueKind": "DWord",
                      "desiredValue": 1
                    }
                  ]
                },
                {
                  "id": "onedrive.uninstall-onedrive",
                  "title": "Uninstall Microsoft OneDrive",
                  "category": "onedrive",
                  "kind": "onedrive-uninstall",
                  "risk": "medium",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "SignOutOrReboot",
                  "rollbackMethod": "ReinstallRequired",
                  "rollbackNotes": "Test",
                  "wingetId": "Microsoft.OneDrive"
                }
              ]
            }
            """;
            File.WriteAllText(catalogPath, catalogJson);

            var testEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath);
            var report = testEngine.Apply(
                runId: "od-fail-run",
                oneDriveApplyOverride: () => throw new TimeoutException("simulated setup timeout"));

            Assert.True(report.HasFailures);
            Assert.Equal(1, report.FailedCount);
            Assert.True(report.AnyChanged);
            Assert.Equal("Created", report.SnapshotAction);
            Assert.True(File.Exists(report.SnapshotPath));
            Assert.Equal(2, report.Items.Count);
            Assert.Equal("Applied", report.Items[0].Status);
            Assert.True(report.Items[0].Changed);
            Assert.Equal("Failed", report.Items[1].Status);
            Assert.False(report.Items[1].Changed);
            Assert.Equal("simulated setup timeout", report.Items[1].Reason);

            // Prior registry change is fully rollbackable from the preserved snapshot
            var rb = testEngine.Rollback(runId: "od-fail-run");
            Assert.Equal(0, rb.ConflictCount);
            Assert.Equal("Restored", rb.Items[0].Status);
            Assert.Equal("SkippedUnchanged", rb.Items[1].Status);
            Assert.False(RegistryEngine.ReadState("HKCU", regSubKey, "Marker").KeyExists);
        }
        finally
        {
            using var rootKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { rootKey?.DeleteSubKeyTree(regGuid, throwOnMissingSubKey: false); } catch { }
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ClickToDoAndRecall_TasksPoliciesAndFeature_HaveExpectedCoverageAndExcludePolicyConfiguration()
    {
        var engine = new DebloatEngine();
        var byId = engine.Catalog.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        const string clickToDoPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\";
        var legacyMaintenance = byId["tasks.disable-ai-family-and-legacy-maintenance"];
        Assert.Equal("tasks", legacyMaintenance.Category);
        Assert.Equal("Machine", legacyMaintenance.Scope);
        Assert.Equal(
            new[]
            {
                @"\Microsoft\Windows\Application Experience\PcaPatchDbTask",
                @"\Microsoft\Windows\Diagnosis\Scheduled",
                @"\Microsoft\Windows\Maintenance\WinSAT",
                @"\Microsoft\Windows\RetailDemo\CleanupOfflineContent",
                @"\Microsoft\Windows\Shell\FamilySafetyMonitor",
                @"\Microsoft\Windows\Shell\FamilySafetyRefreshTask"
            },
            legacyMaintenance.TaskOperations!.Select(t => t.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.All(legacyMaintenance.TaskOperations!, t => Assert.Equal("Disabled", t.DesiredState));

        var clickToDoItem = byId["tasks.disable-click-to-do-caching"];
        Assert.Equal("tasks", clickToDoItem.Category);
        Assert.Equal("LocalSystem", clickToDoItem.Scope);
        Assert.Equal(
            new[]
            {
                $@"{clickToDoPath}ModelCachingIdle",
                $@"{clickToDoPath}ModelCachingLimit",
                $@"{clickToDoPath}ModelCachingUpdate"
            },
            clickToDoItem.TaskOperations!.Select(t => t.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.All(clickToDoItem.TaskOperations!, t => Assert.Equal("Disabled", t.DesiredState));

        var usageInsightsItem = byId["tasks.disable-usage-insights-maintenance"];
        Assert.Equal("tasks", usageInsightsItem.Category);
        Assert.Equal("LocalSystem", usageInsightsItem.Scope);
        var usageInsightsOp = Assert.Single(usageInsightsItem.TaskOperations!);
        Assert.Equal(@"\Microsoft\Windows\UsageAndQualityInsights\UsageAndQualityInsights-MaintenanceTask", usageInsightsOp.FullPath);
        Assert.Equal("Disabled", usageInsightsOp.DesiredState);

        var perfTraceItem = byId["tasks.disable-performance-trace-toasts"];
        Assert.Equal("tasks", perfTraceItem.Category);
        Assert.Equal("Machine", perfTraceItem.Scope);
        Assert.Equal(
            new[]
            {
                @"\Microsoft\Windows\PerformanceTrace\ShowFeedbackToast",
                @"\Microsoft\Windows\PerformanceTrace\WhesvcToast"
            },
            perfTraceItem.TaskOperations!.Select(t => t.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.All(perfTraceItem.TaskOperations!, t => Assert.Equal("Disabled", t.DesiredState));

        const string windowsAiKey = @"Software\Policies\Microsoft\Windows\WindowsAI";
        foreach (var (itemId, hive, valueName, expected) in new[]
        {
            ("privacy.disable-click-to-do", "HKCU", "DisableClickToDo", 1),
            ("privacy.disable-click-to-do", "HKLM", "DisableClickToDo", 1),
            ("privacy.disable-ai-copilot-recall", "HKCU", "DisableAIDataAnalysis", 1),
            ("privacy.disable-ai-copilot-recall", "HKLM", "DisableAIDataAnalysis", 1),
            ("privacy.disable-ai-copilot-recall", "HKLM", "AllowRecallEnablement", 0)
        })
        {
            var op = Assert.Single(byId[itemId].Operations!, o =>
                o.Hive == hive && o.SubKey.Equals(windowsAiKey, StringComparison.OrdinalIgnoreCase) && o.ValueName == valueName);
            Assert.Equal("DWord", op.ValueKind);
            Assert.Equal(expected, op.DesiredValue.GetInt32());
        }

        var recallFeature = Assert.Single(byId["features.disable-recall"].FeatureOperations!);
        Assert.Equal("Recall", recallFeature.FeatureName);
        Assert.Equal("Disabled", recallFeature.DesiredState);

        var allTaskOps = engine.Catalog.Items.Where(i => i.TaskOperations is not null).SelectMany(i => i.TaskOperations!);
        var policyConfigProbe = ScheduledTaskEngine.EvaluateOperations(allTaskOps, [
            new ScheduledTaskLiveInfo { TaskPath = @"\Microsoft\Windows\WindowsAI\Recall\", TaskName = "PolicyConfiguration", State = "Ready" },
            new ScheduledTaskLiveInfo { TaskPath = clickToDoPath, TaskName = "PolicyConfiguration", State = "Ready" }
        ]);
        Assert.DoesNotContain(policyConfigProbe, r => r.Exists);

        var profiles = engine.Profiles.Profiles.ToDictionary(
            p => p.Id, p => engine.ResolveItems(p.Id).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach (var (itemId, expectedProfiles) in new (string, string[])[]
        {
            ("tasks.disable-ai-family-and-legacy-maintenance", ["all", "lean", "recommended", "tasks-clean"]),
            ("tasks.disable-click-to-do-caching", ["all", "lean", "recommended", "tasks-clean"]),
            ("tasks.disable-usage-insights-maintenance", ["all", "lean", "recommended", "tasks-clean"]),
            ("tasks.disable-performance-trace-toasts", ["all", "lean", "recommended", "tasks-clean"]),
            ("privacy.disable-click-to-do", ["all", "lean", "privacy-safe", "recommended"]),
            ("privacy.disable-ai-copilot-recall", ["all", "lean", "privacy-safe", "recommended"]),
            ("features.disable-recall", ["all", "features-clean"])
        })
            Assert.Equal(expectedProfiles, profiles.Where(kv => kv.Value.Contains(itemId)).Select(kv => kv.Key).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    [Fact]
    public void LocalSystemScope_CheckEligibility_SkipsNormalAdminAndAllowsLocalSystem()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        Assert.Equal(id.IsSystem, DebloatEngine.GetOsInfo().IsLocalSystem);

        var engine = new DebloatEngine();
        var byId = engine.Catalog.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var adminOs = new OsInfo { Build = 26300, Architecture = "Arm64", EditionId = "Professional", IsElevated = true, IsLocalSystem = false };
        var systemOs = new OsInfo { Build = 26300, Architecture = "Arm64", EditionId = "Professional", IsElevated = true, IsLocalSystem = true };

        foreach (var itemId in new[] { "tasks.disable-click-to-do-caching", "tasks.disable-usage-insights-maintenance" })
        {
            var (adminEligible, adminReasons) = DebloatEngine.CheckEligibility(byId[itemId], adminOs);
            Assert.False(adminEligible);
            var reason = Assert.Single(adminReasons);
            Assert.Contains("LocalSystem", reason, StringComparison.OrdinalIgnoreCase);
            Assert.True(DebloatEngine.CheckEligibility(byId[itemId], adminOs, includeSystemTasks: true).Eligible);
            var standardUser = new OsInfo { Build = 26300, Architecture = "Arm64", EditionId = "Professional" };
            Assert.False(DebloatEngine.CheckEligibility(byId[itemId], standardUser, includeSystemTasks: true).Eligible);

            var (sysEligible, sysReasons) = DebloatEngine.CheckEligibility(byId[itemId], systemOs);
            Assert.True(sysEligible);
            Assert.Empty(sysReasons);
        }

        var (machineEligible, machineReasons) = DebloatEngine.CheckEligibility(byId["tasks.disable-performance-trace-toasts"], adminOs);
        Assert.True(machineEligible);
        Assert.Empty(machineReasons);
    }

    [Fact]
    public void OptInMaintenanceAndHardeningTasks_MatchExactSixTasksAndProfilePlacement()
    {
        var engine = new DebloatEngine();
        var byId = engine.Catalog.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        var specs = new (string Id, string Category, string[] ExpectedProfiles, (string TaskPath, string TaskName)[] Tasks)[]
        {
            ("system.disable-indexer-maintenance", "system", ["all", "lean"], [(@"\Microsoft\Windows\Shell\", "IndexerAutomaticMaintenance")]),
            ("system.disable-data-usage-task", "system", ["all", "lean"], [(@"\Microsoft\Windows\DUSM\", "dusmtask")]),
            ("system.disable-sysmain-maintenance", "system", ["all", "lean"], [(@"\Microsoft\Windows\Sysmain\", "ResPriStaticDbSync"), (@"\Microsoft\Windows\Sysmain\", "WsSwapAssessmentTask")]),
            ("hardening.disable-synced-theme-download", "hardening", ["all", "hardening"], [(@"\Microsoft\Windows\Shell\", "ThemesSyncedImageDownload")]),
            ("hardening.disable-sqm-inventory", "hardening", ["all", "hardening"], [(@"\Microsoft\Windows\PI\", "Sqm-Tasks")])
        };

        var profileItems = engine.Profiles.Profiles.ToDictionary(
            p => p.Id,
            p => engine.ResolveItems(p.Id).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));

        var allNewOps = new List<ScheduledTaskOperationSpec>();
        foreach (var (id, category, expectedProfiles, expectedTasks) in specs)
        {
            var item = byId[id];
            Assert.Equal(category, item.Category);
            Assert.Equal("scheduled-task", item.Kind);
            Assert.Equal("Machine", item.Scope);
            Assert.True(item.RequiresElevation);
            Assert.Equal(22000, item.MinBuild);
            Assert.Equal("medium", item.Risk);
            Assert.Equal("RestoreScheduledTaskSnapshot", item.RollbackMethod);
            Assert.Null(item.Source);
            Assert.Null(item.Operations);
            Assert.NotNull(item.TaskOperations);
            Assert.All(item.TaskOperations, op =>
            {
                Assert.StartsWith(@"\Microsoft\Windows\", op.TaskPath);
                Assert.EndsWith(@"\", op.TaskPath);
                Assert.Equal("Disabled", op.DesiredState);
            });
            Assert.Equal(expectedTasks, item.TaskOperations.Select(op => (op.TaskPath, op.TaskName)).ToArray());
            allNewOps.AddRange(item.TaskOperations);

            var actualProfiles = profileItems
                .Where(kv => kv.Value.Contains(id))
                .Select(kv => kv.Key)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(expectedProfiles, actualProfiles);
            Assert.DoesNotContain(id, profileItems["recommended"]);
            Assert.DoesNotContain(id, profileItems["tasks-clean"]);
        }

        var targetTasks = new List<ScheduledTaskLiveInfo>
        {
            new() { TaskPath = @"\Microsoft\Windows\Shell\", TaskName = "IndexerAutomaticMaintenance", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\DUSM\", TaskName = "dusmtask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Sysmain\", TaskName = "ResPriStaticDbSync", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Sysmain\", TaskName = "WsSwapAssessmentTask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Shell\", TaskName = "ThemesSyncedImageDownload", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\PI\", TaskName = "Sqm-Tasks", State = "Ready" }
        };
        var untouchedTasks = new List<ScheduledTaskLiveInfo>
        {
            new() { TaskPath = @"\Microsoft\Windows\PI\", TaskName = "Secure-Boot-Update", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\TPM\", TaskName = "Tpm-Maintenance", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Shell\", TaskName = "CreateObjectTask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\DUSM\", TaskName = "dusmtaskExtra", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Sysmain\", TaskName = "HybridDriveCachePrepopulate", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\WindowsUpdate\", TaskName = "Scheduled Start", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Windows Defender\", TaskName = "Windows Defender Scheduled Scan", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\InstallService\", TaskName = "ScanForUpdates", State = "Ready" }
        };

        var matched = ScheduledTaskEngine.EvaluateOperations(allNewOps, [.. targetTasks, .. untouchedTasks]);
        Assert.Equal(6, matched.Count);
        Assert.All(matched, r =>
        {
            Assert.True(r.Exists);
            Assert.Equal("Disabled", r.DesiredState);
            Assert.False(r.Compliant);
        });
        Assert.Equal(
            targetTasks.Select(t => (t.TaskPath, t.TaskName)).ToArray(),
            matched.Select(r => (r.TaskPath, r.TaskName)).ToArray());

        var decoyOnly = ScheduledTaskEngine.EvaluateOperations(allNewOps, untouchedTasks);
        Assert.DoesNotContain(decoyOnly, r => r.Exists);
    }

    [Fact]
    public void HardeningDisableSearchUi_HasExactRegistryTargetMetadataAndProfilePlacement()
    {
        var engine = new DebloatEngine();
        var item = Assert.Single(engine.Catalog.Items, i => i.Id.Equals("hardening.disable-search-ui", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("hardening.disable-search-ui", item.Id);
        Assert.Equal("hardening", item.Category);
        Assert.Equal("registry", item.Kind);
        Assert.Equal("high", item.Risk);
        Assert.Equal("Machine", item.Scope);
        Assert.True(item.RequiresElevation);
        Assert.Equal(new[] { "Professional", "ProfessionalN", "ProfessionalEducation", "ProfessionalEducationN", "ProfessionalWorkstation", "ProfessionalWorkstationN", "Enterprise", "EnterpriseN", "EnterpriseS", "EnterpriseSN", "Education", "EducationN", "IoTEnterprise", "IoTEnterpriseS" }, item.SupportedEditions.ToArray());
        Assert.Equal(new[] { "Arm64", "X64" }, item.Architectures.ToArray());
        Assert.Equal(22621, item.MinBuild);
        Assert.Equal("Reboot", item.RebootRequirement);
        Assert.Equal("RestoreRegistrySnapshot", item.RollbackMethod);
        Assert.Null(item.Source);
        Assert.Null(item.TaskOperations);
        Assert.Null(item.FeatureOperations);
        Assert.Null(item.CapabilityOperations);

        Assert.Contains("Start search", item.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Win+S", item.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("type-to-search", item.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Win+S", item.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reboot", item.RollbackNotes, StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(item.Operations);
        var op = Assert.Single(item.Operations!);
        Assert.Equal("HKLM", op.Hive);
        Assert.Equal(@"SOFTWARE\Policies\Microsoft\Windows\Windows Search", op.SubKey);
        Assert.Equal("DisableSearch", op.ValueName);
        Assert.Equal("DWord", op.ValueKind);
        Assert.Equal(1, op.DesiredValue.GetInt32());
        Assert.Equal(@"HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search\DisableSearch", op.FullPath);

        var matchingProfiles = engine.Profiles.Profiles
            .Where(p => engine.ResolveItems(p.Id).Any(i => i.Id.Equals("hardening.disable-search-ui", StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Id)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(new[] { "all", "hardening" }, matchingProfiles);
    }

    [Fact]
    public void Catalog_PreservesSharedEdgeWebView2UpdaterAndKeepsEdgeTelemetryPolicies()
    {
        var engine = new DebloatEngine();
        var items = engine.Catalog.Items;

        Assert.DoesNotContain(items, i => i.Id.Equals("tasks.disable-edge-update-tasks", StringComparison.OrdinalIgnoreCase));

        var allTaskOps = items.Where(i => i.TaskOperations is not null).SelectMany(i => i.TaskOperations!).ToList();
        Assert.DoesNotContain(allTaskOps, t =>
            t.TaskName.Contains("MicrosoftEdgeUpdateTaskMachine", StringComparison.OrdinalIgnoreCase) ||
            t.TaskName.Contains("EdgeUpdate", StringComparison.OrdinalIgnoreCase));

        var sharedUpdaterTaskProbe = ScheduledTaskEngine.EvaluateOperations(allTaskOps, [
            new ScheduledTaskLiveInfo { TaskPath = @"\", TaskName = "MicrosoftEdgeUpdateTaskMachineCore{1234}", State = "Ready" },
            new ScheduledTaskLiveInfo { TaskPath = @"\", TaskName = "MicrosoftEdgeUpdateTaskMachineUA{5678}", State = "Ready" },
            new ScheduledTaskLiveInfo { TaskPath = @"\", TaskName = "MicrosoftEdgeUpdateTaskMachineCore", State = "Ready" },
            new ScheduledTaskLiveInfo { TaskPath = @"\", TaskName = "MicrosoftEdgeUpdateTaskMachineUA", State = "Ready" }
        ]);
        Assert.DoesNotContain(sharedUpdaterTaskProbe, r => r.Exists);

        var allRegOps = items.Where(i => i.Operations is not null).SelectMany(i => i.Operations!).ToList();
        Assert.DoesNotContain(allRegOps, op =>
            op.SubKey.Equals(@"SYSTEM\CurrentControlSet\Services\edgeupdate", StringComparison.OrdinalIgnoreCase) ||
            op.SubKey.Equals(@"SYSTEM\CurrentControlSet\Services\edgeupdatem", StringComparison.OrdinalIgnoreCase) ||
            op.SubKey.StartsWith(@"SYSTEM\CurrentControlSet\Services\edgeupdate\", StringComparison.OrdinalIgnoreCase) ||
            op.SubKey.StartsWith(@"SYSTEM\CurrentControlSet\Services\edgeupdatem\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allRegOps, op =>
            op.ValueName.Equals("AutoUpdateCheckPeriodMinutes", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allRegOps, op =>
            op.SubKey.Equals(@"SOFTWARE\Policies\Microsoft\EdgeUpdate", StringComparison.OrdinalIgnoreCase) &&
            (op.ValueName.Equals("UpdateDefault", StringComparison.OrdinalIgnoreCase) ||
             op.ValueName.Equals("DisableAutoUpdateChecksCheckboxValue", StringComparison.OrdinalIgnoreCase) ||
             op.ValueName.StartsWith("Update{", StringComparison.OrdinalIgnoreCase)));

        var edgeTelemetry = Assert.Single(items, i => i.Id.Equals("edge.disable-telemetry-and-update-checks", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("edge", edgeTelemetry.Category);
        Assert.Equal("registry", edgeTelemetry.Kind);
        Assert.Equal("RestoreRegistrySnapshot", edgeTelemetry.RollbackMethod);
        Assert.DoesNotContain("edgeupdate", edgeTelemetry.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WebView2", edgeTelemetry.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WebView2", edgeTelemetry.RollbackNotes, StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(edgeTelemetry.Operations);
        Assert.Equal(
            new[]
            {
                "AlternateErrorPagesEnabled",
                "DefaultBrowserSettingEnabled",
                "DiagnosticData",
                "EdgeAssetDeliveryServiceEnabled",
                "EdgeCollectionsEnabled",
                "MicrosoftEdgeInsiderPromotionEnabled",
                "PersonalizationReportingEnabled",
                "TabServicesEnabled"
            },
            edgeTelemetry.Operations!.Select(o => o.ValueName).OrderBy(v => v, StringComparer.Ordinal).ToArray());
        Assert.All(edgeTelemetry.Operations!, op =>
        {
            Assert.Equal("HKLM", op.Hive);
            Assert.Equal(@"SOFTWARE\Policies\Microsoft\Edge", op.SubKey);
            Assert.Equal("DWord", op.ValueKind);
            Assert.Equal(0, op.DesiredValue.GetInt32());
        });
    }

    [Fact]
    public void LocalOnlyCategoryAndProfile_HaveExactItemsOperationsAndProfileIsolation()
    {
        var engine = new DebloatEngine();
        var byId = engine.Catalog.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        var localOnlyProfile = Assert.Single(engine.Profiles.Profiles, p => p.Id.Equals("local-only", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Local Only", localOnlyProfile.Title);
        Assert.Equal(new[] { "local-only" }, localOnlyProfile.Categories?.ToArray());
        Assert.Null(localOnlyProfile.Items);

        var expectedIds = new[]
        {
            "local.disable-cloud-backup",
            "local.disable-wifi-sync",
            "local.remove-openssh-client",
            "local.remove-av1-video-extension",
            "local.remove-hevc-video-extension",
            "local.remove-vp9-video-extensions",
            "local.remove-mpeg2-video-extension",
            "local.remove-avc-encoder-video-extension",
            "local.remove-web-media-extensions",
            "local.remove-heif-image-extension",
            "local.remove-raw-image-extension",
            "local.remove-webp-image-extension",
            "local.remove-compatibility-enhancements",
            "local.disable-remote-desktop-connection"
        };

        var categoryItems = engine.Catalog.Items
            .Where(i => i.Category.Equals("local-only", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(expectedIds.Length, categoryItems.Count);
        Assert.Equal(
            expectedIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(),
            categoryItems.Select(i => i.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray());

        foreach (var item in categoryItems)
        {
            Assert.Equal("local-only", item.Category);
            Assert.Null(item.Source);
            Assert.Null(item.Operations);
            if (item.Kind != "optional-feature")
                Assert.Null(item.FeatureOperations);
            Assert.True(item.RequiresElevation);
            Assert.Equal(new[] { "All" }, item.SupportedEditions.ToArray());
            Assert.Equal(new[] { "Arm64", "X64" }, item.Architectures.ToArray());
            Assert.Equal(22000, item.MinBuild);
        }

        // Profile isolation: only 'local-only' and 'all' include these 14 items; all legacy profiles remain isolated.
        foreach (var profile in engine.Profiles.Profiles)
        {
            var resolvedIds = engine.ResolveItems(profile.Id)
                .Select(i => i.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (profile.Id.Equals("local-only", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal(expectedIds.Length, resolvedIds.Count);
                Assert.All(expectedIds, id => Assert.Contains(id, resolvedIds));
            }
            else if (profile.Id.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                Assert.All(expectedIds, id => Assert.Contains(id, resolvedIds));
            }
            else
            {
                Assert.All(expectedIds, id => Assert.DoesNotContain(id, resolvedIds));
            }
        }

        // Scheduled tasks: exact 4 cloud backup/restore tasks + exact 1 WlanSvc CDSSync task (no services touched).
        var cloudBackup = byId["local.disable-cloud-backup"];
        Assert.Equal("scheduled-task", cloudBackup.Kind);
        Assert.Equal("Machine", cloudBackup.Scope);
        Assert.Equal("RestoreScheduledTaskSnapshot", cloudBackup.RollbackMethod);
        Assert.NotNull(cloudBackup.TaskOperations);
        Assert.Equal(
            new[]
            {
                (@"\Microsoft\Windows\AppListBackup\", "Backup"),
                (@"\Microsoft\Windows\AppListBackup\", "BackupNonMaintenance"),
                (@"\Microsoft\Windows\CloudRestore\", "Backup"),
                (@"\Microsoft\Windows\CloudRestore\", "Restore")
            },
            cloudBackup.TaskOperations!.Select(t => (t.TaskPath, t.TaskName)).ToArray());
        Assert.All(cloudBackup.TaskOperations!, t => Assert.Equal("Disabled", t.DesiredState));

        var wifiSync = byId["local.disable-wifi-sync"];
        Assert.Equal("scheduled-task", wifiSync.Kind);
        Assert.Equal("Machine", wifiSync.Scope);
        Assert.Equal("RestoreScheduledTaskSnapshot", wifiSync.RollbackMethod);
        Assert.NotNull(wifiSync.TaskOperations);
        var wifiOp = Assert.Single(wifiSync.TaskOperations!);
        Assert.Equal(@"\Microsoft\Windows\WlanSvc\", wifiOp.TaskPath);
        Assert.Equal("CDSSync", wifiOp.TaskName);
        Assert.Equal("Disabled", wifiOp.DesiredState);

        var localTaskOps = cloudBackup.TaskOperations!.Concat(wifiSync.TaskOperations!).ToList();
        var targetTasks = new List<ScheduledTaskLiveInfo>
        {
            new() { TaskPath = @"\Microsoft\Windows\AppListBackup\", TaskName = "Backup", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\AppListBackup\", TaskName = "BackupNonMaintenance", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\CloudRestore\", TaskName = "Backup", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\CloudRestore\", TaskName = "Restore", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\WlanSvc\", TaskName = "CDSSync", State = "Ready" }
        };
        var decoyTasks = new List<ScheduledTaskLiveInfo>
        {
            new() { TaskPath = @"\Microsoft\Windows\WlanSvc\", TaskName = "OtherWlanTask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\AppListBackup\", TaskName = "OtherBackupTask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\CloudRestore\", TaskName = "OtherRestoreTask", State = "Ready" },
            new() { TaskPath = @"\Microsoft\Windows\Windows Defender\", TaskName = "Windows Defender Scheduled Scan", State = "Ready" }
        };
        var matchedTasks = ScheduledTaskEngine.EvaluateOperations(localTaskOps, [.. targetTasks, .. decoyTasks]);
        Assert.Equal(5, matchedTasks.Count);
        Assert.All(matchedTasks, r =>
        {
            Assert.True(r.Exists);
            Assert.False(r.Compliant);
            Assert.Equal("Disabled", r.DesiredState);
        });
        Assert.Equal(
            targetTasks.Select(t => (t.TaskPath, t.TaskName)).ToArray(),
            matchedTasks.Select(r => (r.TaskPath, r.TaskName)).ToArray());
        Assert.DoesNotContain(ScheduledTaskEngine.EvaluateOperations(localTaskOps, decoyTasks), r => r.Exists);

        // Windows capability: exact OpenSSH.Client~~~~0.0.1.0 only (never matches Server or other versions).
        var sshClient = byId["local.remove-openssh-client"];
        Assert.Equal("windows-capability", sshClient.Kind);
        Assert.Equal("high", sshClient.Risk);
        Assert.Equal("Machine", sshClient.Scope);
        Assert.Equal("ReinstallCapability", sshClient.RollbackMethod);
        Assert.NotNull(sshClient.CapabilityOperations);
        var sshOp = Assert.Single(sshClient.CapabilityOperations!);
        Assert.Equal("OpenSSH.Client~~~~0.0.1.0", sshOp.CapabilityPattern);
        Assert.Equal("NotPresent", sshOp.DesiredState);

        var capProbe = WindowsCapabilityEngine.EvaluateOperations(sshClient.CapabilityOperations!, [
            new WindowsCapabilityLiveInfo { Name = "OpenSSH.Client~~~~0.0.1.0", State = "Installed" },
            new WindowsCapabilityLiveInfo { Name = "OpenSSH.Server~~~~0.0.1.0", State = "Installed" },
            new WindowsCapabilityLiveInfo { Name = "OpenSSH.Client~~~~0.0.2.0", State = "Installed" },
            new WindowsCapabilityLiveInfo { Name = "Hello.Face.20134~~~~0.0.1.0", State = "Installed" }
        ]);
        var matchedCap = Assert.Single(capProbe);
        Assert.True(matchedCap.Exists);
        Assert.Equal("OpenSSH.Client~~~~0.0.1.0", matchedCap.FullName);
        Assert.False(matchedCap.Compliant);

        // Ten individual Appx media/image/compatibility packages (current user + provisioned, high risk, honest rollback notes).
        var expectedAppx = new (string Id, string PackageName, string Store)[]
        {
            ("local.remove-av1-video-extension", "Microsoft.AV1VideoExtension", "9MVZQVXJBQ9V"),
            ("local.remove-hevc-video-extension", "Microsoft.HEVCVideoExtension", "9N4WGH0Z6VHQ"),
            ("local.remove-vp9-video-extensions", "Microsoft.VP9VideoExtensions", "9N4D0MSMP0PT"),
            ("local.remove-mpeg2-video-extension", "Microsoft.MPEG2VideoExtension", "9N95Q1ZZPMH4"),
            ("local.remove-avc-encoder-video-extension", "Microsoft.AVCEncoderVideoExtension", "9PB0TRCNRHFX"),
            ("local.remove-web-media-extensions", "Microsoft.WebMediaExtensions", "9N5TDP8VCMHS"),
            ("local.remove-heif-image-extension", "Microsoft.HEIFImageExtension", "9PMMSR1CGPWG"),
            ("local.remove-raw-image-extension", "Microsoft.RawImageExtension", "9NCTDW2W1BH8"),
            ("local.remove-webp-image-extension", "Microsoft.WebpImageExtension", "9PG2DK419DRG"),
            ("local.remove-compatibility-enhancements", "Microsoft.ApplicationCompatibilityEnhancements", "9PCSD6N03BKV")
        };

        foreach (var (id, packageName, store) in expectedAppx)
        {
            var appx = byId[id];
            Assert.Equal("appx", appx.Kind);
            Assert.Equal("high", appx.Risk);
            Assert.Equal("CurrentUser+Provisioned", appx.Scope);
            Assert.Equal("ReinstallRequired", appx.RollbackMethod);
            Assert.Equal(packageName, appx.PackageName);
            Assert.True(appx.RemoveCurrentUser);
            Assert.True(appx.RemoveProvisioned);
            Assert.Equal(store, appx.StoreId);
            Assert.Equal(store, appx.WinGetId);
            Assert.Contains("Microsoft Store", appx.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("WebP", byId["local.remove-webp-image-extension"].Title, StringComparison.Ordinal);
        Assert.DoesNotContain("Webp", byId["local.remove-webp-image-extension"].Title, StringComparison.Ordinal);

        var compatNotes = byId["local.remove-compatibility-enhancements"].RollbackNotes;
        Assert.Contains("older apps", compatNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("compatibility fixes", compatNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reinstall", compatNotes, StringComparison.OrdinalIgnoreCase);

        foreach (var imageId in new[]
        {
            "local.remove-heif-image-extension",
            "local.remove-raw-image-extension",
            "local.remove-webp-image-extension"
        })
        {
            var notes = byId[imageId].RollbackNotes;
            Assert.Contains("image", notes, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("thumbnail", notes, StringComparison.OrdinalIgnoreCase);
        }

        // Optional feature: exact Microsoft-RemoteDesktopConnection (mstsc client only, DISM disable without payload removal).
        var rdpClient = byId["local.disable-remote-desktop-connection"];
        Assert.Equal("optional-feature", rdpClient.Kind);
        Assert.Equal("medium", rdpClient.Risk);
        Assert.Equal("Machine", rdpClient.Scope);
        Assert.Equal("RebootRecommended", rdpClient.RebootRequirement);
        Assert.Equal("RestoreOptionalFeature", rdpClient.RollbackMethod);
        Assert.Null(rdpClient.TaskOperations);
        Assert.Null(rdpClient.CapabilityOperations);
        Assert.Null(rdpClient.PackageName);
        Assert.Contains("mstsc", rdpClient.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mstsc", rdpClient.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("client", rdpClient.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("without removing its payload", rdpClient.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(rdpClient.FeatureOperations);
        var rdpOp = Assert.Single(rdpClient.FeatureOperations!);
        Assert.Equal("Microsoft-RemoteDesktopConnection", rdpOp.FeatureName);
        Assert.Equal("Disabled", rdpOp.DesiredState);

        var rdpProbe = OptionalFeatureEngine.EvaluateOperations(rdpClient.FeatureOperations!, [
            new OptionalFeatureLiveInfo { FeatureName = "Microsoft-RemoteDesktopConnection", State = "Enabled" },
            new OptionalFeatureLiveInfo { FeatureName = "Microsoft-RemoteDesktopConnection-Extra", State = "Enabled" },
            new OptionalFeatureLiveInfo { FeatureName = "RemoteDesktopServices", State = "Enabled" }
        ]);
        var matchedRdp = Assert.Single(rdpProbe);
        Assert.True(matchedRdp.Exists);
        Assert.Equal("Microsoft-RemoteDesktopConnection", matchedRdp.FeatureName);
        Assert.False(matchedRdp.Compliant);

    }

    [Theory]
    [InlineData("dev.hide-inetpub", "inetpub")]
    [InlineData("dev.hide-perflogs", "PerfLogs")]
    public void DevHideSystemFolder_ReplacesShowHiddenFilesWithExpectedMetadataAndProfiles(string id, string folder)
    {
        var engine = new DebloatEngine();
        var items = engine.Catalog.Items;

        Assert.DoesNotContain(items, i => i.Id.Equals("dev.show-hidden-files", StringComparison.OrdinalIgnoreCase));

        var allRegOps = items.Where(i => i.Operations is not null).SelectMany(i => i.Operations!).ToList();
        Assert.DoesNotContain(allRegOps, op =>
            op.SubKey.Equals(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", StringComparison.OrdinalIgnoreCase) &&
            op.ValueName.Equals("Hidden", StringComparison.OrdinalIgnoreCase));

        var item = Assert.Single(items, i => i.Id == id);
        Assert.Equal(folder, SystemFolderEngine.FolderName(item.Id));
        Assert.Equal("dev", item.Category);
        Assert.Equal("system-folder", item.Kind);
        Assert.Equal("low", item.Risk);
        Assert.Equal("Machine", item.Scope);
        Assert.True(item.RequiresElevation);
        Assert.Equal("RestoreSystemFolderAttributes", item.RollbackMethod);
        Assert.Null(item.Source);
        Assert.Null(item.Operations);

        var matchingProfiles = engine.Profiles.Profiles
            .Where(p => engine.ResolveItems(p.Id).Any(i => i.Id == id))
            .Select(p => p.Id)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(new[] { "all", "dev-tweaks" }, matchingProfiles);
    }

    [Fact]
    public void FullProfileKeepsTaskbarChangesOptionalAndLegacyPayloadSeparate()
    {
        var engine = new DebloatEngine();
        var all = engine.ResolveItems("all").ToDictionary(x => x.Id);
        foreach (var (id, name, value) in new[] {
            ("dev.align-taskbar-left", "TaskbarAl", 0),
            ("dev.unpin-store", "NoPinningStoreToTaskbar", 1) })
        {
            var op = Assert.Single(all[id].Operations!);
            Assert.Equal("HKCU", op.Hive);
            Assert.Equal(name, op.ValueName);
            Assert.Equal(value, op.DesiredValue.GetInt32());
            Assert.DoesNotContain(engine.ResolveItems("recommended"), x => x.Id == id);
        }
        const string legacy = "capabilities.remove-legacy-player";
        Assert.Equal("Media.WindowsMediaPlayer~~~~0.0.12.0", Assert.Single(all[legacy].CapabilityOperations!).CapabilityPattern);
        Assert.Equal("ReinstallCapability", all[legacy].RollbackMethod);
        Assert.Single(engine.Profiles.Profiles, p => engine.ResolveItems(p.Id).Any(i => i.Id == legacy));
        Assert.Throws<InvalidOperationException>(() => SystemFolderEngine.FolderName(@"..\Windows"));
    }

    [Fact]
    public void AccessibilityShortcutsItem_IsStandaloneReversibleAndInAllProfileOnly()
    {
        var engine = new DebloatEngine();
        var item = Assert.Single(engine.Catalog.Items, i => i.Id == AccessibilityShortcutsEngine.ItemId);

        Assert.Equal("ui.hide-accessibility-shortcuts", item.Id);
        Assert.Equal("ui", item.Category);
        Assert.Equal("accessibility-shortcuts", item.Kind);
        Assert.Equal("medium", item.Risk);
        Assert.Equal("CurrentUser", item.Scope);
        Assert.False(item.RequiresElevation);
        Assert.Equal(22000, item.MinBuild);
        Assert.Equal("SignOutOrReboot", item.RebootRequirement);
        Assert.Equal("RestoreAccessibilityShortcuts", item.RollbackMethod);
        Assert.Null(item.Source);
        Assert.Null(item.Operations);
        Assert.Null(item.TaskOperations);
        Assert.Null(item.FeatureOperations);
        Assert.Null(item.CapabilityOperations);
        Assert.Null(item.PackageName);

        var matchingProfiles = engine.Profiles.Profiles
            .Where(p => engine.ResolveItems(p.Id).Any(i => i.Id == AccessibilityShortcutsEngine.ItemId))
            .Select(p => p.Id)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(new[] { "all" }, matchingProfiles);
        Assert.DoesNotContain(engine.ResolveItems("ui-safe"), i => i.Id == AccessibilityShortcutsEngine.ItemId);
        Assert.DoesNotContain(engine.ResolveItems("recommended"), i => i.Id == AccessibilityShortcutsEngine.ItemId);
        Assert.DoesNotContain(engine.ResolveItems("lean"), i => i.Id == AccessibilityShortcutsEngine.ItemId);
    }

    [Fact]
    public void UnknownProfileOrItem_ThrowsArgumentException()
    {
        var engine = new DebloatEngine();
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(profileId: "does-not-exist"));
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(itemIds: ["no.such.item"]));
    }
}
