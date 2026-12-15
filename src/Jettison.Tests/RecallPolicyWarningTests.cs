using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class RecallPolicyWarningTests
{
    [Fact]
    public void RecallPolicyItem_IsHighRiskWithIrreversibleRollbackNotes_AndRemainsInRecommendedProfile()
    {
        var engine = new DebloatEngine();
        var item = Assert.Single(engine.Catalog.Items, i =>
            string.Equals(i.Id, PlanImpactSummary.RecallPolicyItemId, StringComparison.OrdinalIgnoreCase));

        Assert.Equal("privacy", item.Category);
        Assert.Equal("registry", item.Kind);
        Assert.Equal("high", item.Risk);
        Assert.Equal("RestoreRegistrySnapshot", item.RollbackMethod);
        Assert.Contains("AllowRecallEnablement=0", item.RollbackNotes, StringComparison.Ordinal);
        Assert.Contains("Recall snapshots", item.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot recover", item.RollbackNotes, StringComparison.OrdinalIgnoreCase);
        Assert.True(PlanImpactSummary.HasRecallDataDeletionPolicy(item));

        var recommendedIds = engine.ResolveItems(profileId: "recommended")
            .Select(i => i.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(PlanImpactSummary.RecallPolicyItemId, recommendedIds);

        var supportedOs = new OsInfo
        {
            Build = 26300,
            UBR = 9457,
            BuildString = "26300.9457",
            DisplayVersion = "26H2",
            EditionId = "Professional",
            Architecture = "Arm64",
            IsElevated = true
        };
        Assert.True(DebloatEngine.CheckEligibility(item, supportedOs).Eligible);

        var unsupportedOs = new OsInfo
        {
            Build = 22000,
            UBR = 1,
            BuildString = "22000.1",
            DisplayVersion = "21H2",
            EditionId = "Professional",
            Architecture = "Arm64",
            IsElevated = true
        };
        Assert.False(DebloatEngine.CheckEligibility(item, unsupportedOs).Eligible);
    }

    [Fact]
    public void RecommendedPlan_OnSupportedBuildWithPendingRecallPolicy_DistinguishesIrreversibleEffectAndWarnsInCli()
    {
        var catalog = CatalogLoader.LoadCatalog();
        var profiles = CatalogLoader.LoadProfiles();
        var supportedOs = new OsInfo
        {
            Build = 26300,
            UBR = 9457,
            BuildString = "26300.9457",
            DisplayVersion = "26H2",
            EditionId = "Professional",
            Architecture = "Arm64",
            IsElevated = true
        };

        var pendingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ui.hide-taskbar-search",
            "tasks.disable-telemetry-ceip",
            "appx.remove-bing-news",
            PlanImpactSummary.RecallPolicyItemId
        };

        var plan = BuildPlanReport(catalog, profiles, "recommended", supportedOs, pendingIds, allowRecallAlreadyCompliant: false);
        var summary = PlanImpactSummary.FromPlan(plan);

        Assert.Equal(48, summary.TotalItems);
        Assert.Equal(4, summary.WillChangeItems);
        Assert.Equal(1, summary.ReversibleRegistryChanges);
        Assert.Equal(1, summary.TaskChanges);
        Assert.Equal(1, summary.AppChanges);
        Assert.Equal(1, summary.ReinstallChanges);
        Assert.Equal(0, summary.IrreversibleCleanupChanges);
        Assert.Equal(1, summary.IrreversibleDataEffectChanges);
        Assert.Equal(1, summary.RecallDataDeletionChanges);
        Assert.Equal(2, summary.SnapshotRollbackChanges);
        Assert.Equal(
            summary.WillChangeItems,
            summary.SnapshotRollbackChanges
            + summary.ReinstallChanges
            + summary.IrreversibleCleanupChanges
            + summary.IrreversibleDataEffectChanges);

        var backend = new FakeCliDebloatBackend(catalog, profiles, plan);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int rc = CliDispatcher.Run(
            ["--plan", "--profile", "recommended"],
            typeof(DebloatEngine).Assembly,
            backendFactory: (_, _) => backend,
            stdout: stdout,
            stderr: stderr);

        Assert.Equal(0, rc);
        Assert.False(backend.ApplyCalled);
        var outText = stdout.ToString();
        Assert.Contains("Totals: SnapshotRollback=2, ReinstallRequired=1, IrreversibleDataEffect=1", outText, StringComparison.Ordinal);
        Assert.Contains($"WARNING: {PlanImpactSummary.RecallDataDeletionCliWarning}", outText, StringComparison.Ordinal);
        Assert.Contains("AllowRecallEnablement=0", outText, StringComparison.Ordinal);
        Assert.Contains("cannot recover deleted Recall snapshots", outText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecommendedPlan_WhenRecallCompliantOrAllowRecallAlreadyZeroOrIneligible_DoesNotWarnOrCountIrreversibleEffect()
    {
        var catalog = CatalogLoader.LoadCatalog();
        var profiles = CatalogLoader.LoadProfiles();
        var supportedOs = new OsInfo
        {
            Build = 26300,
            UBR = 9457,
            BuildString = "26300.9457",
            DisplayVersion = "26H2",
            EditionId = "Professional",
            Architecture = "Arm64",
            IsElevated = true
        };

        // Case 1: Recall item already fully compliant (WillChange = false)
        var compliantPlan = BuildPlanReport(
            catalog,
            profiles,
            "recommended",
            supportedOs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ui.hide-taskbar-search" },
            allowRecallAlreadyCompliant: true);

        var compliantSummary = PlanImpactSummary.FromPlan(compliantPlan);
        Assert.Equal(1, compliantSummary.WillChangeItems);
        Assert.Equal(1, compliantSummary.SnapshotRollbackChanges);
        Assert.Equal(1, compliantSummary.ReversibleRegistryChanges);
        Assert.Equal(0, compliantSummary.IrreversibleDataEffectChanges);
        Assert.Equal(0, compliantSummary.RecallDataDeletionChanges);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            int rc = CliDispatcher.Run(
                ["--plan", "--profile", "recommended"],
                typeof(DebloatEngine).Assembly,
                backendFactory: (_, _) => new FakeCliDebloatBackend(catalog, profiles, compliantPlan),
                stdout: stdout,
                stderr: stderr);

            Assert.Equal(0, rc);
            var outText = stdout.ToString();
            Assert.Contains("Totals: SnapshotRollback=1, ReinstallRequired=0", outText, StringComparison.Ordinal);
            Assert.DoesNotContain("IrreversibleDataEffect", outText, StringComparison.Ordinal);
            Assert.DoesNotContain("WARNING:", outText, StringComparison.Ordinal);
        }

        // Only the unrelated Copilot setting is pending.
        var partialPlan = BuildPlanReport(
            catalog,
            profiles,
            "recommended",
            supportedOs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PlanImpactSummary.RecallPolicyItemId },
            allowRecallAlreadyCompliant: true);

        var recall = Assert.Single(partialPlan.Items, p => p.Id == PlanImpactSummary.RecallPolicyItemId);
        var partialSummary = PlanImpactSummary.FromPlan(partialPlan);
        Assert.Equal(1, partialSummary.WillChangeItems);
        Assert.Equal(1, partialSummary.SnapshotRollbackChanges);
        Assert.Equal(1, partialSummary.ReversibleRegistryChanges);
        Assert.Equal(0, partialSummary.IrreversibleDataEffectChanges);
        recall.Preview!.Operations!.First(op => op.Path.EndsWith("DisableAIDataAnalysis", StringComparison.Ordinal)).Compliant = false;
        Assert.True(PlanImpactSummary.HasPendingRecallDataDeletion(recall));

        // Case 3: Unsupported build (< 22621) marks Recall item ineligible
        var unsupportedOs = new OsInfo
        {
            Build = 22000,
            UBR = 1,
            BuildString = "22000.1",
            DisplayVersion = "21H2",
            EditionId = "Professional",
            Architecture = "Arm64",
            IsElevated = true
        };
        var ineligiblePlan = BuildPlanReport(
            catalog,
            profiles,
            "recommended",
            unsupportedOs,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PlanImpactSummary.RecallPolicyItemId },
            allowRecallAlreadyCompliant: false);

        var ineligibleSummary = PlanImpactSummary.FromPlan(ineligiblePlan);
        Assert.Equal(0, ineligibleSummary.WillChangeItems);
        Assert.Equal(0, ineligibleSummary.IrreversibleDataEffectChanges);
        Assert.Equal(0, ineligibleSummary.RecallDataDeletionChanges);
    }

    [Fact]
    public void CliApply_RecommendedProfile_EmitsRecallWarningBeforeApply_AndSkipsWarningWhenUnselected()
    {
        var catalog = CatalogLoader.LoadCatalog();
        var profiles = CatalogLoader.LoadProfiles();

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            string? outputAtApplyEntry = null;
            var backend = new FakeCliDebloatBackend(
                catalog,
                profiles,
                planReport: null,
                onApply: () => outputAtApplyEntry = stdout.ToString());

            int rc = CliDispatcher.Run(
                ["--apply", "--profile", "recommended", "--run-id", "test-recall-apply"],
                typeof(DebloatEngine).Assembly,
                backendFactory: (_, _) => backend,
                stdout: stdout,
                stderr: stderr);

            Assert.Equal(0, rc);
            Assert.True(backend.ApplyCalled);
            Assert.NotNull(outputAtApplyEntry);
            Assert.Contains("WARNING:", outputAtApplyEntry, StringComparison.Ordinal);
            Assert.Contains(PlanImpactSummary.RecallPolicyItemId, outputAtApplyEntry, StringComparison.Ordinal);
            Assert.Contains(PlanImpactSummary.RecallDataDeletionCliWarning, outputAtApplyEntry, StringComparison.Ordinal);
            Assert.DoesNotContain("=== Jettison APPLY", outputAtApplyEntry, StringComparison.Ordinal);
            Assert.Contains("=== Jettison APPLY", stdout.ToString(), StringComparison.Ordinal);
        }

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            string? outputAtApplyEntry = null;
            var backend = new FakeCliDebloatBackend(
                catalog,
                profiles,
                planReport: null,
                onApply: () => outputAtApplyEntry = stdout.ToString());

            int rc = CliDispatcher.Run(
                ["--apply", "--profile", "ui-safe", "--run-id", "test-uisafe-apply"],
                typeof(DebloatEngine).Assembly,
                backendFactory: (_, _) => backend,
                stdout: stdout,
                stderr: stderr);

            Assert.Equal(0, rc);
            Assert.True(backend.ApplyCalled);
            Assert.DoesNotContain("AllowRecallEnablement", outputAtApplyEntry ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("Recall snapshots", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("", stderr.ToString());
        }
    }

    private static PlanReport BuildPlanReport(
        CatalogDocument catalog,
        ProfilesDocument profiles,
        string profileId,
        OsInfo os,
        HashSet<string> pendingIds,
        bool allowRecallAlreadyCompliant)
    {
        var resolved = CatalogLoader.ResolveItems(catalog.Items, profiles.Profiles, profileId: profileId);
        var planItems = new List<PlanItemResult>(resolved.Count);

        foreach (var item in resolved)
        {
            var (eligible, reasons) = DebloatEngine.CheckEligibility(item, os);
            bool isPending = eligible && pendingIds.Contains(item.Id);
            var targets = new List<PlanTarget>();

            if (item.Kind == "registry" && item.Operations is { Count: > 0 })
            {
                foreach (var op in item.Operations)
                {
                    bool isAllowRecall = op.ValueName is "AllowRecallEnablement" or "DisableAIDataAnalysis";
                    bool opWillChange = isPending && !(isAllowRecall && allowRecallAlreadyCompliant);
                    var desired = RegistryEngine.SerializeDesiredValue(op);
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "RegistryValue",
                        Target = op.FullPath,
                        Action = opWillChange ? $"Set {op.ValueKind}={desired}" : "NoOp (already compliant)"
                    });
                }
            }

            planItems.Add(new PlanItemResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                SupportedEditions = item.SupportedEditions,
                MinBuild = item.MinBuild,
                Eligible = eligible,
                EligibilityNotes = reasons,
                WillChange = isPending,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                Preview = new ItemScanResult { Operations = targets.Select(t => new RegistryOpScanResult { Path = t.Target, Compliant = t.Action.StartsWith("NoOp", StringComparison.Ordinal) }).ToList() },
                Targets = targets
            });
        }

        return new PlanReport
        {
            Action = "Plan",
            Profile = profileId,
            Timestamp = DateTimeOffset.UtcNow.ToString("o"),
            OS = os,
            TotalItems = planItems.Count,
            WillChangeItems = planItems.Count(i => i.WillChange),
            Items = planItems
        };
    }

    private sealed class FakeCliDebloatBackend : ICliDebloatBackend
    {
        private readonly PlanReport? _planReport;
        private readonly Action? _onApply;

        public FakeCliDebloatBackend(
            CatalogDocument catalog,
            ProfilesDocument profiles,
            PlanReport? planReport,
            Action? onApply = null)
        {
            Catalog = catalog;
            Profiles = profiles;
            _planReport = planReport;
            _onApply = onApply;
        }

        public CatalogDocument Catalog { get; }
        public ProfilesDocument Profiles { get; }
        public bool ApplyCalled { get; private set; }

        public (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath)
            => throw new NotSupportedException();

        public PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null)
            => throw new NotSupportedException();

        public List<CatalogItem> ResolveItems(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
            => CatalogLoader.ResolveItems(Catalog.Items, Profiles.Profiles, profileId, categories, itemIds);

        public List<RunSummary> ListRuns() => [];

        public ScanReport Scan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
            => throw new NotSupportedException();

        public PlanReport Plan(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null)
            => _planReport ?? throw new InvalidOperationException("No fake plan configured.");

        public ApplyReport Apply(string? profileId = null, IReadOnlyCollection<string>? categories = null, IReadOnlyCollection<string>? itemIds = null, string? runId = null, bool restartExplorer = false)
        {
            _onApply?.Invoke();
            ApplyCalled = true;
            var items = ResolveItems(profileId, categories, itemIds);
            return new ApplyReport
            {
                Profile = profileId,
                RunId = runId ?? "fake-run",
                Timestamp = DateTimeOffset.UtcNow.ToString("o"),
                SnapshotAction = "Created",
                SnapshotPath = @"C:\Temp\fake\snapshot.json",
                AnyChanged = true,
                Items = items.Select(i => new AppliedItemRecord
                {
                    Id = i.Id,
                    Title = i.Title,
                    Category = i.Category,
                    Kind = i.Kind,
                    Scope = i.Scope,
                    Status = "AlreadyCompliant",
                    Changed = false
                }).ToList()
            };
        }

        public RollbackReport Rollback(string? runId = null, bool force = false, bool dryRun = false, bool restartExplorer = false, IReadOnlyCollection<string>? itemIds = null, IReadOnlyCollection<string>? categories = null)
            => throw new NotSupportedException();
    }
}
