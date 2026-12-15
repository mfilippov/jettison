using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Jettison.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class SystemFolderEngineTests
{
    [Fact]
    public void GetSystemSystemFolderPath_DerivesSystemDriveRootAndRejectsInvalidInputs()
    {
        Assert.Equal(@"C:\inetpub", SystemFolderEngine.GetFolderPath(@"C:\Windows\System32", "dev.hide-inetpub"));
        Assert.Equal(@"D:\inetpub", SystemFolderEngine.GetFolderPath(@"D:\Windows\System32", "dev.hide-inetpub"));
        Assert.Throws<InvalidOperationException>(() => SystemFolderEngine.GetFolderPath("", "dev.hide-inetpub"));
        Assert.Throws<InvalidOperationException>(() => SystemFolderEngine.GetFolderPath(@"\\server\share\System32", "dev.hide-inetpub"));
    }

    [Fact]
    public void ScanPlanApplyAndRollback_EmptyDirectory_AddsOnlyHiddenPreservesTimestampsAndRestoresCleanly()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-happy-");
        try
        {
            var inetpubDir = Path.Combine(root.FullName, "system-folder");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(inetpubDir);

            // Set deterministic non-current timestamps to verify FileBasicInfo timestamps=0 preservation.
            var origCreation = new DateTime(2025, 4, 10, 8, 30, 0, DateTimeKind.Utc);
            var origWrite = new DateTime(2025, 4, 10, 9, 45, 0, DateTimeKind.Utc);
            Directory.SetCreationTimeUtc(inetpubDir, origCreation);
            Directory.SetLastWriteTimeUtc(inetpubDir, origWrite);
            var origAttrs = File.GetAttributes(inetpubDir);
            Assert.Equal(0, (int)(origAttrs & FileAttributes.Hidden));
            Assert.Equal(0, (int)(origAttrs & FileAttributes.System));

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = true
            };

            // 1. Scan
            var scan = engine.Scan(itemIds: ["dev.hide-inetpub"]);
            var scanItem = Assert.Single(scan.Items);
            Assert.True(scanItem.Eligible);
            Assert.False(scanItem.Compliant);
            Assert.NotNull(scanItem.SystemFolderState);
            Assert.Equal("ReadyToHide", scanItem.SystemFolderState!.Status);
            Assert.True(scanItem.SystemFolderState.Exists);
            Assert.True(scanItem.SystemFolderState.IsDirectory);
            Assert.False(scanItem.SystemFolderState.IsReparsePoint);
            Assert.True(scanItem.SystemFolderState.IsEmpty);
            Assert.False(scanItem.SystemFolderState.IsHidden);
            Assert.False(string.IsNullOrWhiteSpace(scanItem.SystemFolderState.VolumeSerialNumber));
            Assert.False(string.IsNullOrWhiteSpace(scanItem.SystemFolderState.FileId));

            var scanJson = DebloatEngine.SerializeJson(scan);
            Assert.DoesNotContain(inetpubDir, scanJson, StringComparison.OrdinalIgnoreCase);

            // 2. Plan
            var plan = engine.Plan(itemIds: ["dev.hide-inetpub"]);
            var planItem = Assert.Single(plan.Items);
            Assert.True(planItem.Eligible);
            Assert.True(planItem.WillChange);
            Assert.Equal("RestoreSystemFolderAttributes", planItem.RollbackMethod);
            var target = Assert.Single(planItem.Targets);
            Assert.Equal("DirectoryAttributes", target.ObjectType);
            Assert.Equal(SystemFolderEngine.DisplayPath("dev.hide-inetpub"), target.Target);

            var planJson = DebloatEngine.SerializeJson(plan);
            Assert.DoesNotContain(inetpubDir, planJson, StringComparison.OrdinalIgnoreCase);

            // 3. Apply
            var apply = engine.Apply(itemIds: ["dev.hide-inetpub"], runId: "inetpub-happy");
            Assert.False(apply.HasFailures);
            Assert.True(apply.AnyChanged);
            var appliedItem = Assert.Single(apply.Items);
            Assert.Equal("Applied", appliedItem.Status);
            Assert.True(appliedItem.Changed);
            Assert.NotNull(appliedItem.SystemFolderRecord);
            Assert.Equal("Applied", appliedItem.SystemFolderRecord!.Status);
            Assert.True(appliedItem.SystemFolderRecord.BeforeAttributes.HasValue);
            Assert.True(appliedItem.SystemFolderRecord.AfterAttributes.HasValue);
            Assert.Equal(0u, appliedItem.SystemFolderRecord.BeforeAttributes.Value & (uint)FileAttributes.Hidden);
            Assert.NotEqual(0u, appliedItem.SystemFolderRecord.AfterAttributes.Value & (uint)FileAttributes.Hidden);
            Assert.Equal(0u, appliedItem.SystemFolderRecord.AfterAttributes.Value & (uint)FileAttributes.System);
            Assert.False(string.IsNullOrWhiteSpace(appliedItem.SystemFolderRecord.VolumeSerialNumber));
            Assert.False(string.IsNullOrWhiteSpace(appliedItem.SystemFolderRecord.FileId));

            var snapshotText = File.ReadAllText(apply.SnapshotPath);
            Assert.DoesNotContain(inetpubDir, snapshotText, StringComparison.OrdinalIgnoreCase);

            // Verify live filesystem state: Hidden added, SYSTEM NOT added, timestamps preserved, still empty.
            var afterApplyAttrs = File.GetAttributes(inetpubDir);
            Assert.True((afterApplyAttrs & FileAttributes.Hidden) != 0);
            Assert.True((afterApplyAttrs & FileAttributes.System) == 0);
            Assert.Equal(origCreation, Directory.GetCreationTimeUtc(inetpubDir));
            Assert.Equal(origWrite, Directory.GetLastWriteTimeUtc(inetpubDir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(inetpubDir));

            // 4. Idempotent re-scan and re-apply
            var scanAfter = engine.Scan(itemIds: ["dev.hide-inetpub"]);
            var scanAfterItem = Assert.Single(scanAfter.Items);
            Assert.True(scanAfterItem.Compliant);
            Assert.Equal("AlreadyHidden", scanAfterItem.SystemFolderState!.Status);

            var secondApply = engine.Apply(itemIds: ["dev.hide-inetpub"], runId: "inetpub-second");
            Assert.False(secondApply.AnyChanged);
            var secondItem = Assert.Single(secondApply.Items);
            Assert.Equal("AlreadyCompliant", secondItem.Status);
            Assert.False(secondItem.Changed);
            Assert.Equal("AlreadyHidden", secondItem.SystemFolderRecord!.Status);

            // 5. Dry-run rollback
            var dryRb = engine.Rollback(runId: "inetpub-happy", dryRun: true);
            Assert.Equal(0, dryRb.ConflictCount);
            var dryItem = Assert.Single(dryRb.Items);
            Assert.Equal("WillRestore", dryItem.Status);
            Assert.Equal("RestoreSystemFolderAttributes", dryItem.RollbackMethod);
            Assert.True((File.GetAttributes(inetpubDir) & FileAttributes.Hidden) != 0);

            // 6. Live rollback
            var rb = engine.Rollback(runId: "inetpub-happy", dryRun: false);
            Assert.Equal(0, rb.ConflictCount);
            var rbItem = Assert.Single(rb.Items);
            Assert.Equal("Restored", rbItem.Status);
            Assert.Equal("RestoreSystemFolderAttributes", rbItem.RollbackMethod);

            var restoredAttrs = File.GetAttributes(inetpubDir);
            Assert.True((restoredAttrs & FileAttributes.Hidden) == 0);
            Assert.True((restoredAttrs & FileAttributes.System) == 0);
            Assert.Equal(origCreation, Directory.GetCreationTimeUtc(inetpubDir));
            Assert.Equal(origWrite, Directory.GetLastWriteTimeUtc(inetpubDir));

            // 7. Second rollback sees AlreadyRestored without conflict
            var rbAgain = engine.Rollback(runId: "inetpub-happy", dryRun: false);
            Assert.Equal(0, rbAgain.ConflictCount);
            Assert.Equal("AlreadyRestored", Assert.Single(rbAgain.Items).Status);
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void SafeNoOps_MissingAlreadyHiddenNonEmptyFileAndJunction_NeverMutateTarget()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-noops-");
        string? junctionPath = null;
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");

            // A. Missing directory
            var missingPath = Path.Combine(root.FullName, "missing-inetpub");
            var missingEngine = new DebloatEngine(stateDir: stateDir) { SystemFolderPathOverride = missingPath, IsElevatedOverride = true };
            var missingScan = Assert.Single(missingEngine.Scan(itemIds: ["dev.hide-inetpub"]).Items);
            Assert.True(missingScan.Compliant);
            Assert.Equal("Missing", missingScan.SystemFolderState!.Status);
            Assert.NotEmpty(missingScan.EligibilityNotes);
            Assert.False(Assert.Single(missingEngine.Plan(itemIds: ["dev.hide-inetpub"]).Items).WillChange);

            var missingApply = missingEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "noop-missing");
            Assert.False(missingApply.AnyChanged);
            Assert.False(missingApply.HasFailures);
            var missingItem = Assert.Single(missingApply.Items);
            Assert.Equal("NoOp", missingItem.Status);
            Assert.Equal("Missing", missingItem.SystemFolderRecord!.Status);
            Assert.False(Directory.Exists(missingPath));
            Assert.Equal("SkippedUnchanged", Assert.Single(missingEngine.Rollback(runId: "noop-missing").Items).Status);

            // B. Already hidden directory
            var alreadyHiddenPath = Path.Combine(root.FullName, "hidden-inetpub");
            Directory.CreateDirectory(alreadyHiddenPath);
            File.SetAttributes(alreadyHiddenPath, File.GetAttributes(alreadyHiddenPath) | FileAttributes.Hidden);
            var hiddenEngine = new DebloatEngine(stateDir: stateDir) { SystemFolderPathOverride = alreadyHiddenPath, IsElevatedOverride = true };
            var hiddenScan = Assert.Single(hiddenEngine.Scan(itemIds: ["dev.hide-inetpub"]).Items);
            Assert.True(hiddenScan.Compliant);
            Assert.Equal("AlreadyHidden", hiddenScan.SystemFolderState!.Status);
            var hiddenApply = hiddenEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "noop-hidden");
            Assert.False(hiddenApply.AnyChanged);
            Assert.Equal("AlreadyCompliant", Assert.Single(hiddenApply.Items).Status);
            Assert.Equal("AlreadyHidden", Assert.Single(hiddenApply.Items).SystemFolderRecord!.Status);
            Assert.Equal("SkippedUnchanged", Assert.Single(hiddenEngine.Rollback(runId: "noop-hidden").Items).Status);
            Assert.True((File.GetAttributes(alreadyHiddenPath) & FileAttributes.Hidden) != 0);

            // C. Non-empty IIS-like directory (including hidden child file)
            var nonEmptyPath = Path.Combine(root.FullName, "nonempty-inetpub");
            Directory.CreateDirectory(nonEmptyPath);
            var hiddenChild = Path.Combine(nonEmptyPath, ".iis-marker");
            File.WriteAllText(hiddenChild, "keep-iis");
            File.SetAttributes(hiddenChild, FileAttributes.Hidden);

            var nonEmptyEngine = new DebloatEngine(stateDir: stateDir) { SystemFolderPathOverride = nonEmptyPath, IsElevatedOverride = true };
            var nonEmptyScan = Assert.Single(nonEmptyEngine.Scan(itemIds: ["dev.hide-inetpub"]).Items);
            Assert.True(nonEmptyScan.Compliant);
            Assert.Equal("NonEmpty", nonEmptyScan.SystemFolderState!.Status);
            Assert.False(nonEmptyScan.SystemFolderState.IsEmpty);
            Assert.False(Assert.Single(nonEmptyEngine.Plan(itemIds: ["dev.hide-inetpub"]).Items).WillChange);

            var nonEmptyApply = nonEmptyEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "noop-nonempty");
            Assert.False(nonEmptyApply.AnyChanged);
            Assert.Equal("NoOp", Assert.Single(nonEmptyApply.Items).Status);
            Assert.Equal("NonEmpty", Assert.Single(nonEmptyApply.Items).SystemFolderRecord!.Status);
            Assert.True((File.GetAttributes(nonEmptyPath) & FileAttributes.Hidden) == 0);
            Assert.Equal("keep-iis", File.ReadAllText(hiddenChild));

            // D. Regular file at target path
            var filePath = Path.Combine(root.FullName, "file-inetpub");
            File.WriteAllText(filePath, "not-a-dir");
            var fileEngine = new DebloatEngine(stateDir: stateDir) { SystemFolderPathOverride = filePath, IsElevatedOverride = true };
            var fileScan = Assert.Single(fileEngine.Scan(itemIds: ["dev.hide-inetpub"]).Items);
            Assert.True(fileScan.Compliant);
            Assert.Equal("NotADirectory", fileScan.SystemFolderState!.Status);
            Assert.False(fileScan.SystemFolderState.IsDirectory);
            var fileApply = fileEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "noop-file");
            Assert.False(fileApply.AnyChanged);
            Assert.Equal("NoOp", Assert.Single(fileApply.Items).Status);
            Assert.Equal("NotADirectory", Assert.Single(fileApply.Items).SystemFolderRecord!.Status);
            Assert.True((File.GetAttributes(filePath) & FileAttributes.Hidden) == 0);
            Assert.Equal("not-a-dir", File.ReadAllText(filePath));

            // E. Directory junction (reparse point) pointing to an empty target directory
            var realTarget = Path.Combine(root.FullName, "junction-target");
            Directory.CreateDirectory(realTarget);
            junctionPath = Path.Combine(root.FullName, "junction-inetpub");
            CreateDirectoryJunction(junctionPath, realTarget);

            var juncEngine = new DebloatEngine(stateDir: stateDir) { SystemFolderPathOverride = junctionPath, IsElevatedOverride = true };
            var juncScan = Assert.Single(juncEngine.Scan(itemIds: ["dev.hide-inetpub"]).Items);
            Assert.True(juncScan.Compliant);
            Assert.True(juncScan.SystemFolderState!.IsReparsePoint);
            Assert.Equal("ReparsePoint", juncScan.SystemFolderState.Status);

            var juncApply = juncEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "noop-junction");
            Assert.False(juncApply.AnyChanged);
            Assert.Equal("NoOp", Assert.Single(juncApply.Items).Status);
            Assert.Equal("ReparsePoint", Assert.Single(juncApply.Items).SystemFolderRecord!.Status);
            Assert.True((File.GetAttributes(junctionPath) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(realTarget) & FileAttributes.Hidden) == 0);
        }
        finally
        {
            RemoveJunctionIfExists(junctionPath);
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void Rollback_DetectsExternalAttributeConflict_AndAllowsForceOnlyOnSameObject()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-conflict-");
        try
        {
            var inetpubDir = Path.Combine(root.FullName, "system-folder");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(inetpubDir);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = true
            };

            var apply = engine.Apply(itemIds: ["dev.hide-inetpub"], runId: "attr-conflict");
            Assert.True(apply.AnyChanged);

            // Modify an attribute bit on the SAME directory after Apply.
            var curAttrs = File.GetAttributes(inetpubDir);
            File.SetAttributes(inetpubDir, curAttrs ^ FileAttributes.Archive);
            var actualModifiedAttrs = File.GetAttributes(inetpubDir);
            Assert.NotEqual(curAttrs, actualModifiedAttrs);

            // Both dry-run and live rollback without --force must report Conflict and leave attributes untouched.
            var dryConflict = engine.Rollback(runId: "attr-conflict", dryRun: true, force: false);
            Assert.Equal(1, dryConflict.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(dryConflict.Items).Status);
            Assert.Equal(actualModifiedAttrs, File.GetAttributes(inetpubDir));

            var liveConflict = engine.Rollback(runId: "attr-conflict", dryRun: false, force: false);
            Assert.Equal(1, liveConflict.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(liveConflict.Items).Status);
            Assert.Equal(actualModifiedAttrs, File.GetAttributes(inetpubDir));

            // With --force on the SAME object, rollback restores pre-apply attributes.
            var forced = engine.Rollback(runId: "attr-conflict", dryRun: false, force: true);
            Assert.Equal(0, forced.ConflictCount);
            Assert.Equal("RestoredForced", Assert.Single(forced.Items).Status);
            var restored = File.GetAttributes(inetpubDir);
            Assert.True((restored & FileAttributes.Hidden) == 0);
            Assert.True((restored & FileAttributes.System) == 0);
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void Rollback_RefusesReplacementReparseFileDeletionOrIncompleteSnapshot_EvenWithForce()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-replace-");
        string? junctionPath = null;
        try
        {
            var inetpubDir = Path.Combine(root.FullName, "system-folder");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(inetpubDir);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = true
            };

            var apply = engine.Apply(itemIds: ["dev.hide-inetpub"], runId: "replace-run");
            var appliedRec = Assert.Single(apply.Items);
            Assert.True(appliedRec.Changed);

            // A. Replaced by a newly created directory (even with Hidden set) -> Conflict even with --force
            Directory.Delete(inetpubDir);
            Directory.CreateDirectory(inetpubDir);
            File.SetAttributes(inetpubDir, File.GetAttributes(inetpubDir) | FileAttributes.Hidden);

            var rbReplaced = engine.Rollback(runId: "replace-run", dryRun: false, force: true);
            Assert.Equal(1, rbReplaced.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbReplaced.Items).Status);
            Assert.True((File.GetAttributes(inetpubDir) & FileAttributes.Hidden) != 0);

            // B. Replaced by a directory junction (reparse point) -> Conflict even with --force; neither junction nor target altered
            Directory.Delete(inetpubDir);
            var targetDir = Path.Combine(root.FullName, "real-target");
            Directory.CreateDirectory(targetDir);
            File.SetAttributes(targetDir, File.GetAttributes(targetDir) | FileAttributes.Hidden);
            var targetAttrsBefore = File.GetAttributes(targetDir);
            junctionPath = inetpubDir;
            CreateDirectoryJunction(junctionPath, targetDir);
            var junctionAttrsBefore = File.GetAttributes(junctionPath);

            var rbJunction = engine.Rollback(runId: "replace-run", dryRun: false, force: true);
            Assert.Equal(1, rbJunction.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbJunction.Items).Status);
            Assert.Equal(junctionAttrsBefore, File.GetAttributes(junctionPath));
            Assert.Equal(targetAttrsBefore, File.GetAttributes(targetDir));

            // C. Replaced by a regular file -> Conflict even with --force
            RemoveJunctionIfExists(junctionPath);
            junctionPath = null;
            File.WriteAllText(inetpubDir, "regular-file");
            File.SetAttributes(inetpubDir, FileAttributes.Hidden);

            var rbFile = engine.Rollback(runId: "replace-run", dryRun: false, force: true);
            Assert.Equal(1, rbFile.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbFile.Items).Status);
            Assert.True((File.GetAttributes(inetpubDir) & FileAttributes.Hidden) != 0);

            // D. Deleted (missing) -> Conflict even with --force and never recreated
            File.SetAttributes(inetpubDir, FileAttributes.Normal);
            File.Delete(inetpubDir);
            var rbMissing = engine.Rollback(runId: "replace-run", dryRun: false, force: true);
            Assert.Equal(1, rbMissing.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbMissing.Items).Status);
            Assert.False(Directory.Exists(inetpubDir));
            Assert.False(File.Exists(inetpubDir));

            // E. Incomplete snapshot missing FileId -> Conflict even with --force
            Directory.CreateDirectory(inetpubDir);
            File.SetAttributes(inetpubDir, File.GetAttributes(inetpubDir) | FileAttributes.Hidden);
            var incompleteRec = new AppliedItemRecord
            {
                Id = "dev.hide-inetpub",
                Title = "Hide inetpub",
                Category = "dev",
                Kind = "system-folder",
                Changed = true,
                Status = "Applied",
                SystemFolderRecord = new AppliedSystemFolderRecord
                {
                    Changed = true,
                    Status = "Applied",
                    BeforeAttributes = (uint)FileAttributes.Directory,
                    AfterAttributes = (uint)(FileAttributes.Directory | FileAttributes.Hidden),
                    VolumeSerialNumber = "1234",
                    FileId = null,
                    CreationTimeUtcTicks = 1
                }
            };
            var rbIncomplete = SystemFolderEngine.RollbackPath(incompleteRec, inetpubDir, dryRun: false, force: true);
            Assert.Equal("Conflict", rbIncomplete.Status);
            Assert.True((File.GetAttributes(inetpubDir) & FileAttributes.Hidden) != 0);
        }
        finally
        {
            RemoveJunctionIfExists(junctionPath);
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void ElevationEnforcement_RequiresAdminForApplyAndLiveRollback_AllowsDryRunRollback()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-elev-");
        try
        {
            var inetpubDir = Path.Combine(root.FullName, "system-folder");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(inetpubDir);

            var standardEngine = new DebloatEngine(stateDir: stateDir)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = false
            };

            Assert.Throws<UnauthorizedAccessException>(() =>
                standardEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "should-not-run"));

            var adminEngine = new DebloatEngine(stateDir: stateDir)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = true
            };
            var applied = adminEngine.Apply(itemIds: ["dev.hide-inetpub"], runId: "elev-run");
            Assert.True(applied.AnyChanged);

            // Live rollback requires elevation when inetpub was changed.
            Assert.Throws<UnauthorizedAccessException>(() =>
                standardEngine.Rollback(runId: "elev-run", dryRun: false));

            // Dry-run rollback preview works without elevation.
            var preview = standardEngine.Rollback(runId: "elev-run", dryRun: true);
            Assert.Equal(0, preview.ConflictCount);
            Assert.Equal("WillRestore", Assert.Single(preview.Items).Status);
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void PerItemErrorHandling_ApplyAndRollback_PreserveOtherItemsAndSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("jettison-inetpub-err-");
        var regGuid = Guid.NewGuid().ToString("N");
        var regSubKey = $@"Software\JettisonTest\{regGuid}";
        var regSubKeyJson = regSubKey.Replace("\\", "\\\\");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var catalogPath = Path.Combine(root.FullName, "catalog.json");
            var inetpubDir = Path.Combine(root.FullName, "system-folder");
            Directory.CreateDirectory(inetpubDir);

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
                  "id": "dev.hide-inetpub",
                  "title": "Hide empty system-drive inetpub directory",
                  "category": "dev",
                  "kind": "system-folder",
                  "risk": "low",
                  "scope": "Machine",
                  "requiresElevation": true,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "None",
                  "rollbackMethod": "RestoreSystemFolderAttributes",
                  "rollbackNotes": "Test"
                }
              ]
            }
            """;
            File.WriteAllText(catalogPath, catalogJson);

            // 1. Apply error in inetpub is caught per item while prior item & snapshot are preserved.
            var applyFailEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                IsElevatedOverride = true,
                SystemFolderApplyOverride = () => throw new IOException("simulated inetpub IO error")
            };

            var failReport = applyFailEngine.Apply(runId: "apply-fail-run");
            Assert.True(failReport.HasFailures);
            Assert.Equal(1, failReport.FailedCount);
            Assert.True(failReport.AnyChanged);
            Assert.True(File.Exists(failReport.SnapshotPath));
            Assert.Equal("Applied", failReport.Items[0].Status);
            Assert.Equal("Failed", failReport.Items[1].Status);
            Assert.Equal("simulated inetpub IO error", failReport.Items[1].Reason);

            var cleanRb = applyFailEngine.Rollback(runId: "apply-fail-run");
            Assert.Equal(0, cleanRb.ConflictCount);
            Assert.Equal("Restored", cleanRb.Items[0].Status);
            Assert.Equal("SkippedUnchanged", cleanRb.Items[1].Status);
            Assert.False(RegistryEngine.ReadState("HKCU", regSubKey, "Marker").KeyExists);

            // 2. Rollback error in inetpub is caught per item while other item still restores cleanly.
            var applyOkEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                SystemFolderPathOverride = inetpubDir,
                IsElevatedOverride = true
            };
            var okReport = applyOkEngine.Apply(runId: "rb-fail-run");
            Assert.False(okReport.HasFailures);
            Assert.All(okReport.Items, i => Assert.Equal("Applied", i.Status));

            var rbFailEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                IsElevatedOverride = true,
                SystemFolderRollbackOverride = (_, _, _) => throw new IOException("simulated inetpub rollback error")
            };
            var rbFailReport = rbFailEngine.Rollback(runId: "rb-fail-run");
            Assert.Equal(0, rbFailReport.ConflictCount);
            Assert.Equal(1, CliCommandParser.GetRollbackExitCode(rbFailReport));
            Assert.Equal("Restored", rbFailReport.Items[0].Status);
            Assert.Equal("Failed", rbFailReport.Items[1].Status);
            Assert.Equal("simulated inetpub rollback error", rbFailReport.Items[1].Note);
            Assert.False(RegistryEngine.ReadState("HKCU", regSubKey, "Marker").KeyExists);
        }
        finally
        {
            using var rootKey = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { rootKey?.DeleteSubKeyTree(regGuid, throwOnMissingSubKey: false); } catch { }
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void LegacySnapshot_DevShowHiddenFilesRegistryRollback_StillWorks()
    {
        var root = Directory.CreateTempSubdirectory("jettison-legacy-snap-");
        var regGuid = Guid.NewGuid().ToString("N");
        var testSubKey = $@"Software\JettisonTest\{regGuid}\Advanced";
        const string historicalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var runDir = Path.Combine(stateDir, "legacy-run");
            Directory.CreateDirectory(runDir);

            // Simulate state after an older Jettison version applied dev.show-hidden-files (original 2 -> applied 1).
            RegistryEngine.WriteValue("HKCU", testSubKey, "Hidden", "DWord", "1");

            var legacySnapshot = new ApplyReport
            {
                SchemaVersion = 1,
                Action = "Apply",
                RunId = "legacy-run",
                OS = new OsInfo { User = DebloatEngine.GetOsInfo().User },
                Timestamp = DateTimeOffset.Now.ToString("o"),
                AnyChanged = true,
                SnapshotPath = Path.Combine(runDir, "snapshot.json"),
                SnapshotAction = "Created",
                Items =
                [
                    new AppliedItemRecord
                    {
                        Id = "dev.show-hidden-files",
                        Title = "Show hidden files and folders in File Explorer",
                        Category = "dev",
                        Kind = "registry",
                        Scope = "CurrentUser",
                        Status = "Applied",
                        Changed = true,
                        Operations =
                        [
                            new AppliedRegistryOpRecord
                            {
                                Hive = "HKCU",
                                SubKey = historicalKey,
                                FullPath = $@"HKCU:\{historicalKey}\Hidden",
                                ValueName = "Hidden",
                                Status = "Applied",
                                Changed = true,
                                KeyExistedBefore = true,
                                ExistingAncestorSubKey = historicalKey,
                                ValueExistedBefore = true,
                                OriginalKind = "DWord",
                                OriginalValue = "2",
                                AppliedKind = "DWord",
                                AppliedValue = "1"
                            }
                        ]
                    }
                ]
            };

            File.WriteAllText(legacySnapshot.SnapshotPath, DebloatEngine.SerializeJson(legacySnapshot));

            // Use the current default catalog (where dev.show-hidden-files has been replaced by dev.hide-inetpub).
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                ReadRegistry = (hive, key, name) => RegistryEngine.ReadState(hive, testSubKey, name),
                WriteRegistry = (hive, key, name, kind, value) =>
                {
                    Assert.Equal(historicalKey, key);
                    RegistryEngine.WriteValue(hive, testSubKey, name, kind, value);
                }
            };
            var rb = engine.Rollback(runId: "legacy-run");
            Assert.Equal(0, rb.ConflictCount);
            var rbItem = Assert.Single(rb.Items);
            Assert.Equal("dev.show-hidden-files", rbItem.Id);
            Assert.Equal("registry", rbItem.Kind);
            Assert.Equal("Restored", rbItem.Status);

            var live = RegistryEngine.ReadState("HKCU", testSubKey, "Hidden");
            Assert.True(live.ValueExists);
            Assert.Equal("DWord", live.Kind);
            Assert.Equal("2", live.ValueSerialized);
        }
        finally
        {
            using var rootKey = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { rootKey?.DeleteSubKeyTree(regGuid, throwOnMissingSubKey: false); } catch { }
            CleanupTempRoot(root);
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

    private static void RemoveJunctionIfExists(string? junctionPath)
    {
        if (string.IsNullOrEmpty(junctionPath))
            return;

        try
        {
            if (Directory.Exists(junctionPath))
                Directory.Delete(junctionPath, recursive: false);
        }
        catch { }
    }

    private static void CleanupTempRoot(DirectoryInfo root)
    {
        try
        {
            if (!root.Exists)
                return;

            foreach (var entry in root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            {
                try
                {
                    if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                        entry.Attributes &= ~FileAttributes.ReadOnly;
                }
                catch { }
            }

            root.Delete(recursive: true);
        }
        catch { }
    }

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
