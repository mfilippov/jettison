using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class RecoveryBoundaryTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("jettison-recovery-");
    readonly List<AppxRemoval> removals = [];
    readonly Queue<AppxRemoval> states = [];

    public void Dispose() => root.Delete(true);

    private DebloatEngine Engine() => new(stateDir: root.FullName)
    {
        IsElevatedOverride = true,
        QueryPackages = (names, _) =>
        {
            var state = states.Dequeue();
            var name = Assert.Single(names);
            return new() { [name] = new AppxItemState { PackageName = name,
                CurrentUserInstalled = state.CurrentUser, ProvisionedInstalled = state.Provisioned } };
        },
        RemovePackage = (_, user, provisioned) => removals.Add(new(user, provisioned))
    };

    private static readonly string[] Selection = ["appx.remove-bing-news"];

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void ExpandedScopeInvalidatesPlanBeforeAnyRemoval(bool plannedUser, bool user, bool provisioned)
    {
        states.Enqueue(new(plannedUser, false));
        states.Enqueue(new(user, provisioned));
        var engine = Engine();
        var plan = engine.Plan(itemIds: Selection);
        Assert.Throws<InvalidOperationException>(() => engine.Apply(itemIds: Selection, confirmedPlan: plan));
        Assert.Empty(removals);
        Assert.Empty(engine.ListRuns());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateProvisioningIsPreservedAndReported(bool installed)
    {
        states.Enqueue(new(installed, false));
        states.Enqueue(new(false, true));
        var report = Engine().Apply(itemIds: Selection);
        Assert.True(report.HasFailures);
        Assert.Equal(installed ? 1 : 0, removals.Count);
        Assert.All(removals, operation => Assert.False(operation.Provisioned));
        Assert.False(Assert.Single(report.Items).ProvisionedRemoved);
    }

    [Fact]
    public void RetryOnlyPreviouslyAttemptedUserRemoval()
    {
        states.Enqueue(new(true, false));
        states.Enqueue(new(true, false));
        states.Enqueue(default);
        Assert.False(Engine().Apply(itemIds: Selection).HasFailures);
        Assert.Equal(2, removals.Count);
        Assert.All(removals, op => Assert.Equal(new AppxRemoval(true, false), op));
    }

    private void Save(string id, string timestamp, string? sid, string action = "Apply")
    {
        using var journal = new ApplyJournal(root.FullName, id);
        journal.Save(new ApplyReport
        {
            RunId = id, Timestamp = timestamp, Action = action, OS = new OsInfo { UserSid = sid },
            Items = [new() { Kind = "registry", Scope = "CurrentUser", Changed = true }]
        });
    }

    [Fact]
    public void HistoryUsesInstantsAndIgnoresWrongDocumentTypes()
    {
        Save("new", "2026-01-01T08:00:00Z", null);
        Save("old", "2026-01-01T10:00:00+04:00", null);
        Save("wrong", "2026-01-02T10:00:00Z", null, "Rollback");
        Directory.SetLastWriteTimeUtc(Path.Combine(root.FullName, "old"), DateTime.UtcNow.AddDays(1));
        Assert.Equal("new", Engine().LoadSnapshot().RunId);
        Assert.Throws<InvalidDataException>(() => Engine().LoadSnapshot("wrong"));
    }

    [Theory]
    [InlineData("S-1-0-0")]
    [InlineData(null)]
    public void UnknownOrForeignOwnerCannotBeForced(string? sid)
    {
        Save("foreign", DateTimeOffset.UtcNow.ToString("o"), sid);
        Assert.Throws<UnauthorizedAccessException>(() => Engine().Rollback("foreign", force: true));
        Assert.Throws<UnauthorizedAccessException>(() => Engine().Rollback("foreign", dryRun: true));
    }
}
