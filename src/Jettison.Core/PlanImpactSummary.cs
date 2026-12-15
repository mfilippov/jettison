namespace Jettison.Core;

public sealed class PlanImpactSummary
{
    public const string RecallPolicyItemId = "privacy.disable-ai-copilot-recall";
    public const string RecallDataDeletionCliWarning =
        "AllowRecallEnablement=0 or DisableAIDataAnalysis=1 may permanently delete saved Recall snapshots. Rolling back the registry values cannot recover deleted Recall snapshots.";

    public int TotalItems { get; init; }
    public int WillChangeItems { get; init; }
    public int ReversibleRegistryChanges { get; init; }
    public int TaskChanges { get; init; }
    public int FeatureChanges { get; init; }
    public int CapabilityChanges { get; init; }
    public int AppChanges { get; init; }
    public int FolderChanges { get; init; }
    public int ShortcutChanges { get; init; }
    public int StartPinsChanges { get; init; }
    public int ReinstallChanges { get; init; }
    public int IrreversibleCleanupChanges { get; init; }
    public int IrreversibleDataEffectChanges { get; init; }
    public int RecallDataDeletionChanges { get; init; }
    public int SnapshotRollbackChanges { get; init; }

    public static bool HasRecallDataDeletionPolicy(CatalogItem item) =>
        item.Id.Equals(RecallPolicyItemId, StringComparison.OrdinalIgnoreCase);

    public static bool HasPendingRecallDataDeletion(PlanItemResult item)
    {
        if (!item.Eligible || !item.WillChange ||
            !item.Id.Equals(RecallPolicyItemId, StringComparison.OrdinalIgnoreCase))
            return false;

        // A serialized plan may lack the live preview. Keep the warning in that case.
        return item.Preview?.Operations?.Any(op => !op.ManagedByMdm && !op.Compliant &&
            (op.Path.EndsWith(@"\AllowRecallEnablement", StringComparison.OrdinalIgnoreCase) ||
             op.Path.EndsWith(@"\DisableAIDataAnalysis", StringComparison.OrdinalIgnoreCase))) ?? true;
    }

    public static PlanImpactSummary FromPlan(PlanReport plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var items = plan.Items ?? [];
        int willChange = items.Count > 0 ? items.Count(i => i.WillChange) : plan.WillChangeItems;
        int totalItems = items.Count > 0 ? Math.Max(plan.TotalItems, items.Count) : plan.TotalItems;

        int appChanges = 0;
        int capChanges = 0;
        int irreversibleCleanup = 0;
        int recallDataDeletion = 0;
        int reversibleReg = 0;
        int taskChanges = 0;
        int featChanges = 0;
        int folderChanges = 0;
        int shortcutChanges = 0;
        int startPinsChanges = 0;

        foreach (var item in items)
        {
            if (!item.WillChange)
                continue;

            if (item.Kind == "appx" || item.RollbackMethod == "ReinstallRequired")
            {
                appChanges++;
            }
            else if (item.RollbackMethod == "ReinstallCapability")
            {
                capChanges++;
            }
            else if (item.RollbackMethod == OneDriveEngine.IrreversibleCacheRollbackMethod)
            {
                irreversibleCleanup++;
            }
            else if (HasPendingRecallDataDeletion(item))
            {
                recallDataDeletion++;
            }
            else if (item.Kind == "registry")
            {
                reversibleReg++;
            }
            else if (item.RollbackMethod is "RestoreTaskState" or "RestoreScheduledTaskSnapshot")
            {
                taskChanges++;
            }
            else if (item.RollbackMethod == "RestoreOptionalFeature")
            {
                featChanges++;
            }
            else if (item.Kind == "system-folder")
            {
                folderChanges++;
            }
            else if (item.Kind == AccessibilityShortcutsEngine.ItemKind)
            {
                shortcutChanges++;
            }
            else if (item.Kind == "start-pins")
            {
                startPinsChanges++;
            }
        }

        int reinstallChanges = appChanges + capChanges;
        int irreversibleDataEffects = recallDataDeletion;
        int snapshotRollbackChanges = Math.Max(0, willChange - reinstallChanges - irreversibleCleanup - irreversibleDataEffects);

        return new PlanImpactSummary
        {
            TotalItems = totalItems,
            WillChangeItems = willChange,
            ReversibleRegistryChanges = reversibleReg,
            TaskChanges = taskChanges,
            FeatureChanges = featChanges,
            CapabilityChanges = capChanges,
            AppChanges = appChanges,
            FolderChanges = folderChanges,
            ShortcutChanges = shortcutChanges,
            StartPinsChanges = startPinsChanges,
            ReinstallChanges = reinstallChanges,
            IrreversibleCleanupChanges = irreversibleCleanup,
            IrreversibleDataEffectChanges = irreversibleDataEffects,
            RecallDataDeletionChanges = recallDataDeletion,
            SnapshotRollbackChanges = snapshotRollbackChanges
        };
    }

}
