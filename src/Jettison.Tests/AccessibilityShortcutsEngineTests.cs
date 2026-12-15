using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Jettison.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class AccessibilityShortcutsEngineTests
{
    private static readonly IReadOnlyDictionary<string, string> BuiltInTargets =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LiveCaptions.lnk"] = "LiveCaptions.exe",
            ["Magnify.lnk"] = "magnify.exe",
            ["Narrator.lnk"] = "narrator.exe",
            ["On-Screen Keyboard.lnk"] = "osk.exe",
            ["VoiceAccess.lnk"] = "VoiceAccess.exe"
        };

    [Fact]
    public void GetAccessibilityDirPath_ValidatesLocalProgramsPathAndRejectsInvalidInputs()
    {
        Assert.Equal(
            @"C:\Users\Test\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Accessibility",
            AccessibilityShortcutsEngine.GetAccessibilityDirPath(@"C:\Users\Test\AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));
        Assert.Throws<InvalidOperationException>(() => AccessibilityShortcutsEngine.GetAccessibilityDirPath(""));
        Assert.Throws<InvalidOperationException>(() => AccessibilityShortcutsEngine.GetAccessibilityDirPath(@"\\server\share\Programs"));
    }

    [Fact]
    public void TargetFileNames_MatchExactFiveBuiltInAccessibilityShortcuts()
    {
        Assert.Equal(
            new[]
            {
                "LiveCaptions.lnk",
                "Magnify.lnk",
                "Narrator.lnk",
                "On-Screen Keyboard.lnk",
                "VoiceAccess.lnk"
            },
            AccessibilityShortcutsEngine.TargetFileNames.ToArray());
    }

    [Fact]
    public void ScanPlanApplyAndRollback_AllFiveShortcuts_TogglesHiddenOnlyAndPreservesExactBytes()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-happy-");
        try
        {
            var programsDir = Path.Combine(root.FullName, "Programs");
            var accDir = Path.Combine(programsDir, "Accessibility");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(accDir);

            var expectedBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var expectedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var origCreation = new DateTime(2025, 6, 15, 10, 20, 0, DateTimeKind.Utc);
            var origWrite = new DateTime(2025, 6, 15, 11, 30, 0, DateTimeKind.Utc);

            foreach (var name in AccessibilityShortcutsEngine.TargetFileNames)
            {
                var path = Path.Combine(accDir, name);
                var exe = BuiltInTargets[name];
                // Exercise both %windir%\system32\... and full Environment.SystemDirectory paths.
                var targetPath = name == "Magnify.lnk"
                    ? $@"%windir%\system32\{exe}"
                    : Path.Combine(Environment.SystemDirectory, exe);
                CreateShortcutFile(path, targetPath);
                File.SetCreationTimeUtc(path, origCreation);
                File.SetLastWriteTimeUtc(path, origWrite);

                if (name == "Narrator.lnk")
                    File.SetAttributes(path, FileAttributes.ReadOnly | FileAttributes.Archive);
                else if (name == "LiveCaptions.lnk")
                    File.SetAttributes(path, FileAttributes.Normal);

                var bytes = File.ReadAllBytes(path);
                expectedBytes[name] = bytes;
                expectedHashes[name] = AccessibilityShortcutsEngine.ComputeSha256(bytes);
            }

            // Unrelated user link and desktop.ini must never be touched.
            var userLinkPath = Path.Combine(accDir, "MyCustomTool.lnk");
            var desktopIniPath = Path.Combine(accDir, "desktop.ini");
            CreateShortcutFile(userLinkPath, Path.Combine(Environment.SystemDirectory, "notepad.exe"));
            var userLinkBytes = File.ReadAllBytes(userLinkPath);
            File.WriteAllText(desktopIniPath, "[LocalizedFileNames]\r\n");

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                AccessibilityShortcutsDirOverride = accDir,
                IsElevatedOverride = false
            };

            // 1. Scan
            var scan = engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]);
            var scanItem = Assert.Single(scan.Items);
            Assert.True(scanItem.Eligible);
            Assert.False(scanItem.Compliant);
            Assert.False(scanItem.RequiresElevation);
            Assert.NotNull(scanItem.AccessibilityShortcutsState);
            Assert.Equal("ReadyToHide", scanItem.AccessibilityShortcutsState!.Status);
            Assert.Equal(5, scanItem.AccessibilityShortcutsState.ReadyToHideCount);
            Assert.Equal(0, scanItem.AccessibilityShortcutsState.AlreadyHiddenCount);
            Assert.Equal(0, scanItem.AccessibilityShortcutsState.MissingCount);
            Assert.Equal(0, scanItem.AccessibilityShortcutsState.SkippedCustomCount);
            Assert.DoesNotContain(accDir, DebloatEngine.SerializeJson(scan), StringComparison.OrdinalIgnoreCase);

            // 2. Plan
            var plan = engine.Plan(itemIds: [AccessibilityShortcutsEngine.ItemId]);
            var planItem = Assert.Single(plan.Items);
            Assert.True(planItem.Eligible);
            Assert.True(planItem.WillChange);
            Assert.Equal("RestoreAccessibilityShortcuts", planItem.RollbackMethod);
            Assert.Equal(5, planItem.Targets.Count);
            Assert.All(planItem.Targets, t =>
            {
                Assert.Equal("StartMenuShortcut (CurrentUser)", t.ObjectType);
                Assert.StartsWith(AccessibilityShortcutsEngine.DisplayDirectoryPath, t.Target);
                Assert.Contains("Hidden", t.Action);
            });
            Assert.DoesNotContain(accDir, DebloatEngine.SerializeJson(plan), StringComparison.OrdinalIgnoreCase);

            // 3. Apply: sets Hidden only, never deletes or alters bytes/timestamps, stores no inline bytes
            var apply = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-happy");
            Assert.False(apply.HasFailures);
            Assert.True(apply.AnyChanged);
            var appliedItem = Assert.Single(apply.Items);
            Assert.Equal("Applied", appliedItem.Status);
            Assert.True(appliedItem.Changed);
            Assert.NotNull(appliedItem.AccessibilityShortcutsRecord);
            Assert.Equal(5, appliedItem.AccessibilityShortcutsRecord!.HiddenCount);
            Assert.Equal(0, appliedItem.AccessibilityShortcutsRecord.AlreadyHiddenCount);
            Assert.Equal(0, appliedItem.AccessibilityShortcutsRecord.MissingCount);
            Assert.Equal(0, appliedItem.AccessibilityShortcutsRecord.SkippedCustomCount);

            var snapshotJson = File.ReadAllText(apply.SnapshotPath);
            Assert.DoesNotContain(accDir, snapshotJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ContentBase64", snapshotJson, StringComparison.OrdinalIgnoreCase);

            foreach (var name in AccessibilityShortcutsEngine.TargetFileNames)
            {
                var p = Path.Combine(accDir, name);
                Assert.True(File.Exists(p));
                var attrs = File.GetAttributes(p);
                Assert.True((attrs & FileAttributes.Hidden) != 0, $"{name} should be Hidden");
                Assert.Equal(expectedBytes[name], File.ReadAllBytes(p));
                Assert.Equal(origCreation, File.GetCreationTimeUtc(p));
                Assert.Equal(origWrite, File.GetLastWriteTimeUtc(p));
            }
            Assert.True((File.GetAttributes(Path.Combine(accDir, "Narrator.lnk")) & FileAttributes.ReadOnly) != 0);
            Assert.True((File.GetAttributes(userLinkPath) & FileAttributes.Hidden) == 0);
            Assert.Equal(userLinkBytes, File.ReadAllBytes(userLinkPath));
            Assert.Equal("[LocalizedFileNames]\r\n", File.ReadAllText(desktopIniPath));

            // 4. Idempotent re-scan & re-apply
            var scanAfter = Assert.Single(engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.True(scanAfter.Eligible);
            Assert.True(scanAfter.Compliant);
            Assert.Equal("AlreadyHidden", scanAfter.AccessibilityShortcutsState!.Status);
            Assert.Equal(5, scanAfter.AccessibilityShortcutsState.AlreadyHiddenCount);

            var secondApply = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-second");
            Assert.False(secondApply.AnyChanged);
            Assert.Equal("AlreadyCompliant", Assert.Single(secondApply.Items).Status);

            // 5. Dry-run rollback leaves Hidden set
            var dryRb = engine.Rollback(runId: "acc-happy", dryRun: true);
            Assert.Equal(0, dryRb.ConflictCount);
            Assert.Equal("WillRestore", Assert.Single(dryRb.Items).Status);
            foreach (var name in AccessibilityShortcutsEngine.TargetFileNames)
                Assert.True((File.GetAttributes(Path.Combine(accDir, name)) & FileAttributes.Hidden) != 0);

            // 6. Live rollback clears Hidden and restores exact attributes & SHA-identical bytes
            var rb = engine.Rollback(runId: "acc-happy", dryRun: false);
            Assert.Equal(0, rb.ConflictCount);
            var rbItem = Assert.Single(rb.Items);
            Assert.Equal("Restored", rbItem.Status);
            Assert.Equal(5, rbItem.Operations!.Count);
            Assert.All(rbItem.Operations, o => Assert.Equal("Restored", o.Status));

            foreach (var name in AccessibilityShortcutsEngine.TargetFileNames)
            {
                var p = Path.Combine(accDir, name);
                Assert.True(File.Exists(p));
                var attrs = File.GetAttributes(p);
                Assert.True((attrs & FileAttributes.Hidden) == 0, $"{name} should no longer be Hidden");
                var actualBytes = File.ReadAllBytes(p);
                Assert.Equal(expectedBytes[name], actualBytes);
                Assert.Equal(expectedHashes[name], AccessibilityShortcutsEngine.ComputeSha256(actualBytes));
                Assert.Equal(origCreation, File.GetCreationTimeUtc(p));
                Assert.Equal(origWrite, File.GetLastWriteTimeUtc(p));
            }
            Assert.True((File.GetAttributes(Path.Combine(accDir, "Narrator.lnk")) & FileAttributes.ReadOnly) != 0);
            Assert.Equal(FileAttributes.Normal, File.GetAttributes(Path.Combine(accDir, "LiveCaptions.lnk")));

            // 7. Second rollback sees AlreadyRestored without conflict
            var rbAgain = engine.Rollback(runId: "acc-happy", dryRun: false);
            Assert.Equal(0, rbAgain.ConflictCount);
            Assert.Equal("AlreadyRestored", Assert.Single(rbAgain.Items).Status);
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void SkipsMissingAlreadyHiddenAndUserReplacements_WithoutModifyingThem()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-skip-");
        try
        {
            var programsDir = Path.Combine(root.FullName, "Programs");
            var accDir = Path.Combine(programsDir, "Accessibility");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(programsDir);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                AccessibilityShortcutsDirOverride = accDir,
                IsElevatedOverride = false
            };

            // A. Missing Accessibility directory -> AlreadyHidden / AlreadyCompliant / SkippedUnchanged
            var missingScan = Assert.Single(engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.True(missingScan.Eligible);
            Assert.True(missingScan.Compliant);
            Assert.Equal("AlreadyHidden", missingScan.AccessibilityShortcutsState!.Status);
            Assert.False(missingScan.AccessibilityShortcutsState.DirectoryExists);

            var missingApply = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-nodir");
            Assert.False(missingApply.AnyChanged);
            Assert.Equal("AlreadyCompliant", Assert.Single(missingApply.Items).Status);
            Assert.False(Directory.Exists(accDir));
            Assert.Equal("SkippedUnchanged", Assert.Single(engine.Rollback(runId: "acc-nodir").Items).Status);

            // B. Mixed directory:
            // - Narrator.lnk: valid System32 target, visible -> should be hidden
            // - On-Screen Keyboard.lnk: valid System32 target, ALREADY hidden -> skipped, stays hidden on rollback
            // - LiveCaptions.lnk: absent -> skipped
            // - Magnify.lnk: user replacement targeting magnify.exe WITH arguments -> skipped
            // - VoiceAccess.lnk: user replacement targeting notepad.exe -> skipped
            Directory.CreateDirectory(accDir);
            var narratorPath = Path.Combine(accDir, "Narrator.lnk");
            var oskPath = Path.Combine(accDir, "On-Screen Keyboard.lnk");
            var magnifyPath = Path.Combine(accDir, "Magnify.lnk");
            var voicePath = Path.Combine(accDir, "VoiceAccess.lnk");

            CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"));
            CreateShortcutFile(oskPath, Path.Combine(Environment.SystemDirectory, "osk.exe"));
            File.SetAttributes(oskPath, File.GetAttributes(oskPath) | FileAttributes.Hidden);
            CreateShortcutFile(magnifyPath, Path.Combine(Environment.SystemDirectory, "magnify.exe"), arguments: "--custom");
            CreateShortcutFile(voicePath, Path.Combine(Environment.SystemDirectory, "notepad.exe"));

            var scanMixed = Assert.Single(engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.True(scanMixed.Eligible);
            Assert.False(scanMixed.Compliant);
            var st = scanMixed.AccessibilityShortcutsState!;
            Assert.Equal(1, st.ReadyToHideCount);
            Assert.Equal(1, st.AlreadyHiddenCount);
            Assert.Equal(1, st.MissingCount);
            Assert.Equal(2, st.SkippedCustomCount);

            var applyMixed = engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-mixed");
            Assert.False(applyMixed.HasFailures);
            Assert.True(applyMixed.AnyChanged);
            var rec = Assert.Single(applyMixed.Items).AccessibilityShortcutsRecord!;
            Assert.Equal(1, rec.HiddenCount);
            Assert.Equal(1, rec.AlreadyHiddenCount);
            Assert.Equal(1, rec.MissingCount);
            Assert.Equal(2, rec.SkippedCustomCount);

            Assert.True((File.GetAttributes(narratorPath) & FileAttributes.Hidden) != 0);
            Assert.True((File.GetAttributes(oskPath) & FileAttributes.Hidden) != 0);
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(voicePath) & FileAttributes.Hidden) == 0);

            // Re-scan sees compliant (custom links do not keep item non-compliant).
            var rescan = Assert.Single(engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.True(rescan.Compliant);
            Assert.Equal("AlreadyHidden", rescan.AccessibilityShortcutsState!.Status);

            // Rollback clears Hidden ONLY on Narrator.lnk; leaves On-Screen Keyboard.lnk hidden & custom links untouched.
            var rb = engine.Rollback(runId: "acc-mixed");
            Assert.Equal(0, rb.ConflictCount);
            Assert.Equal("Restored", Assert.Single(rb.Items).Status);
            Assert.True((File.GetAttributes(narratorPath) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(oskPath) & FileAttributes.Hidden) != 0);
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(voicePath) & FileAttributes.Hidden) == 0);

            // C. Non-.lnk garbage bytes under canonical name -> treated as SkippedCustom (not a crash/failure)
            File.WriteAllBytes(Path.Combine(accDir, "LiveCaptions.lnk"), Encoding.UTF8.GetBytes("not a shortcut"));
            var scanGarbage = Assert.Single(engine.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.True(scanGarbage.Eligible);
            Assert.Contains(scanGarbage.AccessibilityShortcutsState!.Files, f => f.FileName == "LiveCaptions.lnk" && f.Status == "SkippedCustom");
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void Rollback_DetectsMissingEditedAndAttributeDriftConflicts()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-conflict-");
        try
        {
            var programsDir = Path.Combine(root.FullName, "Programs");
            var accDir = Path.Combine(programsDir, "Accessibility");
            var stateDir = Path.Combine(root.FullName, "runs");
            Directory.CreateDirectory(accDir);

            var narratorPath = Path.Combine(accDir, "Narrator.lnk");
            var magnifyPath = Path.Combine(accDir, "Magnify.lnk");
            CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"));
            CreateShortcutFile(magnifyPath, Path.Combine(Environment.SystemDirectory, "magnify.exe"));
            var origNarratorBytes = File.ReadAllBytes(narratorPath);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                AccessibilityShortcutsDirOverride = accDir,
                IsElevatedOverride = false
            };

            Assert.True(engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-conflict").AnyChanged);

            // 1. External attribute drift on SHA-identical file -> Conflict without --force, RestoredForced with --force.
            File.SetAttributes(narratorPath, File.GetAttributes(narratorPath) | FileAttributes.ReadOnly);
            foreach (bool dryRun in new[] { true, false })
            {
                var rbAttr = engine.Rollback(runId: "acc-conflict", dryRun: dryRun, force: false);
                Assert.Equal(1, rbAttr.ConflictCount);
                Assert.Equal("Conflict", Assert.Single(rbAttr.Items).Status);
                Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0); // atomic: Magnify untouched
            }

            var rbForced = engine.Rollback(runId: "acc-conflict", dryRun: false, force: true);
            Assert.Equal(0, rbForced.ConflictCount);
            Assert.Equal("RestoredForced", Assert.Single(rbForced.Items).Status);
            Assert.True((File.GetAttributes(narratorPath) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(narratorPath) & FileAttributes.ReadOnly) == 0);
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) == 0);

            // Re-apply to test hard conflicts (content edit & missing file/dir)
            Assert.True(engine.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "acc-hard").AnyChanged);

            // 2. Content edited externally (SHA-256 mismatch) -> hard Conflict even with --force!
            File.SetAttributes(narratorPath, FileAttributes.Normal);
            CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"), arguments: "--edited");
            File.SetAttributes(narratorPath, FileAttributes.Hidden | FileAttributes.Archive);
            var editedBytes = File.ReadAllBytes(narratorPath);
            Assert.NotEqual(origNarratorBytes, editedBytes);

            var rbEdited = engine.Rollback(runId: "acc-hard", dryRun: false, force: true);
            Assert.Equal(1, rbEdited.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbEdited.Items).Status);
            Assert.Equal(editedBytes, File.ReadAllBytes(narratorPath));
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);

            // 3. Missing shortcut (deleted after Apply) -> hard Conflict even with --force!
            File.Delete(narratorPath);
            var rbMissingFile = engine.Rollback(runId: "acc-hard", dryRun: false, force: true);
            Assert.Equal(1, rbMissingFile.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbMissingFile.Items).Status);
            Assert.False(File.Exists(narratorPath));
            Assert.True((File.GetAttributes(magnifyPath) & FileAttributes.Hidden) != 0);

            // 4. Missing Accessibility directory -> hard Conflict even with --force!
            File.Delete(magnifyPath);
            Directory.Delete(accDir);
            var rbMissingDir = engine.Rollback(runId: "acc-hard", dryRun: false, force: true);
            Assert.Equal(1, rbMissingDir.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbMissingDir.Items).Status);
            Assert.False(Directory.Exists(accDir));
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void ReparsePointsHardLinksAndNonFiles_AreNeverTraversedOrModifiedEvenWithForce()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-reparse-");
        var createdJunctions = new List<string>();
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");

            // A. Accessibility directory itself is a junction -> never traversed!
            var realTarget = Path.Combine(root.FullName, "real-target");
            Directory.CreateDirectory(realTarget);
            var targetLink = Path.Combine(realTarget, "Narrator.lnk");
            CreateShortcutFile(targetLink, Path.Combine(Environment.SystemDirectory, "narrator.exe"));

            var programsA = Path.Combine(root.FullName, "ProgramsA");
            Directory.CreateDirectory(programsA);
            var accJunction = Path.Combine(programsA, "Accessibility");
            CreateDirectoryJunction(accJunction, realTarget);
            createdJunctions.Add(accJunction);

            var engineA = new DebloatEngine(stateDir: stateDir) { AccessibilityShortcutsDirOverride = accJunction };
            var scanA = Assert.Single(engineA.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.False(scanA.Eligible);
            Assert.Equal("ReparsePoint", scanA.AccessibilityShortcutsState!.Status);
            Assert.True(scanA.AccessibilityShortcutsState.HasReparsePoint);

            var applyA = engineA.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "reparse-dir");
            Assert.True(applyA.HasFailures);
            Assert.False(applyA.AnyChanged);
            Assert.True((File.GetAttributes(targetLink) & FileAttributes.Hidden) == 0);

            // B. Ancestor Programs directory is a junction -> never traversed!
            var realPrograms = Path.Combine(root.FullName, "real-programs");
            Directory.CreateDirectory(Path.Combine(realPrograms, "Accessibility"));
            var ancestorTargetLink = Path.Combine(realPrograms, "Accessibility", "Magnify.lnk");
            CreateShortcutFile(ancestorTargetLink, Path.Combine(Environment.SystemDirectory, "magnify.exe"));

            var programsJunction = Path.Combine(root.FullName, "ProgramsJunction");
            CreateDirectoryJunction(programsJunction, realPrograms);
            createdJunctions.Add(programsJunction);

            var engineB = new DebloatEngine(stateDir: stateDir)
            {
                AccessibilityShortcutsDirOverride = Path.Combine(programsJunction, "Accessibility")
            };
            Assert.False(Assert.Single(engineB.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items).Eligible);
            Assert.True(engineB.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "reparse-ancestor").HasFailures);
            Assert.True((File.GetAttributes(ancestorTargetLink) & FileAttributes.Hidden) == 0);

            // C. Leaf is a directory junction while sibling is valid -> atomic refusal!
            var programsC = Path.Combine(root.FullName, "ProgramsC");
            var accC = Path.Combine(programsC, "Accessibility");
            Directory.CreateDirectory(accC);
            var validMagnify = Path.Combine(accC, "Magnify.lnk");
            CreateShortcutFile(validMagnify, Path.Combine(Environment.SystemDirectory, "magnify.exe"));
            var sneakyLeaf = Path.Combine(accC, "Narrator.lnk");
            var sneakyTarget = Path.Combine(root.FullName, "sneaky-target");
            Directory.CreateDirectory(sneakyTarget);
            CreateDirectoryJunction(sneakyLeaf, sneakyTarget);
            createdJunctions.Add(sneakyLeaf);

            var engineC = new DebloatEngine(stateDir: stateDir) { AccessibilityShortcutsDirOverride = accC };
            Assert.False(Assert.Single(engineC.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items).Eligible);
            Assert.True(engineC.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "reparse-leaf").HasFailures);
            Assert.True((File.GetAttributes(validMagnify) & FileAttributes.Hidden) == 0);

            // D. Leaf is an NTFS hardlink -> atomic refusal on Apply & hard Conflict on Rollback!
            var programsHL = Path.Combine(root.FullName, "ProgramsHL");
            var accHL = Path.Combine(programsHL, "Accessibility");
            Directory.CreateDirectory(accHL);
            var hlExternal = Path.Combine(root.FullName, "external-narrator.lnk");
            CreateShortcutFile(hlExternal, Path.Combine(Environment.SystemDirectory, "narrator.exe"));
            var hlLeaf = Path.Combine(accHL, "Narrator.lnk");
            Assert.True(CreateHardLinkW(hlLeaf, hlExternal, IntPtr.Zero), $"CreateHardLinkW failed with {Marshal.GetLastWin32Error()}");
            var hlSibling = Path.Combine(accHL, "Magnify.lnk");
            CreateShortcutFile(hlSibling, Path.Combine(Environment.SystemDirectory, "magnify.exe"));

            var engineHL = new DebloatEngine(stateDir: stateDir) { AccessibilityShortcutsDirOverride = accHL };
            var scanHL = Assert.Single(engineHL.Scan(itemIds: [AccessibilityShortcutsEngine.ItemId]).Items);
            Assert.False(scanHL.Eligible);
            Assert.Contains(scanHL.AccessibilityShortcutsState!.Files, f => f.FileName == "Narrator.lnk" && f.Status == "HardLink");

            var applyHL = engineHL.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "hardlink-leaf");
            Assert.True(applyHL.HasFailures);
            Assert.False(applyHL.AnyChanged);
            Assert.True((File.GetAttributes(hlExternal) & FileAttributes.Hidden) == 0);
            Assert.True((File.GetAttributes(hlSibling) & FileAttributes.Hidden) == 0);

            // E. Hardlink added AFTER Apply -> Rollback refuses with Conflict even with --force!
            var programsD = Path.Combine(root.FullName, "ProgramsD");
            var accD = Path.Combine(programsD, "Accessibility");
            Directory.CreateDirectory(accD);
            var origNarrator = Path.Combine(accD, "Narrator.lnk");
            CreateShortcutFile(origNarrator, Path.Combine(Environment.SystemDirectory, "narrator.exe"));

            var engineD = new DebloatEngine(stateDir: stateDir) { AccessibilityShortcutsDirOverride = accD };
            Assert.True(engineD.Apply(itemIds: [AccessibilityShortcutsEngine.ItemId], runId: "hl-rb").AnyChanged);

            var secondLink = Path.Combine(root.FullName, "added-hardlink.lnk");
            Assert.True(CreateHardLinkW(secondLink, origNarrator, IntPtr.Zero));
            var rbHlConflict = engineD.Rollback(runId: "hl-rb", dryRun: false, force: true);
            Assert.Equal(1, rbHlConflict.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbHlConflict.Items).Status);
            Assert.True((File.GetAttributes(origNarrator) & FileAttributes.Hidden) != 0);
            File.Delete(secondLink);

            // F. Accessibility dir swapped for a junction before Rollback -> Conflict even with --force!
            File.Delete(origNarrator);
            Directory.Delete(accD);
            var rbDirTarget = Path.Combine(root.FullName, "rb-dir-target");
            Directory.CreateDirectory(rbDirTarget);
            CreateDirectoryJunction(accD, rbDirTarget);
            createdJunctions.Add(accD);

            var rbDirConflict = engineD.Rollback(runId: "hl-rb", dryRun: false, force: true);
            Assert.Equal(1, rbDirConflict.ConflictCount);
            Assert.Equal("Conflict", Assert.Single(rbDirConflict.Items).Status);
        }
        finally
        {
            for (int i = createdJunctions.Count - 1; i >= 0; i--)
                RemoveJunctionIfExists(createdJunctions[i]);
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void Rollback_RejectsArbitrarySnapshotNamesInvalidDeltaOrMissingHash_EvenWithForce()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-tamper-");
        try
        {
            var programsDir = Path.Combine(root.FullName, "Programs");
            var accDir = Path.Combine(programsDir, "Accessibility");
            Directory.CreateDirectory(accDir);

            var narratorPath = Path.Combine(accDir, "Narrator.lnk");
            CreateShortcutFile(narratorPath, Path.Combine(Environment.SystemDirectory, "narrator.exe"));
            var validSha = AccessibilityShortcutsEngine.ComputeSha256(File.ReadAllBytes(narratorPath));
            const uint beforeArchive = 0x20;
            const uint afterArchiveHidden = 0x22;

            static AppliedItemRecord MakeRecord(params AppliedAccessibilityShortcutEntry[] entries) => new()
            {
                Id = AccessibilityShortcutsEngine.ItemId,
                Title = "Hide Accessibility shortcuts",
                Category = "ui",
                Kind = AccessibilityShortcutsEngine.ItemKind,
                Scope = "CurrentUser",
                Status = "Applied",
                Changed = true,
                AccessibilityShortcutsRecord = new AppliedAccessibilityShortcutsRecord
                {
                    Changed = true,
                    Status = "Applied",
                    HiddenCount = entries.Count(e => e.Modified),
                    Files = entries.ToList()
                }
            };

            // 1. Path traversal / arbitrary file name in snapshot
            foreach (var badName in new[] { @"..\evil.lnk", @"C:\Temp\Narrator.lnk", "sub/Narrator.lnk", "CustomUser.lnk", "" })
            {
                var rec = MakeRecord(new AppliedAccessibilityShortcutEntry
                {
                    FileName = badName,
                    ExistedBefore = true,
                    Modified = true,
                    Sha256 = validSha,
                    BeforeAttributes = beforeArchive,
                    AfterAttributes = afterArchiveHidden
                });
                Assert.Equal("Conflict", AccessibilityShortcutsEngine.RollbackDirectory(rec, accDir, dryRun: false, force: true).Status);
            }

            // 2. Duplicate file name in snapshot
            var dupRec = MakeRecord(
                new AppliedAccessibilityShortcutEntry { FileName = "Narrator.lnk", ExistedBefore = true, Modified = true, Sha256 = validSha, BeforeAttributes = beforeArchive, AfterAttributes = afterArchiveHidden },
                new AppliedAccessibilityShortcutEntry { FileName = "narrator.lnk", ExistedBefore = true, Modified = true, Sha256 = validSha, BeforeAttributes = beforeArchive, AfterAttributes = afterArchiveHidden });
            Assert.Equal("Conflict", AccessibilityShortcutsEngine.RollbackDirectory(dupRec, accDir, dryRun: false, force: true).Status);

            // 3. Missing or invalid SHA-256
            var badShaRec = MakeRecord(new AppliedAccessibilityShortcutEntry
            {
                FileName = "Narrator.lnk",
                ExistedBefore = true,
                Modified = true,
                Sha256 = "not-a-sha",
                BeforeAttributes = beforeArchive,
                AfterAttributes = afterArchiveHidden
            });
            Assert.Equal("Conflict", AccessibilityShortcutsEngine.RollbackDirectory(badShaRec, accDir, dryRun: false, force: true).Status);

            // 4. Snapshot attributes do not describe adding only Hidden
            var badDeltaRec = MakeRecord(new AppliedAccessibilityShortcutEntry
            {
                FileName = "Narrator.lnk",
                ExistedBefore = true,
                Modified = true,
                Sha256 = validSha,
                BeforeAttributes = 0x22, // already hidden
                AfterAttributes = 0x22
            });
            Assert.Equal("Conflict", AccessibilityShortcutsEngine.RollbackDirectory(badDeltaRec, accDir, dryRun: false, force: true).Status);
        }
        finally
        {
            CleanupTempRoot(root);
        }
    }

    [Fact]
    public void PerItemErrorHandling_ApplyAndRollback_PreserveOtherItemsAndSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("jettison-acc-err-");
        var regGuid = Guid.NewGuid().ToString("N");
        var regSubKey = $@"Software\JettisonTest\{regGuid}";
        var regSubKeyJson = regSubKey.Replace("\\", "\\\\");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var catalogPath = Path.Combine(root.FullName, "catalog.json");
            var accDir = Path.Combine(root.FullName, "Programs", "Accessibility");
            Directory.CreateDirectory(accDir);
            CreateShortcutFile(Path.Combine(accDir, "Narrator.lnk"), Path.Combine(Environment.SystemDirectory, "narrator.exe"));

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
                  "id": "ui.hide-accessibility-shortcuts",
                  "title": "Hide current-user Start menu Accessibility shortcuts",
                  "category": "ui",
                  "kind": "accessibility-shortcuts",
                  "risk": "medium",
                  "scope": "CurrentUser",
                  "requiresElevation": false,
                  "supportedEditions": ["All"],
                  "architectures": ["Arm64", "X64"],
                  "minBuild": 22000,
                  "rebootRequirement": "SignOutOrReboot",
                  "rollbackMethod": "RestoreAccessibilityShortcuts",
                  "rollbackNotes": "Test"
                }
              ]
            }
            """;
            File.WriteAllText(catalogPath, catalogJson);

            var applyFailEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                AccessibilityShortcutsApplyOverride = () => throw new IOException("simulated shortcut IO error")
            };
            var failReport = applyFailEngine.Apply(runId: "acc-apply-fail");
            Assert.True(failReport.HasFailures);
            Assert.Equal(1, failReport.FailedCount);
            Assert.True(failReport.AnyChanged);
            Assert.True(File.Exists(failReport.SnapshotPath));
            Assert.Equal("Applied", failReport.Items[0].Status);
            Assert.Equal("Failed", failReport.Items[1].Status);
            Assert.Equal("simulated shortcut IO error", failReport.Items[1].Reason);

            var cleanRb = applyFailEngine.Rollback(runId: "acc-apply-fail");
            Assert.Equal(0, cleanRb.ConflictCount);
            Assert.Equal("Restored", cleanRb.Items[0].Status);
            Assert.Equal("SkippedUnchanged", cleanRb.Items[1].Status);
            Assert.False(RegistryEngine.ReadState("HKCU", regSubKey, "Marker").KeyExists);

            var okEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                AccessibilityShortcutsDirOverride = accDir
            };
            var okReport = okEngine.Apply(runId: "acc-rb-fail");
            Assert.False(okReport.HasFailures);
            Assert.All(okReport.Items, i => Assert.Equal("Applied", i.Status));

            var rbFailEngine = new DebloatEngine(stateDir: stateDir, catalogPath: catalogPath)
            {
                AccessibilityShortcutsRollbackOverride = (_, _, _) => throw new IOException("simulated shortcut rollback error")
            };
            var rbFail = rbFailEngine.Rollback(runId: "acc-rb-fail");
            Assert.Equal(0, rbFail.ConflictCount);
            Assert.Equal(1, CliCommandParser.GetRollbackExitCode(rbFail));
            Assert.Equal("Restored", rbFail.Items[0].Status);
            Assert.Equal("Failed", rbFail.Items[1].Status);
            Assert.Equal("simulated shortcut rollback error", rbFail.Items[1].Note);
            Assert.False(RegistryEngine.ReadState("HKCU", regSubKey, "Marker").KeyExists);
        }
        finally
        {
            using var rootKey = Registry.CurrentUser.OpenSubKey(@"Software\JettisonTest", writable: true);
            try { rootKey?.DeleteSubKeyTree(regGuid, throwOnMissingSubKey: false); } catch { }
            CleanupTempRoot(root);
        }
    }

    private static void CreateShortcutFile(string lnkPath, string targetPath, string? arguments = null)
    {
        object? linkObj = null;
        try
        {
            linkObj = new TestShellLinkComObject();
            var link = (ITestShellLinkW)linkObj;
            link.SetPath(targetPath);
            if (!string.IsNullOrEmpty(arguments))
                link.SetArguments(arguments);
            ((ITestPersistFile)linkObj).Save(lnkPath, true);
        }
        finally
        {
            if (linkObj is not null) Marshal.ReleaseComObject(linkObj);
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
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        using var handle = CreateFileW(
            junctionPath,
            0x40000000,
            0x00000007,
            IntPtr.Zero,
            3,
            0x02200000,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open directory for junction: {junctionPath}");

        if (!DeviceIoControl(handle, 0x000900A4, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_SET_REPARSE_POINT failed for junction: {junctionPath}");
    }

    private static void RemoveJunctionIfExists(string? junctionPath)
    {
        if (string.IsNullOrEmpty(junctionPath)) return;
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
            if (!root.Exists) return;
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
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);
}
