using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Jettison.Core;

public sealed class DebloatEngine
{
    public const string DefaultStateDir = @"C:\ProgramData\Jettison\runs";

    public CatalogDocument Catalog { get; }
    public ProfilesDocument Profiles { get; }
    public string StateDir { get; }
    public bool IncludeSystemTasks { get; init; }
    internal string? SystemFolderPathOverride { get; init; }
    internal bool? IsElevatedOverride { get; init; }
    internal Func<List<ScheduledTaskLiveInfo>> QueryTasks { get; init; } = ScheduledTaskEngine.QueryAll;
    internal Func<List<OptionalFeatureLiveInfo>> QueryFeatures { get; init; } = OptionalFeatureEngine.QueryAll;
    internal Action<IEnumerable<(string FeatureName, bool Enable)>> SetFeatures { get; init; } = OptionalFeatureEngine.SetFeatureStatesBatch;
    internal Func<List<WindowsCapabilityLiveInfo>> QueryCapabilities { get; init; } = WindowsCapabilityEngine.QueryAll;
    internal Action<IEnumerable<string>> RemoveCapabilities { get; init; } = WindowsCapabilityEngine.RemoveCapabilitiesBatch;
    internal Action<IEnumerable<(string TaskPath, string TaskName, bool Enable)>> SetTasks { get; init; } = ScheduledTaskEngine.SetTaskStatesBatch;
    internal Func<IEnumerable<string>, IReadOnlyDictionary<string, string?>?, Dictionary<string, AppxItemState>> QueryPackages { get; init; } = AppxEngine.QueryBatch;
    internal Action<string, bool, bool> RemovePackage { get; init; } = AppxEngine.RemovePackage;
    internal Func<string, string, string, RegistryValueSnapshot> ReadRegistry { get; init; } = RegistryEngine.ReadState;
    internal Action<string, string, string, string, string?> WriteRegistry { get; init; } = RegistryEngine.WriteValue;
    internal Func<SystemFolderState>? SystemFolderScanOverride { get; init; }
    internal Func<AppliedSystemFolderRecord>? SystemFolderApplyOverride { get; init; }
    internal Func<AppliedItemRecord, bool, bool, RollbackItemResult>? SystemFolderRollbackOverride { get; init; }
    internal string? AccessibilityShortcutsDirOverride { get; init; }
    internal Func<AccessibilityShortcutsState>? AccessibilityShortcutsScanOverride { get; init; }
    internal Func<AppliedAccessibilityShortcutsRecord>? AccessibilityShortcutsApplyOverride { get; init; }
    internal Func<AppliedItemRecord, bool, bool, RollbackItemResult>? AccessibilityShortcutsRollbackOverride { get; init; }

    public DebloatEngine(string? stateDir = null, string? catalogPath = null, string? profilesPath = null)
    {
        StateDir = string.IsNullOrWhiteSpace(stateDir) ? DefaultStateDir : stateDir;
        Catalog = CatalogLoader.LoadCatalog(catalogPath);
        Profiles = CatalogLoader.LoadProfiles(profilesPath);
    }

    private OsInfo GetEffectiveOsInfo()
    {
        var os = GetOsInfo();
        if (IsElevatedOverride.HasValue)
            os.IsElevated = IsElevatedOverride.Value;
        return os;
    }

    public static OsInfo GetOsInfo()
    {
        using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false)
            ?? throw new InvalidOperationException("Cannot open CurrentVersion registry key.");

        var productName = cv.GetValue("ProductName")?.ToString() ?? "";
        var editionId = cv.GetValue("EditionID")?.ToString() ?? "";
        var displayVersion = cv.GetValue("DisplayVersion")?.ToString() ?? "";
        int.TryParse(cv.GetValue("CurrentBuild")?.ToString(), out int build);
        int ubr = Convert.ToInt32(cv.GetValue("UBR") ?? 0);

        using var id = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(id);

