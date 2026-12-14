using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class OneDriveResidueTests
{
    [Fact]
    public void EmbeddedManifest_Loads400ValidUniqueEntries()
    {
        var entries = OneDriveResidueEngine.LoadEmbeddedManifest();

        Assert.Equal(400, entries.Count);
        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in entries)
        {
            Assert.Equal(64, e.Sha256.Length);
            Assert.All(e.Sha256, c => Assert.True((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F')));
            Assert.True(e.Size >= 0);
            Assert.False(string.IsNullOrWhiteSpace(e.RelativePath));
            Assert.DoesNotContain('\\', e.RelativePath);
            Assert.DoesNotContain("..", e.RelativePath, StringComparison.Ordinal);
            Assert.True(uniquePaths.Add(e.RelativePath), $"Duplicate manifest path: {e.RelativePath}");
        }

        var adal = Assert.Single(entries, e => e.RelativePath.Equals("adal.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("1743CCA3335F9BB36ADA347E53639EAEE1609F8D0F29CE9542F4A447DBE9F09F", adal.Sha256);
        Assert.Equal(1694024, adal.Size);
    }

    [Fact]
    public void OrphanOnlyRun_ScanPlanApplyJsonIdempotenceAndRollback_PreservesNonmatchingAndUnrelatedFiles()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-residue-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var oneDriveRoot = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive");
            var versionDir = Path.Combine(oneDriveRoot, OneDriveResidueEngine.ResidueVersion);
            var otherVersionDir = Path.Combine(oneDriveRoot, "25.999.0001.0001");
            var userDataDir = Path.Combine(root.FullName, "UserProfile", "OneDrive");
            var stateDir = Path.Combine(root.FullName, "runs");

            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(Path.Combine(versionDir, "adm"));
            Directory.CreateDirectory(otherVersionDir);
            Directory.CreateDirectory(userDataDir);

            // Prepare exact matching known files
            byte[] adalBytes = Encoding.UTF8.GetBytes("known-onedrive-adal-binary-v25");
            byte[] admlBytes = Encoding.UTF8.GetBytes("<policyDefinitionResources>OneDrive</policyDefinitionResources>");
            byte[] admxExpectedBytes = Encoding.UTF8.GetBytes("<policyDefinitions>OneDrive-ADMX-EXPECTED</policyDefinitions>");
            byte[] admxMismatchBytes = Encoding.UTF8.GetBytes("<policyDefinitions>OneDrive-ADMX-TAMPERED</policyDefinitions>");
            Assert.Equal(admxExpectedBytes.Length, admxMismatchBytes.Length);
            byte[] iconExpectedBytes = Encoding.UTF8.GetBytes("PNG-ICON-EXPECTED-123456");
            byte[] iconWrongSizeBytes = Encoding.UTF8.GetBytes("PNG-SHORT");

            var manifest = new List<OneDriveResidueManifestEntry>
            {
                MakeEntry("adal.dll", adalBytes),
                MakeEntry("adm/OneDrive.adml", admlBytes),
                MakeEntry("adm/OneDrive.admx", admxExpectedBytes),
                MakeEntry("alertIcon.png", iconExpectedBytes),
                MakeEntry("missing/not-present.dll", Encoding.UTF8.GetBytes("absent"))
            };

            var adalPath = Path.Combine(versionDir, "adal.dll");
            var admlPath = Path.Combine(versionDir, "adm", "OneDrive.adml");
            var admxPath = Path.Combine(versionDir, "adm", "OneDrive.admx");
            var iconPath = Path.Combine(versionDir, "alertIcon.png");
            var unrelatedRoot = Path.Combine(versionDir, "custom-notes.txt");
            var unrelatedNested = Path.Combine(versionDir, "adm", "keep-me.txt");
            var otherVersionFile = Path.Combine(otherVersionDir, "adal.dll");
            var userDoc = Path.Combine(userDataDir, "important.txt");

            File.WriteAllBytes(adalPath, adalBytes);
            File.SetAttributes(adalPath, FileAttributes.ReadOnly); // Verify verified ReadOnly file can be cleaned via handle
            File.WriteAllBytes(admlPath, admlBytes);
            File.WriteAllBytes(admxPath, admxMismatchBytes); // Same size, hash mismatch -> MUST preserve
            File.WriteAllBytes(iconPath, iconWrongSizeBytes); // Wrong size -> MUST preserve
            File.WriteAllText(unrelatedRoot, "do-not-delete-root");
            File.WriteAllText(unrelatedNested, "do-not-delete-nested");
            File.WriteAllBytes(otherVersionFile, adalBytes); // Arbitrary version folder -> MUST preserve
            File.WriteAllText(userDoc, "keep-user-data");

            long expectedEligibleBytes = adalBytes.Length + admlBytes.Length;

            OneDriveState ScanIsolated() => OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            AppliedOneDriveRecord ApplyIsolated() => OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => throw new InvalidOperationException("OneDriveSetup must not be invoked for orphan-only cleanup."),
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            // 1. Scan & Plan surface eligible residual bytes cleanly (even with missing System32 OneDriveSetup.exe)
            var engine = new DebloatEngine(stateDir: stateDir);
            var scanReport = engine.Scan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: ScanIsolated);
            var scanItem = Assert.Single(scanReport.Items);
            Assert.True(scanItem.Eligible);
            Assert.False(scanItem.Compliant);
            Assert.NotNull(scanItem.OneDriveState);
            Assert.False(scanItem.OneDriveState!.Installed);
            Assert.True(scanItem.OneDriveState.ResidueDirExists);
            Assert.Equal(2, scanItem.OneDriveState.ResidueEligibleFileCount);
            Assert.Equal(expectedEligibleBytes, scanItem.OneDriveState.ResidueEligibleBytes);
            Assert.Equal(2, scanItem.OneDriveState.ResiduePreservedMismatchCount);
            Assert.Null(scanItem.OneDriveState.ResidueError);

            using (var scanJson = JsonDocument.Parse(DebloatEngine.SerializeJson(scanReport)))
            {
                var odJson = scanJson.RootElement.GetProperty("Items")[0].GetProperty("OneDriveState");
                Assert.Equal(2, odJson.GetProperty("ResidueEligibleFileCount").GetInt32());
                Assert.Equal(expectedEligibleBytes, odJson.GetProperty("ResidueEligibleBytes").GetInt64());
            }

            var planReport = engine.Plan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: ScanIsolated);
            var planItem = Assert.Single(planReport.Items);
            Assert.True(planItem.Eligible);
            Assert.True(planItem.WillChange);
            Assert.Equal(2, planItem.EligibleResidueFileCount);
            Assert.Equal(expectedEligibleBytes, planItem.EligibleResidueBytes);
            var residueTarget = Assert.Single(planItem.Targets, t => t.ObjectType.Contains("OneDriveResidue", StringComparison.Ordinal));
            Assert.Contains($"{expectedEligibleBytes} bytes", residueTarget.Action, StringComparison.Ordinal);

            using (var planJson = JsonDocument.Parse(DebloatEngine.SerializeJson(planReport)))
            {
                var pJson = planJson.RootElement.GetProperty("Items")[0];
                Assert.Equal(2, pJson.GetProperty("EligibleResidueFileCount").GetInt32());
                Assert.Equal(expectedEligibleBytes, pJson.GetProperty("EligibleResidueBytes").GetInt64());
            }

            // 2. Apply deletes ONLY the 2 exact matching files & surfaces actual counts in Apply JSON
            var applyReport = engine.Apply(
                itemIds: ["onedrive.uninstall-onedrive"],
                runId: "orphan-clean-run",
                oneDriveApplyOverride: ApplyIsolated);

            Assert.False(applyReport.HasFailures);
            Assert.Equal(0, applyReport.FailedCount);
            Assert.True(applyReport.AnyChanged);
            var appliedItem = Assert.Single(applyReport.Items);
            Assert.Equal("Applied", appliedItem.Status);
            Assert.True(appliedItem.Changed);
            Assert.NotNull(appliedItem.OneDriveRecord);
            Assert.False(appliedItem.OneDriveRecord!.Uninstalled);
            Assert.True(appliedItem.OneDriveRecord.ResidueCleaned);
            Assert.Equal(2, appliedItem.OneDriveRecord.ResidueRemovedFileCount);
            Assert.Equal(expectedEligibleBytes, appliedItem.OneDriveRecord.ResidueRemovedBytes);
            Assert.Equal(2, appliedItem.OneDriveRecord.ResiduePreservedFileCount);
            Assert.Equal(0, appliedItem.OneDriveRecord.ResidueFailedCount);

            using (var applyJson = JsonDocument.Parse(DebloatEngine.SerializeJson(applyReport)))
            {
                var odRecJson = applyJson.RootElement.GetProperty("Items")[0].GetProperty("OneDriveRecord");
                Assert.False(odRecJson.GetProperty("Uninstalled").GetBoolean());
                Assert.True(odRecJson.GetProperty("ResidueCleaned").GetBoolean());
                Assert.Equal(2, odRecJson.GetProperty("ResidueRemovedFileCount").GetInt32());
                Assert.Equal(expectedEligibleBytes, odRecJson.GetProperty("ResidueRemovedBytes").GetInt64());
            }

            // Exact matching files deleted; all nonmatching, unrelated, arbitrary-version, and user-data files preserved
            Assert.False(File.Exists(adalPath));
            Assert.False(File.Exists(admlPath));
            Assert.Equal(admxMismatchBytes, File.ReadAllBytes(admxPath));
            Assert.Equal(iconWrongSizeBytes, File.ReadAllBytes(iconPath));
            Assert.Equal("do-not-delete-root", File.ReadAllText(unrelatedRoot));
            Assert.Equal("do-not-delete-nested", File.ReadAllText(unrelatedNested));
            Assert.Equal(adalBytes, File.ReadAllBytes(otherVersionFile));
            Assert.Equal("keep-user-data", File.ReadAllText(userDoc));

            // 3. Idempotence: second Scan is compliant and second Apply is a clean NoOp
            var scanAfter = ScanIsolated();
            Assert.True(scanAfter.Compliant);
            Assert.Equal(0, scanAfter.ResidueEligibleFileCount);
            Assert.Equal(0, scanAfter.ResidueEligibleBytes);

            var secondApply = ApplyIsolated();
            Assert.False(secondApply.Changed);
            Assert.Equal("AlreadyCompliant", secondApply.Status);
            Assert.Equal(0, secondApply.ResidueRemovedFileCount);
            Assert.Equal(0, secondApply.ResidueRemovedBytes);
            Assert.True(File.Exists(admxPath));
            Assert.True(File.Exists(unrelatedRoot));

            // 4. Orphan-only Rollback: honest irreversible cache cleanup, does NOT require OneDrive reinstall
            var rbReport = engine.Rollback(
                runId: "orphan-clean-run",
                oneDriveRollbackOverride: rec => OneDriveEngine.Rollback(
                    rec,
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: fakeLocalAppData,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest));

            Assert.Equal(0, rbReport.ConflictCount);
            var rbItem = Assert.Single(rbReport.Items);
            Assert.Equal("NotReversible", rbItem.Status);
            Assert.Equal(OneDriveEngine.IrreversibleCacheRollbackMethod, rbItem.RollbackMethod);
            Assert.False(rbItem.CurrentUserRemoved);
            Assert.Null(rbItem.ReinstallCommand);
            Assert.Null(rbItem.WinGetId);
            Assert.Contains("irreversible", rbItem.Note ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("reinstall is not required", rbItem.Note ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void FullUninstallFollowedByResidueCleanup_RemovesMatchingFilesAndKeepsReinstallRequiredRollback()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-full-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var oneDriveRoot = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive");
            var versionDir = Path.Combine(oneDriveRoot, OneDriveResidueEngine.ResidueVersion);
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(versionDir);

            var fakeSetupExe = Path.Combine(fakeSys32, "OneDriveSetup.exe");
            var fakeOneDriveExe = Path.Combine(oneDriveRoot, "OneDrive.exe");
            File.WriteAllText(fakeSetupExe, "trusted-setup");
            File.WriteAllText(fakeOneDriveExe, "live-onedrive");

            using (var k = Registry.CurrentUser.CreateSubKey($@"{testUninstallBase}\OneDriveSetup.exe", writable: true)!)
            {
                k.SetValue("DisplayName", "Microsoft OneDrive", RegistryValueKind.String);
                k.SetValue("DisplayVersion", OneDriveResidueEngine.ResidueVersion, RegistryValueKind.String);
            }

            byte[] adalBytes = Encoding.UTF8.GetBytes("real-version-binary-payload");
            var manifest = new List<OneDriveResidueManifestEntry> { MakeEntry("adal.dll", adalBytes) };
            var adalPath = Path.Combine(versionDir, "adal.dll");
            var keepPath = Path.Combine(versionDir, "user-extra.txt");
            File.WriteAllBytes(adalPath, adalBytes);
            File.WriteAllText(keepPath, "keep-me");

            // While installed, residue is NOT yet reported as eligible
            var beforeScan = OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.True(beforeScan.Installed);
            Assert.Equal(0, beforeScan.ResidueEligibleFileCount);
            Assert.Equal(0, beforeScan.ResidueEligibleBytes);

            // Apply runs OneDriveSetup.exe /uninstall, verifies removal, then cleans matching residue
            var applied = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, arg) =>
                {
                    Assert.Equal("/uninstall", arg);
                    using var u = Registry.CurrentUser.OpenSubKey(testUninstallBase, writable: true);
                    u?.DeleteSubKeyTree("OneDriveSetup.exe", throwOnMissingSubKey: false);
                    File.Delete(fakeOneDriveExe);
                    return 0;
                },
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 1000,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            Assert.True(applied.Changed);
            Assert.True(applied.Uninstalled);
            Assert.True(applied.ResidueCleaned);
            Assert.Equal("Applied", applied.Status);
            Assert.Equal(1, applied.ResidueRemovedFileCount);
            Assert.Equal(adalBytes.Length, applied.ResidueRemovedBytes);
            Assert.False(File.Exists(adalPath));
            Assert.Equal("keep-me", File.ReadAllText(keepPath));

            // Rollback MUST still report ReinstallRequired when OneDrive was uninstalled
            var rec = new AppliedItemRecord
            {
                Id = "onedrive.uninstall-onedrive",
                Title = "Uninstall OneDrive",
                Category = "onedrive",
                Kind = "onedrive-uninstall",
                Scope = "CurrentUser",
                Status = "Applied",
                Changed = true,
                WinGetId = OneDriveEngine.DefaultWinGetId,
                OneDriveRecord = applied
            };
            var rb = OneDriveEngine.Rollback(
                rec,
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            Assert.Equal("ReinstallRequired", rb.Status);
            Assert.Equal("ReinstallRequired", rb.RollbackMethod);
            Assert.True(rb.CurrentUserRemoved);
            Assert.Equal(OneDriveEngine.DefaultReinstallCommand, rb.ReinstallCommand);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void Preconditions_BlockResidualDeletion_WhenMachineInstalledClientRunningSetupRunningOrInstalled()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-precond-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var versionDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(versionDir);

            byte[] adalBytes = Encoding.UTF8.GetBytes("protected-by-preconditions");
            var manifest = new List<OneDriveResidueManifestEntry> { MakeEntry("adal.dll", adalBytes) };
            var adalPath = Path.Combine(versionDir, "adal.dll");
            File.WriteAllBytes(adalPath, adalBytes);

            // 1. Per-machine OneDrive install present -> refuse cleanup, ineligible, 0 deleted
            var scanMachine = OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => true,
                residueManifestOverride: manifest);
            Assert.True(scanMachine.MachineInstalled);
            Assert.Equal(0, scanMachine.ResidueEligibleFileCount);
            Assert.Equal(0, scanMachine.ResidueEligibleBytes);
            Assert.NotNull(scanMachine.ResidueBlockedReason);

            var applyMachine = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 100,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => true,
                residueManifestOverride: manifest);
            Assert.Equal("SkippedIneligible", applyMachine.Status);
            Assert.False(applyMachine.Changed);
            Assert.Equal(0, applyMachine.ResidueRemovedFileCount);
            Assert.True(File.Exists(adalPath));

            // 2. Client running -> fail closed, 0 deleted, error reported
            var scanClient = OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => true,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.True(scanClient.ClientRunning);
            Assert.False(scanClient.Compliant);
            Assert.Equal(0, scanClient.ResidueEligibleBytes);

            var applyClient = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 100,
                pollIntervalMs: 10,
                setupWaitTimeoutMs: 40,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => true,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.Equal("Failed", applyClient.Status);
            Assert.False(applyClient.Changed);
            Assert.Equal(0, applyClient.ResidueRemovedFileCount);
            Assert.NotNull(applyClient.ResidueErrors);
            Assert.NotEmpty(applyClient.ResidueErrors!);
            Assert.True(File.Exists(adalPath));

            // 3. Setup running -> throws TimeoutException, 0 deleted
            Assert.Throws<TimeoutException>(() => OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => true,
                verifyTimeoutMs: 100,
                pollIntervalMs: 10,
                setupWaitTimeoutMs: 40,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest));
            Assert.True(File.Exists(adalPath));

            // 4. Current-user OneDrive installed with missing trusted System32 setup -> SkippedIneligible, 0 deleted
            using (var k = Registry.CurrentUser.CreateSubKey($@"{testUninstallBase}\OneDriveSetup.exe", writable: true)!)
                k.SetValue("DisplayName", "Microsoft OneDrive", RegistryValueKind.String);

            var applyInstalled = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 100,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.Equal("SkippedIneligible", applyInstalled.Status);
            Assert.False(applyInstalled.Changed);
            Assert.True(File.Exists(adalPath));
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void ReparsePoints_RejectedAtAncestorVersionDirSubdirAndFile_FailClosedWithoutFollowingLinks()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-reparse-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        var createdJunctions = new List<string>();
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            Directory.CreateDirectory(fakeSys32);

            byte[] adalBytes = Encoding.UTF8.GetBytes("external-victim-matching-adal");
            byte[] admlBytes = Encoding.UTF8.GetBytes("external-victim-matching-adml");
            var manifest = new List<OneDriveResidueManifestEntry>
            {
                MakeEntry("adal.dll", adalBytes),
                MakeEntry("adm/OneDrive.adml", admlBytes)
            };

            // A. Ancestor NTFS junction: LocalAppData\Microsoft\OneDrive -> external victim dir
            {
                var localA = Path.Combine(root.FullName, "CaseA", "LocalAppData");
                var msDir = Path.Combine(localA, "Microsoft");
                var victimOneDrive = Path.Combine(root.FullName, "CaseA", "VictimOneDrive");
                var victimVersion = Path.Combine(victimOneDrive, OneDriveResidueEngine.ResidueVersion);
                Directory.CreateDirectory(msDir);
                Directory.CreateDirectory(victimVersion);
                var victimFile = Path.Combine(victimVersion, "adal.dll");
                File.WriteAllBytes(victimFile, adalBytes);

                var oneDriveJunction = Path.Combine(msDir, "OneDrive");
                CreateDirectoryJunction(oneDriveJunction, victimOneDrive);
                createdJunctions.Add(oneDriveJunction);

                var scanA = OneDriveEngine.Scan(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localA,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);
                Assert.False(scanA.Compliant);
                Assert.Equal(0, scanA.ResidueEligibleFileCount);
                Assert.Equal(0, scanA.ResidueEligibleBytes);
                Assert.Contains("reparse point", scanA.ResidueError ?? "", StringComparison.OrdinalIgnoreCase);

                var applyA = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localA,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);
                Assert.Equal("Failed", applyA.Status);
                Assert.False(applyA.Changed);
                Assert.Equal(0, applyA.ResidueRemovedFileCount);
                Assert.NotNull(applyA.ResidueErrors);
                Assert.Contains(applyA.ResidueErrors!, e => e.Contains("reparse point", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(adalBytes, File.ReadAllBytes(victimFile));
            }

            // B. Version-dir NTFS junction: 25.087.0506.0001 -> external victim dir
            {
                var localB = Path.Combine(root.FullName, "CaseB", "LocalAppData");
                var oneDriveB = Path.Combine(localB, "Microsoft", "OneDrive");
                var victimDirB = Path.Combine(root.FullName, "CaseB", "VictimVersion");
                Directory.CreateDirectory(oneDriveB);
                Directory.CreateDirectory(victimDirB);
                var victimFileB = Path.Combine(victimDirB, "adal.dll");
                File.WriteAllBytes(victimFileB, adalBytes);

                var versionJunction = Path.Combine(oneDriveB, OneDriveResidueEngine.ResidueVersion);
                CreateDirectoryJunction(versionJunction, victimDirB);
                createdJunctions.Add(versionJunction);

                var applyB = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localB,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);
                Assert.Equal("Failed", applyB.Status);
                Assert.Equal(0, applyB.ResidueRemovedFileCount);
                Assert.Equal(adalBytes, File.ReadAllBytes(victimFileB));
            }

            // C. Child subdirectory NTFS junction: 25.087.0506.0001\adm -> external victim dir
            {
                var localC = Path.Combine(root.FullName, "CaseC", "LocalAppData");
                var versionC = Path.Combine(localC, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
                var victimAdm = Path.Combine(root.FullName, "CaseC", "VictimAdm");
                Directory.CreateDirectory(versionC);
                Directory.CreateDirectory(victimAdm);
                var victimAdml = Path.Combine(victimAdm, "OneDrive.adml");
                File.WriteAllBytes(victimAdml, admlBytes);

                var admJunction = Path.Combine(versionC, "adm");
                CreateDirectoryJunction(admJunction, victimAdm);
                createdJunctions.Add(admJunction);

                var scanC = OneDriveEngine.Scan(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localC,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);
                Assert.False(scanC.Compliant);
                Assert.Equal(0, scanC.ResidueEligibleFileCount);
                Assert.Contains("reparse point", scanC.ResidueError ?? "", StringComparison.OrdinalIgnoreCase);

                var applyC = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localC,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest);
                Assert.Equal("Failed", applyC.Status);
                Assert.Equal(0, applyC.ResidueRemovedFileCount);
                Assert.Equal(admlBytes, File.ReadAllBytes(victimAdml));
            }

            // D. File symbolic link: 25.087.0506.0001\adal.dll -> external victim file with exact matching hash
            {
                var localD = Path.Combine(root.FullName, "CaseD", "LocalAppData");
                var versionD = Path.Combine(localD, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
                var victimDirD = Path.Combine(root.FullName, "CaseD", "VictimFiles");
                Directory.CreateDirectory(versionD);
                Directory.CreateDirectory(victimDirD);
                var victimFileD = Path.Combine(victimDirD, "target.dll");
                File.WriteAllBytes(victimFileD, adalBytes);

                var symlinkPath = Path.Combine(versionD, "adal.dll");
                bool symlinkCreated = TryCreateFileSymlink(symlinkPath, victimFileD);
                if (symlinkCreated)
                {
                    var scanD = OneDriveEngine.Scan(
                        systemDirectoryOverride: fakeSys32,
                        uninstallSubKeyOverride: testUninstallBase,
                        isSetupRunningOverride: () => false,
                        localAppDataOverride: localD,
                        isClientRunningOverride: () => false,
                        isMachineInstalledOverride: () => false,
                        residueManifestOverride: manifest);
                    Assert.False(scanD.Compliant);
                    Assert.Equal(0, scanD.ResidueEligibleFileCount);
                    Assert.Contains("reparse point", scanD.ResidueError ?? "", StringComparison.OrdinalIgnoreCase);

                    var applyD = OneDriveEngine.Apply(
                        systemDirectoryOverride: fakeSys32,
                        uninstallSubKeyOverride: testUninstallBase,
                        isSetupRunningOverride: () => false,
                        localAppDataOverride: localD,
                        isClientRunningOverride: () => false,
                        isMachineInstalledOverride: () => false,
                        residueManifestOverride: manifest);
                    Assert.Equal("Failed", applyD.Status);
                    Assert.Equal(0, applyD.ResidueRemovedFileCount);
                    Assert.NotNull(applyD.ResidueErrors);
                    Assert.Contains(applyD.ResidueErrors!, e => e.Contains("reparse point", StringComparison.OrdinalIgnoreCase));
                    Assert.True(File.Exists(symlinkPath));
                    Assert.Equal(adalBytes, File.ReadAllBytes(victimFileD));
                }
            }
        }
        finally
        {
            foreach (var j in createdJunctions)
            {
                try { if (Directory.Exists(j)) Directory.Delete(j, recursive: false); } catch { }
            }
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void EmptyKnownSubdirectoriesAndVersionDir_PrunedNonRecursivelyOnlyWhenEmpty()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-prune-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var oneDriveRoot = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive");
            var versionDir = Path.Combine(oneDriveRoot, OneDriveResidueEngine.ResidueVersion);
            var afDir = Path.Combine(versionDir, "af");
            var admDir = Path.Combine(versionDir, "adm");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(afDir);
            Directory.CreateDirectory(admDir);

            byte[] afBytes = Encoding.UTF8.GetBytes("{\"locale\":\"af\"}");
            byte[] admlBytes = Encoding.UTF8.GetBytes("<adml/>");
            var manifest = new List<OneDriveResidueManifestEntry>
            {
                MakeEntry("af/localizable.json", afBytes),
                MakeEntry("adm/OneDrive.adml", admlBytes)
            };

            File.WriteAllBytes(Path.Combine(afDir, "localizable.json"), afBytes);
            File.WriteAllBytes(Path.Combine(admDir, "OneDrive.adml"), admlBytes);
            var keepFile = Path.Combine(admDir, "keep.txt");
            File.WriteAllText(keepFile, "stay");

            var res1 = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            Assert.Equal("Applied", res1.Status);
            Assert.Equal(2, res1.ResidueRemovedFileCount);
            Assert.False(Directory.Exists(afDir)); // Now-empty known subdir pruned non-recursively
            Assert.True(Directory.Exists(admDir)); // Non-empty subdir preserved
            Assert.True(Directory.Exists(versionDir));
            Assert.Equal("stay", File.ReadAllText(keepFile));

            // Now test complete cleanup when no unrelated files remain: empty versionDir pruned, Microsoft\OneDrive kept
            File.Delete(keepFile);
            Directory.Delete(admDir, recursive: false);
            Directory.CreateDirectory(afDir);
            File.WriteAllBytes(Path.Combine(afDir, "localizable.json"), afBytes);

            var res2 = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);

            Assert.Equal("Applied", res2.Status);
            Assert.Equal(1, res2.ResidueRemovedFileCount);
            Assert.False(Directory.Exists(afDir));
            Assert.False(Directory.Exists(versionDir));
            Assert.True(Directory.Exists(oneDriveRoot));
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void LockedMatchingFile_ReportsResidualFailureInApplyJsonAndRecoversAfterUnlock()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-lock-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var versionDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(versionDir);

            byte[] adalBytes = Encoding.UTF8.GetBytes("locked-residual-binary");
            var manifest = new List<OneDriveResidueManifestEntry> { MakeEntry("adal.dll", adalBytes) };
            var adalPath = Path.Combine(versionDir, "adal.dll");
            File.WriteAllBytes(adalPath, adalBytes);

            var engine = new DebloatEngine(stateDir: stateDir);
            using (var lockStream = new FileStream(adalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failedReport = engine.Apply(
                    itemIds: ["onedrive.uninstall-onedrive"],
                    runId: "od-locked-run",
                    oneDriveApplyOverride: () => OneDriveEngine.Apply(
                        systemDirectoryOverride: fakeSys32,
                        uninstallSubKeyOverride: testUninstallBase,
                        isSetupRunningOverride: () => false,
                        localAppDataOverride: fakeLocalAppData,
                        isClientRunningOverride: () => false,
                        isMachineInstalledOverride: () => false,
                        residueManifestOverride: manifest));

                Assert.True(failedReport.HasFailures);
                Assert.Equal(1, failedReport.FailedCount);
                var item = Assert.Single(failedReport.Items);
                Assert.Equal("Failed", item.Status);
                Assert.False(item.Changed);
                Assert.NotNull(item.OneDriveRecord);
                Assert.Equal(0, item.OneDriveRecord!.ResidueRemovedFileCount);
                Assert.Equal(0, item.OneDriveRecord.ResidueRemovedBytes);
                Assert.Equal(1, item.OneDriveRecord.ResidueFailedCount);
                Assert.NotNull(item.OneDriveRecord.ResidueErrors);
                Assert.NotEmpty(item.OneDriveRecord.ResidueErrors!);

                using var applyJson = JsonDocument.Parse(DebloatEngine.SerializeJson(failedReport));
                var odRecJson = applyJson.RootElement.GetProperty("Items")[0].GetProperty("OneDriveRecord");
                Assert.Equal(1, odRecJson.GetProperty("ResidueFailedCount").GetInt32());
                Assert.True(odRecJson.GetProperty("ResidueErrors").GetArrayLength() >= 1);
            }

            Assert.True(File.Exists(adalPath));

            // After lock is released, cleanup succeeds cleanly
            var okReport = engine.Apply(
                itemIds: ["onedrive.uninstall-onedrive"],
                runId: "od-unlocked-run",
                oneDriveApplyOverride: () => OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: fakeLocalAppData,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false,
                    residueManifestOverride: manifest));

            Assert.False(okReport.HasFailures);
            var okItem = Assert.Single(okReport.Items);
            Assert.Equal("Applied", okItem.Status);
            Assert.Equal(1, okItem.OneDriveRecord!.ResidueRemovedFileCount);
            Assert.Equal(adalBytes.Length, okItem.OneDriveRecord.ResidueRemovedBytes);
            Assert.False(File.Exists(adalPath));
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void HardlinkedMatchingFile_PreservedAsMismatchWithoutModifyingReadOnlyOrRemoving()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-hardlink-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        string? adalPath = null;
        string? externalLinkPath = null;
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var versionDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
            var admDir = Path.Combine(versionDir, "adm");
            var externalDir = Path.Combine(root.FullName, "External");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(admDir);
            Directory.CreateDirectory(externalDir);

            byte[] adalBytes = Encoding.UTF8.GetBytes("hardlinked-matching-onedrive-binary");
            byte[] admlBytes = Encoding.UTF8.GetBytes("<adml>single-link-clean-file</adml>");
            var manifest = new List<OneDriveResidueManifestEntry>
            {
                MakeEntry("adal.dll", adalBytes),
                MakeEntry("adm/OneDrive.adml", admlBytes)
            };

            adalPath = Path.Combine(versionDir, "adal.dll");
            var admlPath = Path.Combine(admDir, "OneDrive.adml");
            externalLinkPath = Path.Combine(externalDir, "shared-hardlink.dll");

            File.WriteAllBytes(adalPath, adalBytes);
            CreateHardLink(externalLinkPath, adalPath);
            File.SetAttributes(adalPath, FileAttributes.ReadOnly);
            File.WriteAllBytes(admlPath, admlBytes);

            var scan = OneDriveResidueEngine.Scan(versionDir, manifest);
            Assert.True(scan.VersionDirExists);
            Assert.Equal(1, scan.EligibleFileCount);
            Assert.Equal(admlBytes.Length, scan.EligibleBytes);
            Assert.Equal(1, scan.PreservedMismatchCount);
            Assert.Equal(0, scan.RejectedReparsePointCount);
            Assert.Empty(scan.Errors);

            var clean = OneDriveResidueEngine.Clean(versionDir, manifest);
            Assert.True(clean.VersionDirExistsBefore);
            Assert.Equal(1, clean.RemovedFileCount);
            Assert.Equal(admlBytes.Length, clean.RemovedBytes);
            Assert.Equal(1, clean.PreservedMismatchCount);
            Assert.Equal(0, clean.FailedCount);
            Assert.Empty(clean.Errors);

            Assert.False(File.Exists(admlPath));
            Assert.True(File.Exists(adalPath));
            Assert.True(File.Exists(externalLinkPath));
            Assert.Equal(adalBytes, File.ReadAllBytes(adalPath));
            Assert.Equal(adalBytes, File.ReadAllBytes(externalLinkPath));
            Assert.True((File.GetAttributes(adalPath) & FileAttributes.ReadOnly) != 0);
            Assert.True((File.GetAttributes(externalLinkPath) & FileAttributes.ReadOnly) != 0);

            var cleanAgain = OneDriveResidueEngine.Clean(versionDir, manifest);
            Assert.Equal(0, cleanAgain.RemovedFileCount);
            Assert.Equal(0, cleanAgain.RemovedBytes);
            Assert.Equal(1, cleanAgain.PreservedMismatchCount);
            Assert.Equal(0, cleanAgain.FailedCount);
            Assert.Empty(cleanAgain.Errors);
            Assert.True(File.Exists(adalPath));
            Assert.True((File.GetAttributes(adalPath) & FileAttributes.ReadOnly) != 0);

            var odScan = OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.True(odScan.Compliant);
            Assert.Equal(0, odScan.ResidueEligibleFileCount);
            Assert.Equal(1, odScan.ResiduePreservedMismatchCount);
            Assert.Null(odScan.ResidueError);
        }
        finally
        {
            ClearReadOnlyIfExists(adalPath);
            ClearReadOnlyIfExists(externalLinkPath);
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void AlternateDataStreamMatchingFile_PreservedAsMismatchWithoutModifyingReadOnlyOrRemoving()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-ads-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        string? adalPath = null;
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var versionDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", OneDriveResidueEngine.ResidueVersion);
            var admDir = Path.Combine(versionDir, "adm");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(admDir);

            byte[] adalBytes = Encoding.UTF8.GetBytes("ads-bearing-matching-onedrive-binary");
            byte[] adsBytes = Encoding.UTF8.GetBytes("user-attached-alternate-stream-data");
            byte[] admlBytes = Encoding.UTF8.GetBytes("<adml>default-stream-only</adml>");
            var manifest = new List<OneDriveResidueManifestEntry>
            {
                MakeEntry("adal.dll", adalBytes),
                MakeEntry("adm/OneDrive.adml", admlBytes)
            };

            adalPath = Path.Combine(versionDir, "adal.dll");
            var admlPath = Path.Combine(admDir, "OneDrive.adml");

            File.WriteAllBytes(adalPath, adalBytes);
            WriteAlternateDataStream(adalPath, "extra", adsBytes);
            File.SetAttributes(adalPath, FileAttributes.ReadOnly);
            File.WriteAllBytes(admlPath, admlBytes);

            var scan = OneDriveResidueEngine.Scan(versionDir, manifest);
            Assert.True(scan.VersionDirExists);
            Assert.Equal(1, scan.EligibleFileCount);
            Assert.Equal(admlBytes.Length, scan.EligibleBytes);
            Assert.Equal(1, scan.PreservedMismatchCount);
            Assert.Equal(0, scan.RejectedReparsePointCount);
            Assert.Empty(scan.Errors);

            var clean = OneDriveResidueEngine.Clean(versionDir, manifest);
            Assert.True(clean.VersionDirExistsBefore);
            Assert.Equal(1, clean.RemovedFileCount);
            Assert.Equal(admlBytes.Length, clean.RemovedBytes);
            Assert.Equal(1, clean.PreservedMismatchCount);
            Assert.Equal(0, clean.FailedCount);
            Assert.Empty(clean.Errors);

            Assert.False(File.Exists(admlPath));
            Assert.True(File.Exists(adalPath));
            Assert.Equal(adalBytes, File.ReadAllBytes(adalPath));
            Assert.Equal(adsBytes, ReadAlternateDataStream(adalPath, "extra"));
            Assert.True((File.GetAttributes(adalPath) & FileAttributes.ReadOnly) != 0);

            var cleanAgain = OneDriveResidueEngine.Clean(versionDir, manifest);
            Assert.Equal(0, cleanAgain.RemovedFileCount);
            Assert.Equal(0, cleanAgain.RemovedBytes);
            Assert.Equal(1, cleanAgain.PreservedMismatchCount);
            Assert.Equal(0, cleanAgain.FailedCount);
            Assert.Empty(cleanAgain.Errors);
            Assert.True(File.Exists(adalPath));
            Assert.Equal(adsBytes, ReadAlternateDataStream(adalPath, "extra"));
            Assert.True((File.GetAttributes(adalPath) & FileAttributes.ReadOnly) != 0);

            var odScan = OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false,
                residueManifestOverride: manifest);
            Assert.True(odScan.Compliant);
            Assert.Equal(0, odScan.ResidueEligibleFileCount);
            Assert.Equal(1, odScan.ResiduePreservedMismatchCount);
            Assert.Null(odScan.ResidueError);
        }
        finally
        {
            ClearReadOnlyIfExists(adalPath);
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    private static OneDriveResidueManifestEntry MakeEntry(string relativePath, byte[] bytes)
        => new(Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length, relativePath);

    private static void CleanupTestRegistryAndDirectory(string testUninstallBase, DirectoryInfo root)
    {
        try
        {
            using var rootKey = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            var guidSegment = testUninstallBase.Split('\\')[2];
            rootKey?.DeleteSubKeyTree(guidSegment, throwOnMissingSubKey: false);
        }
        catch { }

        try
        {
            if (root.Exists)
                root.Delete(recursive: true);
        }
        catch { }
    }

    private static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Non-elevated host without Windows Developer Mode lacks SeCreateSymbolicLinkPrivilege.
            return false;
        }
    }

    private static void CreateDirectoryJunction(string junctionPath, string targetDir)
    {
        Directory.CreateDirectory(junctionPath);
        var fullTarget = Path.GetFullPath(targetDir).TrimEnd('\\');
        var substituteName = @"\??\" + fullTarget;
        var printName = fullTarget;

        var subBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        ushort reparseDataLength = checked((ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2));

        var buffer = new byte[8 + reparseDataLength];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), reparseDataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), 0); // SubstituteNameOffset
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2))); // PrintNameOffset
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_ALL = 0x00000007;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;

        using var handle = CreateFileW(
            junctionPath,
            GENERIC_WRITE,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open directory for junction: {junctionPath}");

        if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_SET_REPARSE_POINT failed for junction: {junctionPath}");
    }

    private static void CreateHardLink(string newLinkPath, string existingFilePath)
    {
        if (!CreateHardLinkW(newLinkPath, existingFilePath, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateHardLinkW failed: {newLinkPath} -> {existingFilePath}");
    }

    private static void WriteAlternateDataStream(string filePath, string streamName, byte[] data)
    {
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_ALL = 0x00000007;
        const uint CREATE_ALWAYS = 2;
        const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

        var streamPath = @"\\?\" + Path.GetFullPath(filePath) + ":" + streamName + ":$DATA";
        using var handle = CreateFileW(
            streamPath,
            GENERIC_WRITE,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to create alternate data stream: {streamPath}");

        RandomAccess.Write(handle, data, 0);
    }

    private static byte[] ReadAlternateDataStream(string filePath, string streamName)
    {
        const uint GENERIC_READ = 0x80000000;
        const uint FILE_SHARE_ALL = 0x00000007;
        const uint OPEN_EXISTING = 3;
        const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

        var streamPath = @"\\?\" + Path.GetFullPath(filePath) + ":" + streamName + ":$DATA";
        using var handle = CreateFileW(
            streamPath,
            GENERIC_READ,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open alternate data stream: {streamPath}");

        long length = RandomAccess.GetLength(handle);
        var buffer = new byte[length];
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = RandomAccess.Read(handle, buffer.AsSpan(offset), offset);
            if (read <= 0)
                break;
            offset += read;
        }

        return buffer;
    }

    private static void ClearReadOnlyIfExists(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            if (File.Exists(path))
                File.SetAttributes(path, FileAttributes.Normal);
        }
        catch { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
