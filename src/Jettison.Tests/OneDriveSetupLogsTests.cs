using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class OneDriveSetupLogsTests
{
    [Theory]
    [InlineData("Install-2026-12-02.1007.8444.1.odl", true)]
    [InlineData("Install-PerUser-2026-12-15.1208.4048.1.aodl", true)]
    [InlineData("Uninstall-2026-12-15.0702.9088.1.odl", true)]
    [InlineData("Uninstall-PerUser-2026-12-15.0702.9088.12.aodl", true)]
    [InlineData("Uninstall-PerMachine-2026-12-15.1218.2916.1.aodl", true)]
    [InlineData("Uninstall-PerMachine-2026-12-15.1218.2916.1.odl", true)]
    [InlineData("Install-PerUser_2026-12-02_100732_7320-3948.log", true)]
    [InlineData("Install_2026-12-02_100732_7320-3948.log", true)]
    [InlineData("Uninstall_2026-12-15_070246_9088-5808.log", true)]
    [InlineData("Uninstall-PerUser_2026-12-15_070246_9088-5808.log", true)]
    [InlineData("Uninstall-PerMachine_2026-12-15_121828_2916-2896.log", true)]
    [InlineData("Update_2026-12-15_120920_9180-5972.log", true)]
    [InlineData("Install.log", false)]
    [InlineData("Uninstall.log", false)]
    [InlineData("Update.log", false)]
    [InlineData("Update_2026-12-15.log", false)]
    [InlineData("Update_2026-12-15_120920.log", false)]
    [InlineData("Update_notes.log", false)]
    [InlineData("Update_2026-12-15_120920_9180-5972.txt", false)]
    [InlineData("Update_2026-12-15_120920_9180-5972.log.bak", false)]
    [InlineData("Update_2026-13-40_120920_9180-5972.log", false)]
    [InlineData("Update_2026-02-29_120920_9180-5972.log", false)]
    [InlineData("Update_2026-12-15_249999_9180-5972.log", false)]
    [InlineData("Update-2026-12-15.1209.9180.1.odl", false)]
    [InlineData("Update-2026-12-15.1209.9180.1.aodl", false)]
    [InlineData("Update-PerUser_2026-12-15_120920_9180-5972.log", false)]
    [InlineData("Update-PerMachine_2026-12-15_120920_9180-5972.log", false)]
    [InlineData("Install-PerMachine-2026-12-15.1218.2916.1.aodl", false)]
    [InlineData("Install-PerMachine_2026-12-15_121828_2916-2896.log", false)]
    [InlineData("Uninstall-PerMachine-2026-13-40.1218.2916.1.aodl", false)]
    [InlineData("Uninstall-PerMachine-2026-12-15.2561.2916.1.odl", false)]
    [InlineData("Uninstall-PerMachine_2026-12-15_249999_2916-2896.log", false)]
    [InlineData("Uninstall-PerMachine-2026-12-15.1218.2916.1.log", false)]
    [InlineData("Uninstall-PerMachine_2026-12-15_121828_2916-2896.odl", false)]
    [InlineData("Uninstall-AllUsers-2026-12-15.1218.2916.1.aodl", false)]
    [InlineData("Setup.log", false)]
    [InlineData("SyncEngine-2026-12-02.1007.8444.1.odl", false)]
    [InlineData("General-2026-12-02.1007.8444.1.aodl", false)]
    [InlineData("Install-AllUsers-2026-12-02.1007.8444.1.odl", false)]
    [InlineData("Install-2026-12-02.1007.8444.1.odl.bak", false)]
    [InlineData("Install-2026-12-02.1007.8444.1.log", false)]
    [InlineData("Install-PerUser_2026-12-02_100732_7320-3948.odl", false)]
    [InlineData("Install-PerUser_2026-12-02_100732_7320-3948.txt", false)]
    [InlineData("Install-2026-13-40.1007.8444.1.odl", false)]
    [InlineData("Install-2026-12-02.2561.8444.1.odl", false)]
    [InlineData("Uninstall_2026-12-15_249999_9088-5808.log", false)]
    [InlineData("Install-2026-12-02.1007.8444.1.odl\n", false)]
    [InlineData("notes.txt", false)]
    [InlineData("", false)]
    public void SetupLogFileNameFilter_AllowsOnlyExpectedWindowsSetupLogForms(string name, bool expected)
    {
        Assert.Equal(expected, OneDriveResidueEngine.IsAllowedSetupLogFileName(name));
    }

    [Fact]
    public void LogsOnlyRun_ScanPlanApplyIdempotenceAndRollback_KeepsArbitraryNestedSyncedAndLogDir()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-logs-only-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var setupLogsDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", "setup", "logs");
            var nestedDir = Path.Combine(setupLogsDir, "nested");
            var matchingNamedDir = Path.Combine(setupLogsDir, "Uninstall-2026-12-15.0702.1111.1.odl");
            var matchingUpdateDir = Path.Combine(setupLogsDir, "Update_2026-12-14_120920_9180-5972.log");
            var syncedUserDir = Path.Combine(root.FullName, "UserProfile", "OneDrive", "setup", "logs");
            var stateDir = Path.Combine(root.FullName, "runs");

            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(nestedDir);
            Directory.CreateDirectory(matchingNamedDir);
            Directory.CreateDirectory(matchingUpdateDir);
            Directory.CreateDirectory(syncedUserDir);

            byte[] odlBytes = Encoding.UTF8.GetBytes("odl-install-telemetry");
            byte[] aodlBytes = Encoding.UTF8.GetBytes("aodl-peruser-install");
            byte[] installLogBytes = Encoding.UTF8.GetBytes("install-peruser-text-log");
            byte[] uninstallLogBytes = Encoding.UTF8.GetBytes("uninstall-text-log-payload");
            byte[] perMachineAodlBytes = Encoding.UTF8.GetBytes("aodl-permachine-uninstall");
            byte[] perMachineOdlBytes = Encoding.UTF8.GetBytes("odl-permachine-uninstall");
            byte[] perMachineLogBytes = Encoding.UTF8.GetBytes("log-permachine-uninstall");
            byte[] updateLogBytes = Encoding.UTF8.GetBytes("log-onedrive-update");

            var odlPath = Path.Combine(setupLogsDir, "Install-2026-12-02.1007.8444.1.odl");
            var aodlPath = Path.Combine(setupLogsDir, "Install-PerUser-2026-12-15.1208.4048.1.aodl");
            var installLogPath = Path.Combine(setupLogsDir, "Install-PerUser_2026-12-02_100732_7320-3948.log");
            var uninstallLogPath = Path.Combine(setupLogsDir, "Uninstall_2026-12-15_070246_9088-5808.log");
            var perMachineAodlPath = Path.Combine(setupLogsDir, "Uninstall-PerMachine-2026-12-15.1218.2916.1.aodl");
            var perMachineOdlPath = Path.Combine(setupLogsDir, "Uninstall-PerMachine-2026-12-15.1218.2916.1.odl");
            var perMachineLogPath = Path.Combine(setupLogsDir, "Uninstall-PerMachine_2026-12-15_121828_2916-2896.log");
            var updateLogPath = Path.Combine(setupLogsDir, "Update_2026-12-15_120920_9180-5972.log");

            var arbitraryFile = Path.Combine(setupLogsDir, "custom.log");
            var arbitraryUpdateFile = Path.Combine(setupLogsDir, "Update.log");
            var unknownVariantFile = Path.Combine(setupLogsDir, "Install-PerMachine_2026-12-15_121828_2916-2896.log");
            var syncEngineOdl = Path.Combine(setupLogsDir, "SyncEngine-2026-12-02.1007.8444.1.odl");
            var nestedAllowedName = Path.Combine(nestedDir, "Install-2026-12-02.1007.8444.1.odl");
            var nestedUpdateLog = Path.Combine(nestedDir, "Update_2026-12-15_120920_9180-5972.log");
            var insideMatchingDir = Path.Combine(matchingNamedDir, "keep.txt");
            var insideMatchingUpdateDir = Path.Combine(matchingUpdateDir, "keep-update-dir.txt");
            var syncedDoc = Path.Combine(syncedUserDir, "Install-2026-12-02.1007.8444.1.odl");

            File.WriteAllBytes(odlPath, odlBytes);
            File.SetAttributes(odlPath, FileAttributes.ReadOnly);
            File.WriteAllBytes(aodlPath, aodlBytes);
            File.WriteAllBytes(installLogPath, installLogBytes);
            File.WriteAllBytes(uninstallLogPath, uninstallLogBytes);
            File.WriteAllBytes(perMachineAodlPath, perMachineAodlBytes);
            File.WriteAllBytes(perMachineOdlPath, perMachineOdlBytes);
            File.WriteAllBytes(perMachineLogPath, perMachineLogBytes);
            File.WriteAllBytes(updateLogPath, updateLogBytes);

            File.WriteAllText(arbitraryFile, "keep-arbitrary");
            File.WriteAllText(arbitraryUpdateFile, "keep-arbitrary-update");
            File.WriteAllText(unknownVariantFile, "keep-unknown-variant");
            File.WriteAllText(syncEngineOdl, "keep-sync-engine-log");
            File.WriteAllText(nestedAllowedName, "keep-nested-no-recursion");
            File.WriteAllText(nestedUpdateLog, "keep-nested-update-log");
            File.WriteAllText(insideMatchingDir, "keep-matching-named-dir");
            File.WriteAllText(insideMatchingUpdateDir, "keep-matching-update-dir");
            File.WriteAllText(syncedDoc, "keep-synced-user-data");

            long expectedBytes = odlBytes.Length + aodlBytes.Length + installLogBytes.Length + uninstallLogBytes.Length
                + perMachineAodlBytes.Length + perMachineOdlBytes.Length + perMachineLogBytes.Length + updateLogBytes.Length;

            OneDriveState ScanIsolated() => OneDriveEngine.Scan(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            AppliedOneDriveRecord ApplyIsolated() => OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, _) => throw new InvalidOperationException("OneDriveSetup must not run for logs-only cleanup."),
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 500,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            var engine = new DebloatEngine(stateDir: stateDir);

            // 1. Scan discovers logs-only cleanup cleanly and preserves JSON schema (internal ScanBreakdown not serialized)
            var scanReport = engine.Scan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: ScanIsolated);
            var scanItem = Assert.Single(scanReport.Items);
            Assert.True(scanItem.Eligible);
            Assert.False(scanItem.Compliant);
            Assert.NotNull(scanItem.OneDriveState);
            Assert.False(scanItem.OneDriveState!.Installed);
            Assert.Equal(8, scanItem.OneDriveState.ResidueEligibleFileCount);
            Assert.Equal(expectedBytes, scanItem.OneDriveState.ResidueEligibleBytes);
            Assert.Equal(2, scanItem.OneDriveState.ResiduePreservedMismatchCount); // matchingNamedDir + matchingUpdateDir
            Assert.Null(scanItem.OneDriveState.ResidueError);

            using (var scanJson = JsonDocument.Parse(DebloatEngine.SerializeJson(scanReport)))
            {
                var odJson = scanJson.RootElement.GetProperty("Items")[0].GetProperty("OneDriveState");
                Assert.False(odJson.TryGetProperty("ScanBreakdown", out _));
                Assert.Equal(8, odJson.GetProperty("ResidueEligibleFileCount").GetInt32());
                Assert.Equal(expectedBytes, odJson.GetProperty("ResidueEligibleBytes").GetInt64());
            }

            // 2. Plan clearly states irreversible, file count, and byte count
            var planReport = engine.Plan(itemIds: ["onedrive.uninstall-onedrive"], oneDriveScanOverride: ScanIsolated);
            var planItem = Assert.Single(planReport.Items);
            Assert.True(planItem.Eligible);
            Assert.True(planItem.WillChange);
            Assert.Equal(8, planItem.EligibleResidueFileCount);
            Assert.Equal(expectedBytes, planItem.EligibleResidueBytes);
            var logsTarget = Assert.Single(planItem.Targets, t => t.ObjectType.Contains("OneDriveSetupLogs", StringComparison.Ordinal));
            Assert.Equal(setupLogsDir, logsTarget.Target);
            Assert.Contains("irreversib", logsTarget.Action, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("8", logsTarget.Action, StringComparison.Ordinal);
            Assert.Contains($"{expectedBytes} bytes", logsTarget.Action, StringComparison.Ordinal);

            // 3. Apply removes only the 8 direct-child Install/Uninstall/Update logs and preserves everything else + log directory
            var applyReport = engine.Apply(
                itemIds: ["onedrive.uninstall-onedrive"],
                runId: "od-logs-only-run",
                oneDriveApplyOverride: ApplyIsolated);

            Assert.False(applyReport.HasFailures);
            var appliedItem = Assert.Single(applyReport.Items);
            Assert.Equal("Applied", appliedItem.Status);
            Assert.True(appliedItem.Changed);
            Assert.NotNull(appliedItem.OneDriveRecord);
            Assert.False(appliedItem.OneDriveRecord!.Uninstalled);
            Assert.True(appliedItem.OneDriveRecord.ResidueCleaned);
            Assert.Equal(setupLogsDir, appliedItem.OneDriveRecord.ResidueDirPath);
            Assert.True(OneDriveEngine.IsSetupLogsDirPath(appliedItem.OneDriveRecord.ResidueDirPath));
            Assert.Equal(8, appliedItem.OneDriveRecord.ResidueRemovedFileCount);
            Assert.Equal(expectedBytes, appliedItem.OneDriveRecord.ResidueRemovedBytes);
            Assert.Equal(0, appliedItem.OneDriveRecord.ResidueFailedCount);

            Assert.False(File.Exists(odlPath));
            Assert.False(File.Exists(aodlPath));
            Assert.False(File.Exists(installLogPath));
            Assert.False(File.Exists(uninstallLogPath));
            Assert.False(File.Exists(perMachineAodlPath));
            Assert.False(File.Exists(perMachineOdlPath));
            Assert.False(File.Exists(perMachineLogPath));
            Assert.False(File.Exists(updateLogPath));

            Assert.True(Directory.Exists(setupLogsDir));
            Assert.Equal("keep-arbitrary", File.ReadAllText(arbitraryFile));
            Assert.Equal("keep-arbitrary-update", File.ReadAllText(arbitraryUpdateFile));
            Assert.Equal("keep-unknown-variant", File.ReadAllText(unknownVariantFile));
            Assert.Equal("keep-sync-engine-log", File.ReadAllText(syncEngineOdl));
            Assert.Equal("keep-nested-no-recursion", File.ReadAllText(nestedAllowedName));
            Assert.Equal("keep-nested-update-log", File.ReadAllText(nestedUpdateLog));
            Assert.Equal("keep-matching-named-dir", File.ReadAllText(insideMatchingDir));
            Assert.Equal("keep-matching-update-dir", File.ReadAllText(insideMatchingUpdateDir));
            Assert.Equal("keep-synced-user-data", File.ReadAllText(syncedDoc));

            // 4. Even when logs dir becomes completely empty after cleaning a log, the logs directory itself is NOT deleted
            File.Delete(arbitraryFile);
            File.Delete(arbitraryUpdateFile);
            File.Delete(unknownVariantFile);
            File.Delete(syncEngineOdl);
            Directory.Delete(nestedDir, recursive: true);
            Directory.Delete(matchingNamedDir, recursive: true);
            Directory.Delete(matchingUpdateDir, recursive: true);
            File.WriteAllBytes(uninstallLogPath, uninstallLogBytes);

            var cleanEmpty = ApplyIsolated();
            Assert.Equal("Applied", cleanEmpty.Status);
            Assert.Equal(1, cleanEmpty.ResidueRemovedFileCount);
            Assert.Equal(uninstallLogBytes.Length, cleanEmpty.ResidueRemovedBytes);
            Assert.False(File.Exists(uninstallLogPath));
            Assert.True(Directory.Exists(setupLogsDir));

            // 5. Idempotence
            var scanAfter = ScanIsolated();
            Assert.True(scanAfter.Compliant);
            Assert.Equal(0, scanAfter.ResidueEligibleFileCount);
            Assert.Equal(0, scanAfter.ResidueEligibleBytes);

            var secondApply = ApplyIsolated();
            Assert.False(secondApply.Changed);
            Assert.Equal("AlreadyCompliant", secondApply.Status);

            // 6. Rollback honestly reports irreversible setup log cleanup without requiring OneDrive reinstall or mentioning version binary cache
            var rbReport = engine.Rollback(
                runId: "od-logs-only-run",
                oneDriveRollbackOverride: rec => OneDriveEngine.Rollback(
                    rec,
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: fakeLocalAppData,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false));
            var rbItem = Assert.Single(rbReport.Items);
            Assert.Equal("NotReversible", rbItem.Status);
            Assert.Equal(OneDriveEngine.IrreversibleCacheRollbackMethod, rbItem.RollbackMethod);
            Assert.False(rbItem.CurrentUserRemoved);
            Assert.Null(rbItem.ReinstallCommand);
            Assert.Contains("OneDrive setup log cleanup", rbItem.Note ?? "", StringComparison.Ordinal);
            Assert.Contains("irreversible", rbItem.Note ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("reinstall is not required", rbItem.Note ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(OneDriveResidueEngine.ResidueVersion, rbItem.Note ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("binary cache", rbItem.Note ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void FullUninstall_CleansPreexistingAndNewlyWrittenSetupLogsWhileKeepingReinstallRequired()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-logs-full-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var oneDriveRoot = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive");
            var setupLogsDir = Path.Combine(oneDriveRoot, "setup", "logs");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(setupLogsDir);

            var fakeSetupExe = Path.Combine(fakeSys32, "OneDriveSetup.exe");
            var fakeOneDriveExe = Path.Combine(oneDriveRoot, "OneDrive.exe");
            File.WriteAllText(fakeSetupExe, "trusted-setup");
            File.WriteAllText(fakeOneDriveExe, "live-onedrive");

            using (var k = Registry.CurrentUser.CreateSubKey($@"{testUninstallBase}\OneDriveSetup.exe", writable: true)!)
                k.SetValue("DisplayName", "Microsoft OneDrive", RegistryValueKind.String);

            byte[] installBytes = Encoding.UTF8.GetBytes("preexisting-install-odl");
            byte[] updateBytes = Encoding.UTF8.GetBytes("preexisting-update-log");
            byte[] uninstallBytes = Encoding.UTF8.GetBytes("newly-created-uninstall-log");
            byte[] perMachineBytes = Encoding.UTF8.GetBytes("newly-created-permachine-aodl");
            var installOdl = Path.Combine(setupLogsDir, "Install-2026-12-02.1007.8444.1.odl");
            var updateLog = Path.Combine(setupLogsDir, "Update_2026-12-15_120920_9180-5972.log");
            var uninstallLog = Path.Combine(setupLogsDir, "Uninstall-PerMachine_2026-12-15_121828_2916-2896.log");
            var perMachineAodl = Path.Combine(setupLogsDir, "Uninstall-PerMachine-2026-12-15.1218.2916.1.aodl");
            File.WriteAllBytes(installOdl, installBytes);
            File.WriteAllBytes(updateLog, updateBytes);

            var engine = new DebloatEngine(stateDir: Path.Combine(root.FullName, "runs"));
            var plan = engine.Plan(
                itemIds: ["onedrive.uninstall-onedrive"],
                oneDriveScanOverride: () => OneDriveEngine.Scan(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: fakeLocalAppData,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false));
            var logsTarget = Assert.Single(Assert.Single(plan.Items).Targets, t => t.ObjectType.Contains("OneDriveSetupLogs", StringComparison.Ordinal));
            Assert.Contains("irreversib", logsTarget.Action, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Install/Uninstall/Update", logsTarget.Action, StringComparison.Ordinal);

            var applied = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                runSetupOverride: (_, arg) =>
                {
                    Assert.Equal("/uninstall", arg);
                    using var u = Registry.CurrentUser.OpenSubKey(testUninstallBase, writable: true);
                    u?.DeleteSubKeyTree("OneDriveSetup.exe", throwOnMissingSubKey: false);
                    File.Delete(fakeOneDriveExe);
                    File.WriteAllBytes(uninstallLog, uninstallBytes);
                    File.WriteAllBytes(perMachineAodl, perMachineBytes);
                    return 0;
                },
                isSetupRunningOverride: () => false,
                verifyTimeoutMs: 1000,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            Assert.True(applied.Changed);
            Assert.True(applied.Uninstalled);
            Assert.True(applied.ResidueCleaned);
            Assert.Equal("Applied", applied.Status);
            Assert.Equal(setupLogsDir, applied.ResidueDirPath);
            Assert.Equal(4, applied.ResidueRemovedFileCount);
            Assert.Equal(installBytes.Length + updateBytes.Length + uninstallBytes.Length + perMachineBytes.Length, applied.ResidueRemovedBytes);
            Assert.False(File.Exists(installOdl));
            Assert.False(File.Exists(updateLog));
            Assert.False(File.Exists(uninstallLog));
            Assert.False(File.Exists(perMachineAodl));
            Assert.True(Directory.Exists(setupLogsDir));

            var rb = OneDriveEngine.Rollback(
                new AppliedItemRecord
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
                },
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => false);

            Assert.Equal("ReinstallRequired", rb.Status);
            Assert.Equal("ReinstallRequired", rb.RollbackMethod);
            Assert.Contains("OneDrive setup log", rb.Note ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(OneDriveResidueEngine.ResidueVersion, rb.Note ?? "", StringComparison.Ordinal);
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void UnsafePaths_RejectedWithoutTouchingFiles()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-logs-unsafe-");
        try
        {
            var arbitraryLogs = Path.Combine(root.FullName, "Arbitrary", "logs");
            var syncedLogs = Path.Combine(root.FullName, "UserProfile", "OneDrive", "setup", "logs");
            Directory.CreateDirectory(arbitraryLogs);
            Directory.CreateDirectory(syncedLogs);

            var file1 = Path.Combine(arbitraryLogs, "Install-2026-12-02.1007.8444.1.odl");
            var file2 = Path.Combine(syncedLogs, "Uninstall_2026-12-15_070246_9088-5808.log");
            File.WriteAllText(file1, "must-not-delete-1");
            File.WriteAllText(file2, "must-not-delete-2");

            string[] badPaths =
            [
                "",
                arbitraryLogs,
                syncedLogs,
                @"\\server\share\Microsoft\OneDrive\setup\logs",
                @"Microsoft\OneDrive\setup\logs",
                @"C:\Microsoft\OneDrive\setup\logs",
                Path.Combine(root.FullName, "LocalAppData", "Microsoft", "OneDrive", "setup", "..", "setup", "logs")
            ];

            foreach (var bad in badPaths)
            {
                var scan = OneDriveResidueEngine.ScanSetupLogs(bad);
                Assert.NotEmpty(scan.Errors);
                Assert.Equal(0, scan.EligibleFileCount);

                var clean = OneDriveResidueEngine.CleanSetupLogs(bad);
                Assert.NotEmpty(clean.Errors);
                Assert.True(clean.FailedCount >= 1);
                Assert.Equal(0, clean.RemovedFileCount);
            }

            Assert.Equal("must-not-delete-1", File.ReadAllText(file1));
            Assert.Equal("must-not-delete-2", File.ReadAllText(file2));
        }
        finally
        {
            try { if (root.Exists) root.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void ReparsePointsHardlinksAdsAndLockedLogs_FailClosedOrPreserveSafely()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-logs-guards-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        var createdJunctions = new List<string>();
        string? hardlinkLog = null;
        string? externalHardlink = null;
        string? adsLog = null;
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            Directory.CreateDirectory(fakeSys32);

            // A. Junction at setup\logs -> external victim dir
            {
                var localA = Path.Combine(root.FullName, "CaseA", "LocalAppData");
                var setupDirA = Path.Combine(localA, "Microsoft", "OneDrive", "setup");
                var victimLogsA = Path.Combine(root.FullName, "CaseA", "VictimLogs");
                Directory.CreateDirectory(setupDirA);
                Directory.CreateDirectory(victimLogsA);
                var victimFile = Path.Combine(victimLogsA, "Install-2026-12-02.1007.8444.1.odl");
                File.WriteAllText(victimFile, "victim-a");

                var logsJunction = Path.Combine(setupDirA, "logs");
                CreateDirectoryJunction(logsJunction, victimLogsA);
                createdJunctions.Add(logsJunction);

                var scanA = OneDriveEngine.Scan(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localA,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false);
                Assert.False(scanA.Compliant);
                Assert.Equal(0, scanA.ResidueEligibleFileCount);
                Assert.Contains("reparse point", scanA.ResidueError ?? "", StringComparison.OrdinalIgnoreCase);

                var applyA = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localA,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false);
                Assert.Equal("Failed", applyA.Status);
                Assert.False(applyA.Changed);
                Assert.Equal(0, applyA.ResidueRemovedFileCount);
                Assert.Equal("victim-a", File.ReadAllText(victimFile));
            }

            // B. Junction at ancestor setup dir
            {
                var localB = Path.Combine(root.FullName, "CaseB", "LocalAppData");
                var oneDriveB = Path.Combine(localB, "Microsoft", "OneDrive");
                var victimSetupB = Path.Combine(root.FullName, "CaseB", "VictimSetup");
                var victimLogsB = Path.Combine(victimSetupB, "logs");
                Directory.CreateDirectory(oneDriveB);
                Directory.CreateDirectory(victimLogsB);
                var victimFile = Path.Combine(victimLogsB, "Uninstall_2026-12-15_070246_9088-5808.log");
                File.WriteAllText(victimFile, "victim-b");

                var setupJunction = Path.Combine(oneDriveB, "setup");
                CreateDirectoryJunction(setupJunction, victimSetupB);
                createdJunctions.Add(setupJunction);

                var applyB = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localB,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false);
                Assert.Equal("Failed", applyB.Status);
                Assert.Equal(0, applyB.ResidueRemovedFileCount);
                Assert.Equal("victim-b", File.ReadAllText(victimFile));
            }

            // C. Direct-child reparse point with allowed log name (directory junction + optional file symlink)
            {
                var localC = Path.Combine(root.FullName, "CaseC", "LocalAppData");
                var logsC = Path.Combine(localC, "Microsoft", "OneDrive", "setup", "logs");
                var victimC = Path.Combine(root.FullName, "CaseC", "VictimChild");
                Directory.CreateDirectory(logsC);
                Directory.CreateDirectory(victimC);
                var victimInside = Path.Combine(victimC, "keep.txt");
                File.WriteAllText(victimInside, "victim-c-dir");

                var childJunction = Path.Combine(logsC, "Install-2026-12-02.1007.8444.1.odl");
                CreateDirectoryJunction(childJunction, victimC);
                createdJunctions.Add(childJunction);

                var scanC = OneDriveResidueEngine.ScanSetupLogs(logsC);
                Assert.Equal(0, scanC.EligibleFileCount);
                Assert.Equal(1, scanC.RejectedReparsePointCount);
                Assert.Contains(scanC.Errors, e => e.Contains("reparse point", StringComparison.OrdinalIgnoreCase));

                var cleanC = OneDriveResidueEngine.CleanSetupLogs(logsC);
                Assert.Equal(0, cleanC.RemovedFileCount);
                Assert.Equal(1, cleanC.FailedCount);
                Assert.True(Directory.Exists(childJunction));
                Assert.Equal("victim-c-dir", File.ReadAllText(victimInside));

                var victimFileC = Path.Combine(root.FullName, "CaseC", "victim-target.log");
                File.WriteAllText(victimFileC, "victim-c-symlink");
                var fileSymlink = Path.Combine(logsC, "Uninstall_2026-12-15_070246_9088-5808.log");
                if (TryCreateFileSymlink(fileSymlink, victimFileC))
                {
                    var cleanSym = OneDriveResidueEngine.CleanSetupLogs(logsC);
                    Assert.Equal(0, cleanSym.RemovedFileCount);
                    Assert.True(cleanSym.FailedCount >= 2);
                    Assert.True(File.Exists(fileSymlink));
                    Assert.Equal("victim-c-symlink", File.ReadAllText(victimFileC));
                }
            }

            // D. Hardlink + ADS preserved untouched without clearing ReadOnly; locked log reports error
            {
                var localD = Path.Combine(root.FullName, "CaseD", "LocalAppData");
                var logsD = Path.Combine(localD, "Microsoft", "OneDrive", "setup", "logs");
                var externalD = Path.Combine(root.FullName, "CaseD", "External");
                Directory.CreateDirectory(logsD);
                Directory.CreateDirectory(externalD);

                hardlinkLog = Path.Combine(logsD, "Install-2026-12-02.1007.8444.1.odl");
                externalHardlink = Path.Combine(externalD, "shared.odl");
                File.WriteAllText(hardlinkLog, "hardlink-payload");
                CreateHardLink(externalHardlink, hardlinkLog);
                File.SetAttributes(hardlinkLog, FileAttributes.ReadOnly);

                adsLog = Path.Combine(logsD, "Install-PerUser-2026-12-15.1208.4048.1.aodl");
                File.WriteAllText(adsLog, "ads-payload");
                WriteAlternateDataStream(adsLog, "meta", Encoding.UTF8.GetBytes("extra-stream"));
                File.SetAttributes(adsLog, FileAttributes.ReadOnly);

                var lockedLog = Path.Combine(logsD, "Uninstall_2026-12-15_070246_9088-5808.log");
                File.WriteAllText(lockedLog, "locked-log-bytes");

                var scanD = OneDriveResidueEngine.ScanSetupLogs(logsD);
                Assert.Equal(1, scanD.EligibleFileCount); // only lockedLog (hardlink and ADS preserved)
                Assert.Equal(2, scanD.PreservedCount);
                Assert.Empty(scanD.Errors);

                using (var lockStream = new FileStream(lockedLog, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var failedApply = OneDriveEngine.Apply(
                        systemDirectoryOverride: fakeSys32,
                        uninstallSubKeyOverride: testUninstallBase,
                        isSetupRunningOverride: () => false,
                        localAppDataOverride: localD,
                        isClientRunningOverride: () => false,
                        isMachineInstalledOverride: () => false);

                    Assert.Equal("Failed", failedApply.Status);
                    Assert.False(failedApply.Changed);
                    Assert.Equal(0, failedApply.ResidueRemovedFileCount);
                    Assert.Equal(1, failedApply.ResidueFailedCount);
                    Assert.NotNull(failedApply.ResidueErrors);
                    Assert.NotEmpty(failedApply.ResidueErrors!);
                }

                // Hardlink & ADS remained untouched with ReadOnly intact; locked log now cleans cleanly
                var okApply = OneDriveEngine.Apply(
                    systemDirectoryOverride: fakeSys32,
                    uninstallSubKeyOverride: testUninstallBase,
                    isSetupRunningOverride: () => false,
                    localAppDataOverride: localD,
                    isClientRunningOverride: () => false,
                    isMachineInstalledOverride: () => false);
                Assert.Equal("Applied", okApply.Status);
                Assert.Equal(1, okApply.ResidueRemovedFileCount);
                Assert.False(File.Exists(lockedLog));
                Assert.True(File.Exists(hardlinkLog));
                Assert.True((File.GetAttributes(hardlinkLog) & FileAttributes.ReadOnly) != 0);
                Assert.True(File.Exists(adsLog));
                Assert.True((File.GetAttributes(adsLog) & FileAttributes.ReadOnly) != 0);
                Assert.True(Directory.Exists(logsD));
            }
        }
        finally
        {
            foreach (var j in createdJunctions)
            {
                try { if (Directory.Exists(j)) Directory.Delete(j, recursive: false); } catch { }
            }
            ClearReadOnlyIfExists(hardlinkLog);
            ClearReadOnlyIfExists(externalHardlink);
            ClearReadOnlyIfExists(adsLog);
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

    [Fact]
    public void LogsOnly_BlockedWhenMachineInstalledOrClientRunning()
    {
        var root = Directory.CreateTempSubdirectory("jettison-od-logs-precond-");
        var testUninstallBase = $@"Software\JettisonTest\{Guid.NewGuid():N}\Uninstall";
        try
        {
            var fakeSys32 = Path.Combine(root.FullName, "System32");
            var fakeLocalAppData = Path.Combine(root.FullName, "LocalAppData");
            var logsDir = Path.Combine(fakeLocalAppData, "Microsoft", "OneDrive", "setup", "logs");
            Directory.CreateDirectory(fakeSys32);
            Directory.CreateDirectory(logsDir);

            var logPath = Path.Combine(logsDir, "Install-2026-12-02.1007.8444.1.odl");
            File.WriteAllText(logPath, "protected-log");

            var applyMachine = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => false,
                isMachineInstalledOverride: () => true);
            Assert.Equal("SkippedIneligible", applyMachine.Status);
            Assert.False(applyMachine.Changed);
            Assert.Equal(0, applyMachine.ResidueRemovedFileCount);
            Assert.Contains("setup log cleanup", applyMachine.Reason ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(logsDir, applyMachine.ResidueDirPath);
            Assert.True(File.Exists(logPath));

            var applyClient = OneDriveEngine.Apply(
                systemDirectoryOverride: fakeSys32,
                uninstallSubKeyOverride: testUninstallBase,
                isSetupRunningOverride: () => false,
                setupWaitTimeoutMs: 30,
                pollIntervalMs: 10,
                localAppDataOverride: fakeLocalAppData,
                isClientRunningOverride: () => true,
                isMachineInstalledOverride: () => false);
            Assert.Equal("Failed", applyClient.Status);
            Assert.False(applyClient.Changed);
            Assert.Equal(0, applyClient.ResidueRemovedFileCount);
            Assert.Contains("setup log cleanup", applyClient.Reason ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(logsDir, applyClient.ResidueDirPath);
            Assert.True(File.Exists(logPath));
        }
        finally
        {
            CleanupTestRegistryAndDirectory(testUninstallBase, root);
        }
    }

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
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 0xA0000003u);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), reparseDataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2)));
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
