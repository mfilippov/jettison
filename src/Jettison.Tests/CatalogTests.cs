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
        Assert.Equal(123, cat.Items.Count);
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
            Assert.Contains(item.Category, new[] { "ui", "privacy", "edge", "tasks", "features", "capabilities", "hardening", "dev", "system", "appx", "appx-optional", "appx-xbox", "appx-media", "onedrive" });
            Assert.Contains(item.Kind, new[] { "registry", "scheduled-task", "optional-feature", "windows-capability", "start-pins", "onedrive-uninstall", "appx" });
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
            else if (item.Kind == "onedrive-uninstall")
            {
                Assert.Equal("ReinstallRequired", item.RollbackMethod);
                Assert.Equal("onedrive", item.Category);
                Assert.Equal("CurrentUser", item.Scope);
                Assert.False(item.RequiresElevation);
                Assert.Equal("Microsoft.OneDrive", item.WinGetId);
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
    [InlineData("all", 123)]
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
    public void UnknownProfileOrItem_ThrowsArgumentException()
    {
        var engine = new DebloatEngine();
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(profileId: "does-not-exist"));
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(itemIds: ["no.such.item"]));
    }
}
