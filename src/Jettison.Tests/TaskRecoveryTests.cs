using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class TaskRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialTaskFailurePreservesOriginalStatesAndContinues(bool disappeared)
    {
        var root = Directory.CreateTempSubdirectory("jettison-partial-tasks-");
        try
        {
            var first = new ScheduledTaskLiveInfo { TaskPath = @"\Microsoft\Windows\AppListBackup\", TaskName = "Backup", State = "Ready" };
            var second = new ScheduledTaskLiveInfo { TaskPath = first.TaskPath, TaskName = "BackupNonMaintenance", State = "Ready" };
            var wifi = new ScheduledTaskLiveInfo { TaskPath = @"\Microsoft\Windows\WlanSvc\", TaskName = "CDSSync", State = "Ready" };
            bool failed = false;
            DebloatEngine? engine = null;
            engine = new DebloatEngine(stateDir: root.FullName)
            {
                IsElevatedOverride = true,
                QueryTasks = () => failed && disappeared ? [first, wifi] : [first, second, wifi],
                SetTasks = batch =>
                {
                    foreach (var op in batch)
                    {
                        if (op.TaskName == second.TaskName)
                        {
                            var pending = engine!.LoadSnapshot("partial").Snapshot;
                            Assert.Equal("Incomplete", pending.SnapshotAction);
                            Assert.All(Assert.Single(pending.Items).TaskOperations!.Where(o => o.Changed),
                                o => Assert.Equal("PendingVerification", o.Status));
                            failed = true;
                            throw new InvalidOperationException("lookup failed");
                        }
                        var task = op.TaskName == first.TaskName ? first : wifi;
                        task.State = op.Enable ? "Ready" : "Disabled";
                    }
                }
            };
            var result = engine.Apply(itemIds: ["local.disable-cloud-backup", "local.disable-wifi-sync"], runId: "partial");
            var failure = Assert.Single(result.Items, i => i.Status == "Failed");
            Assert.Equal("lookup failed", failure.Reason);
            Assert.Equal(2, failure.TaskOperations!.Count(o => o.Changed && o.Status == "PendingVerification"));
            Assert.Equal("Disabled", first.State);
            Assert.Equal("Disabled", wifi.State);
            var restored = engine.Rollback(runId: "partial");
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(restored));
            Assert.Equal(disappeared ? 1 : 0, restored.ConflictCount);
            Assert.Equal("Ready", first.State);
            Assert.Equal("Ready", wifi.State);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void Apply_UnknownLiveScheduledTask_ThrowsInvalidOperationBeforeWrites()
    {
        var root = Directory.CreateTempSubdirectory("jettison-task-unknown-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () =>
                [
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\WlanSvc\",
                        TaskName = "CDSSync",
                        State = "Unknown"
                    }
                ],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            Assert.Throws<InvalidOperationException>(() =>
                engine.Apply(itemIds: ["local.disable-wifi-sync"], runId: "unknown-live-single"));

            Assert.Empty(setCalls);
            Assert.False(File.Exists(Path.Combine(stateDir, "unknown-live-single", "snapshot.json")));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Apply_MixedReadyAndUnknownScheduledTasks_ThrowsInvalidOperationBeforeAnyWrite()
    {
        var root = Directory.CreateTempSubdirectory("jettison-task-mixed-unknown-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () =>
                [
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\AppListBackup\",
                        TaskName = "Backup",
                        State = "Ready"
                    },
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\AppListBackup\",
                        TaskName = "BackupNonMaintenance",
                        State = "Unknown"
                    },
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\CloudRestore\",
                        TaskName = "Backup",
                        State = "Ready"
                    },
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\CloudRestore\",
                        TaskName = "Restore",
                        State = "Disabled"
                    }
                ],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            Assert.Throws<InvalidOperationException>(() =>
                engine.Apply(itemIds: ["local.disable-cloud-backup"], runId: "unknown-live-mixed"));

            Assert.Empty(setCalls);
            Assert.False(File.Exists(Path.Combine(stateDir, "unknown-live-mixed", "snapshot.json")));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, "Disabled")]
    [InlineData(false, false, "Disabled")]
    [InlineData(true, true, "Disabled")]
    [InlineData(true, false, "Disabled")]
    [InlineData(true, false, "Ready")]
    public void Rollback_TaskWithUnknownOriginalState_ReportsFailedEvenWithForceAndNeverWrites(
        bool force,
        bool dryRun,
        string liveState)
    {
        var root = Directory.CreateTempSubdirectory("jettison-task-unknown-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "unknown-original";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateTaskItemRecord(
                    id: "local.disable-wifi-sync",
                    title: "Disable Wi-Fi sync task",
                    taskPath: @"\Microsoft\Windows\WlanSvc\",
                    taskName: "CDSSync",
                    changed: true,
                    existedBefore: true,
                    originalState: "Unknown",
                    appliedState: "Disabled")
            ]);

            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () =>
                [
                    new ScheduledTaskLiveInfo
                    {
                        TaskPath = @"\Microsoft\Windows\WlanSvc\",
                        TaskName = "CDSSync",
                        State = liveState
                    }
                ],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            var report = engine.Rollback(runId: runId, force: force, dryRun: dryRun);

            Assert.Empty(setCalls);
            Assert.Equal(0, report.ConflictCount);
            Assert.Equal(1, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(1, CliCommandParser.GetRollbackExitCode(report));

            var item = Assert.Single(report.Items);
            Assert.Equal("Failed", item.Status);
            var op = Assert.Single(item.Operations!);
            Assert.Equal(@"\Microsoft\Windows\WlanSvc\CDSSync", op.FullPath);
            Assert.Equal("Failed", op.Status);
            Assert.False(string.IsNullOrWhiteSpace(op.Message));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Rollback_MissingPreviouslyChangedTask_ReportsConflictEvenWithForce(bool force, bool dryRun)
    {
        var root = Directory.CreateTempSubdirectory("jettison-task-missing-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "missing-task";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateTaskItemRecord(
                    id: "tasks.disable-telemetry-ceip",
                    title: "Synthetic missing scheduled task",
                    taskPath: @"\Microsoft\Windows\Application Experience\",
                    taskName: "Microsoft Compatibility Appraiser",
                    changed: true,
                    existedBefore: true,
                    originalState: "Ready",
                    appliedState: "Disabled")
            ]);

            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () => [],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            var report = engine.Rollback(runId: runId, force: force, dryRun: dryRun);

            Assert.Empty(setCalls);
            Assert.Equal(1, report.ConflictCount);
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(2, CliCommandParser.GetRollbackExitCode(report));

            var item = Assert.Single(report.Items);
            Assert.Equal("Conflict", item.Status);
            var op = Assert.Single(item.Operations!);
            Assert.Equal(@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser", op.FullPath);
            Assert.Equal("Conflict", op.Status);
            Assert.False(op.ActualExists);
            Assert.False(op.ConflictOverridden);
            Assert.False(string.IsNullOrWhiteSpace(op.Message));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Rollback_MissingPreviouslyChangedOptionalFeature_ReportsConflictEvenWithForce(bool force, bool dryRun)
    {
        var root = Directory.CreateTempSubdirectory("jettison-feature-missing-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "missing-feature";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateFeatureItemRecord(
                    id: "features.disable-recall",
                    title: "Synthetic missing optional feature",
                    featureName: "Recall",
                    changed: true,
                    existedBefore: true,
                    originalState: "Enabled",
                    appliedState: "Disabled")
            ]);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryFeatures = () => []
            };

            var report = engine.Rollback(runId: runId, force: force, dryRun: dryRun);

            Assert.Equal(1, report.ConflictCount);
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(2, CliCommandParser.GetRollbackExitCode(report));

            var item = Assert.Single(report.Items);
            Assert.Equal("Conflict", item.Status);
            var op = Assert.Single(item.Operations!);
            Assert.Equal("Recall", op.FullPath);
            Assert.Equal("Conflict", op.Status);
            Assert.False(op.ActualExists);
            Assert.False(op.ConflictOverridden);
            Assert.False(string.IsNullOrWhiteSpace(op.Message));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Rollback_MissingChangedTaskAndOptionalFeatureTogether_ReportsBothConflictsWithExit2(bool force, bool dryRun)
    {
        var root = Directory.CreateTempSubdirectory("jettison-both-missing-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "missing-both";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateTaskItemRecord(
                    id: "tasks.disable-telemetry-ceip",
                    title: "Synthetic missing scheduled task",
                    taskPath: @"\Microsoft\Windows\Application Experience\",
                    taskName: "Microsoft Compatibility Appraiser",
                    changed: true,
                    existedBefore: true,
                    originalState: "Ready",
                    appliedState: "Disabled"),
                CreateFeatureItemRecord(
                    id: "features.disable-recall",
                    title: "Synthetic missing optional feature",
                    featureName: "Recall",
                    changed: true,
                    existedBefore: true,
                    originalState: "Enabled",
                    appliedState: "Disabled")
            ]);

            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () => [],
                QueryFeatures = () => [],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            var report = engine.Rollback(runId: runId, force: force, dryRun: dryRun);

            Assert.Empty(setCalls);
            Assert.Equal(2, report.ConflictCount);
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(2, CliCommandParser.GetRollbackExitCode(report));
            Assert.Equal(2, report.Items.Count);
            Assert.All(report.Items, item =>
            {
                Assert.Equal("Conflict", item.Status);
                var op = Assert.Single(item.Operations!);
                Assert.Equal("Conflict", op.Status);
                Assert.False(op.ActualExists);
                Assert.False(op.ConflictOverridden);
                Assert.False(string.IsNullOrWhiteSpace(op.Message));
            });
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Rollback_MissingUnchangedTaskAndOptionalFeature_RemainsSkippedUnchanged()
    {
        var root = Directory.CreateTempSubdirectory("jettison-unchanged-missing-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "unchanged-missing";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateTaskItemRecord(
                    id: "tasks.disable-telemetry-ceip",
                    title: "Already absent task",
                    taskPath: @"\Microsoft\Windows\Application Experience\",
                    taskName: "Microsoft Compatibility Appraiser",
                    changed: false,
                    existedBefore: false,
                    originalState: "Missing",
                    appliedState: "Disabled"),
                CreateFeatureItemRecord(
                    id: "features.disable-recall",
                    title: "Already absent optional feature",
                    featureName: "Recall",
                    changed: false,
                    existedBefore: false,
                    originalState: "NotPresent",
                    appliedState: "Disabled")
            ]);

            var setCalls = new List<List<(string TaskPath, string TaskName, bool Enable)>>();
            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryTasks = () => [],
                QueryFeatures = () => [],
                SetTasks = changes => setCalls.Add(changes.ToList())
            };

            var report = engine.Rollback(runId: runId, force: false, dryRun: false);

            Assert.Empty(setCalls);
            Assert.Equal(0, report.ConflictCount);
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(0, CliCommandParser.GetRollbackExitCode(report));
            Assert.Equal(2, report.Items.Count);
            Assert.All(report.Items, item => Assert.Equal("SkippedUnchanged", item.Status));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Rollback_MissingLegacyWindowsMediaPlayerFeature_PreservesReinstallGuidance(bool force, bool dryRun)
    {
        var root = Directory.CreateTempSubdirectory("jettison-wmp-missing-rb-");
        try
        {
            var stateDir = Path.Combine(root.FullName, "runs");
            const string runId = "missing-wmp";
            WriteSyntheticSnapshot(stateDir, runId,
            [
                CreateFeatureItemRecord(
                    id: "features.disable-windows-media-player-legacy",
                    title: "Disable Windows Media Player Legacy",
                    featureName: "WindowsMediaPlayer",
                    changed: true,
                    existedBefore: true,
                    originalState: "Enabled",
                    appliedState: "Disabled")
            ]);

            var engine = new DebloatEngine(stateDir: stateDir)
            {
                IsElevatedOverride = true,
                QueryFeatures = () => []
            };

            var report = engine.Rollback(runId: runId, force: force, dryRun: dryRun);

            Assert.Equal(0, report.ConflictCount);
            Assert.Equal(0, CliCommandParser.CountRollbackFailures(report));
            Assert.Equal(0, CliCommandParser.GetRollbackExitCode(report));

            var item = Assert.Single(report.Items);
            Assert.Equal("ReinstallRequired", item.Status);
            Assert.Equal("ReinstallCapability", item.RollbackMethod);
            Assert.Equal(
                "Add-WindowsCapability -Online -Name 'Media.WindowsMediaPlayer~~~~0.0.12.0'",
                item.ReinstallCommand);
            Assert.False(string.IsNullOrWhiteSpace(item.Note));
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    private static void WriteSyntheticSnapshot(string stateDir, string runId, List<AppliedItemRecord> items)
    {
        var runDir = Path.Combine(stateDir, runId);
        Directory.CreateDirectory(runDir);
        var snapshotPath = Path.Combine(runDir, "snapshot.json");

        var report = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            RunId = runId,
            Timestamp = "2026-12-15T12:00:00Z",
            OS = new OsInfo
            {
                ProductName = "Windows 11 Pro",
                EditionId = "Professional",
                DisplayVersion = "26H2",
                Build = 26300,
                UBR = 9457,
                BuildString = "26300.9457",
                Architecture = "Arm64",
                IsElevated = true
            },
            AnyChanged = items.Any(i => i.Changed),
            SnapshotPath = snapshotPath,
            SnapshotAction = "Created",
            Items = items
        };

        File.WriteAllText(snapshotPath, DebloatEngine.SerializeJson(report));
    }

    private static AppliedItemRecord CreateTaskItemRecord(
        string id,
        string title,
        string taskPath,
        string taskName,
        bool changed,
        bool existedBefore,
        string originalState,
        string appliedState) => new()
    {
        Id = id,
        Title = title,
        Category = "tasks",
        Kind = "scheduled-task",
        Scope = "Machine",
        Status = changed ? "Applied" : "AlreadyCompliant",
        Changed = changed,
        TaskOperations =
        [
            new AppliedTaskOpRecord
            {
                TaskPath = taskPath,
                TaskName = taskName,
                FullPath = ScheduledTaskEngine.NormalizeTaskPath(taskPath) + taskName,
                Status = changed ? "Applied" : existedBefore ? "AlreadyCompliant" : "NotPresent",
                Changed = changed,
                ExistedBefore = existedBefore,
                OriginalState = originalState,
                AppliedState = appliedState
            }
        ]
    };

    private static AppliedItemRecord CreateFeatureItemRecord(
        string id,
        string title,
        string featureName,
        bool changed,
        bool existedBefore,
        string originalState,
        string appliedState) => new()
    {
        Id = id,
        Title = title,
        Category = "features",
        Kind = "optional-feature",
        Scope = "Machine",
        Status = changed ? "Applied" : "AlreadyCompliant",
        Changed = changed,
        FeatureOperations =
        [
            new AppliedFeatureOpRecord
            {
                FeatureName = featureName,
                Status = changed ? "Applied" : existedBefore ? "AlreadyCompliant" : "NotPresent",
                Changed = changed,
                ExistedBefore = existedBefore,
                OriginalState = originalState,
                AppliedState = appliedState
            }
        ]
    };
}
