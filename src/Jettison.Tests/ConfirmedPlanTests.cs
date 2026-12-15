using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class ConfirmedPlanTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("jettison-preview-");
    public void Dispose() => root.Delete(true);

    [Fact]
    public void DoNotInvokeOneDriveForAnApprovedNoOp()
    {
        var engine = new DebloatEngine(root.FullName) { IsElevatedOverride = true };
        string[] ids = ["onedrive.uninstall-onedrive"];
        var plan = engine.Plan(itemIds: ids, oneDriveScanOverride: () => new() { Compliant = true });
        Assert.False(Assert.Single(plan.Items).WillChange);
        var result = engine.Apply(itemIds: ids, confirmedPlan: plan,
            oneDriveApplyOverride: () => throw new Exception("Unexpected uninstall"));
        Assert.False(result.AnyChanged);
        Assert.Equal("SkippedByPlan", Assert.Single(result.Items).Status);
    }

    [Fact]
    public void CleanupOnlyNeverAuthorizesUninstallOrExpandedCleanup()
    {
        var engine = new DebloatEngine(root.FullName) { IsElevatedOverride = true };
        var item = engine.Catalog.Items.Single(i => i.Kind == "onedrive-uninstall");
        var plan = engine.Plan(itemIds: [item.Id], oneDriveScanOverride: () =>
            new() { ResidueDirExists = true, ResidueEligibleFileCount = 1, ResidueEligibleBytes = 10 });
        var row = Assert.Single(plan.Items);
        Assert.True(row.WillChange);
        Assert.Equal(OneDriveEngine.IrreversibleCacheRollbackMethod, row.RollbackMethod);
        void Check(OneDriveState state) => DebloatEngine.CheckConfirmedWrite(item, row.Preview!,
            new() { OneDriveRecord = new() { Before = state } });
        Check(new() { ResidueEligibleFileCount = 1, ResidueEligibleBytes = 10 });
        Assert.Throws<InvalidOperationException>(() => Check(new() { Installed = true }));
        Assert.Throws<InvalidOperationException>(() => Check(new() { ResidueEligibleFileCount = 2 }));
        row.Preview!.OneDriveState!.ScanBreakdown = new() { EligiblePaths = ["adal.dll"] };
        Assert.Throws<InvalidOperationException>(() => Check(new()
        {
            ResidueEligibleFileCount = 1, ResidueEligibleBytes = 5,
            ScanBreakdown = new() { EligibleLogs = new() { ["Install-2026-12-15.1200.1234.1.odl"] = 5 } }
        }));
    }

    [Fact]
    public void PartialOneDriveInventoryCannotAuthorizeCleanup()
    {
        var engine = new DebloatEngine(root.FullName) { IsElevatedOverride = true };
        string[] ids = ["onedrive.uninstall-onedrive"];
        var plan = engine.Plan(itemIds: ids, oneDriveScanOverride: () => new()
        {
            ResidueDirExists = true, ResidueEligibleFileCount = 1, ResidueError = "Access denied",
            ScanBreakdown = new() { SetupLogsDirExists = true, SetupLogsError = "Access denied", SetupLogsEligibleFileCount = 1 }
        });
        var row = Assert.Single(plan.Items);
        Assert.False(row.Eligible);
        Assert.False(row.WillChange);
        var result = engine.Apply(itemIds: ids, confirmedPlan: plan,
            oneDriveApplyOverride: () => throw new Exception("Blocked cleanup invoked"));
        Assert.Equal("SkippedIneligible", Assert.Single(result.Items).Status);
    }

    [Fact]
    public void LogsAppearingAfterPreviewArePreserved()
    {
        var logs = OneDriveResidueEngine.GetSetupLogsDirPath(root.FullName, null);
        Directory.CreateDirectory(logs);
        var approved = OneDriveResidueEngine.ScanSetupLogs(logs);
        var path = Path.Combine(logs, "Install-2026-12-15.1200.1234.1.odl");
        File.WriteAllText(path, "new");
        var result = OneDriveResidueEngine.CleanSetupLogs(logs, approved.EligibleLogs);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("windows-capability")]
    [InlineData("optional-feature")]
    public void UnprivilegedPreviewCannotPromiseDismRecovery(string kind)
    {
        var engine = new DebloatEngine(root.FullName) { IsElevatedOverride = false };
        using (var journal = new ApplyJournal(root.FullName, "dism"))
            journal.Save(new ApplyReport { RunId = "dism", Timestamp = DateTimeOffset.UtcNow.ToString("o"),
                Items = [new() { Id = kind == "optional-feature" ? "features.disable-recall" : "capabilities.remove-legacy-player",
                    Changed = true, Kind = kind, Scope = "Machine",
                    FeatureOperations = kind == "optional-feature" ? [new() { FeatureName = "Recall", Changed = true, ExistedBefore = true, OriginalState = "Enabled", AppliedState = "Disabled" }] : null,
                    CapabilityOperations = kind == "windows-capability" ? [new() { FullName = "Media.WindowsMediaPlayer~~~~0.0.12.0", Changed = true }] : null }] });
        Assert.Throws<UnauthorizedAccessException>(() => engine.Rollback("dism", dryRun: true));
    }

    [Fact]
    public void IneligibleSystemTaskDoesNotBlockAnUnrelatedAction()
    {
        var engine = new DebloatEngine(root.FullName)
        {
            IsElevatedOverride = true,
            QueryTasks = () => [new() { TaskName = "ModelCachingIdle",
                TaskPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\", State = "Unknown" }],
            SetTasks = _ => throw new Exception("Unexpected task change")
        };
        var result = engine.Apply(itemIds: ["tasks.disable-click-to-do-caching", "onedrive.uninstall-onedrive"],
            oneDriveApplyOverride: () => new() { Status = "AlreadyCompliant" });
        Assert.Contains(result.Items, i => i.Status == "SkippedIneligible");
        Assert.Contains(result.Items, i => i.Status == "AlreadyCompliant");
    }

    [Fact]
    public void NewFolderAtTheSamePathIsNotTheConfirmedTarget()
    {
        var dir = root.CreateSubdirectory("PerfLogs");
        var engine = new DebloatEngine(Path.Combine(root.FullName, "state"))
        {
            IsElevatedOverride = true, SystemFolderPathOverride = dir.FullName
        };
        string[] ids = ["dev.hide-perflogs"];
        var plan = engine.Plan(itemIds: ids);
        Assert.True(Assert.Single(plan.Items).WillChange);
        Directory.Move(dir.FullName, Path.Combine(root.FullName, "original"));
        Directory.CreateDirectory(dir.FullName);
        var result = engine.Apply(itemIds: ids, confirmedPlan: plan);
        Assert.True(result.HasFailures);
        Assert.False(File.GetAttributes(dir.FullName).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public void NewCapabilityRequiresAnotherPreview()
    {
        var present = false;
        var engine = new DebloatEngine(root.FullName)
        {
            IsElevatedOverride = true,
            RemoveCapabilities = _ => throw new Exception("Unexpected capability removal"),
            QueryCapabilities = () => present
                ? [new() { Name = "Media.WindowsMediaPlayer~~~~0.0.12.0", State = "Installed" }] : []
        };
        string[] ids = ["capabilities.remove-legacy-player"];
        var plan = engine.Plan(itemIds: ids);
        present = true;
        var ex = Assert.Throws<InvalidOperationException>(() => engine.Apply(itemIds: ids, confirmedPlan: plan));
        Assert.Contains("Review a new plan", ex.Message);
        Assert.Empty(engine.ListRuns());
    }

    [Fact]
    public void PresetCannotReplaceSnapshotAndEmptyRollbackFilterFails()
    {
        var engine = new DebloatEngine(root.FullName);
        using (var journal = new ApplyJournal(root.FullName, "preview"))
            journal.Save(new ApplyReport { RunId = "preview", Timestamp = DateTimeOffset.UtcNow.ToString("o"),
                Items = [new() { Id = "retired.item", Kind = "registry" }] });
        string path = Path.Combine(root.FullName, "preview", "snapshot.json");
        var before = File.ReadAllBytes(path);
        Assert.Throws<InvalidOperationException>(() => engine.SavePreset(path, "preset", ["ui.hide-taskview-button"]));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Throws<InvalidOperationException>(() => engine.Rollback("preview", dryRun: true, itemIds: ["other"]));
        Assert.Single(engine.Rollback("preview", dryRun: true, itemIds: ["retired.item"]).Items);
    }
}