        return new OsInfo
        {
            ProductName = productName,
            EditionId = editionId,
            DisplayVersion = displayVersion,
            Build = build,
            UBR = ubr,
            BuildString = $"{build}.{ubr}",
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            User = id.Name,
            UserSid = id.User?.Value ?? throw new InvalidOperationException("Missing Windows user SID."),
            IsElevated = principal.IsInRole(WindowsBuiltInRole.Administrator),
            IsLocalSystem = id.IsSystem
        };
    }

    public List<CatalogItem> ResolveItems(
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null)
        => CatalogLoader.ResolveItems(Catalog.Items, Profiles.Profiles, profileId, categories, itemIds);

    public ScanReport Scan(
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null,
        Func<OneDriveState>? oneDriveScanOverride = null)
    {
        var os = GetEffectiveOsInfo();
        var items = ResolveItems(profileId, categories, itemIds);
        var appxStates = QueryAppxForItems(items);
        var liveTasks = QueryScheduledTasksForItems(items);
        var (liveFeatures, featuresUnavailable) = QueryOptionalFeaturesForItems(items, os);
        var (liveCaps, capsUnavailable) = QueryCapabilitiesForItems(items, os);
        var results = items.Select(it => ScanItem(it, os, appxStates, liveTasks, liveFeatures, featuresUnavailable, liveCaps, capsUnavailable, oneDriveScanOverride)).ToList();
        int compliant = results.Count(r => r.Compliant);

        return new ScanReport
        {
            Action = "Scan",
            Profile = profileId,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = os,
            TotalItems = results.Count,
            CompliantItems = compliant,
            PendingItems = results.Count - compliant,
            Items = results
        };
    }

    public PlanReport Plan(
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null,
        Func<OneDriveState>? oneDriveScanOverride = null)
    {
        var os = GetEffectiveOsInfo();
        var items = ResolveItems(profileId, categories, itemIds);
        var appxStates = QueryAppxForItems(items);
        var liveTasks = QueryScheduledTasksForItems(items);
        var (liveFeatures, featuresUnavailable) = QueryOptionalFeaturesForItems(items, os);
        var (liveCaps, capsUnavailable) = QueryCapabilitiesForItems(items, os);
        var planItems = new List<PlanItemResult>(items.Count);
        var plannedWrites = new Dictionary<string, (string Kind, string Value, string Owner)>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var scan = ScanItem(item, os, appxStates, liveTasks, liveFeatures, featuresUnavailable, liveCaps, capsUnavailable, oneDriveScanOverride);
            var targets = new List<PlanTarget>();
            bool willChange = !scan.Compliant && scan.Eligible;

            if (item.Kind == "registry" && scan.Operations is not null)
            {
                willChange = false;
                foreach (var o in scan.Operations)
                {
                    string action = o.ManagedByMdm
                        ? $"Skipped (managed by MDM provider {o.MdmProvider})"
                        : o.Compliant ? GetRegistryNoOpAction(o) : $"Set {o.DesiredKind}={o.DesiredValue}";
                    if (scan.Eligible && !o.ManagedByMdm && !o.Compliant)
                    {
                        if (plannedWrites.TryGetValue(o.Path, out var previous) &&
                            previous.Kind == o.DesiredKind && previous.Value == o.DesiredValue)
                            action = $"Covered by {previous.Owner}";
                        else
                        {
                            plannedWrites[o.Path] = (o.DesiredKind, o.DesiredValue, item.Id);
                            willChange = true;
                        }
                    }
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "RegistryValue",
                        Target = o.Path,
                        Action = action
                    });
                }
            }
            else if (item.Kind == "scheduled-task" && scan.TaskOperations is not null)
            {
                foreach (var t in scan.TaskOperations)
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "ScheduledTask",
                        Target = t.FullPath,
                        Action = !t.Exists
                            ? "NoOp (task not present on this build)"
                            : t.Compliant
                                ? $"NoOp (already {t.CurrentState})"
                                : $"Set state {t.CurrentState} -> {t.DesiredState}"
                    });
                }
            }
            else if (item.Kind == "optional-feature" && scan.FeatureOperations is not null)
            {
                foreach (var f in scan.FeatureOperations)
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "WindowsOptionalFeature",
                        Target = f.FeatureName,
                        Action = f.CurrentState == "RequiresAdmin"
                            ? "Requires Administrator elevation to inspect & modify"
                            : !f.Exists
                                ? "NoOp (feature not present on this build)"
                                : f.Compliant
                                    ? $"NoOp (already {f.CurrentState})"
                                    : $"DISM {f.CurrentState} -> {f.DesiredState}"
                    });
                }
            }
            else if (item.Kind == "windows-capability" && scan.CapabilityOperations is not null)
            {
                foreach (var c in scan.CapabilityOperations)
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "WindowsCapability (FoD)",
                        Target = c.FullName,
                        Action = c.CurrentState == "RequiresAdmin"
                            ? "Requires Administrator elevation to inspect & remove"
                            : !c.Exists
                                ? "NoOp (capability not installed on this build)"
                                : c.Compliant
                                    ? $"NoOp (already {c.CurrentState})"
                                    : $"Remove-WindowsCapability ({c.CurrentState} -> {c.DesiredState})"
                    });
                }
            }
            else if (item.Kind == "start-pins" && scan.StartPinsState is not null)
            {
                var sp = scan.StartPinsState;
                targets.Add(new PlanTarget
                {
                    ObjectType = "StartMenuLayout (start2.bin)",
                    Target = sp.UserStartBinPath,
                    Action = sp.Compliant
                        ? "NoOp (already cleared)"
                        : "Back up existing start2.bin to run snapshot and replace with blank layout (plus Default profile & ConfigureStartPins policy)"
                });
            }
            else if (item.Kind == "onedrive-uninstall" && scan.OneDriveState is not null)
            {
                var od = scan.OneDriveState;
                targets.Add(new PlanTarget
                {
                    ObjectType = "OneDrive (CurrentUser)",
                    Target = od.UninstallKeyPath ?? od.OneDriveExePath,
                    Action = od.SetupRunning && !od.Installed
                        ? $"Wait for running OneDriveSetup.exe, then run {od.SetupExePath} /uninstall if installed (user data untouched)"
                        : !od.Installed
                            ? "NoOp (OneDrive is not installed for current user)"
                            : !od.SetupExeExists
                                ? $"Ineligible (trusted {od.SetupExePath} not found)"
                                : od.SetupRunning
                                    ? $"Wait for running OneDriveSetup.exe, then run {od.SetupExePath} /uninstall (user data untouched)"
                                    : $"Run {od.SetupExePath} /uninstall (user data untouched)"
                });

                if (od.ScanBreakdown is { } bd)
                {
                    if (od.Installed || od.SetupRunning || bd.VersionDirExists
                        || bd.VersionEligibleFileCount > 0
                        || !string.IsNullOrWhiteSpace(bd.VersionError))
                    {
                        string residueAction;
                        if (!string.IsNullOrWhiteSpace(bd.VersionError))
                            residueAction = $"Blocked ({bd.VersionError})";
                        else if (!string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                            residueAction = $"Blocked ({od.ResidueBlockedReason})";
                        else if (od.Installed || od.SetupRunning)
                            residueAction = $"After verified uninstall, irreversibly remove exact path/size/SHA-256 matched residual files in {OneDriveResidueEngine.ResidueVersion} (nonmatching files & user data untouched)";
                        else if (bd.VersionEligibleFileCount > 0)
                            residueAction = $"Irreversibly remove {bd.VersionEligibleFileCount} verified residual file(s) ({bd.VersionEligibleBytes} bytes); preserve nonmatching files & user data";
                        else
                            residueAction = "NoOp (0 eligible residual bytes; nonmatching files preserved)";

                        targets.Add(new PlanTarget
                        {
                            ObjectType = $"OneDriveResidue ({OneDriveResidueEngine.ResidueVersion})",
                            Target = od.ResidueDirPath,
                            Action = residueAction
                        });
                    }

                    if (bd.SetupLogsDirExists
                        || bd.SetupLogsEligibleFileCount > 0
                        || !string.IsNullOrWhiteSpace(bd.SetupLogsError)
                        || od.Installed || od.SetupRunning)
                    {
                        string logsAction;
                        if (!string.IsNullOrWhiteSpace(bd.SetupLogsError))
                            logsAction = $"Blocked ({bd.SetupLogsError})";
                        else if (!string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                            logsAction = $"Blocked ({od.ResidueBlockedReason})";
                        else if (od.Installed || od.SetupRunning)
                            logsAction = @"After verified uninstall, irreversibly remove matching Windows Install/Uninstall/Update setup log files directly under setup\logs (nonmatching files, log directory & user data untouched)";
                        else if (bd.SetupLogsEligibleFileCount > 0)
                            logsAction = $"Irreversibly remove {bd.SetupLogsEligibleFileCount} OneDrive setup log file(s) ({bd.SetupLogsEligibleBytes} bytes); preserve nonmatching files, log directory & user data";
                        else
                            logsAction = "NoOp (0 eligible setup log files / 0 bytes; nonmatching files & log directory preserved)";

                        targets.Add(new PlanTarget
                        {
                            ObjectType = "OneDriveSetupLogs (CurrentUser)",
                            Target = bd.SetupLogsDirPath,
                            Action = logsAction
                        });
                    }
                }
                else if (od.ResidueDirExists
                    || od.ResidueEligibleFileCount > 0
                    || !string.IsNullOrWhiteSpace(od.ResidueError)
                    || !string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                {
                    string residueAction;
                    if (!string.IsNullOrWhiteSpace(od.ResidueError))
                        residueAction = $"Blocked ({od.ResidueError})";
                    else if (!string.IsNullOrWhiteSpace(od.ResidueBlockedReason))
                        residueAction = $"Blocked ({od.ResidueBlockedReason})";
                    else if (od.Installed)
                        residueAction = $"After verified uninstall, irreversibly remove exact path/size/SHA-256 matched residual files in {OneDriveResidueEngine.ResidueVersion} (nonmatching files & user data untouched)";
                    else if (od.ResidueEligibleFileCount > 0)
                        residueAction = $"Irreversibly remove {od.ResidueEligibleFileCount} verified residual file(s) ({od.ResidueEligibleBytes} bytes); preserve nonmatching files & user data";
                    else
                        residueAction = "NoOp (0 eligible residual bytes; nonmatching files preserved)";

                    targets.Add(new PlanTarget
                    {
                        ObjectType = $"OneDriveResidue ({OneDriveResidueEngine.ResidueVersion})",
                        Target = od.ResidueDirPath,
                        Action = residueAction
                    });
                }
            }
            else if (item.Kind == "system-folder" && scan.SystemFolderState is not null)
            {
                var st = scan.SystemFolderState;
                targets.Add(new PlanTarget
                {
                    ObjectType = "DirectoryAttributes",
                    Target = SystemFolderEngine.DisplayPath(item.Id),
                    Action = st.Status switch
                    {
                        "ReadyToHide" => "Add FileAttributes.Hidden via handle (no SYSTEM bit, no ACL/content changes)",
                        "AlreadyHidden" => "NoOp (already hidden)",
                        "Missing" => "NoOp (directory does not exist)",
                        "NonEmpty" => "NoOp (directory is not empty; preserving contents)",
                        "ReparsePoint" => "NoOp (reparse point / junction detected; refusing to modify)",
                        "NotADirectory" => "NoOp (target is not a directory; refusing to modify)",
                        _ => $"Error ({st.Note ?? "unable to inspect directory"})"
                    }
                });
            }
            else if (item.Kind == AccessibilityShortcutsEngine.ItemKind && scan.AccessibilityShortcutsState is not null)
            {
                var st = scan.AccessibilityShortcutsState;
                if (st.Files.Count > 0)
                {
                    foreach (var f in st.Files)
                    {
                        targets.Add(new PlanTarget
                        {
                            ObjectType = "StartMenuShortcut (CurrentUser)",
                            Target = AccessibilityShortcutsEngine.DisplayFilePath(f.FileName),
                            Action = f.Status switch
                            {
                                "ReadyToHide" => "Set Hidden attribute (record original attributes & SHA-256)",
                                "AlreadyHidden" => "NoOp (already hidden)",
                                "Missing" => "NoOp (shortcut absent)",
                                "SkippedCustom" => $"NoOp ({f.Note ?? "custom user shortcut; skipped"})",
                                "ReparsePoint" => $"Blocked ({f.Note ?? "reparse point detected; refusing to traverse"})",
                                "HardLink" => $"Blocked ({f.Note ?? "hardlink detected; refusing to modify"})",
                                _ => $"Blocked ({f.Note ?? f.Status})"
                            }
                        });
                    }
                }
                else
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "StartMenuShortcut (CurrentUser)",
                        Target = AccessibilityShortcutsEngine.DisplayDirectoryPath,
                        Action = st.Status == "ReparsePoint"
                            ? $"Blocked ({st.Note ?? "reparse point detected; refusing to traverse"})"
                            : $"Error ({st.Note ?? "unable to inspect Start Menu Accessibility directory"})"
                    });
                }
            }
            else if (item.Kind == "appx" && scan.AppxState is not null)
            {
                var a = scan.AppxState;
                if (item.RemoveCurrentUser)
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "AppxPackage (CurrentUser)",
                        Target = a.CurrentUserFullName ?? item.PackageName ?? "",
                        Action = a.CurrentUserInstalled ? "Remove-AppxPackage" : "NoOp (not installed for current user)"
                    });
                }
                if (item.RemoveProvisioned)
                {
                    targets.Add(new PlanTarget
                    {
                        ObjectType = "AppxProvisionedPackage (NewUsers)",
                        Target = a.ProvisionedPackageName ?? item.PackageName ?? "",
                        Action = a.ProvisioningUnknown ? "Unknown (run as administrator to check provisioning)" :
                            a.ProvisionedInstalled ? "Remove-AppxProvisionedPackage -Online" : "NoOp (not provisioned)"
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
                Eligible = scan.Eligible,
                EligibilityNotes = scan.EligibilityNotes,
                WillChange = willChange,
                Preview = scan,
                AppxRemoval = willChange ? AppxRemoval.Needed(item, scan.AppxState) : default,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = scan.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                EligibleResidueFileCount = item.Kind == "onedrive-uninstall" && scan.OneDriveState is not null
                    ? scan.OneDriveState.ResidueEligibleFileCount
                    : null,
                EligibleResidueBytes = item.Kind == "onedrive-uninstall" && scan.OneDriveState is not null
                    ? scan.OneDriveState.ResidueEligibleBytes
                    : null,
                Targets = targets
            });
        }

        return new PlanReport
        {
            Action = "Plan",
            Profile = profileId,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = os,
            TotalItems = planItems.Count,
            WillChangeItems = planItems.Count(p => p.WillChange),
            Items = planItems
        };
    }

    public ApplyReport Apply(
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null,
        string? runId = null,
        bool restartExplorer = false,
        Action<string, int, int>? progress = null,
        Func<AppliedOneDriveRecord>? oneDriveApplyOverride = null,
        PlanReport? confirmedPlan = null)
    {
        var os = GetEffectiveOsInfo();
        var items = ResolveItems(profileId, categories, itemIds);
        if (items.Any(i => i.RequiresElevation) && !os.IsElevated)
            throw new UnauthorizedAccessException("Selected items require an elevated Administrator session (HKLM policies or provisioned Appx).");

        if (items.Count == 0 || itemIds is { Count: 0 })
            throw new ArgumentException("Apply requires a nonempty selection.");
        runId = string.IsNullOrWhiteSpace(runId) ? $"run-{DateTime.Now:yyyyMMdd-HHmmss-fff}" : runId;
        using var journal = new ApplyJournal(StateDir, runId);
        var runPath = journal.RunDir;
        var snapPath = journal.SnapshotPath;
        if (journal.Existing)
        {
            var saved = LoadSnapshot(runId).Snapshot;
            EnsureSnapshotOwner(saved, saved.Items, os);
            if (saved.SnapshotAction == "Incomplete" ||
                !saved.Items.Select(x => x.Id).SequenceEqual(items.Select(x => x.Id), StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Run is incomplete or has a different selection. Use a new run ID.");
            // A retry must be read-only even if the machine changes during this check.
            var plan = Plan(profileId, categories, itemIds);
            if (plan.WillChangeItems != 0)
                throw new InvalidOperationException("This run already has a snapshot. Use a new run ID for additional changes.");
            return new ApplyReport
            {
                Profile = profileId, RunId = runId, OS = os, Timestamp = DateTimeOffset.Now.ToString("o"),
                SnapshotPath = snapPath, SnapshotAction = "PreservedExisting",
                Items = plan.Items.Select(p => new AppliedItemRecord
                {
                    Id = p.Id, Category = p.Category, Title = p.Title, Kind = p.Kind, Scope = p.Scope,
                    Status = p.Eligible ? "AlreadyCompliant" : "SkippedIneligible",
                    Reason = p.Eligible ? null : string.Join(", ", p.EligibilityNotes)
                }).ToList()
            };
        }

        var appxBeforeAll = QueryAppxForItems(items);
        var approved = confirmedPlan?.Items.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        if (approved is not null)
        {
            foreach (var item in items)
                if (!approved.TryGetValue(item.Id, out var planRow) || planRow.Preview?.Kind != item.Kind)
                    throw new InvalidOperationException($"Missing preview for {item.Id}. Review a new plan before applying.");
            foreach (var item in items.Where(i => i.Kind == "appx" && !string.IsNullOrWhiteSpace(i.PackageName)))
            {
                if (!approved[item.Id].Eligible) continue;
                if (!appxBeforeAll.TryGetValue(item.PackageName!, out var live) ||
                    !approved.TryGetValue(item.Id, out var row) ||
                    !row.AppxRemoval.Covers(AppxRemoval.Needed(item, live)))
                    throw new InvalidOperationException($"Package state changed for {item.Id}. Review a new plan before applying.");
            }
        }
        var tasksBeforeAll = QueryScheduledTasksForItems(items);
        var (featuresBeforeAll, _) = QueryOptionalFeaturesForItems(items, os);
        var (capsBeforeAll, _) = QueryCapabilitiesForItems(items, os);
        // Validate all batch inventories before the first write, including wildcard expansion.
        foreach (var item in items)
        {
            if (!CheckEligibility(item, os, IncludeSystemTasks).Eligible || approved?[item.Id].Eligible == false)
                continue;
            var preview = approved?[item.Id].Preview;
            if (item.Kind == "scheduled-task")
            {
                foreach (var task in ScheduledTaskEngine.EvaluateOperations(item.TaskOperations ?? [], tasksBeforeAll))
                {
                    if (!task.Exists) continue;
                    if (!ScheduledTaskEngine.HasKnownState(task.CurrentState))
                        throw new InvalidOperationException($"Cannot save unknown task state for {task.FullPath}.");
                    if (!task.Compliant && preview is not null &&
                        !preview.TaskOperations!.Any(t => t.Exists && !t.Compliant && SameTarget(t.FullPath, task.FullPath)))
                        throw PlanChanged(item);
                }
            }
            if (preview is null) continue;
            if (item.Kind == "optional-feature")
                foreach (var feature in OptionalFeatureEngine.EvaluateOperations(item.FeatureOperations ?? [], featuresBeforeAll))
                    if (feature.Exists && !feature.Compliant &&
                        !preview.FeatureOperations!.Any(f => f.Exists && !f.Compliant && SameTarget(f.FeatureName, feature.FeatureName)))
                        throw PlanChanged(item);
            if (item.Kind == "windows-capability")
                foreach (var cap in WindowsCapabilityEngine.EvaluateOperations(item.CapabilityOperations ?? [], capsBeforeAll))
                    if (cap.Exists && !cap.Compliant &&
                        !preview.CapabilityOperations!.Any(c => c.Exists && !c.Compliant && SameTarget(c.FullName, cap.FullName)))
                        throw PlanChanged(item);
        }
        var itemRecords = new List<AppliedItemRecord>(items.Count);
        bool anyChanged = false;

        AppliedItemRecord? lastPending = null;
        // A pending operation may or may not have reached Windows. Rollback compares
        // live state with both sides of each operation before restoring anything.
        void Checkpoint(CatalogItem item, Action<AppliedItemRecord> fill)
        {
            var pending = new AppliedItemRecord
            {
                Id = item.Id, Title = item.Title, Category = item.Category, Kind = item.Kind,
                Scope = item.Scope, Changed = true, Status = "PendingVerification"
            };
            fill(pending);
            if (approved is not null)
                CheckConfirmedWrite(item, approved[item.Id].Preview!, pending);
            journal.Save(new ApplyReport
            {
                Profile = profileId, RunId = runId, Timestamp = DateTimeOffset.Now.ToString("o"),
                OS = os, SnapshotPath = snapPath, SnapshotAction = "Incomplete",
                AnyChanged = true, Items = [.. itemRecords, pending]
            });
            lastPending = pending;
        }

        bool KeepPendingForRollback(Exception error)
        {
            if (lastPending is null) return false;
            // Verification may fail after the write. Keep the original operation
            // in the final snapshot so live rollback checks can still use it.
            lastPending.Status = "Failed";
            lastPending.Reason = error.Message;
            itemRecords.Add(lastPending);
            anyChanged = true;
            return true;
        }

        for (int idx = 0; idx < items.Count; idx++)
        {
            var item = items[idx];
            lastPending = null;
            progress?.Invoke(item.Title, idx + 1, items.Count);

            if (approved is not null && !approved[item.Id].WillChange)
            {
                var row = approved[item.Id];
                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id, Title = item.Title, Category = item.Category, Kind = item.Kind, Scope = item.Scope,
                    Status = row.Eligible ? "SkippedByPlan" : "SkippedIneligible",
                    Reason = row.Eligible ? "No changes were approved for this item." : string.Join("; ", row.EligibilityNotes)
                });
                continue;
            }

            var (eligible, reasons) = CheckSelection(item, os, capsBeforeAll);
            if (!eligible)
            {
                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = item.Kind,
                    Scope = item.Scope,
                    Status = "SkippedIneligible",
                    Reason = string.Join("; ", reasons)
                });
                continue;
            }

            if (item.Kind == "registry")
            {
                var opRecords = new List<AppliedRegistryOpRecord>();
                var skippedMdmNotes = new List<string>();
                bool itemChanged = false;

                foreach (var op in item.Operations ?? [])
                {
                    var subKey = RegistryEngine.ResolveSubKey(op.SubKey);
                    var fullPath = $"{op.Hive}:\\{subKey}\\{op.ValueName}";
                    var before = ReadRegistry(op.Hive, subKey, op.ValueName);
                    var desiredSer = RegistryEngine.SerializeDesiredValue(op);

                    if (RegistryEngine.TryGetMdmPolicyManagerProvider(op.Hive, subKey, op.ValueName, out var mdmProvider))
                    {
                        skippedMdmNotes.Add($"{fullPath} (MDM provider {mdmProvider})");
                        opRecords.Add(new AppliedRegistryOpRecord
                        {
                            Hive = op.Hive,
                            SubKey = subKey,
                            FullPath = fullPath,
                            ValueName = op.ValueName,
                            Status = "SkippedMdmManaged",
                            Changed = false,
                            KeyExistedBefore = before.KeyExists,
                            ExistingAncestorSubKey = before.ExistingAncestorSubKey,
                            ValueExistedBefore = before.ValueExists,
                            OriginalKind = before.Kind,
                            OriginalValue = before.ValueSerialized,
                            AppliedKind = op.ValueKind,
                            AppliedValue = desiredSer
                        });
                        continue;
                    }

                    bool serviceSkip = TryGetServiceStartSkipReason(
                        op.Hive, subKey, op.ValueName, op.ValueKind, desiredSer,
                        before.KeyExists, before.ValueExists, before.Kind, before.ValueSerialized,
                        out var serviceSkipStatus, out _);
                    bool already = serviceSkip || RegistryEngine.ValuesEqual(before.ValueExists, before.Kind, before.ValueSerialized, true, op.ValueKind, desiredSer);

                    if (already)
                    {
                        opRecords.Add(new AppliedRegistryOpRecord
                        {
                            Hive = op.Hive,
                            SubKey = subKey,
                            FullPath = fullPath,
                            ValueName = op.ValueName,
                            Status = serviceSkip ? serviceSkipStatus : "AlreadyCompliant",
                            Changed = false,
                            KeyExistedBefore = before.KeyExists,
                            ExistingAncestorSubKey = before.ExistingAncestorSubKey,
                            ValueExistedBefore = before.ValueExists,
                            OriginalKind = before.Kind,
                            OriginalValue = before.ValueSerialized,
                            AppliedKind = op.ValueKind,
                            AppliedValue = desiredSer
                        });
                    }
                    else
                    {
                        bool pca = before.ValueExists && PcaService.IsTarget(item.Id, op.Hive, subKey,
                            op.ValueName, op.ValueKind, desiredSer, before.Kind, before.ValueSerialized);
                        var pending = new AppliedRegistryOpRecord
                        {
                            Hive = op.Hive, SubKey = subKey, FullPath = fullPath, ValueName = op.ValueName,
                            Changed = true, Status = "PendingVerification", KeyExistedBefore = before.KeyExists,
                            ExistingAncestorSubKey = before.ExistingAncestorSubKey, ValueExistedBefore = before.ValueExists,
                            OriginalKind = before.Kind, OriginalValue = before.ValueSerialized,
                            PcaWasRunning = pca ? PcaService.IsRunning() : null,
                            AppliedKind = op.ValueKind, AppliedValue = desiredSer
                        };
                        opRecords.Add(pending);
                        Checkpoint(item, r => r.Operations = opRecords);
                        if (pca)
                            PcaService.Configure("4");
                        else
                            WriteRegistry(op.Hive, subKey, op.ValueName, op.ValueKind, desiredSer);

                        bool? pcaServiceStopped = pca ? pending.PcaWasRunning == true && PcaService.TryStopIfRunning() : null;
                        var after = ReadRegistry(op.Hive, subKey, op.ValueName);
                        if (!RegistryEngine.ValuesEqual(after.ValueExists, after.Kind, after.ValueSerialized, true, op.ValueKind, desiredSer))
                            throw new InvalidOperationException($"Verification failed after writing {fullPath}");

                        itemChanged = true;
                        anyChanged = true;
                        pending.Status = "Applied";
                        pending.AppliedKind = after.Kind;
                        pending.AppliedValue = after.ValueSerialized;
                        pending.PcaServiceStopped = pcaServiceStopped;
                    }
                }

                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "registry",
                    Scope = item.Scope,
                    Status = itemChanged
                        ? "Applied"
                        : skippedMdmNotes.Count > 0 && skippedMdmNotes.Count == opRecords.Count
                            ? "SkippedMdmManaged"
                            : "AlreadyCompliant",
                    Changed = itemChanged,
                    Reason = skippedMdmNotes.Count > 0
                        ? $"Skipped MDM-managed PolicyManager values: {string.Join(", ", skippedMdmNotes)}"
                        : null,
                    Operations = opRecords
                });
            }
            else if (item.Kind == "scheduled-task")
            {
                var evaluated = ScheduledTaskEngine.EvaluateOperations(item.TaskOperations ?? [], tasksBeforeAll);
                var toChange = new List<(string TaskPath, string TaskName, bool Enable)>();
                var taskRecords = new List<AppliedTaskOpRecord>(evaluated.Count);
                bool itemChanged = false;

                foreach (var t in evaluated)
                {
                    if (!t.Exists || t.Compliant)
                    {
                        taskRecords.Add(new AppliedTaskOpRecord
                        {
                            TaskPath = t.TaskPath,
                            TaskName = t.TaskName,
                            FullPath = t.FullPath,
                            Status = t.Exists ? "AlreadyCompliant" : "NotPresent",
                            Changed = false,
                            ExistedBefore = t.Exists,
                            OriginalState = t.CurrentState,
                            AppliedState = t.DesiredState
                        });
                    }
                    else
                    {
                        bool enable = !t.DesiredState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
                        toChange.Add((t.TaskPath, t.TaskName, enable));
                        itemChanged = true;
                        anyChanged = true;
                        taskRecords.Add(new AppliedTaskOpRecord
                        {
                            TaskPath = t.TaskPath,
                            TaskName = t.TaskName,
                            FullPath = t.FullPath,
                            Status = "PendingVerification",
                            Changed = true,
                            ExistedBefore = true,
                            OriginalState = t.CurrentState,
                            AppliedState = t.DesiredState
                        });
                    }
                }

                string? taskError = null;
                if (toChange.Count > 0)
                {
                    Checkpoint(item, r => r.TaskOperations = taskRecords);
                    try
                    {
                        if (item.Scope == "LocalSystem" && !os.IsLocalSystem)
                            ProtectedTaskBatch.Apply(item.Id, toChange);
                        else
                            SetTasks(toChange);
                        foreach (var op in taskRecords.Where(o => o.Changed))
                            op.Status = "Applied";
                    }
                    // A partial batch needs live comparison during rollback.
                    catch (Exception e) { taskError = e.Message; }
                }

                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "scheduled-task",
                    Scope = item.Scope,
                    Status = taskError != null ? "Failed" : itemChanged ? "Applied" : "AlreadyCompliant",
                    Reason = taskError,
                    Changed = itemChanged,
                    TaskOperations = taskRecords
                });
            }
            else if (item.Kind == "optional-feature")
            {
                var evaluated = OptionalFeatureEngine.EvaluateOperations(item.FeatureOperations ?? [], featuresBeforeAll);
                var toChange = new List<(string FeatureName, bool Enable)>();
                var featRecords = new List<AppliedFeatureOpRecord>(evaluated.Count);
                bool itemChanged = false;

                foreach (var f in evaluated)
                {
                    if (!f.Exists || f.Compliant)
                    {
                        featRecords.Add(new AppliedFeatureOpRecord
                        {
                            FeatureName = f.FeatureName,
                            Status = f.Exists ? "AlreadyCompliant" : "NotPresent",
                            Changed = false,
                            ExistedBefore = f.Exists,
                            OriginalState = f.CurrentState,
                            AppliedState = f.DesiredState
                        });
                    }
                    else
                    {
                        bool enable = !OptionalFeatureEngine.IsDisabledState(f.DesiredState);
                        toChange.Add((f.FeatureName, enable));
                        itemChanged = true;
                        anyChanged = true;
                        featRecords.Add(new AppliedFeatureOpRecord
                        {
                            FeatureName = f.FeatureName,
                            Status = "Applied",
                            Changed = true,
                            ExistedBefore = true,
                            OriginalState = f.CurrentState,
                            AppliedState = f.DesiredState
                        });
                    }
                }

                if (toChange.Count > 0)
                {
                    Checkpoint(item, r => r.FeatureOperations = featRecords);
                    SetFeatures(toChange);
                }

                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "optional-feature",
                    Scope = item.Scope,
                    Status = itemChanged ? "Applied" : "AlreadyCompliant",
                    Changed = itemChanged,
                    FeatureOperations = featRecords
                });
            }
            else if (item.Kind == "windows-capability")
            {
                var evaluated = WindowsCapabilityEngine.EvaluateOperations(item.CapabilityOperations ?? [], capsBeforeAll);
                var toRemove = new List<string>();
                var capRecords = new List<AppliedCapabilityOpRecord>(evaluated.Count);
                bool itemChanged = false;

                foreach (var c in evaluated)
                {
                    if (!c.Exists || c.Compliant)
                    {
                        capRecords.Add(new AppliedCapabilityOpRecord
                        {
                            CapabilityPattern = c.CapabilityPattern,
                            FullName = c.FullName,
                            Status = c.Exists ? "AlreadyCompliant" : "NotPresent",
                            Changed = false,
                            ExistedBefore = c.Exists,
                            OriginalState = c.CurrentState,
                            AppliedState = c.DesiredState
                        });
                    }
                    else
                    {
                        toRemove.Add(c.FullName);
                        itemChanged = true;
                        anyChanged = true;
                        capRecords.Add(new AppliedCapabilityOpRecord
                        {
                            CapabilityPattern = c.CapabilityPattern,
                            FullName = c.FullName,
                            Status = "Applied",
                            Changed = true,
                            ExistedBefore = true,
                            OriginalState = c.CurrentState,
                            AppliedState = c.DesiredState
                        });
                    }
                }

                if (toRemove.Count > 0)
                {
                    Checkpoint(item, r => r.CapabilityOperations = capRecords);
                    RemoveCapabilities(toRemove);
                }

                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "windows-capability",
                    Scope = item.Scope,
                    Status = itemChanged ? "Applied" : "AlreadyCompliant",
                    Changed = itemChanged,
                    CapabilityOperations = capRecords
                });
            }
            else if (item.Kind == "appx" && !string.IsNullOrWhiteSpace(item.PackageName))
            {
                var before = appxBeforeAll[item.PackageName];

                bool needUser = item.RemoveCurrentUser && before.CurrentUserInstalled;
                bool needProv = item.RemoveProvisioned && before.ProvisionedInstalled;

                if (needUser || needProv)
                {
                    Checkpoint(item, r =>
                    {
                        r.PackageName = item.PackageName;
                        r.StoreId = item.StoreId;
                        r.WinGetId = item.WinGetId;
                        r.Before = before;
                        r.CurrentUserRemoved = needUser;
                        r.ProvisionedRemoved = needProv;
                    });
                    RemovePackage(item.PackageName, needUser, needProv);
                }

                bool itemChanged = needUser || needProv;
                if (itemChanged) anyChanged = true;

                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "appx",
                    Scope = item.Scope,
                    PackageName = item.PackageName,
                    StoreId = item.StoreId,
                    WinGetId = item.WinGetId,
                    Status = itemChanged ? "Applied" : "AlreadyCompliant",
                    Changed = itemChanged,
                    CurrentUserRemoved = needUser,
                    ProvisionedRemoved = needProv,
                    Before = before,
                    After = before
                });
            }
            else if (item.Kind == "start-pins")
            {
                var spRec = StartMenuPinsEngine.Apply(runPath, os.IsElevated,
                    beforeChange: sp => Checkpoint(item, r => r.StartPinsRecord = sp));
                if (spRec.Changed) anyChanged = true;
                itemRecords.Add(new AppliedItemRecord
                {
                    Id = item.Id,
                    Title = item.Title,
                    Category = item.Category,
                    Kind = "start-pins",
                    Scope = item.Scope,
                    Status = spRec.Status,
                    Changed = spRec.Changed,
                    StartPinsRecord = spRec
                });
            }
            else if (item.Kind == "onedrive-uninstall")
            {
                try
                {
                    var odRec = oneDriveApplyOverride is not null
                        ? oneDriveApplyOverride()
                        : OneDriveEngine.Apply(beforeChange: od => Checkpoint(item, r => r.OneDriveRecord = od),
                            confirmedPreview: approved?[item.Id].Preview?.OneDriveState);
                    if (odRec.Changed) anyChanged = true;
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = "onedrive-uninstall",
                        Scope = item.Scope,
                        Status = odRec.Status,
                        Changed = odRec.Changed,
                        Reason = odRec.Reason,
                        WinGetId = item.WinGetId ?? OneDriveEngine.DefaultWinGetId,
                        OneDriveRecord = odRec
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or TimeoutException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    if (KeepPendingForRollback(ex)) continue;
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = "onedrive-uninstall",
                        Scope = item.Scope,
                        Status = "Failed",
                        Changed = false,
                        Reason = ex.Message,
                        WinGetId = item.WinGetId ?? OneDriveEngine.DefaultWinGetId,
                        OneDriveRecord = new AppliedOneDriveRecord
                        {
                            Changed = false,
                            Status = "Failed",
                            Reason = ex.Message,
                            WinGetId = item.WinGetId ?? OneDriveEngine.DefaultWinGetId,
                            ReinstallCommand = OneDriveEngine.DefaultReinstallCommand
                        }
                    });
                }
            }
            else if (item.Kind == "system-folder")
            {
                try
                {
                    var folderRec = SystemFolderApplyOverride is not null
                        ? SystemFolderApplyOverride()
                        : SystemFolderPathOverride is null
                            ? SystemFolderEngine.Apply(item.Id, beforeChange: SaveFolder)
                            : SystemFolderEngine.ApplyPath(SystemFolderPathOverride, beforeChange: SaveFolder);
                    void SaveFolder(AppliedSystemFolderRecord f) => Checkpoint(item, r => r.SystemFolderRecord = f);
                    if (folderRec.Changed) anyChanged = true;
                    var itemStatus = folderRec.Status switch
                    {
                        "Applied" => "Applied",
                        "AlreadyHidden" => "AlreadyCompliant",
                        "Failed" => "Failed",
                        _ => "NoOp"
                    };
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = "system-folder",
                        Scope = item.Scope,
                        Status = itemStatus,
                        Changed = folderRec.Changed,
                        Reason = folderRec.Reason,
                        SystemFolderRecord = folderRec
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    if (KeepPendingForRollback(ex)) continue;
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = "system-folder",
                        Scope = item.Scope,
                        Status = "Failed",
                        Changed = false,
                        Reason = ex.Message,
                        SystemFolderRecord = new AppliedSystemFolderRecord
                        {
                            Changed = false,
                            Status = "Failed",
                            Reason = ex.Message
                        }
                    });
                }
            }
            else if (item.Kind == AccessibilityShortcutsEngine.ItemKind)
            {
                try
                {
                    var accRec = AccessibilityShortcutsApplyOverride is not null
                        ? AccessibilityShortcutsApplyOverride()
                        : AccessibilityShortcutsDirOverride is null
                            ? AccessibilityShortcutsEngine.Apply(beforeChange: SaveShortcuts)
                            : AccessibilityShortcutsEngine.ApplyDirectory(AccessibilityShortcutsDirOverride, beforeChange: SaveShortcuts);
                    void SaveShortcuts(AppliedAccessibilityShortcutsRecord a) =>
                        Checkpoint(item, r => r.AccessibilityShortcutsRecord = a);
                    if (accRec.Changed) anyChanged = true;
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = AccessibilityShortcutsEngine.ItemKind,
                        Scope = item.Scope,
                        Status = accRec.Status,
                        Changed = accRec.Changed,
                        Reason = accRec.Reason,
                        AccessibilityShortcutsRecord = accRec
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    if (KeepPendingForRollback(ex)) continue;
                    itemRecords.Add(new AppliedItemRecord
                    {
                        Id = item.Id,
                        Title = item.Title,
                        Category = item.Category,
                        Kind = AccessibilityShortcutsEngine.ItemKind,
                        Scope = item.Scope,
                        Status = "Failed",
                        Changed = false,
                        Reason = ex.Message,
                        AccessibilityShortcutsRecord = new AppliedAccessibilityShortcutsRecord
                        {
                            Changed = false,
                            Status = "Failed",
                            Reason = ex.Message
                        }
                    });
                }
            }
        }

        // Batch-verify all touched Appx items in ONE PowerShell/DISM call instead of N separate calls
        var appxRecords = itemRecords
            .Where(r => r.Kind == "appx" && !string.IsNullOrWhiteSpace(r.PackageName) && r.Status is not ("SkippedIneligible" or "SkippedByPlan"))
            .ToList();
        if (appxRecords.Count > 0)
        {
            var knownPfns = appxRecords.ToDictionary(
                r => r.PackageName!,
                r => r.Before?.CurrentUserFamilyName,
                StringComparer.OrdinalIgnoreCase);
            var afterMap = QueryPackages(appxRecords.Select(r => r.PackageName!), knownPfns);
            var itemSpecMap = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

            // Handle online Store background-update race (e.g. MSTeams stub finishing an update mid-batch):
            // retry removal once for any package that reappeared before failing.
            var raced = new List<AppliedItemRecord>();
            foreach (var rec in appxRecords)
            {
                var spec = itemSpecMap[rec.Id];
                var after = afterMap[rec.PackageName!];
                var (userLeft, provLeft) = AppxRemoval.Retry(rec, after);
                if (!new AppxRemoval(rec.CurrentUserRemoved, rec.ProvisionedRemoved).Covers(AppxRemoval.Needed(spec, after)))
                {
                    rec.Status = "Failed";
                    rec.After = after;
                    rec.Reason = "A new package installation appeared outside the original removal scope. Review a new plan.";
                    continue;
                }
                if (userLeft || provLeft)
                {
                    rec.Status = "PendingVerification";
                    journal.Save(new ApplyReport
                    {
                        Profile = profileId, RunId = runId, Timestamp = DateTimeOffset.Now.ToString("o"),
                        OS = os, SnapshotPath = snapPath, SnapshotAction = "Incomplete",
                        AnyChanged = true, Items = itemRecords
                    });
                    RemovePackage(rec.PackageName!, userLeft, provLeft);
                    raced.Add(rec);
                }
                else
                {
                    rec.After = after;
                }
            }

            if (raced.Count > 0)
            {
                var recheckMap = QueryPackages(raced.Select(r => r.PackageName!), knownPfns);
                foreach (var rec in raced)
                {
                    var spec = itemSpecMap[rec.Id];
                    var after = recheckMap[rec.PackageName!];
                    rec.After = after;
                    if (spec.RemoveCurrentUser && after.CurrentUserInstalled)
                        throw new InvalidOperationException($"Failed to remove current-user Appx package {rec.PackageName}.");
                    if (spec.RemoveProvisioned && after.ProvisionedInstalled)
                        throw new InvalidOperationException($"Failed to remove provisioned Appx package {rec.PackageName}.");
                    rec.Status = "Applied";
                }
            }
        }

        int failedCount = itemRecords.Count(r => r.Status == "Failed");
        var report = new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            Profile = profileId,
            RunId = runId,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = os,
            AnyChanged = anyChanged,
            HasFailures = failedCount > 0,
            FailedCount = failedCount,
            SnapshotPath = snapPath,
            SnapshotAction = "Created",
            Items = itemRecords
        };

        journal.Save(report);

        if (restartExplorer && anyChanged)
            RestartExplorerProcess();

        return report;
    }

    public RollbackReport Rollback(
        string? runId = null,
        bool force = false,
        bool dryRun = false,
        bool restartExplorer = false,
        IReadOnlyCollection<string>? itemIds = null,
        IReadOnlyCollection<string>? categories = null,
        Func<AppliedItemRecord, RollbackItemResult>? oneDriveRollbackOverride = null,
        Func<string, string, string, string?>? mdmProviderLookupOverride = null,
        Func<IEnumerable<string>, IReadOnlyDictionary<string, string?>?, Dictionary<string, AppxItemState>>? appxQueryOverride = null)
    {
        static string AggregateOpItemStatus(
            bool hasFailure,
            bool hasConflict,
            bool hasRestored,
            bool hasForced,
            bool hasAlreadyRestored,
            bool isDryRun)
        {
            if (hasFailure) return "Failed";
            if (hasConflict) return "Conflict";
            if (hasRestored)
                return isDryRun
                    ? (hasForced ? "WillRestoreForced" : "WillRestore")
                    : (hasForced ? "RestoredForced" : "Restored");
            if (hasAlreadyRestored) return "AlreadyRestored";
            return "SkippedUnchanged";
        }

        var os = GetEffectiveOsInfo();
        var (resolvedRunId, snap) = LoadSnapshot(runId);
        using var rollbackGuard = dryRun ? null : new ApplyJournal(StateDir, resolvedRunId);
        if (!dryRun && snap.SnapshotAction == "Incomplete")
            snap = LoadSnapshot(resolvedRunId).Snapshot;
        if (itemIds is { Count: 0 } || categories is { Count: 0 })
            throw new ArgumentException("Rollback filters cannot be empty.");

        IEnumerable<AppliedItemRecord> selected = snap.Items;
        if (itemIds is { Count: > 0 })
        {
            var idSet = new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
            selected = selected.Where(i => idSet.Contains(i.Id));
        }
        if (categories is { Count: > 0 })
        {
            var catSet = new HashSet<string>(categories, StringComparer.OrdinalIgnoreCase);
            selected = selected.Where(i => catSet.Contains(i.Category));
        }
        var snapItems = selected.ToList();
        if (snapItems.Count == 0 && (itemIds is { Count: > 0 } || categories is { Count: > 0 }))
            throw new InvalidOperationException("The rollback filters matched no items in this snapshot.");
        EnsureSnapshotOwner(snap, snapItems, os);
        SnapshotValidation.Validate(snapItems, Catalog.Items, Path.Combine(StateDir, resolvedRunId));
        if (!dryRun && !os.IsLocalSystem && !IncludeSystemTasks &&
            snapItems.Any(r => r.Kind == "scheduled-task" && r.Scope == "LocalSystem" && r.Changed))
            throw new InvalidOperationException("This snapshot includes protected tasks. Run rollback as LocalSystem or use --include-system as Administrator.");

        if (!dryRun && snapItems.Any(r =>
                (r.Kind == "registry" && (r.Operations?.Any(o => o.Changed && o.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase)) ?? false)) ||
                (r.Kind == "scheduled-task" && (r.TaskOperations?.Any(t => t.Changed) ?? false)) ||
                (r.Kind == "optional-feature" && (r.FeatureOperations?.Any(f => f.Changed) ?? false)) ||
                (r.Kind == "start-pins" && r.Changed) ||
                (r.Kind == "system-folder" && r.Changed)) && !os.IsElevated)
            throw new UnauthorizedAccessException("Rollback of HKLM entries, Scheduled Tasks, Start Menu pins, Windows Optional Features, or system folder attributes requires an elevated Administrator session.");

        // Batch-query live Appx, ScheduledTask & OptionalFeature states once
        var appxItems = snapItems.Where(r => r.Kind == "appx" && r.Changed && !string.IsNullOrWhiteSpace(r.PackageName)).ToList();
        var knownPfns = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in appxItems)
        {
            var pfn = a.Before?.CurrentUserFamilyName;
            if (!knownPfns.TryGetValue(a.PackageName!, out var existing) || string.IsNullOrWhiteSpace(existing))
                knownPfns[a.PackageName!] = pfn;
        }
        Dictionary<string, AppxItemState> liveAppx;
        if (appxItems.Count == 0)
        {
            liveAppx = new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase);
        }
        else if (appxQueryOverride is not null)
        {
            var rawAppx = appxQueryOverride(appxItems.Select(r => r.PackageName!), knownPfns);
            liveAppx = new Dictionary<string, AppxItemState>(rawAppx, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            liveAppx = AppxEngine.QueryBatch(appxItems.Select(r => r.PackageName!), knownPfns);
        }

        foreach (var item in snapItems.Where(r => r.Kind == "appx" && r.Changed))
        {
            if (item.PackageName is null || !liveAppx.TryGetValue(item.PackageName, out var state))
                throw new InvalidOperationException($"Missing Appx inventory for {item.Id}.");
            if (item.ProvisionedRemoved && state.ProvisioningUnknown)
                throw new UnauthorizedAccessException("Run rollback as administrator to verify Appx provisioning.");
        }

        bool hasTaskItems = snapItems.Any(r => r.Kind == "scheduled-task" && (r.TaskOperations?.Any(t => t.Changed) ?? false));
        var liveTasks = hasTaskItems ? QueryTasks() : [];
        var liveTaskLookup = liveTasks.ToDictionary(
            t => ScheduledTaskEngine.NormalizeTaskPath(t.TaskPath) + t.TaskName,
            t => t,
            StringComparer.OrdinalIgnoreCase);

        bool hasFeatureItems = snapItems.Any(r => r.Kind == "optional-feature" && (r.FeatureOperations?.Any(f => f.Changed) ?? false));
        bool hasCapItems = snapItems.Any(r => r.Kind == "windows-capability" && (r.CapabilityOperations?.Any(c => c.Changed) ?? false));
        if (!os.IsElevated && (hasFeatureItems || hasCapItems))
            throw new UnauthorizedAccessException("Run as administrator to inspect Windows features and capabilities before rollback.");
        var liveFeatures = (hasFeatureItems && os.IsElevated) ? QueryFeatures() : [];
        var liveFeatureLookup = liveFeatures.ToDictionary(
            f => f.FeatureName,
            f => f,
            StringComparer.OrdinalIgnoreCase);

        var liveCaps = (hasCapItems && os.IsElevated) ? QueryCapabilities() : [];
        var liveCapLookup = liveCaps.ToDictionary(
            c => c.Name,
            c => c,
            StringComparer.OrdinalIgnoreCase);

        var (sharedChangedRegistryTargets, syntheticSharedTargetsByItem) = FindSharedChangedRegistryTargets(snap, Catalog.Items);
        var selectedIdSet = snapItems.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        int conflictCount = 0;
        var reversedResults = new List<RollbackItemResult>(snapItems.Count);

        // Reverse order so shared parent keys created earlier are cleanly pruned once all child keys are removed.
        for (int i = snapItems.Count - 1; i >= 0; i--)
        {
            var rec = snapItems[i];
            if (rec.Kind == "registry")
            {
                var ops = rec.Operations ?? [];
                var opResultsRev = new List<RollbackOpResult>(ops.Count);
                bool itemHasFailure = false;
                bool itemHasConflict = false;
                bool itemRestored = false;
                bool itemForced = false;
                bool itemAlreadyRestored = false;
                var itemNotesRev = new List<string>();

                // A row covered by another plan item has no operations of its own.
                // Include a read-only entry so both owners use the same conflict logic.
                if (ops.Count == 0 && syntheticSharedTargetsByItem.TryGetValue(rec.Id, out var coveredKeys))
                    ops = coveredKeys.Where(sharedChangedRegistryTargets.ContainsKey)
                        .Select(key => sharedChangedRegistryTargets[key])
                        .Select(t => new AppliedRegistryOpRecord
                        {
                            Hive = t.Hive, SubKey = t.SubKey, ValueName = t.ValueName, FullPath = t.DisplayPath
                        }).ToList();

                for (int j = ops.Count - 1; j >= 0; j--)
                {
                    var op = ops[j];
                    var targetKey = NormalizeRegistryTargetKey(op.Hive, op.SubKey, op.ValueName);
                    if (sharedChangedRegistryTargets.TryGetValue(targetKey, out var sharedTarget)
                        && sharedTarget.OwnerIds.Contains(rec.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        var missingOwners = sharedTarget.OwnerIds.Where(id => !selectedIdSet.Contains(id)).ToList();
                        if (missingOwners.Count > 0)
                        {
                            RegistryValueSnapshot? liveSnapshot = null;
                            try { liveSnapshot = ReadRegistry(op.Hive, op.SubKey, op.ValueName); }
                            catch (Exception ex) when (ex is InvalidOperationException or IOException or Win32Exception or UnauthorizedAccessException or SecurityException) { }

                            var original = sharedTarget.Original;
                            if (liveSnapshot is not null && RegistryEngine.ValuesEqual(
                                liveSnapshot.ValueExists, liveSnapshot.Kind, liveSnapshot.ValueSerialized,
                                original.ValueExistedBefore, original.OriginalKind, original.OriginalValue))
                            {
                                itemAlreadyRestored = true;
                                opResultsRev.Add(new RollbackOpResult { FullPath = op.FullPath, Status = "AlreadyRestored" });
                                continue;
                            }
                            var msg = BuildSharedTargetConflictMessage(resolvedRunId, rec.Id, op.FullPath, op.Changed, sharedTarget, missingOwners);
                            itemHasConflict = true;
                            conflictCount++;
                            itemNotesRev.Add(msg);
                            opResultsRev.Add(new RollbackOpResult
                            {
                                FullPath = op.FullPath,
                                Status = "Conflict",
                                ForceBlocked = true,
                                ActualExists = liveSnapshot?.ValueExists ?? false,
                                ActualKind = liveSnapshot?.Kind,
                                ActualValue = liveSnapshot?.ValueSerialized,
                                Message = msg
                            });
                            continue;
                        }
                    }

                    if (!op.Changed)
                    {
                        opResultsRev.Add(new RollbackOpResult { FullPath = op.FullPath, Status = "SkippedUnchanged" });
                        continue;
                    }

                    RegistryValueSnapshot live;
                    string? mdmProvider;
                    try
                    {
                        live = ReadRegistry(op.Hive, op.SubKey, op.ValueName);
                        if (mdmProviderLookupOverride is not null)
                            mdmProvider = mdmProviderLookupOverride(op.Hive, op.SubKey, op.ValueName);
                        else if (!RegistryEngine.TryGetMdmPolicyManagerProvider(op.Hive, op.SubKey, op.ValueName, out mdmProvider))
                            mdmProvider = null;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException
                                                  or IOException
                                                  or Win32Exception
                                                  or UnauthorizedAccessException
                                                  or SecurityException)
                    {
                        itemHasFailure = true;
                        itemNotesRev.Add($"{op.FullPath}: {ex.Message}");
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = "Failed",
                            ExpectedKind = op.AppliedKind,
                            ExpectedValue = op.AppliedValue,
                            Message = ex.Message
                        });
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(mdmProvider))
                    {
                        var providerName = mdmProvider!.Trim();
                        var msg = $"Policy ownership changed after Apply: {op.FullPath} is now managed by MDM provider '{providerName}'; preserving managed entry and refusing to modify even with --force.";
                        itemHasConflict = true;
                        conflictCount++;
                        itemNotesRev.Add(msg);
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = "Conflict",
                            ForceBlocked = true,
                            ExpectedKind = op.AppliedKind,
                            ExpectedValue = op.AppliedValue,
                            ActualExists = live.ValueExists,
                            ActualKind = live.Kind,
                            ActualValue = live.ValueSerialized,
                            Message = msg
                        });
                        continue;
                    }

                    bool matchesApplied = RegistryEngine.ValuesEqual(live.ValueExists, live.Kind, live.ValueSerialized, true, op.AppliedKind, op.AppliedValue);
                    bool matchesOriginal = RegistryEngine.ValuesEqual(live.ValueExists, live.Kind, live.ValueSerialized, op.ValueExistedBefore, op.OriginalKind, op.OriginalValue);
                    bool pca = (op.PcaWasRunning.HasValue || op.PcaServiceStopped.HasValue) && op.ValueExistedBefore &&
                        PcaService.IsTarget(rec.Id, op.Hive, op.SubKey, op.ValueName, op.AppliedKind,
                            op.AppliedValue, op.OriginalKind, op.OriginalValue);
                    bool restoreRunning = pca && (op.PcaWasRunning ?? op.PcaServiceStopped) == true;

                    if (matchesOriginal && !matchesApplied)
                    {
                        if (restoreRunning)
                        {
                            try
                            {
                                if (PcaService.RestoreRunning(dryRun))
                                {
                                    itemRestored = true;
                                    opResultsRev.Add(new RollbackOpResult { FullPath = op.FullPath,
                                        Status = dryRun ? "WillRestore" : "Restored", Message = "Restore PcaSvc running state." });
                                    continue;
                                }
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException or TimeoutException)
                            {
                                itemHasFailure = true;
                                itemNotesRev.Add($"{op.FullPath}: {ex.Message}");
                                opResultsRev.Add(new RollbackOpResult { FullPath = op.FullPath, Status = "Failed", Message = ex.Message });
                                continue;
                            }
                        }
                        var deleted = new List<string>();
                        if (!dryRun && !op.KeyExistedBefore && live.KeyExists)
                        {
                            try
                            {
                                deleted = RegistryEngine.RemoveValueAndPruneEmptyKeys(op.Hive, op.SubKey, op.ValueName, true, op.ExistingAncestorSubKey);
                            }
                            catch (Exception ex) when (ex is InvalidOperationException
                                                          or IOException
                                                          or Win32Exception
                                                          or UnauthorizedAccessException
                                                          or SecurityException)
                            {
                                itemHasFailure = true;
                                itemNotesRev.Add($"{op.FullPath}: {ex.Message}");
                                opResultsRev.Add(new RollbackOpResult
                                {
                                    FullPath = op.FullPath,
                                    Status = "Failed",
                                    ExpectedKind = op.AppliedKind,
                                    ExpectedValue = op.AppliedValue,
                                    ActualExists = live.ValueExists,
                                    ActualKind = live.Kind,
                                    ActualValue = live.ValueSerialized,
                                    Message = ex.Message
                                });
                                continue;
                            }
                        }

                        itemAlreadyRestored = true;
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = "AlreadyRestored",
                            DeletedEmptyKey = deleted.Count > 0,
                            DeletedKeys = deleted
                        });
                        continue;
                    }

                    if (!matchesApplied && !force)
                    {
                        itemHasConflict = true;
                        conflictCount++;
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = "Conflict",
                            ExpectedKind = op.AppliedKind,
                            ExpectedValue = op.AppliedValue,
                            ActualExists = live.ValueExists,
                            ActualKind = live.Kind,
                            ActualValue = live.ValueSerialized,
                            Message = "Value was modified externally after Apply; refusing to overwrite without -Force."
                        });
                        continue;
                    }

                    bool overridden = !matchesApplied && force;
                    if (dryRun)
                    {
                        itemRestored = true;
                        if (overridden) itemForced = true;
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = overridden ? "WillRestoreForced" : "WillRestore",
                            ConflictOverridden = overridden,
                            RestoredExisted = op.ValueExistedBefore,
                            RestoredKind = op.OriginalKind,
                            RestoredValue = op.OriginalValue
                        });
                        continue;
                    }

                    try
                    {
                        var deletedKeys = new List<string>();
                        if (pca)
                            PcaService.Configure(op.OriginalValue!);
                        else if (op.ValueExistedBefore)
                            WriteRegistry(op.Hive, op.SubKey, op.ValueName, op.OriginalKind, op.OriginalValue);
                        else
                            deletedKeys = RegistryEngine.RemoveValueAndPruneEmptyKeys(op.Hive, op.SubKey, op.ValueName, !op.KeyExistedBefore, op.ExistingAncestorSubKey);

                        var after = ReadRegistry(op.Hive, op.SubKey, op.ValueName);
                        if (!RegistryEngine.ValuesEqual(after.ValueExists, after.Kind, after.ValueSerialized, op.ValueExistedBefore, op.OriginalKind, op.OriginalValue))
                            throw new InvalidOperationException($"Rollback verification failed for {op.FullPath}");

                        if (restoreRunning) PcaService.RestoreRunning(false);

                        itemRestored = true;
                        if (overridden) itemForced = true;
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = overridden ? "RestoredForced" : "Restored",
                            ConflictOverridden = overridden,
                            RestoredExisted = op.ValueExistedBefore,
                            RestoredKind = op.OriginalKind,
                            RestoredValue = op.OriginalValue,
                            DeletedEmptyKey = deletedKeys.Count > 0,
                            DeletedKeys = deletedKeys
                        });
                    }
                    catch (Exception ex) when (ex is InvalidOperationException
                                                  or IOException
                                                  or Win32Exception
                                                  or UnauthorizedAccessException
                                                  or SecurityException)
                    {
                        itemHasFailure = true;
                        itemNotesRev.Add($"{op.FullPath}: {ex.Message}");
                        opResultsRev.Add(new RollbackOpResult
                        {
                            FullPath = op.FullPath,
                            Status = "Failed",
                            ConflictOverridden = overridden,
                            ExpectedKind = op.AppliedKind,
                            ExpectedValue = op.AppliedValue,
                            ActualExists = live.ValueExists,
                            ActualKind = live.Kind,
                            ActualValue = live.ValueSerialized,
                            Message = ex.Message
                        });
                    }
                }

                opResultsRev.Reverse();
                itemNotesRev.Reverse();
                string itemStatus = AggregateOpItemStatus(
                    itemHasFailure, itemHasConflict, itemRestored, itemForced, itemAlreadyRestored, dryRun);

                reversedResults.Add(new RollbackItemResult
                {
                    Id = rec.Id,
                    Title = rec.Title,
                    Category = rec.Category,
                    Kind = "registry",
                    Status = itemStatus,
                    Operations = opResultsRev,
                    Note = itemNotesRev.Count > 0 ? string.Join(" ", itemNotesRev) : null
                });
            }
            else if (rec.Kind == "scheduled-task")
            {
                var taskOps = rec.TaskOperations ?? [];
                var opResults = new List<RollbackOpResult>(taskOps.Count);
                var batchRestore = new List<(string TaskPath, string TaskName, bool Enable)>();
                bool itemHasFailure = false;
                bool itemHasConflict = false;
                bool itemRestored = false;
                bool itemForced = false;
                bool itemAlreadyRestored = false;
                string? itemNote = null;

                foreach (var t in taskOps)
                {
                    if (!t.Changed)
                    {
                        opResults.Add(new RollbackOpResult { FullPath = t.FullPath, Status = "SkippedUnchanged" });
                        continue;
                    }

                    if (!ScheduledTaskEngine.HasKnownState(t.OriginalState))
                    {
                        itemHasFailure = true;
                        opResults.Add(new RollbackOpResult { FullPath = t.FullPath, Status = "Failed",
                            Message = "The original task state is unknown. Cannot safely restore it." });
                        continue;
                    }
                    bool existsNow = liveTaskLookup.TryGetValue(t.FullPath, out var liveTask);
                    string actualState = existsNow ? liveTask!.State : "Missing";
                    bool matchesApplied = existsNow && ScheduledTaskEngine.StatesEquivalent(actualState, t.AppliedState);
                    bool matchesOriginal = existsNow && ScheduledTaskEngine.StatesEquivalent(actualState, t.OriginalState);

                    if (matchesOriginal && !matchesApplied)
                    {
                        itemAlreadyRestored = true;
                        opResults.Add(new RollbackOpResult { FullPath = t.FullPath, Status = "AlreadyRestored" });
                        continue;
                    }

                    if (!existsNow || !ScheduledTaskEngine.HasKnownState(actualState))
                    {
                        itemHasConflict = true;
                        conflictCount++;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = t.FullPath,
                            Status = "Conflict",
                            ForceBlocked = true, ActualExists = existsNow,
                            Message = existsNow ? "The current task state is unknown." :
                                "Scheduled task no longer exists. The snapshot cannot recreate it."
                        });
                        continue;
                    }

                    if (!matchesApplied && !force)
                    {
                        itemHasConflict = true;
                        conflictCount++;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = t.FullPath,
                            Status = "Conflict",
                            ExpectedKind = "TaskState",
                            ExpectedValue = t.AppliedState,
                            ActualExists = true,
                            ActualKind = "TaskState",
                            ActualValue = actualState,
                            Message = "Scheduled task state was modified externally after Apply; refusing to overwrite without --force."
                        });
                        continue;
                    }

                    bool overridden = !matchesApplied && force;
                    if (dryRun)
                    {
                        itemRestored = true;
                        if (overridden) itemForced = true;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = t.FullPath,
                            Status = overridden ? "WillRestoreForced" : "WillRestore",
                            ConflictOverridden = overridden,
                            RestoredExisted = true,
                            RestoredKind = "TaskState",
                            RestoredValue = t.OriginalState
                        });
                        continue;
                    }

                    bool restoreEnable = !t.OriginalState.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
                    batchRestore.Add((t.TaskPath, t.TaskName, restoreEnable));
                    itemRestored = true;
                    if (overridden) itemForced = true;
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = t.FullPath,
                        Status = overridden ? "RestoredForced" : "Restored",
                        ConflictOverridden = overridden,
                        RestoredExisted = true,
                        RestoredKind = "TaskState",
                        RestoredValue = t.OriginalState
                    });
                }

                if (!dryRun && batchRestore.Count > 0)
                {
                    try
                    {
                        if (rec.Scope == "LocalSystem" && !os.IsLocalSystem)
                            ProtectedTaskBatch.Apply(rec.Id, batchRestore);
                        else
                            SetTasks(batchRestore);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException
                                                  or TimeoutException
                                                  or IOException
                                                  or Win32Exception
                                                  or UnauthorizedAccessException
                                                  or SecurityException)
                    {
                        itemHasFailure = true;
                        itemNote = ex.Message;
                        foreach (var opRes in opResults)
                        {
                            if (opRes.Status is "Restored" or "RestoredForced")
                            {
                                opRes.Status = "Failed";
                                opRes.Message = ex.Message;
                            }
                        }
                    }
                }

                string itemStatus = AggregateOpItemStatus(
                    itemHasFailure, itemHasConflict, itemRestored, itemForced, itemAlreadyRestored, dryRun);

                reversedResults.Add(new RollbackItemResult
                {
                    Id = rec.Id,
                    Title = rec.Title,
                    Category = rec.Category,
                    Kind = "scheduled-task",
                    Status = itemStatus,
                    Operations = opResults,
                    Note = itemNote
                });
            }
            else if (rec.Kind == "optional-feature")
            {
                var featOps = rec.FeatureOperations ?? [];
                // Removing the FoD also removes the DISM feature definition. Its
                // previous enabled state cannot be restored until the FoD returns.
                if (os.IsElevated && featOps.Count == 1 && featOps[0].Changed &&
                    featOps[0].FeatureName == "WindowsMediaPlayer" &&
                    !liveFeatureLookup.ContainsKey("WindowsMediaPlayer"))
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id, Title = rec.Title, Category = rec.Category, Kind = rec.Kind,
                        Status = "ReinstallRequired",
                        RollbackMethod = "ReinstallCapability",
                        ReinstallCommand = "Add-WindowsCapability -Online -Name 'Media.WindowsMediaPlayer~~~~0.0.12.0'",
                        Note = "Reinstall the legacy player capability, then retry the optional feature rollback."
                    });
                    continue;
                }
                var opResults = new List<RollbackOpResult>(featOps.Count);
                var batchRestore = new List<(string FeatureName, bool Enable)>();
                bool itemHasFailure = false;
                bool itemHasConflict = false;
                bool itemRestored = false;
                bool itemForced = false;
                bool itemAlreadyRestored = false;
                string? itemNote = null;

                foreach (var f in featOps)
                {
                    if (!f.Changed)
                    {
                        opResults.Add(new RollbackOpResult { FullPath = f.FeatureName, Status = "SkippedUnchanged" });
                        continue;
                    }

                    bool existsNow = liveFeatureLookup.TryGetValue(f.FeatureName, out var liveFeat);
                    string actualState = existsNow ? liveFeat!.State : "NotPresent";
                    bool matchesApplied = existsNow && OptionalFeatureEngine.StatesMatchForRollback(actualState, f.AppliedState);
                    bool matchesOriginal = existsNow && OptionalFeatureEngine.StatesMatchForRollback(actualState, f.OriginalState);

                    if (matchesOriginal && !matchesApplied)
                    {
                        itemAlreadyRestored = true;
                        opResults.Add(new RollbackOpResult { FullPath = f.FeatureName, Status = "AlreadyRestored" });
                        continue;
                    }

                    if (!existsNow)
                    {
                        itemHasConflict = true;
                        conflictCount++;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = f.FeatureName,
                            Status = "Conflict",
                            ForceBlocked = true,
                            Message = "Optional feature no longer exists. The snapshot cannot recreate it."
                        });
                        continue;
                    }

                    if (!matchesApplied && !force)
                    {
                        itemHasConflict = true;
                        conflictCount++;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = f.FeatureName,
                            Status = "Conflict",
                            ExpectedKind = "OptionalFeature",
                            ExpectedValue = f.AppliedState,
                            ActualExists = true,
                            ActualKind = "OptionalFeature",
                            ActualValue = actualState,
                            Message = OptionalFeatureEngine.IsPayloadRemovedState(actualState)
                                ? "Optional feature payload was removed externally after Apply (DisabledWithPayloadRemoved); re-enabling may require installation media or Windows Update. Refusing to overwrite without --force."
                                : "Optional feature state was modified externally after Apply; refusing to overwrite without --force."
                        });
                        continue;
                    }

                    bool overridden = !matchesApplied && force;
                    if (dryRun)
                    {
                        itemRestored = true;
                        if (overridden) itemForced = true;
                        opResults.Add(new RollbackOpResult
                        {
                            FullPath = f.FeatureName,
                            Status = overridden ? "WillRestoreForced" : "WillRestore",
                            ConflictOverridden = overridden,
                            RestoredExisted = true,
                            RestoredKind = "OptionalFeature",
                            RestoredValue = f.OriginalState
                        });
                        continue;
                    }

                    bool restoreEnable = OptionalFeatureEngine.IsEnabledState(f.OriginalState);
                    batchRestore.Add((f.FeatureName, restoreEnable));
                    itemRestored = true;
                    if (overridden) itemForced = true;
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = f.FeatureName,
                        Status = overridden ? "RestoredForced" : "Restored",
                        ConflictOverridden = overridden,
                        RestoredExisted = true,
                        RestoredKind = "OptionalFeature",
                        RestoredValue = f.OriginalState
                    });
                }

                if (!dryRun && batchRestore.Count > 0)
                {
                    try
                    {
                        SetFeatures(batchRestore);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException
                                                  or TimeoutException
                                                  or IOException
                                                  or Win32Exception
                                                  or UnauthorizedAccessException
                                                  or SecurityException)
                    {
                        itemHasFailure = true;
                        itemNote = ex.Message;
                        foreach (var opRes in opResults)
                        {
                            if (opRes.Status is "Restored" or "RestoredForced")
                            {
                                opRes.Status = "Failed";
                                opRes.Message = ex.Message;
                            }
                        }
                    }
                }

                string itemStatus = AggregateOpItemStatus(
                    itemHasFailure, itemHasConflict, itemRestored, itemForced, itemAlreadyRestored, dryRun);

                reversedResults.Add(new RollbackItemResult
                {
                    Id = rec.Id,
                    Title = rec.Title,
                    Category = rec.Category,
                    Kind = "optional-feature",
                    Status = itemStatus,
                    Operations = opResults,
                    Note = itemNote
                });
            }
            else if (rec.Kind == "windows-capability")
            {
                var changedCaps = (rec.CapabilityOperations ?? []).Where(c => c.Changed).ToList();
                if (changedCaps.Count == 0)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "windows-capability",
                        Status = "SkippedUnchanged"
                    });
                }
                else
                {
                    bool allInstalledNow = os.IsElevated && changedCaps.All(c =>
                        liveCapLookup.TryGetValue(c.FullName, out var lc) && WindowsCapabilityEngine.IsInstalledState(lc.State));
                    var reinstallCmd = string.Join("; ", changedCaps.Select(c => $"Add-WindowsCapability -Online -Name '{c.FullName}'"));
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "windows-capability",
                        Status = allInstalledNow ? "Reinstalled" : "ReinstallRequired",
                        RollbackMethod = "ReinstallCapability",
                        ReinstallCommand = reinstallCmd,
                        Note = "Removed Windows Capability (Feature on Demand) requires Windows Update / FoD source to reinstall via Add-WindowsCapability."
                    });
                }
            }
            else if (rec.Kind == "start-pins")
            {
                try
                {
                    var spRb = StartMenuPinsEngine.Rollback(rec, dryRun, force: force);
                    if (spRb.Status == "Conflict") conflictCount++;
                    reversedResults.Add(spRb);
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "start-pins",
                        RollbackMethod = "RestoreStartPinsBackup",
                        Status = "Failed",
                        Note = ex.Message
                    });
                }
            }
            else if (rec.Kind == "onedrive-uninstall")
            {
                try
                {
                    var odRb = oneDriveRollbackOverride is not null
                        ? oneDriveRollbackOverride(rec)
                        : OneDriveEngine.Rollback(rec);
                    if (odRb.Status == "Conflict") conflictCount++;
                    reversedResults.Add(odRb);
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or TimeoutException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "onedrive-uninstall",
                        RollbackMethod = "ReinstallRequired",
                        Status = "Failed",
                        Note = ex.Message
                    });
                }
            }
            else if (rec.Kind == "system-folder")
            {
                try
                {
                    var folderRb = SystemFolderRollbackOverride is not null
                        ? SystemFolderRollbackOverride(rec, dryRun, force)
                        : SystemFolderPathOverride is null
                            ? SystemFolderEngine.Rollback(rec, dryRun, force)
                            : SystemFolderEngine.RollbackPath(rec, SystemFolderPathOverride, dryRun, force);
                    if (folderRb.Status == "Conflict") conflictCount++;
                    reversedResults.Add(folderRb);
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "system-folder",
                        RollbackMethod = SystemFolderEngine.RollbackMethodName,
                        Status = "Failed",
                        Note = ex.Message
                    });
                }
            }
            else if (rec.Kind == AccessibilityShortcutsEngine.ItemKind)
            {
                try
                {
                    var accRb = AccessibilityShortcutsRollbackOverride is not null
                        ? AccessibilityShortcutsRollbackOverride(rec, dryRun, force)
                        : AccessibilityShortcutsDirOverride is null
                            ? AccessibilityShortcutsEngine.Rollback(rec, dryRun, force)
                            : AccessibilityShortcutsEngine.RollbackDirectory(rec, AccessibilityShortcutsDirOverride, dryRun, force);
                    if (accRb.Status == "Conflict") conflictCount++;
                    reversedResults.Add(accRb);
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                              or IOException
                                              or Win32Exception
                                              or UnauthorizedAccessException
                                              or SecurityException)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = AccessibilityShortcutsEngine.ItemKind,
                        RollbackMethod = AccessibilityShortcutsEngine.RollbackMethodName,
                        Status = "Failed",
                        Note = ex.Message
                    });
                }
            }
            else if (rec.Kind == "appx")
            {
                if (!rec.Changed)
                {
                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "appx",
                        Status = "SkippedUnchanged"
                    });
                }
                else
                {
                    var live = liveAppx[rec.PackageName!];

                    bool checkCurrentUser = rec.CurrentUserRemoved || !rec.ProvisionedRemoved;
                    bool missingCurrentUser = checkCurrentUser && !live.CurrentUserInstalled;
                    bool missingProvisioned = rec.ProvisionedRemoved && !live.ProvisionedInstalled;

                    var trusted = Catalog.Items.FirstOrDefault(item => item.Kind == "appx" && item.Id == rec.Id &&
                        string.Equals(item.PackageName, rec.PackageName, StringComparison.OrdinalIgnoreCase));
                    string? wingetCmd = !string.IsNullOrWhiteSpace(trusted?.WinGetId)
                        ? $"winget install --id {trusted.WinGetId} --source msstore --accept-package-agreements --accept-source-agreements"
                        : null;

                    string status;
                    string? reinstallCommand;
                    string note;
                    if (missingCurrentUser && missingProvisioned)
                    {
                        status = "ReinstallRequired";
                        reinstallCommand = wingetCmd;
                        note = "Removed current-user and provisioned Appx package requires explicit reinstall; Store/WinGet reinstalls for the current user only, while restoring machine provisioning for new users requires Add-AppxProvisionedPackage -Online with an offline package bundle/license. Local AppData state is reported separately.";
                    }
                    else if (missingCurrentUser)
                    {
                        status = "ReinstallRequired";
                        reinstallCommand = wingetCmd;
                        note = rec.ProvisionedRemoved
                            ? "Machine provisioning for new users is present, but the removed current-user Appx package is still absent and requires explicit reinstall from Store/WinGet; local AppData state is reported separately."
                            : "Removed current-user Appx package requires explicit reinstall from Store/WinGet; local AppData state is reported separately.";
                    }
                    else if (missingProvisioned)
                    {
                        status = "ProvisioningRequired";
                        reinstallCommand = null;
                        note = rec.CurrentUserRemoved
                            ? "Package is reinstalled for the current user, but machine provisioning for new users was removed and is still missing. Store/WinGet reinstalls for the current user only; restoring provisioning for new users requires Add-AppxProvisionedPackage -Online with an offline package bundle/license. Local AppData state is reported separately."
                            : "Removed provisioned Appx package for new users is still missing. Store/WinGet installs for the current user only; restoring provisioning for new users requires Add-AppxProvisionedPackage -Online with an offline package bundle/license. Local AppData state is reported separately.";
                    }
                    else
                    {
                        status = "Reinstalled";
                        reinstallCommand = null;
                        note = rec.CurrentUserRemoved && rec.ProvisionedRemoved
                            ? "Package is present again for both the current user and machine provisioning (new users); local AppData state is reported separately."
                            : rec.ProvisionedRemoved
                                ? "Provisioned package for new users is present again; local AppData state is reported separately."
                                : "Package is reinstalled for the current user; local AppData state is reported separately.";
                    }

                    reversedResults.Add(new RollbackItemResult
                    {
                        Id = rec.Id,
                        Title = rec.Title,
                        Category = rec.Category,
                        Kind = "appx",
                        PackageName = rec.PackageName,
                        Status = status,
                        RollbackMethod = "ReinstallRequired",
                        CurrentUserRemoved = rec.CurrentUserRemoved,
                        ProvisionedRemoved = rec.ProvisionedRemoved,
                        CurrentUserInstalledNow = live.CurrentUserInstalled,
                        ProvisionedInstalledNow = live.ProvisionedInstalled,
                        ProvisioningUnknown = live.ProvisioningUnknown,
                        StagedForOfflineRegister = live.StagedForAllUsers,
                        StoreId = trusted?.StoreId,
                        WinGetId = trusted?.WinGetId,
                        ReinstallCommand = reinstallCommand,
                        AppDataPath = live.AppDataPath,
                        AppDataExistedBefore = rec.Before?.AppDataExists ?? false,
                        AppDataExistsNow = live.AppDataExists,
                        Note = note
                    });
                }
            }
        }

        reversedResults.Reverse();
        foreach (var item in reversedResults.Where(r => r.Kind is "registry" or "scheduled-task" or "optional-feature"))
            item.CanForce = item.Operations?.Any(o => o.Status == "Conflict" && !o.ForceBlocked) == true;

        if (!dryRun && restartExplorer && reversedResults.Any(r => r.Status is "Restored" or "RestoredForced"))
            RestartExplorerProcess();

        return new RollbackReport
        {
            Action = "Rollback",
            RunId = resolvedRunId,
            DryRun = dryRun,
            Force = force,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            OS = os,
            ConflictCount = conflictCount,
            Items = reversedResults
        };
    }

    private static bool SameTarget(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRegistryTargetKey(string hive, string subKey, string valueName)
        => $"{hive.Trim().ToUpperInvariant()}:\\{subKey.Trim('\\')}\\{valueName}";

    private sealed record SharedRegistryTargetInfo(
        string Hive,
        string SubKey,
        string ValueName,
        string DisplayPath,
        List<string> OwnerIds,
        List<string> WriterIds, AppliedRegistryOpRecord Original);

    private static (Dictionary<string, SharedRegistryTargetInfo> SharedTargets, Dictionary<string, List<string>> SyntheticTargetsByItem)
        FindSharedChangedRegistryTargets(ApplyReport snap, IReadOnlyList<CatalogItem> catalogItems)
    {
        var writersByKey = new Dictionary<string, (string Hive, string SubKey, string ValueName, string DisplayPath, string AppliedKind, string? AppliedValue, List<string> WriterIds, AppliedRegistryOpRecord Original)>(StringComparer.OrdinalIgnoreCase);
        var ownersByKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        static void AddUnique(List<string> list, string id)
        {
            if (!list.Contains(id, StringComparer.OrdinalIgnoreCase))
                list.Add(id);
        }

        foreach (var rec in snap.Items)
        {
            if (!string.Equals(rec.Kind, "registry", StringComparison.OrdinalIgnoreCase) || rec.Operations is null)
                continue;

            foreach (var op in rec.Operations)
            {
                if (string.Equals(op.Status, "SkippedMdmManaged", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(op.Status, "NotPresent", StringComparison.OrdinalIgnoreCase))
                    continue;

                var key = NormalizeRegistryTargetKey(op.Hive, op.SubKey, op.ValueName);
                if (!ownersByKey.TryGetValue(key, out var owners))
                {
                    owners = [];
                    ownersByKey[key] = owners;
                }
                AddUnique(owners, rec.Id);

                if (op.Changed)
                {
                    if (!writersByKey.TryGetValue(key, out var writer))
                    {
                        writer = (op.Hive, op.SubKey, op.ValueName, op.FullPath, op.AppliedKind, op.AppliedValue, [], op);
                        writersByKey[key] = writer;
                    }
                    AddUnique(writer.WriterIds, rec.Id);
                }
            }
        }

        var syntheticTargetsByItem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (writersByKey.Count > 0)
        {
            var catalogById = catalogItems.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var rec in snap.Items)
            {
                if (!string.Equals(rec.Kind, "registry", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(rec.Status, "SkippedByPlan", StringComparison.OrdinalIgnoreCase)
                    || (rec.Operations is not null && rec.Operations.Count > 0))
                    continue;

                if (!catalogById.TryGetValue(rec.Id, out var catItem) || catItem.Operations is null)
                    continue;

                foreach (var spec in catItem.Operations)
                {
                    var resolvedSubKey = RegistryEngine.ResolveSubKey(spec.SubKey, snap.OS.UserSid);
                    var key = NormalizeRegistryTargetKey(spec.Hive, resolvedSubKey, spec.ValueName);
                    if (!writersByKey.TryGetValue(key, out var writer))
                        continue;

                    var desiredSer = RegistryEngine.SerializeDesiredValue(spec);
                    if (!RegistryEngine.ValuesEqual(true, spec.ValueKind, desiredSer, true, writer.AppliedKind, writer.AppliedValue))
                        continue;

                    AddUnique(ownersByKey[key], rec.Id);
                    if (!syntheticTargetsByItem.TryGetValue(rec.Id, out var itemKeys))
                    {
                        itemKeys = [];
                        syntheticTargetsByItem[rec.Id] = itemKeys;
                    }
                    AddUnique(itemKeys, key);
                }
            }
        }

        var shared = new Dictionary<string, SharedRegistryTargetInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, writer) in writersByKey)
        {
            if (ownersByKey.TryGetValue(key, out var owners) && owners.Count > 1)
            {
                shared[key] = new SharedRegistryTargetInfo(
                    writer.Hive,
                    writer.SubKey,
                    writer.ValueName,
                    writer.DisplayPath,
                    owners,
                    writer.WriterIds, writer.Original);
            }
        }

        return (shared, syntheticTargetsByItem);
    }

    private static string BuildSharedTargetConflictMessage(
        string runId,
        string selectedItemId,
        string fullPath,
        bool itemChangedTarget,
        SharedRegistryTargetInfo shared,
        IReadOnlyList<string> missingOwners)
    {
        var missingList = string.Join(", ", missingOwners);
        var allItemsArgs = string.Join(" ", shared.OwnerIds.Select(id => $"--item {id}"));
        if (itemChangedTarget)
        {
            return $"Refusing partial rollback of shared target {fullPath}: changed by '{selectedItemId}' and also shared with {missingList} in run '{runId}'. Rolling back '{selectedItemId}' alone would undo a setting still used by {missingList}. Run a full rollback of '{runId}' or roll back all sharing items together ({allItemsArgs}).";
        }

        var writerList = string.Join(", ", shared.WriterIds);
        return $"Refusing partial rollback of shared target {fullPath}: changed during Apply by {writerList} (not '{selectedItemId}'), so rolling back '{selectedItemId}' alone cannot safely restore or account for it. Run a full rollback of '{runId}' or roll back all sharing items together ({allItemsArgs}).";
    }

    private static bool TryGetDesiredServiceStart(
        string hive,
        string subKey,
        string valueName,
        string valueKind,
        string desiredSerialized,
        out long desiredStart)
    {
        desiredStart = 0;
        const string prefix = @"SYSTEM\CurrentControlSet\Services\";
        if (!hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase)
            || !valueName.Equals("Start", StringComparison.OrdinalIgnoreCase)
            || !valueKind.Equals("DWord", StringComparison.OrdinalIgnoreCase))
            return false;

        var trimmed = subKey.Trim('\\');
        if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var serviceName = trimmed[prefix.Length..];
        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Contains('\\'))
            return false;

        return long.TryParse(desiredSerialized, NumberStyles.Integer, CultureInfo.InvariantCulture, out desiredStart);
    }

    internal static bool TryGetServiceStartSkipReason(
        string hive,
        string subKey,
        string valueName,
        string desiredKind,
        string desiredSerialized,
        bool keyExists,
        bool valueExists,
        string currentKind,
        string? currentSerialized,
        out string status,
        out string planReason)
    {
        status = "";
        planReason = "";
        if (!TryGetDesiredServiceStart(hive, subKey, valueName, desiredKind, desiredSerialized, out long desiredStart))
            return false;

        if (!keyExists || !valueExists)
        {
            status = "NotPresent";
            planReason = "service not present on this build";
            return true;
        }

        if (desiredStart == 3
            && currentKind.Equals("DWord", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(currentSerialized, NumberStyles.Integer, CultureInfo.InvariantCulture, out long currentStart)
            && currentStart == 4)
        {
            status = "AlreadyCompliant";
            planReason = "service already disabled";
            return true;
        }

        return false;
    }

    private static string GetRegistryNoOpAction(RegistryOpScanResult o)
    {
        const string prefix = @"HKLM:\SYSTEM\CurrentControlSet\Services\";
        const string suffix = @"\Start";
        if (o.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && o.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            && o.Path.Length > prefix.Length + suffix.Length)
        {
            var serviceName = o.Path[prefix.Length..^suffix.Length];
            if (!serviceName.Contains('\\')
                && TryGetServiceStartSkipReason(
                    "HKLM",
                    $@"SYSTEM\CurrentControlSet\Services\{serviceName}",
                    "Start",
                    o.DesiredKind,
                    o.DesiredValue,
                    o.KeyExists,
                    o.ValueExists,
                    o.CurrentKind,
                    o.CurrentValue,
                    out _,
                    out var reason))
            {
                return $"NoOp ({reason})";
            }
        }

        return "NoOp (already compliant)";
    }

    private static InvalidOperationException PlanChanged(CatalogItem item) =>
        new($"Targets changed for {item.Id}. Review a new plan before applying.");

    // These engines re-read live state immediately before writing. The checkpoint
    // callback is the last place to reject a newly discovered operation.
    internal static void CheckConfirmedWrite(CatalogItem item, ItemScanResult preview, AppliedItemRecord pending)
    {
        if (pending.SystemFolderRecord is { } folder &&
            (preview.SystemFolderState is not { Status: "ReadyToHide", FileId: not null, VolumeSerialNumber: not null,
                CreationTimeUtcTicks: not null } expected || folder.FileId != expected.FileId ||
             folder.VolumeSerialNumber != expected.VolumeSerialNumber || folder.CreationTimeUtcTicks != expected.CreationTimeUtcTicks))
            throw PlanChanged(item);
        foreach (var op in pending.Operations ?? [])
            if (op.Changed && !preview.Operations!.Any(o => !o.ManagedByMdm && !o.Compliant && SameTarget(o.Path, op.FullPath)))
                throw PlanChanged(item);
        foreach (var file in pending.AccessibilityShortcutsRecord?.Files ?? [])
            if (file.Modified && !preview.AccessibilityShortcutsState!.Files.Any(f =>
                f.Status == "ReadyToHide" && SameTarget(f.FileName, file.FileName) && f.Sha256 == file.Sha256))
                throw PlanChanged(item);
        if (pending.OneDriveRecord?.Before is { } live)
        {
            var prior = preview.OneDriveState!;
            if (!live.Installed && (!string.IsNullOrWhiteSpace(live.ResidueError) ||
                !string.IsNullOrWhiteSpace(live.ResidueBlockedReason)))
                throw PlanChanged(item);
            if (live.Installed && !prior.Installed && !prior.SetupRunning)
                throw PlanChanged(item);
            if (!live.Installed && live.ScanBreakdown is { } current && prior.ScanBreakdown is { } seen &&
                (!current.EligiblePaths.IsSubsetOf(seen.EligiblePaths) ||
                 current.EligibleLogs.Any(log => !seen.EligibleLogs.TryGetValue(log.Key, out var bytes) || bytes != log.Value)))
                throw PlanChanged(item);
            if (!prior.Installed && !prior.SetupRunning &&
                (live.ResidueEligibleFileCount > prior.ResidueEligibleFileCount || live.ResidueEligibleBytes > prior.ResidueEligibleBytes))
                throw PlanChanged(item);
        }
    }

    private static void EnsureSnapshotOwner(ApplyReport snapshot, IEnumerable<AppliedItemRecord> selected, OsInfo current)
    {
        if (!selected.Any(r => r.Changed && (r.Scope.StartsWith("CurrentUser", StringComparison.OrdinalIgnoreCase)
            || r.Kind is "start-pins" or "accessibility-shortcuts" or "onedrive-uninstall"
            || r.CurrentUserRemoved || r.Operations?.Any(o => o.Changed &&
                o.Hive.Equals("HKCU", StringComparison.OrdinalIgnoreCase)) == true))) return;

        var owner = snapshot.OS.UserSid;
        // Older reports stored only DOMAIN\name. Require the original full name
        // to resolve to this token, never fall back from an explicit SID mismatch.
        if (owner is null && !string.IsNullOrWhiteSpace(snapshot.OS.User) &&
            string.Equals(snapshot.OS.User, current.User, StringComparison.OrdinalIgnoreCase))
        {
            try { owner = new NTAccount(snapshot.OS.User).Translate(typeof(SecurityIdentifier)).Value; }
            catch (IdentityNotMappedException) { }
        }
        if (string.IsNullOrEmpty(owner) || !string.Equals(owner, current.UserSid, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Cannot verify snapshot ownership. Sign in as the original user or select only machine-wide items.");
    }

    private static ApplyReport ReadSnapshot(string path, string runId)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Action", out var action) ||
            action.GetString() != "Apply" || !root.TryGetProperty("Items", out var items) ||
            items.ValueKind != JsonValueKind.Array || !root.TryGetProperty("SchemaVersion", out var schema) ||
            schema.GetInt32() != 1)
            throw new InvalidDataException($"Expected a Jettison apply snapshot: {path}");
        var snap = root.Deserialize(JettisonJsonContext.Default.ApplyReport);
        if (snap?.OS is null || !string.Equals(runId, snap.RunId, StringComparison.OrdinalIgnoreCase) ||
            !DateTimeOffset.TryParse(snap.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidDataException($"Invalid snapshot identity or timestamp: {path}");
        return snap;
    }

    public List<RunSummary> ListRuns()
    {
        var list = new List<RunSummary>();
        if (!Directory.Exists(StateDir)) return list;

        foreach (var dir in new DirectoryInfo(StateDir).GetDirectories())
        {
            var snapPath = Path.Combine(dir.FullName, "snapshot.json");
            if (!File.Exists(snapPath)) continue;
            try
            {
                var snap = LoadSnapshot(dir.Name).Snapshot;
                list.Add(new RunSummary
                {
                    Incomplete = snap.SnapshotAction == "Incomplete",
                    RunId = snap.RunId,
                    Timestamp = snap.Timestamp,
                    Profile = snap.Profile,
                    BuildString = snap.OS.BuildString,
                    TotalItems = snap.Items.Count,
                    ChangedItems = snap.Items.Count(i => i.Changed),
                    SnapshotPath = snapPath
                });
            }
            catch
            {
                // Ignore corrupted/incomplete run folders
            }
        }
        return list.OrderByDescending(r => DateTimeOffset.Parse(r.Timestamp, CultureInfo.InvariantCulture))
            .ThenByDescending(r => r.RunId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public (string RunId, ApplyReport Snapshot) LoadSnapshot(string? runId = null)
    {
        if (string.IsNullOrWhiteSpace(runId))
        {
            var latest = ListRuns().FirstOrDefault()
                ?? throw new FileNotFoundException($"No saved runs found in {StateDir}.");
            runId = latest.RunId;
        }
        var snapPath = Path.Combine(ApplyJournal.RunPath(StateDir, runId), "snapshot.json");
        if (!File.Exists(snapPath))
            throw new FileNotFoundException($"Snapshot not found: {snapPath}");

        return (runId, ReadSnapshot(snapPath, runId));
    }

    public static void RestartExplorerProcess() => SessionShell.RestartExplorer();

    public static string SerializeJson(ScanReport r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.ScanReport);
    public static string SerializeJson(PlanReport r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.PlanReport);
    public static string SerializeJson(ApplyReport r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.ApplyReport);
    public static string SerializeJson(RollbackReport r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.RollbackReport);
    public static string SerializeJson(List<RunSummary> r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.ListRunSummary);
    public static string SerializeJson(List<StartupAppEntry> r) => JsonSerializer.Serialize(r, JettisonJsonContext.Default.ListStartupAppEntry);
    public static string SerializeJson(PresetDocument p) => JsonSerializer.Serialize(p, JettisonJsonContext.Default.PresetDocument);

    public PresetDocument SavePreset(string filePath, string name, IReadOnlyCollection<string> itemIds, string? description = null)
    {
        CliCommandParser.ValidateOutputPathSafety(filePath, "preset", StateDir);
        var known = Catalog.Items.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var uniqueValid = itemIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && known.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var doc = new PresetDocument
        {
            SchemaVersion = 1,
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(filePath) : name.Trim(),
            Description = description,
            CreatedAt = DateTimeOffset.Now.ToString("o"),
            ItemIds = uniqueValid
        };

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(filePath, SerializeJson(doc));
        return doc;
    }

    public (PresetDocument Preset, List<string> ValidItemIds, List<string> UnknownItemIds) LoadPreset(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Preset file not found: {filePath}");

        var doc = JsonSerializer.Deserialize(File.ReadAllText(filePath), JettisonJsonContext.Default.PresetDocument)
            ?? throw new InvalidOperationException($"Failed to parse preset JSON: {filePath}");

        if (doc.ItemIds is null || doc.ItemIds.Count == 0)
            throw new InvalidOperationException($"Preset '{filePath}' contains no itemIds.");

        var known = Catalog.Items.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var valid = new List<string>();
        var unknown = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in doc.ItemIds)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
            if (known.Contains(id)) valid.Add(id);
            else unknown.Add(id);
        }

        return (doc, valid, unknown);
    }

    private Dictionary<string, AppxItemState> QueryAppxForItems(IEnumerable<CatalogItem> items)
    {
        var pkgs = items
            .Where(i => i.Kind == "appx" && !string.IsNullOrWhiteSpace(i.PackageName))
            .Select(i => i.PackageName!)
            .ToList();
        return pkgs.Count == 0 ? new Dictionary<string, AppxItemState>(StringComparer.OrdinalIgnoreCase) : QueryPackages(pkgs, null);
    }

    private List<ScheduledTaskLiveInfo> QueryScheduledTasksForItems(IEnumerable<CatalogItem> items)
    {
        return items.Any(i => i.Kind == "scheduled-task") ? QueryTasks() : [];
    }

    private (List<OptionalFeatureLiveInfo> Features, bool Unavailable) QueryOptionalFeaturesForItems(IEnumerable<CatalogItem> items, OsInfo os)
    {
        if (!items.Any(i => i.Kind == "optional-feature"))
            return ([], false);
        if (!os.IsElevated)
            return ([], true);
        return (QueryFeatures(), false);
    }

    private (List<WindowsCapabilityLiveInfo> Capabilities, bool Unavailable) QueryCapabilitiesForItems(IEnumerable<CatalogItem> items, OsInfo os)
    {
        if (!items.Any(i => i.Kind == "windows-capability"))
            return ([], false);
        if (!os.IsElevated)
            return ([], true);
        return (QueryCapabilities(), false);
    }

    public static (bool Eligible, List<string> Reasons) CheckEligibility(CatalogItem item, OsInfo os, bool includeSystemTasks = false)
    {
        var reasons = new List<string>();
        if (os.Build < item.MinBuild)
            reasons.Add($"Build {os.Build} < minBuild {item.MinBuild}");
        if (item.Architectures.Count > 0 && !item.Architectures.Contains(os.Architecture, StringComparer.OrdinalIgnoreCase))
            reasons.Add($"Architecture {os.Architecture} not in [{string.Join(", ", item.Architectures)}]");
        if (item.SupportedEditions.Count > 0 &&
            !item.SupportedEditions.Contains("All", StringComparer.OrdinalIgnoreCase) &&
            !item.SupportedEditions.Contains(os.EditionId, StringComparer.OrdinalIgnoreCase))
            reasons.Add($"Edition {os.EditionId} not in [{string.Join(", ", item.SupportedEditions)}]");
        if (string.Equals(item.Scope, "LocalSystem", StringComparison.OrdinalIgnoreCase) && !os.IsLocalSystem &&
            !(includeSystemTasks && os.IsElevated && ProtectedTaskBatch.Supports(item)))
            reasons.Add("Requires LocalSystem (NT AUTHORITY\\SYSTEM) context; protected tasks cannot be modified from a normal Administrator session");
        return (reasons.Count == 0, reasons);
    }

    private (bool Eligible, List<string> Reasons) CheckSelection(CatalogItem item, OsInfo os,
        IReadOnlyList<WindowsCapabilityLiveInfo> capabilities)
    {
        var (_, reasons) = CheckEligibility(item, os, IncludeSystemTasks);
        if (item.Id == "local.remove-openssh-client" &&
            capabilities.Any(c => c.Name.Equals("OpenSSH.Client~~~~0.0.1.0", StringComparison.OrdinalIgnoreCase)
                && !c.State.Equals("NotPresent", StringComparison.OrdinalIgnoreCase)) &&
            InboxSshGuard.GetBlockReason() is { } reason)
            reasons.Add(reason);
        return (reasons.Count == 0, reasons);
    }

    private ItemScanResult ScanItem(
        CatalogItem item,
        OsInfo os,
        IReadOnlyDictionary<string, AppxItemState> appxStates,
        IReadOnlyList<ScheduledTaskLiveInfo> liveTasks,
        IReadOnlyList<OptionalFeatureLiveInfo> liveFeatures,
        bool featuresUnavailable,
        IReadOnlyList<WindowsCapabilityLiveInfo> liveCaps,
        bool capsUnavailable,
        Func<OneDriveState>? oneDriveScanOverride = null)
    {
        var (eligible, reasons) = CheckSelection(item, os, liveCaps);

        if (item.Kind == "registry")
        {
            var ops = new List<RegistryOpScanResult>();
            bool allCompliant = true;
            foreach (var op in item.Operations ?? [])
            {
                var subKey = RegistryEngine.ResolveSubKey(op.SubKey);
                var fullPath = $"{op.Hive}:\\{subKey}\\{op.ValueName}";
                var cur = ReadRegistry(op.Hive, subKey, op.ValueName);
                var desiredSer = RegistryEngine.SerializeDesiredValue(op);
                bool mdmManaged;
                string? mdmProvider;
                try
                {
                    mdmManaged = RegistryEngine.TryGetMdmPolicyManagerProvider(op.Hive, subKey, op.ValueName, out mdmProvider);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
                {
                    eligible = false;
                    allCompliant = false;
                    reasons.Add($"Cannot verify policy ownership for {fullPath}: {ex.Message}");
                    continue;
                }
                bool serviceSkip = TryGetServiceStartSkipReason(
                    op.Hive, subKey, op.ValueName, op.ValueKind, desiredSer,
                    cur.KeyExists, cur.ValueExists, cur.Kind, cur.ValueSerialized,
                    out _, out _);
                bool ok = serviceSkip || RegistryEngine.ValuesEqual(cur.ValueExists, cur.Kind, cur.ValueSerialized, true, op.ValueKind, desiredSer);
                if (!ok && !mdmManaged) allCompliant = false;
                if (mdmManaged)
                {
                    var note = $"MDM-managed PolicyManager policy skipped ({mdmProvider}): {fullPath}";
                    if (!reasons.Contains(note, StringComparer.Ordinal))
                        reasons.Add(note);
                }
                ops.Add(new RegistryOpScanResult
                {
                    Path = fullPath,
                    KeyExists = cur.KeyExists,
                    ValueExists = cur.ValueExists,
                    CurrentKind = cur.Kind,
                    CurrentValue = cur.ValueSerialized,
                    DesiredKind = op.ValueKind,
                    DesiredValue = desiredSer,
                    Compliant = ok,
                    ManagedByMdm = mdmManaged,
                    MdmProvider = mdmProvider
                });
            }

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = allCompliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                Operations = ops
            };
        }

        if (item.Kind == "scheduled-task")
        {
            var ops = ScheduledTaskEngine.EvaluateOperations(item.TaskOperations ?? [], liveTasks);
            bool allCompliant = ops.All(o => o.Compliant);
            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = allCompliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                TaskOperations = ops
            };
        }

        if (item.Kind == "optional-feature")
        {
            var ops = OptionalFeatureEngine.EvaluateOperations(item.FeatureOperations ?? [], liveFeatures, featuresUnavailable);
            bool allCompliant = !featuresUnavailable && ops.All(o => o.Compliant);
            if (featuresUnavailable)
                reasons.Add("Run as Administrator to inspect/modify Windows Optional Features");

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = allCompliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                FeatureOperations = ops
            };
        }

        if (item.Kind == "windows-capability")
        {
            var ops = WindowsCapabilityEngine.EvaluateOperations(item.CapabilityOperations ?? [], liveCaps, capsUnavailable);
            bool allCompliant = !capsUnavailable && ops.All(o => o.Compliant);
            if (capsUnavailable)
                reasons.Add("Run as Administrator to inspect/remove Windows Capabilities");

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = allCompliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                CapabilityOperations = ops
            };
        }

        if (item.Kind == "start-pins")
        {
            var sp = StartMenuPinsEngine.Scan();
            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = sp.Compliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                StartPinsState = sp
            };
        }

        if (item.Kind == "onedrive-uninstall")
        {
            var od = oneDriveScanOverride is not null ? oneDriveScanOverride() : OneDriveEngine.Scan();
            if (od.Installed && !od.SetupExeExists)
            {
                eligible = false;
                reasons.Add($"Trusted Windows System32 OneDriveSetup.exe not found at {od.SetupExePath}");
            }
            else if (!od.Installed && od.ResidueDirExists && od.MachineInstalled)
            {
                eligible = false;
                reasons.Add(od.ResidueBlockedReason ?? "Per-machine Microsoft OneDrive installation detected; skipping current-user residual cleanup");
            }
            else if (od.SetupRunning)
            {
                reasons.Add("Current-session OneDriveSetup.exe is running; OneDrive state is pending until setup completes");
            }
            else if (!od.Installed && od.ResidueDirExists && od.ClientRunning)
            {
                eligible = false;
                reasons.Add(od.ResidueBlockedReason ?? "Microsoft OneDrive client process is running; residual cleanup is pending until it exits");
            }

            if (!od.Installed && !string.IsNullOrWhiteSpace(od.ResidueError))
            {
                eligible = false;
                reasons.Add(od.ResidueError);
            }

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = od.Compliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = !od.Installed && !od.SetupRunning && !od.Compliant
                    ? OneDriveEngine.IrreversibleCacheRollbackMethod : item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                OneDriveState = od
            };
        }

        if (item.Kind == "system-folder")
        {
            SystemFolderState st;
            try
            {
                st = SystemFolderScanOverride is not null
                    ? SystemFolderScanOverride()
                    : SystemFolderPathOverride is null
                        ? SystemFolderEngine.Scan(item.Id)
                        : SystemFolderEngine.ScanPath(SystemFolderPathOverride);
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                          or IOException
                                          or Win32Exception
                                          or UnauthorizedAccessException
                                          or SecurityException)
            {
                st = new SystemFolderState
                {
                    Status = "Error",
                    Compliant = false,
                    Note = ex.Message
                };
            }

            if (st.Status == "Error") eligible = false;
            if (st.Status != "ReadyToHide" && !string.IsNullOrWhiteSpace(st.Note))
                reasons.Add(st.Note);

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = st.Compliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                SystemFolderState = st
            };
        }

        if (item.Kind == AccessibilityShortcutsEngine.ItemKind)
        {
            AccessibilityShortcutsState st;
            try
            {
                st = AccessibilityShortcutsScanOverride is not null
                    ? AccessibilityShortcutsScanOverride()
                    : AccessibilityShortcutsDirOverride is null
                        ? AccessibilityShortcutsEngine.Scan()
                        : AccessibilityShortcutsEngine.ScanDirectory(AccessibilityShortcutsDirOverride);
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                          or IOException
                                          or Win32Exception
                                          or UnauthorizedAccessException
                                          or SecurityException)
            {
                st = new AccessibilityShortcutsState
                {
                    Status = "Error",
                    Compliant = false,
                    Note = ex.Message
                };
            }

            if (st.Status is "ReparsePoint" or "Error")
            {
                eligible = false;
                if (!string.IsNullOrWhiteSpace(st.Note))
                    reasons.Add(st.Note);
            }
            else if (st.Status != "ReadyToHide" && !string.IsNullOrWhiteSpace(st.Note))
            {
                reasons.Add(st.Note);
            }

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = st.Compliant,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                AccessibilityShortcutsState = st
            };
        }

        if (item.Kind == "appx" && !string.IsNullOrWhiteSpace(item.PackageName))
        {
            var st = appxStates[item.PackageName];
            bool userOk = !item.RemoveCurrentUser || !st.CurrentUserInstalled;
            bool provOk = !item.RemoveProvisioned || (!st.ProvisioningUnknown && !st.ProvisionedInstalled);

            return new ItemScanResult
            {
                Id = item.Id,
                Title = item.Title,
                Category = item.Category,
                Kind = item.Kind,
                Risk = item.Risk,
                Scope = item.Scope,
                RequiresElevation = item.RequiresElevation,
                Eligible = eligible,
                EligibilityNotes = reasons,
                Compliant = userOk && provOk,
                RebootRequirement = item.RebootRequirement,
                RollbackMethod = item.RollbackMethod,
                RollbackNotes = item.RollbackNotes,
                Source = item.Source,
                AppxState = st
            };
        }

        throw new NotSupportedException($"Unsupported catalog item kind: {item.Kind}");
    }
}
