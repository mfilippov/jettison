using System.Security.Principal;
using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class ProtectedTaskBatchTests
{
    private const string ClickToDoItemId = "tasks.disable-click-to-do-caching";
    private const string ClickToDoTaskPath = @"\Microsoft\Windows\WindowsAI\ClickToDo\";
    private const string UsageInsightsItemId = "tasks.disable-usage-insights-maintenance";
    private const string UsageInsightsTaskPath = @"\Microsoft\Windows\UsageAndQualityInsights\";

    [Fact]
    public void Supports_EmbeddedCatalog_MatchesOnlyTwoBuiltInLocalSystemTaskItemsWithExactFourTargets()
    {
        var catalog = CatalogLoader.LoadCatalog();
        var supported = catalog.Items.Where(ProtectedTaskBatch.Supports).ToList();

        Assert.Equal(
            new[] { ClickToDoItemId, UsageInsightsItemId },
            supported.Select(i => i.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray());

        var supportedTargets = supported
            .SelectMany(i => i.TaskOperations ?? [])
            .Select(t => (t.TaskPath, t.TaskName))
            .OrderBy(t => t.TaskPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.TaskName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(
            new (string TaskPath, string TaskName)[]
            {
                (UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask"),
                (ClickToDoTaskPath, "ModelCachingIdle"),
                (ClickToDoTaskPath, "ModelCachingLimit"),
                (ClickToDoTaskPath, "ModelCachingUpdate")
            },
            supportedTargets);

        foreach (var other in catalog.Items.Where(i =>
            !i.Id.Equals(ClickToDoItemId, StringComparison.OrdinalIgnoreCase)
            && !i.Id.Equals(UsageInsightsItemId, StringComparison.OrdinalIgnoreCase)))
        {
            Assert.False(ProtectedTaskBatch.Supports(other), $"Unexpectedly supported item: {other.Id}");
        }
    }

    [Fact]
    public void Supports_AcceptsReorderedExactTaskSet_ForClickToDo()
    {
        var reordered = new CatalogItem
        {
            Id = ClickToDoItemId,
            Kind = "scheduled-task",
            Scope = "LocalSystem",
            RequiresElevation = true,
            TaskOperations =
            [
                new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingUpdate", DesiredState = "Disabled" },
                new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingIdle", DesiredState = "Disabled" },
                new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingLimit", DesiredState = "Disabled" }
            ]
        };

        Assert.True(ProtectedTaskBatch.Supports(reordered));
    }

    [Fact]
    public void Supports_RejectsNullWrongMetadataAndTamperedTargets()
    {
        Assert.False(ProtectedTaskBatch.Supports(null));

        // Unknown item id even with exact ClickToDo tasks
        var unknownId = CreateValidClickToDoItem();
        unknownId.Id = "tasks.custom-localsystem";
        Assert.False(ProtectedTaskBatch.Supports(unknownId));

        // Wrong kind
        var wrongKind = CreateValidUsageInsightsItem();
        wrongKind.Kind = "registry";
        Assert.False(ProtectedTaskBatch.Supports(wrongKind));

        // Wrong scope
        var wrongScope = CreateValidUsageInsightsItem();
        wrongScope.Scope = "Machine";
        Assert.False(ProtectedTaskBatch.Supports(wrongScope));

        // Missing TaskOperations
        var nullOps = CreateValidUsageInsightsItem();
        nullOps.TaskOperations = null;
        Assert.False(ProtectedTaskBatch.Supports(nullOps));

        // Subset (missing one of the three ClickToDo tasks)
        var subset = CreateValidClickToDoItem();
        subset.TaskOperations!.RemoveAt(2);
        Assert.False(ProtectedTaskBatch.Supports(subset));

        // Superset (extra arbitrary task)
        var superset = CreateValidUsageInsightsItem();
        superset.TaskOperations!.Add(new ScheduledTaskOperationSpec
        {
            TaskPath = @"\Microsoft\Windows\Maps\",
            TaskName = "MapsUpdateTask",
            DesiredState = "Disabled"
        });
        Assert.False(ProtectedTaskBatch.Supports(superset));

        // Duplicate entry keeping count == 3
        var duplicate = CreateValidClickToDoItem();
        duplicate.TaskOperations![2] = new ScheduledTaskOperationSpec
        {
            TaskPath = ClickToDoTaskPath,
            TaskName = "ModelCachingIdle",
            DesiredState = "Disabled"
        };
        Assert.False(ProtectedTaskBatch.Supports(duplicate));

        // Cross-item task swap
        var crossItem = CreateValidUsageInsightsItem();
        crossItem.TaskOperations![0] = new ScheduledTaskOperationSpec
        {
            TaskPath = ClickToDoTaskPath,
            TaskName = "ModelCachingIdle",
            DesiredState = "Disabled"
        };
        Assert.False(ProtectedTaskBatch.Supports(crossItem));

        // Wildcard task name
        var wildcard = CreateValidUsageInsightsItem();
        wildcard.TaskOperations![0].TaskName = "UsageAndQualityInsights-*";
        Assert.False(ProtectedTaskBatch.Supports(wildcard));

        // Mismatched path (missing trailing slash)
        var missingSlash = CreateValidUsageInsightsItem();
        missingSlash.TaskOperations![0].TaskPath = @"\Microsoft\Windows\UsageAndQualityInsights";
        Assert.False(ProtectedTaskBatch.Supports(missingSlash));

        // Mismatched path (forward slashes)
        var forwardSlashes = CreateValidUsageInsightsItem();
        forwardSlashes.TaskOperations![0].TaskPath = "/Microsoft/Windows/UsageAndQualityInsights/";
        Assert.False(ProtectedTaskBatch.Supports(forwardSlashes));

        // PolicyConfiguration in ClickToDo folder must never match
        var policyConfig = CreateValidClickToDoItem();
        policyConfig.TaskOperations![2].TaskName = "PolicyConfiguration";
        Assert.False(ProtectedTaskBatch.Supports(policyConfig));

        // Unexpected desiredState
        var wrongDesiredState = CreateValidUsageInsightsItem();
        wrongDesiredState.TaskOperations![0].DesiredState = "Enabled";
        Assert.False(ProtectedTaskBatch.Supports(wrongDesiredState));

        // Non-task payload attached to scheduled-task item
        var extraPayload = CreateValidUsageInsightsItem();
        extraPayload.Operations =
        [
            new RegistryOperationSpec { Hive = "HKLM", SubKey = @"SOFTWARE\Test", ValueName = "X", ValueKind = "DWord" }
        ];
        Assert.False(ProtectedTaskBatch.Supports(extraPayload));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tasks.disable-maps-updates")]
    [InlineData("tasks.disable-performance-trace-toasts")]
    [InlineData("tasks.disable-telemetry-ceip")]
    [InlineData(" tasks.disable-usage-insights-maintenance ")]
    [InlineData("unknown.item")]
    public void Apply_RejectsOtherAndInvalidItemIds(string invalidItemId)
    {
        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            invalidItemId,
            [(UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", false)]));

        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            invalidItemId,
            [(UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", true)]));
    }

    [Fact]
    public void Apply_RejectsNullItemIdAndNullChanges()
    {
        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            null!,
            [(UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", false)]));

        Assert.Throws<ArgumentNullException>(() => ProtectedTaskBatch.Apply(UsageInsightsItemId, null!));
    }

    [Theory]
    [InlineData(ClickToDoItemId, ClickToDoTaskPath, "ModelCaching*", false)]
    [InlineData(ClickToDoItemId, ClickToDoTaskPath, "ModelCaching*", true)]
    [InlineData(ClickToDoItemId, ClickToDoTaskPath, "ModelCachingIdl?", false)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\WindowsAI\*\", "ModelCachingIdle", true)]
    [InlineData(UsageInsightsItemId, UsageInsightsTaskPath, "UsageAndQualityInsights-*", false)]
    [InlineData(UsageInsightsItemId, UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTas?", true)]
    public void Apply_RejectsWildcardTargets_ForApplyAndRollback(
        string itemId,
        string taskPath,
        string taskName,
        bool enable)
    {
        var ex = Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            itemId,
            [(taskPath, taskName, enable)]));

        Assert.Contains("wildcard", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_RejectsDuplicateTargets_ForApplyAndRollback()
    {
        // Exact duplicate during apply
        var dupApply = Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            ClickToDoItemId,
            [
                (ClickToDoTaskPath, "ModelCachingIdle", false),
                (ClickToDoTaskPath, "ModelCachingIdle", false)
            ]));
        Assert.Contains("duplicate", dupApply.Message, StringComparison.OrdinalIgnoreCase);

        // Case-insensitive duplicate with conflicting Enable values (apply + rollback)
        var dupMixed = Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            ClickToDoItemId,
            [
                (ClickToDoTaskPath, "ModelCachingLimit", false),
                (ClickToDoTaskPath, "modelcachinglimit", true)
            ]));
        Assert.Contains("duplicate", dupMixed.Message, StringComparison.OrdinalIgnoreCase);

        // Duplicate during rollback
        var dupRollback = Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            UsageInsightsItemId,
            [
                (UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", true),
                (UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", true)
            ]));
        Assert.Contains("duplicate", dupRollback.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ClickToDoItemId, UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", false)]
    [InlineData(ClickToDoItemId, UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", true)]
    [InlineData(UsageInsightsItemId, ClickToDoTaskPath, "ModelCachingIdle", false)]
    [InlineData(UsageInsightsItemId, ClickToDoTaskPath, "ModelCachingIdle", true)]
    [InlineData(ClickToDoItemId, ClickToDoTaskPath, "PolicyConfiguration", false)]
    [InlineData(ClickToDoItemId, ClickToDoTaskPath, "PolicyConfiguration", true)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\WindowsAI\ClickToDo", "ModelCachingIdle", false)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\WindowsAI\ClickToDo", "ModelCachingIdle", true)]
    [InlineData(ClickToDoItemId, @"Microsoft\Windows\WindowsAI\ClickToDo\", "ModelCachingIdle", true)]
    [InlineData(ClickToDoItemId, "/Microsoft/Windows/WindowsAI/ClickToDo/", "ModelCachingIdle", true)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\WindowsAI\ClickToDo\..\ClickToDo\", "ModelCachingIdle", true)]
    [InlineData(ClickToDoItemId, @" \Microsoft\Windows\WindowsAI\ClickToDo\ ", "ModelCachingIdle", false)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\Maps\", "MapsUpdateTask", false)]
    [InlineData(ClickToDoItemId, @"\Microsoft\Windows\Maps\", "MapsUpdateTask", true)]
    [InlineData(UsageInsightsItemId, @"\Microsoft\Windows\UsageAndQualityInsights", "UsageAndQualityInsights-MaintenanceTask", true)]
    [InlineData(UsageInsightsItemId, UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask\" /Disable & calc.exe", false)]
    [InlineData(UsageInsightsItemId, "", "UsageAndQualityInsights-MaintenanceTask", false)]
    [InlineData(UsageInsightsItemId, UsageInsightsTaskPath, "", true)]
    public void Apply_RejectsCrossItemAndMismatchedPaths_EvenForRollback(
        string itemId,
        string taskPath,
        string taskName,
        bool enable)
    {
        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            itemId,
            [(taskPath, taskName, enable)]));
    }

    [Fact]
    public void Apply_PrevalidatesEntireBatchBeforeExecution_RejectsMixedValidAndInvalidTargets()
    {
        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            ClickToDoItemId,
            [
                (ClickToDoTaskPath, "ModelCachingIdle", false),
                (ClickToDoTaskPath, "PolicyConfiguration", false)
            ]));

        Assert.Throws<ArgumentException>(() => ProtectedTaskBatch.Apply(
            ClickToDoItemId,
            [
                (ClickToDoTaskPath, "ModelCachingIdle", true),
                (UsageInsightsTaskPath, "UsageAndQualityInsights-MaintenanceTask", true)
            ]));
    }

    [Fact]
    public void Apply_EmptyValidBatch_RequiresElevationWhenNotAdminAndNeverModifiesWindows()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var isAdmin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        if (!isAdmin)
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                ProtectedTaskBatch.Apply(UsageInsightsItemId, []));
        }
        else
        {
            // Empty batch returns cleanly after elevation check without touching Task Scheduler.
            ProtectedTaskBatch.Apply(UsageInsightsItemId, []);
        }
    }

    private static CatalogItem CreateValidClickToDoItem() => new()
    {
        Id = ClickToDoItemId,
        Title = "Disable Click to Do model caching tasks (LocalSystem only)",
        Category = "tasks",
        Kind = "scheduled-task",
        Scope = "LocalSystem",
        RequiresElevation = true,
        TaskOperations =
        [
            new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingIdle", DesiredState = "Disabled" },
            new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingLimit", DesiredState = "Disabled" },
            new ScheduledTaskOperationSpec { TaskPath = ClickToDoTaskPath, TaskName = "ModelCachingUpdate", DesiredState = "Disabled" }
        ]
    };

    private static CatalogItem CreateValidUsageInsightsItem() => new()
    {
        Id = UsageInsightsItemId,
        Title = "Disable Usage and Quality Insights maintenance (LocalSystem only)",
        Category = "tasks",
        Kind = "scheduled-task",
        Scope = "LocalSystem",
        RequiresElevation = true,
        TaskOperations =
        [
            new ScheduledTaskOperationSpec
            {
                TaskPath = UsageInsightsTaskPath,
                TaskName = "UsageAndQualityInsights-MaintenanceTask",
                DesiredState = "Disabled"
            }
        ]
    };
}
