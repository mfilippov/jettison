using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core;

internal static class SnapshotValidation
{
    private const string UserStartBackupFileName = "start2.bin.bak";
    private const string DefaultStartBackupFileName = "default-start2.bin.bak";

    private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    private const uint FILE_ATTRIBUTE_HIDDEN = 0x00000002;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    private const uint AccessibilityModifiableAttributeMask = 0x00023127;

    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_SHARE_ALL = 0x00000007;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const int FileBasicInfo = 0;
    private const int FileStandardInfo = 1;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;

    private readonly record struct AllowedRegistryTarget(string Hive, string SubKey, string ValueName, string ValueKind);
    private readonly record struct AllowedTaskTarget(string TaskPath, string TaskName);
    private sealed record RetiredItemSpec(
        string Id,
        string Kind,
        string Scope,
        AllowedRegistryTarget[]? RegistryTargets = null,
        AllowedTaskTarget[]? TaskTargets = null);

    // Explicit compatibility rules for retired catalog IDs so historical snapshots can still roll back safely.
    private static readonly Dictionary<string, RetiredItemSpec> RetiredItemsById =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["dev.show-hidden-files"] = new RetiredItemSpec(
                Id: "dev.show-hidden-files",
                Kind: "registry",
                Scope: "CurrentUser",
                RegistryTargets:
                [
                    new AllowedRegistryTarget(
                        "HKCU",
                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                        "Hidden",
                        "DWord")
                ]),
            ["tasks.disable-edge-update-tasks"] = new RetiredItemSpec(
                Id: "tasks.disable-edge-update-tasks",
                Kind: "scheduled-task",
                Scope: "Machine",
                TaskTargets:
                [
                    new AllowedTaskTarget(@"\", "MicrosoftEdgeUpdateTaskMachine*")
                ])
        };

