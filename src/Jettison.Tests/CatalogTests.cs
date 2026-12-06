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
        Assert.Equal(60, cat.Items.Count);
        Assert.Equal(10, profs.Profiles.Count);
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
            Assert.Contains(item.Category, new[] { "ui", "privacy", "edge", "tasks", "system", "appx", "appx-optional", "appx-xbox" });
            Assert.Contains(item.Kind, new[] { "registry", "scheduled-task", "appx" });
            Assert.False(string.IsNullOrWhiteSpace(item.Scope));
            Assert.False(string.IsNullOrWhiteSpace(item.RollbackMethod));
            Assert.NotNull(item.Source);
            Assert.Equal("MIT", item.Source!.License);
            Assert.False(string.IsNullOrWhiteSpace(item.Source.Repo));
            Assert.Equal(40, item.Source.Commit.Length);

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
    [InlineData("privacy-safe", 14)]
    [InlineData("edge-clean", 5)]
    [InlineData("tasks-clean", 3)]
    [InlineData("apps-safe", 9)]
    [InlineData("apps-optional", 6)]
    [InlineData("no-xbox", 4)]
    [InlineData("recommended", 43)]
    [InlineData("lean", 56)]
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
    public void UnknownProfileOrItem_ThrowsArgumentException()
    {
        var engine = new DebloatEngine();
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(profileId: "does-not-exist"));
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(itemIds: ["no.such.item"]));
    }
}