    // Historical registry targets removed from still-active catalog items.
    private static readonly Dictionary<string, AllowedRegistryTarget[]> HistoricalRegistryTargetsById =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["edge.disable-telemetry-and-update-checks"] =
            [
                new AllowedRegistryTarget("HKLM", @"SOFTWARE\Policies\Microsoft\EdgeUpdate", "AutoUpdateCheckPeriodMinutes", "DWord"),
                new AllowedRegistryTarget("HKLM", @"SYSTEM\CurrentControlSet\Services\edgeupdate", "Start", "DWord")
            ]
        };

    internal static void Validate(
        IReadOnlyList<AppliedItemRecord> selected,
        IReadOnlyList<CatalogItem> catalog,
        string runDir)
        => ValidateInternal(
            selected,
            catalog,
            runDir,
            userSidOverride: null,
            currentUserStartBinOverride: null,
            defaultProfileStartBinOverride: null);

    internal static void ValidateInternal(
        IReadOnlyList<AppliedItemRecord> selected,
        IReadOnlyList<CatalogItem> catalog,
        string runDir,
        string? userSidOverride = null,
        string? currentUserStartBinOverride = null,
        string? defaultProfileStartBinOverride = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(catalog);

        if (string.IsNullOrWhiteSpace(runDir))
            throw new InvalidDataException("Snapshot run directory is required for rollback validation.");

        var catalogById = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in catalog)
        {
            if (item is not null && !string.IsNullOrWhiteSpace(item.Id))
                catalogById[item.Id] = item;
        }

        string? validatedRunDir = null;

        foreach (var rec in selected)
        {
            if (rec is null)
                throw new InvalidDataException("Snapshot contains a null item record.");

            if (string.IsNullOrWhiteSpace(rec.Kind))
            {
                if (rec.Changed || HasAnyChangedInnerOperation(rec))
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' has an empty kind.");
                continue;
            }

            if (rec.Kind != rec.Kind.ToLowerInvariant())
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has noncanonical kind '{rec.Kind}'.");
            if (rec.Kind == "windows-capability" && (rec.Changed || rec.CapabilityOperations?.Any(op => op?.Changed == true) == true))
            {
                if (!rec.Changed || !catalogById.TryGetValue(rec.Id, out var capability) || capability.Kind != rec.Kind ||
                    rec.CapabilityOperations?.Any(op => op?.Changed == true) != true || rec.CapabilityOperations.Any(op => op is null))
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' is missing a known capability.");
                foreach (var op in rec.CapabilityOperations.Where(op => op.Changed))
                {
                    if (string.IsNullOrWhiteSpace(op.FullName) ||
                        op.FullName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '~' or '-' or '_')) ||
                        capability.CapabilityOperations?.Any(spec =>
                            ScheduledTaskEngine.WildcardMatch(op.FullName, spec.CapabilityPattern)) != true)
                        throw new InvalidDataException($"Snapshot item '{rec.Id}' has an unexpected capability name.");
                }
            }
            if (IsReadOnlyRollbackKind(rec.Kind))
                continue;

            if (!IsWritableRollbackKind(rec.Kind))
            {
                if (rec.Changed || HasAnyChangedInnerOperation(rec))
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' has unsupported kind '{rec.Kind}'.");
                continue;
            }

            EnsureNoNullInnerEntries(rec);

            bool hasWritableOps = HasWritableRollbackActivity(rec);
            if (rec.Changed && !hasWritableOps)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has no changed operations.");
            if (!hasWritableOps)
                continue;

            if (!rec.Changed)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' marks an operation as changed while item Changed is false.");

            if (string.IsNullOrWhiteSpace(rec.Id))
                throw new InvalidDataException($"Snapshot item of kind '{rec.Kind}' is missing its catalog item ID.");

            catalogById.TryGetValue(rec.Id, out var catalogItem);
            // Through v0.7.0 this ID referred only to the machine policy.
            if (rec.Id == "hardening.clear-start-menu-pins" && rec.Kind == "registry" &&
                rec.Scope == "Machine" && catalogItem?.Kind == "start-pins")
            {
                var policy = new RetiredItemSpec(rec.Id, "registry", "Machine",
                    RegistryTargets: [new("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "ConfigureStartPins", "String")]);
                ValidateRegistryItem(rec, null, policy, userSidOverride);
                continue;
            }
            RetiredItemSpec? retiredSpec = catalogItem is null && RetiredItemsById.TryGetValue(rec.Id, out var foundRetired)
                ? foundRetired
                : null;

            if (catalogItem is null && retiredSpec is null)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' is not present in the catalog or retired compatibility list.");

            string expectedKind = catalogItem?.Kind ?? retiredSpec!.Kind;
            if (!string.Equals(expectedKind, rec.Kind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has kind '{rec.Kind}', expected '{expectedKind}'.");

            switch (rec.Kind.ToLowerInvariant())
            {
                case "registry":
                    ValidateRegistryItem(rec, catalogItem, retiredSpec, userSidOverride);
                    break;
                case "scheduled-task":
                    ValidateScheduledTaskItem(rec, catalogItem, retiredSpec);
                    break;
                case "optional-feature":
                    ValidateOptionalFeatureItem(rec, catalogItem);
                    break;
                case "start-pins":
                    validatedRunDir ??= ValidateAndNormalizeRunDir(runDir);
                    ValidateStartPinsItem(rec, validatedRunDir, currentUserStartBinOverride, defaultProfileStartBinOverride);
                    break;
                case "system-folder":
                    ValidateSystemFolderItem(rec);
                    break;
                case AccessibilityShortcutsEngine.ItemKind:
                    ValidateAccessibilityShortcutsItem(rec);
                    break;
                default:
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' has unsupported writable kind '{rec.Kind}'.");
            }
        }
    }

    private static bool IsReadOnlyRollbackKind(string kind)
        => kind.Equals("appx", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("windows-capability", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("onedrive-uninstall", StringComparison.OrdinalIgnoreCase);

    private static bool IsWritableRollbackKind(string kind)
        => kind.Equals("registry", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("scheduled-task", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("optional-feature", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("start-pins", StringComparison.OrdinalIgnoreCase)
           || kind.Equals("system-folder", StringComparison.OrdinalIgnoreCase)
           || kind.Equals(AccessibilityShortcutsEngine.ItemKind, StringComparison.OrdinalIgnoreCase);

    private static bool HasAnyChangedInnerOperation(AppliedItemRecord rec)
        => (rec.Operations?.Any(o => o is not null && o.Changed) ?? false)
           || (rec.TaskOperations?.Any(t => t is not null && t.Changed) ?? false)
           || (rec.FeatureOperations?.Any(f => f is not null && f.Changed) ?? false)
           || rec.StartPinsRecord is { Changed: true }
           || rec.SystemFolderRecord is { Changed: true }
           || rec.AccessibilityShortcutsRecord is { Changed: true };

    private static void EnsureNoNullInnerEntries(AppliedItemRecord rec)
    {
        if (rec.Operations is not null && rec.Operations.Any(o => o is null))
            throw new InvalidDataException($"Snapshot item '{rec.Id}' contains a null registry operation.");
        if (rec.TaskOperations is not null && rec.TaskOperations.Any(t => t is null))
            throw new InvalidDataException($"Snapshot item '{rec.Id}' contains a null scheduled-task operation.");
        if (rec.FeatureOperations is not null && rec.FeatureOperations.Any(f => f is null))
            throw new InvalidDataException($"Snapshot item '{rec.Id}' contains a null optional-feature operation.");
        if (rec.AccessibilityShortcutsRecord?.Files is not null && rec.AccessibilityShortcutsRecord.Files.Any(f => f is null))
            throw new InvalidDataException($"Snapshot item '{rec.Id}' contains a null accessibility shortcut entry.");
    }

    private static bool HasWritableRollbackActivity(AppliedItemRecord rec) => rec.Kind.ToLowerInvariant() switch
    {
        "registry" => rec.Operations?.Any(o => o.Changed) ?? false,
        "scheduled-task" => rec.TaskOperations?.Any(t => t.Changed) ?? false,
        "optional-feature" => rec.FeatureOperations?.Any(f => f.Changed) ?? false,
        "start-pins" => rec.StartPinsRecord is { Changed: true },
        "system-folder" => rec.Changed || rec.SystemFolderRecord is { Changed: true },
        AccessibilityShortcutsEngine.ItemKind => rec.Changed || rec.AccessibilityShortcutsRecord is { Changed: true },
        _ => false
    };

    private static void ValidateRegistryItem(
        AppliedItemRecord rec,
        CatalogItem? catalogItem,
        RetiredItemSpec? retiredSpec,
        string? userSidOverride)
    {
        var allowed = new List<AllowedRegistryTarget>();
        if (catalogItem?.Operations is not null)
        {
            foreach (var spec in catalogItem.Operations)
            {
                if (spec is null)
                    continue;
                var resolvedSubKey = RegistryEngine.ResolveSubKey(spec.SubKey, userSidOverride);
                allowed.Add(new AllowedRegistryTarget(spec.Hive, resolvedSubKey, spec.ValueName, spec.ValueKind));
            }
        }

        if (retiredSpec?.RegistryTargets is not null)
        {
            foreach (var spec in retiredSpec.RegistryTargets)
            {
                var resolvedSubKey = RegistryEngine.ResolveSubKey(spec.SubKey, userSidOverride);
                allowed.Add(spec with { SubKey = resolvedSubKey });
            }
        }

        if (HistoricalRegistryTargetsById.TryGetValue(rec.Id, out var historical))
        {
            foreach (var spec in historical)
            {
                var resolvedSubKey = RegistryEngine.ResolveSubKey(spec.SubKey, userSidOverride);
                allowed.Add(spec with { SubKey = resolvedSubKey });
            }
        }

        if (allowed.Count == 0)
            throw new InvalidDataException($"Catalog item '{rec.Id}' defines no allowed registry operations.");

        foreach (var op in rec.Operations ?? [])
        {
            if (!op.Changed)
                continue;

            if (string.IsNullOrWhiteSpace(op.Hive)
                || (!op.Hive.Equals("HKCU", StringComparison.OrdinalIgnoreCase)
                    && !op.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains unsupported registry hive '{op.Hive}'.");
            }

            ValidateRegistrySubKeyFormat(rec.Id, op.SubKey, "SubKey");
            if (op.ValueName is null || ContainsControlOrNul(op.ValueName))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains an invalid registry value name.");

            if (!string.IsNullOrEmpty(op.FullPath))
            {
                var expectedFullPath = $"{op.Hive}:\\{op.SubKey}\\{op.ValueName}";
                if (!string.Equals(op.FullPath, expectedFullPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' has inconsistent registry FullPath '{op.FullPath}' (expected '{expectedFullPath}').");
            }

            ValidateRegistryAncestorSubKey(rec.Id, op.SubKey, op.ExistingAncestorSubKey, "ExistingAncestorSubKey");

            AllowedRegistryTarget? matched = null;
            foreach (var spec in allowed)
            {
                if (string.Equals(op.Hive, spec.Hive, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(op.SubKey, spec.SubKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(op.ValueName, spec.ValueName, StringComparison.OrdinalIgnoreCase))
                {
                    matched = spec;
                    break;
                }
            }

            if (matched is null)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' targets unauthorized registry value '{op.Hive}:\\{op.SubKey}\\{op.ValueName}'.");

            ValidateWritableRegistryKindAndValue(rec.Id, op.AppliedKind, op.AppliedValue, "AppliedKind", matched.Value.ValueKind);
            if (op.ValueExistedBefore)
            {
                if (!op.KeyExistedBefore)
                    throw new InvalidDataException($"Snapshot item '{rec.Id}' marks registry value '{op.Hive}:\\{op.SubKey}\\{op.ValueName}' as existing before Apply while KeyExistedBefore is false.");
                ValidateWritableRegistryKindAndValue(rec.Id, op.OriginalKind, op.OriginalValue, "OriginalKind", expectedKind: null);
            }
        }
    }

    private static void ValidateScheduledTaskItem(
        AppliedItemRecord rec,
        CatalogItem? catalogItem,
        RetiredItemSpec? retiredSpec)
    {
        string expectedScope = catalogItem?.Scope ?? retiredSpec!.Scope;
        bool expectedLocalSystem = string.Equals(expectedScope, "LocalSystem", StringComparison.OrdinalIgnoreCase);
        bool actualLocalSystem = string.Equals(rec.Scope, "LocalSystem", StringComparison.OrdinalIgnoreCase);
        if (expectedLocalSystem != actualLocalSystem)
            throw new InvalidDataException($"Snapshot item '{rec.Id}' has scope '{rec.Scope}', expected '{expectedScope}'.");

        var allowed = new List<AllowedTaskTarget>();
        if (catalogItem?.TaskOperations is not null)
        {
            foreach (var spec in catalogItem.TaskOperations)
            {
                if (spec is not null)
                    allowed.Add(new AllowedTaskTarget(spec.TaskPath, spec.TaskName));
            }
        }
        if (retiredSpec?.TaskTargets is not null)
            allowed.AddRange(retiredSpec.TaskTargets);

        if (allowed.Count == 0)
            throw new InvalidDataException($"Catalog item '{rec.Id}' defines no allowed scheduled-task operations.");

        foreach (var t in rec.TaskOperations ?? [])
        {
            if (!t.Changed)
                continue;

            if (string.IsNullOrWhiteSpace(t.TaskPath)
                || ContainsControlOrNul(t.TaskPath)
                || ContainsWildcard(t.TaskPath)
                || HasRelativePathSegment(t.TaskPath))
            {
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains an invalid scheduled-task path '{t.TaskPath}'.");
            }

            if (string.IsNullOrWhiteSpace(t.TaskName)
                || ContainsControlOrNul(t.TaskName)
                || ContainsWildcard(t.TaskName)
                || t.TaskName.IndexOfAny(['\\', '/']) >= 0)
            {
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains an invalid scheduled-task name '{t.TaskName}'.");
            }

            var normPath = ScheduledTaskEngine.NormalizeTaskPath(t.TaskPath);
            var expectedFullPath = normPath + t.TaskName;
            if (!string.Equals(t.FullPath, expectedFullPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Snapshot item '{rec.Id}' has inconsistent scheduled-task FullPath '{t.FullPath}' (expected '{expectedFullPath}').");
            }

            bool matched = false;
            foreach (var spec in allowed)
            {
                var specNormPath = ScheduledTaskEngine.NormalizeTaskPath(spec.TaskPath);
                if (!string.Equals(normPath, specNormPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (expectedLocalSystem && !string.Equals(t.TaskPath, spec.TaskPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ScheduledTaskEngine.WildcardMatch(t.TaskName, spec.TaskName))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' targets unauthorized scheduled task '{expectedFullPath}'.");
        }
    }

    private static void ValidateOptionalFeatureItem(AppliedItemRecord rec, CatalogItem? catalogItem)
    {
        var specs = catalogItem?.FeatureOperations;
        if (specs is null || specs.Count == 0)
            throw new InvalidDataException($"Catalog item '{rec.Id}' defines no allowed optional-feature operations.");

        foreach (var f in rec.FeatureOperations ?? [])
        {
            if (!f.Changed)
                continue;

            if (string.IsNullOrWhiteSpace(f.FeatureName)
                || ContainsControlOrNul(f.FeatureName)
                || ContainsWildcard(f.FeatureName))
            {
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains an invalid optional-feature name '{f.FeatureName}'.");
            }

            bool matched = specs.Any(s =>
                s is not null && string.Equals(s.FeatureName, f.FeatureName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(s.DesiredState, f.AppliedState, StringComparison.OrdinalIgnoreCase));
            if (!f.ExistedBefore || f.OriginalState is not ("Enabled" or "EnablePending" or "Disabled" or "DisablePending") ||
                OptionalFeatureEngine.StatesEquivalent(f.OriginalState, f.AppliedState))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has an invalid optional feature transition.");
            if (!matched)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' targets unauthorized optional feature '{f.FeatureName}'.");
        }
    }

    private static void ValidateStartPinsItem(
        AppliedItemRecord rec,
        string validatedRunDir,
        string? currentUserStartBinOverride,
        string? defaultProfileStartBinOverride)
    {
        var sp = rec.StartPinsRecord;
        if (sp is null || !sp.Changed)
            return;

        string expectedUserBin = NormalizeExpectedLocalFilePath(
            currentUserStartBinOverride ?? StartMenuPinsEngine.GetCurrentUserStartBinPath(),
            "current-user start2.bin");
        string expectedDefaultBin = NormalizeExpectedLocalFilePath(
            defaultProfileStartBinOverride ?? StartMenuPinsEngine.GetDefaultProfileStartBinPath(),
            "Default profile start2.bin");

        string savedUserBin = NormalizeUntrustedLocalFilePath(sp.UserStartBinPath, $"Snapshot item '{rec.Id}' UserStartBinPath");
        if (!string.Equals(savedUserBin, expectedUserBin, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Snapshot item '{rec.Id}' UserStartBinPath '{sp.UserStartBinPath}' does not match current user destination '{expectedUserBin}'.");
        }

        InspectStartPinsTargetFilePath(expectedUserBin, "current-user start2.bin");

        if (sp.DefaultBinWritten)
        {
            string savedDefaultBin = NormalizeUntrustedLocalFilePath(sp.DefaultStartBinPath, $"Snapshot item '{rec.Id}' DefaultStartBinPath");
            if (!string.Equals(savedDefaultBin, expectedDefaultBin, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Snapshot item '{rec.Id}' DefaultStartBinPath '{sp.DefaultStartBinPath}' does not match Default profile destination '{expectedDefaultBin}'.");
            }

            InspectStartPinsTargetFilePath(expectedDefaultBin, "Default profile start2.bin");
        }
        else if (!string.IsNullOrWhiteSpace(sp.DefaultStartBinPath))
        {
            string savedDefaultBin = NormalizeUntrustedLocalFilePath(sp.DefaultStartBinPath, $"Snapshot item '{rec.Id}' DefaultStartBinPath");
            if (!string.Equals(savedDefaultBin, expectedDefaultBin, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Snapshot item '{rec.Id}' DefaultStartBinPath '{sp.DefaultStartBinPath}' does not match Default profile destination '{expectedDefaultBin}'.");
            }
        }

        string expectedUserBackup = Path.Combine(validatedRunDir, UserStartBackupFileName);
        if (sp.UserBinExistedBefore)
        {
            if (string.IsNullOrWhiteSpace(sp.BackupFilePath))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' is missing BackupFilePath for existing user start2.bin.");

            string savedUserBackup = NormalizeUntrustedLocalFilePath(sp.BackupFilePath, $"Snapshot item '{rec.Id}' BackupFilePath");
            if (!string.Equals(savedUserBackup, expectedUserBackup, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Snapshot item '{rec.Id}' BackupFilePath '{sp.BackupFilePath}' must be '{expectedUserBackup}'.");
            }

            if (!IsValidHexSha256(sp.OriginalUserBinSha256))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has an invalid OriginalUserBinSha256.");

            InspectRegularFileNoFollowIfExists(expectedUserBackup, "user start2.bin backup");
        }
        else if (!string.IsNullOrWhiteSpace(sp.BackupFilePath))
        {
            throw new InvalidDataException($"Snapshot item '{rec.Id}' specifies BackupFilePath even though UserBinExistedBefore is false.");
        }

        string expectedDefaultBackup = Path.Combine(validatedRunDir, DefaultStartBackupFileName);
        // Older snapshots have neither field. The Start engine reports a local
        // non-overridable conflict for them and leaves unrelated items recoverable.
        if (sp.DefaultBinWritten && sp.DefaultBinExistedBefore &&
            (sp.DefaultBackupFilePath is not null || sp.OriginalDefaultBinSha256 is not null))
        {
            if (string.IsNullOrWhiteSpace(sp.DefaultBackupFilePath))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' is missing DefaultBackupFilePath for existing Default profile start2.bin.");

            string savedDefaultBackup = NormalizeUntrustedLocalFilePath(sp.DefaultBackupFilePath, $"Snapshot item '{rec.Id}' DefaultBackupFilePath");
            if (!string.Equals(savedDefaultBackup, expectedDefaultBackup, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Snapshot item '{rec.Id}' DefaultBackupFilePath '{sp.DefaultBackupFilePath}' must be '{expectedDefaultBackup}'.");
            }

            if (!IsValidHexSha256(sp.OriginalDefaultBinSha256))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has an invalid OriginalDefaultBinSha256.");

            InspectRegularFileNoFollowIfExists(expectedDefaultBackup, "Default profile start2.bin backup");
        }
        else if (!string.IsNullOrWhiteSpace(sp.DefaultBackupFilePath))
        {
            throw new InvalidDataException($"Snapshot item '{rec.Id}' specifies DefaultBackupFilePath even though Default profile backup is not applicable.");
        }

        ValidateRegistryAncestorSubKey(rec.Id, StartMenuPinsEngine.PolicySubKey, sp.PolicyExistingAncestor, "PolicyExistingAncestor");
        ValidateRegistryAncestorSubKey(rec.Id, StartMenuPinsEngine.MarkerSubKey, sp.MarkerExistingAncestor, "MarkerExistingAncestor");

        if (sp.PolicyValueExistedBefore)
        {
            if (!sp.PolicyKeyExistedBefore)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' marks ConfigureStartPins policy value as existing before Apply while PolicyKeyExistedBefore is false.");
            ValidateWritableRegistryKindAndValue(rec.Id, sp.PolicyOriginalKind, sp.PolicyOriginalValue, "PolicyOriginalKind", expectedKind: null);
        }
        if (sp.MarkerValueExistedBefore)
        {
            if (!sp.MarkerKeyExistedBefore)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' marks StartPinsCleared marker value as existing before Apply while MarkerKeyExistedBefore is false.");
            ValidateWritableRegistryKindAndValue(rec.Id, sp.MarkerOriginalKind, sp.MarkerOriginalValue, "MarkerOriginalKind", expectedKind: null);
        }
    }

    private static void ValidateSystemFolderItem(AppliedItemRecord rec)
    {
        try
        {
            _ = SystemFolderEngine.FolderName(rec.Id);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException($"Snapshot item '{rec.Id}' is not an allowed system-folder target.", ex);
        }

        var snap = rec.SystemFolderRecord;
        if (snap is null || !snap.Changed
            || !snap.BeforeAttributes.HasValue
            || !snap.AfterAttributes.HasValue
            || string.IsNullOrWhiteSpace(snap.VolumeSerialNumber)
            || string.IsNullOrWhiteSpace(snap.FileId)
            || !snap.CreationTimeUtcTicks.HasValue)
        {
            throw new InvalidDataException($"Snapshot item '{rec.Id}' is missing required system-folder attributes or file identity.");
        }

        uint beforeAttrs = snap.BeforeAttributes.Value;
        uint afterAttrs = snap.AfterAttributes.Value;
        if ((beforeAttrs ^ afterAttrs) != FILE_ATTRIBUTE_HIDDEN || (beforeAttrs & FILE_ATTRIBUTE_HIDDEN) != 0)
            throw new InvalidDataException($"Snapshot item '{rec.Id}' does not describe adding only FileAttributes.Hidden.");
    }

    private static void ValidateAccessibilityShortcutsItem(AppliedItemRecord rec)
    {
        if (!string.Equals(rec.Id, AccessibilityShortcutsEngine.ItemId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Snapshot item '{rec.Id}' is not the allowed accessibility-shortcuts item.");

        var snap = rec.AccessibilityShortcutsRecord;
        if (snap is null || !snap.Changed || snap.Files is null || snap.Files.Count == 0)
            throw new InvalidDataException($"Snapshot item '{rec.Id}' is missing recorded accessibility shortcut entries.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int modifiedCount = 0;

        foreach (var entry in snap.Files)
        {
            if (!AccessibilityShortcutsEngine.TryGetCanonicalTargetFileName(entry.FileName, out var canonicalName))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains unauthorized accessibility shortcut name '{entry.FileName}'.");

            if (!seen.Add(canonicalName))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' contains duplicate accessibility shortcut entry '{canonicalName}'.");

            if (!entry.Modified)
                continue;

            modifiedCount++;
            if (!entry.ExistedBefore)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' marks '{canonicalName}' as modified even though ExistedBefore is false.");

            if (!IsValidHexSha256(entry.Sha256))
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has invalid SHA-256 metadata for '{canonicalName}'.");

            if (!entry.BeforeAttributes.HasValue || !entry.AfterAttributes.HasValue)
                throw new InvalidDataException($"Snapshot item '{rec.Id}' has incomplete attribute metadata for '{canonicalName}'.");

            if (entry.BeforeAttributes.HasValue && entry.AfterAttributes.HasValue)
            {
                uint beforeNorm = entry.BeforeAttributes.Value & AccessibilityModifiableAttributeMask;
                uint afterNorm = entry.AfterAttributes.Value & AccessibilityModifiableAttributeMask;
                if ((beforeNorm & FILE_ATTRIBUTE_HIDDEN) != 0 || (beforeNorm ^ afterNorm) != FILE_ATTRIBUTE_HIDDEN)
                {
                    throw new InvalidDataException(
                        $"Snapshot item '{rec.Id}' for '{canonicalName}' does not describe adding only FileAttributes.Hidden.");
                }
            }
        }

        if (modifiedCount == 0)
            throw new InvalidDataException($"Snapshot item '{rec.Id}' is marked changed but contains no modified accessibility shortcuts.");
    }

    private static void ValidateRegistrySubKeyFormat(string itemId, string? subKey, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(subKey)
            || ContainsControlOrNul(subKey)
            || subKey.Contains('/')
            || subKey.StartsWith('\\')
            || subKey.EndsWith('\\')
            || subKey.Contains(@"\\", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Snapshot item '{itemId}' has invalid registry {fieldName} '{subKey}'.");
        }
    }

    private static void ValidateRegistryAncestorSubKey(string itemId, string targetSubKey, string? ancestorSubKey, string fieldName)
    {
        if (string.IsNullOrEmpty(ancestorSubKey))
            return;

        if (ContainsControlOrNul(ancestorSubKey)
            || ancestorSubKey.Contains('/')
            || ancestorSubKey.Contains(@"\\", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Snapshot item '{itemId}' has invalid {fieldName} '{ancestorSubKey}'.");
        }

        var normTarget = targetSubKey.Trim('\\');
        var normAncestor = ancestorSubKey.Trim('\\');
        if (normAncestor.Length == 0)
            return;

        bool isEqualOrPrefix = normTarget.Equals(normAncestor, StringComparison.OrdinalIgnoreCase)
            || normTarget.StartsWith(normAncestor + "\\", StringComparison.OrdinalIgnoreCase);
        if (!isEqualOrPrefix)
        {
            throw new InvalidDataException(
                $"Snapshot item '{itemId}' has {fieldName} '{ancestorSubKey}' that is not an ancestor of '{targetSubKey}'.");
        }
    }

    private static void ValidateWritableRegistryKindAndValue(
        string itemId,
        string? kindName,
        string? serializedValue,
        string fieldName,
        string? expectedKind)
    {
        if (string.IsNullOrWhiteSpace(kindName))
            throw new InvalidDataException($"Snapshot item '{itemId}' is missing registry {fieldName}.");

        RegistryValueKind parsedKind;
        try
        {
            parsedKind = RegistryEngine.ParseKind(kindName);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"Snapshot item '{itemId}' has unsupported registry {fieldName} '{kindName}'.", ex);
        }

        if (parsedKind is RegistryValueKind.None or RegistryValueKind.Unknown)
            throw new InvalidDataException($"Snapshot item '{itemId}' has non-writable registry {fieldName} '{kindName}'.");

        if (expectedKind is not null && !string.Equals(kindName, expectedKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Snapshot item '{itemId}' has registry {fieldName} '{kindName}', expected '{expectedKind}'.");
        }

        if (serializedValue is null)
            throw new InvalidDataException($"Snapshot item '{itemId}' is missing the value for {fieldName}.");
        switch (parsedKind)
        {
            case RegistryValueKind.DWord:
            case RegistryValueKind.QWord:
                if (!long.TryParse(serializedValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ||
                    (parsedKind == RegistryValueKind.DWord && (number < int.MinValue || number > int.MaxValue)))
                    throw new InvalidDataException($"Snapshot item '{itemId}' has malformed numeric value for {fieldName} '{kindName}'.");
                break;
            case RegistryValueKind.Binary:
                try
                {
                    _ = Convert.FromBase64String(serializedValue);
                }
                catch (FormatException ex)
                {
                    throw new InvalidDataException($"Snapshot item '{itemId}' has malformed Base64 value for {fieldName} 'Binary'.", ex);
                }
                break;
        }
    }

    private static string ValidateAndNormalizeRunDir(string runDir)
    {
        string fullRunDir = NormalizeExpectedLocalDirPath(runDir, "snapshot run directory");
        InspectDirectoryPathTreeNoFollow(fullRunDir, mustExist: true, "snapshot run directory");
        return fullRunDir;
    }

    private static string NormalizeExpectedLocalDirPath(string rawPath, string label)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || ContainsControlOrNul(rawPath))
            throw new InvalidDataException($"Resolved {label} path is empty or invalid.");

        if (rawPath.StartsWith(@"\\", StringComparison.Ordinal)
            || rawPath.StartsWith("//", StringComparison.Ordinal)
            || rawPath.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Resolved {label} cannot be a UNC or device path.");
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"Resolved {label} path '{rawPath}' is invalid: {ex.Message}", ex);
        }

        if (full.Length < 4 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            throw new InvalidDataException($"Resolved {label} must reside on a local drive.");

        return full;
    }

    private static string NormalizeExpectedLocalFilePath(string rawPath, string label)
    {
        string full = NormalizeExpectedLocalDirPath(rawPath, label);
        if (full.IndexOf(':', 2) >= 0)
            throw new InvalidDataException($"Resolved {label} path contains an alternate data stream.");
        return full;
    }

    private static string NormalizeUntrustedLocalFilePath(string? rawPath, string label)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new InvalidDataException($"{label} is missing.");

        if (ContainsControlOrNul(rawPath))
            throw new InvalidDataException($"{label} contains invalid control characters.");

        if (rawPath.StartsWith(@"\\", StringComparison.Ordinal)
            || rawPath.StartsWith("//", StringComparison.Ordinal)
            || rawPath.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{label} cannot use UNC or device path syntax.");
        }

        if (rawPath.Length < 4 || !char.IsAsciiLetter(rawPath[0]) || rawPath[1] != ':' || (rawPath[2] != '\\' && rawPath[2] != '/'))
            throw new InvalidDataException($"{label} must be an absolute local drive path.");

        if (rawPath.IndexOf(':', 2) >= 0)
            throw new InvalidDataException($"{label} cannot contain alternate data stream syntax.");

        var slashNormalized = rawPath.Replace('/', '\\');
        if (slashNormalized.EndsWith('\\'))
            throw new InvalidDataException($"{label} must reference a file, not a directory.");

        var rawSegments = slashNormalized[3..].Split('\\');
        if (rawSegments.Length == 0)
            throw new InvalidDataException($"{label} must reference a file under a local drive.");

        foreach (var seg in rawSegments)
        {
            if (string.IsNullOrEmpty(seg)
                || seg is "." or ".."
                || seg[^1] == '.'
                || seg[^1] == ' ')
            {
                throw new InvalidDataException($"{label} contains unsafe or non-canonical path segment '{seg}'.");
            }
        }

        string full;
        try
        {
            full = Path.GetFullPath(slashNormalized);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"{label} is not a valid Windows file path: {ex.Message}", ex);
        }

        if (!string.Equals(full, slashNormalized, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{label} is not in canonical form.");

        return full;
    }

    private static void InspectStartPinsTargetFilePath(string fullFilePath, string label)
    {
        var parentDir = Path.GetDirectoryName(fullFilePath);
        if (string.IsNullOrEmpty(parentDir))
            throw new InvalidDataException($"Cannot determine parent directory for {label}.");

        if (!InspectDirectoryPathTreeNoFollow(parentDir, mustExist: false, $"{label} directory"))
            return;

        InspectRegularFileNoFollowIfExists(fullFilePath, label);
    }

    private static bool InspectDirectoryPathTreeNoFollow(string fullDirPath, bool mustExist, string label)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(fullDirPath);
        var segments = trimmed[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = trimmed[..2];

        for (int i = 0; i < segments.Length; i++)
        {
            current = current + "\\" + segments[i];
            uint attrs = GetFileAttributesW(ToExtendedPath(current));
            if (attrs == INVALID_FILE_ATTRIBUTES)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                {
                    if (mustExist)
                        throw new IOException($"Expected {label} segment '{current}' does not exist.");
                    return false;
                }

                throw new IOException(
                    $"Cannot inspect {label} segment '{current}' (Win32 error {err}).",
                    new Win32Exception(err));
            }

            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                throw new IOException($"Refusing to traverse reparse point at '{current}' for {label}.");

            if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
                throw new IOException($"Expected directory at '{current}' for {label}, found a non-directory entry.");
        }

        return true;
    }

    private static void InspectRegularFileNoFollowIfExists(string fullFilePath, string label)
    {
        var extPath = ToExtendedPath(fullFilePath);
        uint attrs = GetFileAttributesW(extPath);
        if (attrs == INVALID_FILE_ATTRIBUTES)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                return;

            throw new IOException(
                $"Cannot inspect {label} '{fullFilePath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            throw new IOException($"Refusing to use reparse point at '{fullFilePath}' for {label}.");

        if ((attrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
            throw new IOException($"Expected file at '{fullFilePath}' for {label}, found a directory.");

        using var handle = CreateFileW(
            extPath,
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                return;

            throw new IOException(
                $"Cannot open {label} '{fullFilePath}' for verification (Win32 error {err}).",
                new Win32Exception(err));
        }

        if (!GetFileInformationByHandleEx(handle, FileBasicInfo, out FILE_BASIC_INFO basic, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"Cannot query attributes of {label} '{fullFilePath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if ((basic.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            throw new IOException($"Refusing to use reparse point at '{fullFilePath}' for {label}.");

        if ((basic.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            throw new IOException($"Expected file at '{fullFilePath}' for {label}, found a directory.");

        if (!GetFileInformationByHandleEx(handle, FileStandardInfo, out FILE_STANDARD_INFO std, (uint)Unsafe.SizeOf<FILE_STANDARD_INFO>()))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException(
                $"Cannot query file info of {label} '{fullFilePath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if (std.Directory != 0)
            throw new IOException($"Expected file at '{fullFilePath}' for {label}, found a directory.");

        if (std.NumberOfLinks != 1)
            throw new IOException($"Refusing to use hardlinked file ({std.NumberOfLinks} links) at '{fullFilePath}' for {label}.");
    }

    private static bool ContainsControlOrNul(string s)
    {
        foreach (char c in s)
        {
            if (c == '\0' || char.IsControl(c))
                return true;
        }
        return false;
    }

    private static bool ContainsWildcard(string s)
        => s.Contains('*') || s.Contains('?');

    private static bool HasRelativePathSegment(string path)
    {
        var normalized = path.Replace('/', '\\');
        foreach (var seg in normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg is "." or "..")
                return true;
        }
        return false;
    }

    private static bool IsValidHexSha256(string? sha256)
        => sha256 is { Length: 64 }
           && sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    private static string ToExtendedPath(string fullPath)
        => fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullPath : @"\\?\" + fullPath;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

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
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        out FILE_BASIC_INFO lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        out FILE_STANDARD_INFO lpFileInformation,
        uint dwBufferSize);
}
