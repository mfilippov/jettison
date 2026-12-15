using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jettison.Core;

public sealed class CatalogDocument
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("items")] public List<CatalogItem> Items { get; set; } = [];
}

public sealed class ProfilesDocument
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("profiles")] public List<ProfileDefinition> Profiles { get; set; } = [];
}

public sealed class ProfileDefinition
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("categories")] public List<string>? Categories { get; set; }
    [JsonPropertyName("items")] public List<string>? Items { get; set; }
}

public sealed class PresetDocument
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = [];
}

public sealed class SourceProvenance
{
    [JsonPropertyName("repo")] public string Repo { get; set; } = "";
    [JsonPropertyName("commit")] public string Commit { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("license")] public string License { get; set; } = "";
}

public sealed class RegistryOperationSpec
{
    [JsonPropertyName("hive")] public string Hive { get; set; } = "HKCU";
    [JsonPropertyName("subKey")] public string SubKey { get; set; } = "";
    [JsonPropertyName("valueName")] public string ValueName { get; set; } = "";
    [JsonPropertyName("valueKind")] public string ValueKind { get; set; } = "DWord";
    [JsonPropertyName("desiredValue")] public JsonElement DesiredValue { get; set; }

    [JsonIgnore] public string FullPath => $"{Hive}:\\{SubKey}\\{ValueName}";
}

public sealed class ScheduledTaskOperationSpec
{
    [JsonPropertyName("taskPath")] public string TaskPath { get; set; } = "\\";
    [JsonPropertyName("taskName")] public string TaskName { get; set; } = "";
    [JsonPropertyName("desiredState")] public string DesiredState { get; set; } = "Disabled";

    [JsonIgnore] public string FullPath => $"{ScheduledTaskEngine.NormalizeTaskPath(TaskPath)}{TaskName}";
}

public sealed class OptionalFeatureOperationSpec
{
    [JsonPropertyName("featureName")] public string FeatureName { get; set; } = "";
    [JsonPropertyName("desiredState")] public string DesiredState { get; set; } = "Disabled";
}

public sealed class WindowsCapabilityOperationSpec
{
    [JsonPropertyName("capabilityPattern")] public string CapabilityPattern { get; set; } = "";
    [JsonPropertyName("desiredState")] public string DesiredState { get; set; } = "NotPresent";
}

public sealed class CatalogItem
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("risk")] public string Risk { get; set; } = "low";
    [JsonPropertyName("scope")] public string Scope { get; set; } = "";
    [JsonPropertyName("requiresElevation")] public bool RequiresElevation { get; set; }
    [JsonPropertyName("supportedEditions")] public List<string> SupportedEditions { get; set; } = ["All"];
    [JsonPropertyName("architectures")] public List<string> Architectures { get; set; } = ["Arm64", "X64"];
    [JsonPropertyName("minBuild")] public int MinBuild { get; set; } = 22000;
    [JsonPropertyName("rebootRequirement")] public string RebootRequirement { get; set; } = "None";
    [JsonPropertyName("rollbackMethod")] public string RollbackMethod { get; set; } = "";
    [JsonPropertyName("rollbackNotes")] public string RollbackNotes { get; set; } = "";
    [JsonPropertyName("source")] public SourceProvenance? Source { get; set; }

    // Registry-specific
    [JsonPropertyName("operations")] public List<RegistryOperationSpec>? Operations { get; set; }

    // ScheduledTask-specific
    [JsonPropertyName("taskOperations")] public List<ScheduledTaskOperationSpec>? TaskOperations { get; set; }

    // OptionalFeature-specific (DISM)
    [JsonPropertyName("featureOperations")] public List<OptionalFeatureOperationSpec>? FeatureOperations { get; set; }

    // WindowsCapability-specific (DISM Features on Demand)
    [JsonPropertyName("capabilityOperations")] public List<WindowsCapabilityOperationSpec>? CapabilityOperations { get; set; }

    // Appx-specific
    [JsonPropertyName("packageName")] public string? PackageName { get; set; }
    [JsonPropertyName("removeCurrentUser")] public bool RemoveCurrentUser { get; set; }
    [JsonPropertyName("removeProvisioned")] public bool RemoveProvisioned { get; set; }
    [JsonPropertyName("storeId")] public string? StoreId { get; set; }
    [JsonPropertyName("wingetId")] public string? WinGetId { get; set; }
}

public sealed class OsInfo
{
    public string ProductName { get; set; } = "";
    public string EditionId { get; set; } = "";
    public string DisplayVersion { get; set; } = "";
    public int Build { get; set; }
    public int UBR { get; set; }
    public string BuildString { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string User { get; set; } = "";
    public string? UserSid { get; set; }
    public bool IsElevated { get; set; }
    public bool IsLocalSystem { get; set; }
}

public sealed class RegistryValueSnapshot
{
    public string Hive { get; set; } = "";
    public string SubKey { get; set; } = "";
    public string FullPath { get; set; } = "";
    public string ValueName { get; set; } = "";
    public bool KeyExists { get; set; }
    public string ExistingAncestorSubKey { get; set; } = "";
    public bool ValueExists { get; set; }
    public string Kind { get; set; } = "None";
    public string? ValueSerialized { get; set; }
    public long? IntValue { get; set; }
}

public sealed class RegistryOpScanResult
{
    public string Path { get; set; } = "";
    public bool KeyExists { get; set; }
    public bool ValueExists { get; set; }
    public string CurrentKind { get; set; } = "None";
    public string? CurrentValue { get; set; }
    public string DesiredKind { get; set; } = "DWord";
    public string DesiredValue { get; set; } = "";
    public bool Compliant { get; set; }
    public bool ManagedByMdm { get; set; }
    public string? MdmProvider { get; set; }
}

public sealed class AppxItemState
{
    public bool ProvisioningUnknown { get; set; }
    public string PackageName { get; set; } = "";
    public bool CurrentUserInstalled { get; set; }
    public string? CurrentUserFullName { get; set; }
    public string? CurrentUserFamilyName { get; set; }
    public string? CurrentUserVersion { get; set; }
    public string? CurrentUserLocation { get; set; }
    public bool ProvisionedInstalled { get; set; }
    public string? ProvisionedPackageName { get; set; }
    public string? ProvisionedVersion { get; set; }
    public bool StagedForAllUsers { get; set; }
    public string? AppDataPath { get; set; }
    public bool AppDataExists { get; set; }
}

public sealed class ScheduledTaskLiveInfo
{
    public string TaskPath { get; set; } = "\\";
    public string TaskName { get; set; } = "";
    public string State { get; set; } = "Unknown";
}

public sealed class ScheduledTaskScanResult
{
    public string TaskPath { get; set; } = "\\";
    public string TaskName { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool Exists { get; set; }
    public string CurrentState { get; set; } = "Missing";
    public string DesiredState { get; set; } = "Disabled";
    public bool Compliant { get; set; }
}

public sealed class AppliedTaskOpRecord
{
    public string TaskPath { get; set; } = "\\";
    public string TaskName { get; set; } = "";
    public string FullPath { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Changed { get; set; }
    public bool ExistedBefore { get; set; }
    public string OriginalState { get; set; } = "Missing";
    public string AppliedState { get; set; } = "Disabled";
}

public sealed class OptionalFeatureLiveInfo
{
    public string FeatureName { get; set; } = "";
    public string State { get; set; } = "Unknown";
}

public sealed class OptionalFeatureScanResult
{
    public string FeatureName { get; set; } = "";
    public bool Exists { get; set; }
    public string CurrentState { get; set; } = "NotPresent";
    public string DesiredState { get; set; } = "Disabled";
    public bool Compliant { get; set; }
}

public sealed class AppliedFeatureOpRecord
{
    public string FeatureName { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Changed { get; set; }
    public bool ExistedBefore { get; set; }
    public string OriginalState { get; set; } = "NotPresent";
    public string AppliedState { get; set; } = "Disabled";
}

public sealed class WindowsCapabilityLiveInfo
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "Unknown";
}

public sealed class WindowsCapabilityScanResult
{
    public string CapabilityPattern { get; set; } = "";
    public string FullName { get; set; } = "";
    public bool Exists { get; set; }
    public string CurrentState { get; set; } = "NotPresent";
    public string DesiredState { get; set; } = "NotPresent";
    public bool Compliant { get; set; }
}

public sealed class AppliedCapabilityOpRecord
{
    public string CapabilityPattern { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Changed { get; set; }
    public bool ExistedBefore { get; set; }
    public string OriginalState { get; set; } = "NotPresent";
    public string AppliedState { get; set; } = "NotPresent";
}

public sealed class StartPinsState
{
    public string UserStartBinPath { get; set; } = "";
    public bool UserStartBinExists { get; set; }
    public long UserStartBinSize { get; set; }
    public string? UserStartBinSha256 { get; set; }
    public string DefaultStartBinPath { get; set; } = "";
    public bool DefaultStartBinExists { get; set; }
    public bool PolicyConfigured { get; set; }
    public bool ClearedMarkerSet { get; set; }
    public bool Compliant { get; set; }
}

public sealed class AppliedStartPinsRecord
{
    public string UserStartBinPath { get; set; } = "";
    public string DefaultStartBinPath { get; set; } = "";
    public string? BackupFilePath { get; set; }
    public bool Changed { get; set; }
    public string Status { get; set; } = "";
    public bool UserBinExistedBefore { get; set; }
    public long OriginalUserBinSize { get; set; }
    public string? OriginalUserBinSha256 { get; set; }
    public bool DefaultBinExistedBefore { get; set; }
    public bool DefaultBinWritten { get; set; }
    public string? DefaultBackupFilePath { get; set; }
    public string? OriginalDefaultBinSha256 { get; set; }
    public bool PolicyKeyExistedBefore { get; set; }
    public string PolicyExistingAncestor { get; set; } = "";
    public bool PolicyValueExistedBefore { get; set; }
    public string PolicyOriginalKind { get; set; } = "None";
    public string? PolicyOriginalValue { get; set; }
    public bool MarkerKeyExistedBefore { get; set; }
    public string MarkerExistingAncestor { get; set; } = "";
    public bool MarkerValueExistedBefore { get; set; }
    public string MarkerOriginalKind { get; set; } = "None";
    public string? MarkerOriginalValue { get; set; }
}

internal sealed class OneDriveScanBreakdown
{
    internal HashSet<string> EligiblePaths { get; init; } = [];
    internal Dictionary<string, long> EligibleLogs { get; init; } = [];
    public bool VersionDirExists { get; init; }
    public int VersionEligibleFileCount { get; init; }
    public long VersionEligibleBytes { get; init; }
    public string? VersionError { get; init; }
    public string SetupLogsDirPath { get; init; } = "";
    public bool SetupLogsDirExists { get; init; }
    public int SetupLogsEligibleFileCount { get; init; }
    public long SetupLogsEligibleBytes { get; init; }
    public string? SetupLogsError { get; init; }
}

public sealed class OneDriveState
{
    public bool UninstallKeyPresent { get; set; }
    public string? UninstallKeyPath { get; set; }
    public string? InstalledVersion { get; set; }
    public string OneDriveExePath { get; set; } = "";
    public bool OneDriveExeExists { get; set; }
    public string SetupExePath { get; set; } = "";
    public bool SetupExeExists { get; set; }
    public bool SetupRunning { get; set; }
    public bool ClientRunning { get; set; }
    public bool MachineInstalled { get; set; }
    public bool Installed { get; set; }
    public string ResidueDirPath { get; set; } = "";
    public bool ResidueDirExists { get; set; }
    public int ResidueEligibleFileCount { get; set; }
    public long ResidueEligibleBytes { get; set; }
    public int ResiduePreservedMismatchCount { get; set; }
    public string? ResidueBlockedReason { get; set; }
    public string? ResidueError { get; set; }
    public bool Compliant { get; set; }

    [JsonIgnore]
    internal OneDriveScanBreakdown? ScanBreakdown { get; set; }
}

public sealed class AppliedOneDriveRecord
{
    public bool Changed { get; set; }
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public bool Uninstalled { get; set; }
    public bool ResidueCleaned { get; set; }
    public string SetupExePath { get; set; } = "";
    public int? SetupExitCode { get; set; }
    public string ResidueDirPath { get; set; } = "";
    public int ResidueRemovedFileCount { get; set; }
    public long ResidueRemovedBytes { get; set; }
    public int ResiduePreservedFileCount { get; set; }
    public int ResidueFailedCount { get; set; }
    public List<string>? ResidueErrors { get; set; }
    public string? ResidueSkippedReason { get; set; }
    public OneDriveState? Before { get; set; }
    public OneDriveState? After { get; set; }
    public string WinGetId { get; set; } = OneDriveEngine.DefaultWinGetId;
    public string ReinstallCommand { get; set; } = OneDriveEngine.DefaultReinstallCommand;
}

public sealed class SystemFolderState
{
    public string Status { get; set; } = "";
    public bool Exists { get; set; }
    public bool IsDirectory { get; set; }
    public bool IsReparsePoint { get; set; }
    public bool IsEmpty { get; set; }
    public bool IsHidden { get; set; }
    public uint? Attributes { get; set; }
    public string? VolumeSerialNumber { get; set; }
    public string? FileId { get; set; }
    public long? CreationTimeUtcTicks { get; set; }
    public string? Note { get; set; }
    public bool Compliant { get; set; }
}

public sealed class AppliedSystemFolderRecord
{
    public bool Changed { get; set; }
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public uint? BeforeAttributes { get; set; }
    public uint? AfterAttributes { get; set; }
    public string? VolumeSerialNumber { get; set; }
    public string? FileId { get; set; }
    public long? CreationTimeUtcTicks { get; set; }
}

public sealed class AccessibilityShortcutScanEntry
{
    public string FileName { get; set; } = "";
    public bool Exists { get; set; }
    public string Status { get; set; } = "";
    public uint? Attributes { get; set; }
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public string? Note { get; set; }
}

public sealed class AccessibilityShortcutsState
{
    public string Status { get; set; } = "";
    public bool DirectoryExists { get; set; }
    public bool HasReparsePoint { get; set; }
    public int ReadyToHideCount { get; set; }
    public int AlreadyHiddenCount { get; set; }
    public int MissingCount { get; set; }
    public int SkippedCustomCount { get; set; }
    public List<AccessibilityShortcutScanEntry> Files { get; set; } = [];
    public string? Note { get; set; }
    public bool Compliant { get; set; }
}

public sealed class AppliedAccessibilityShortcutEntry
{
    public string FileName { get; set; } = "";
    public bool ExistedBefore { get; set; }
    public bool Modified { get; set; }
    public string Status { get; set; } = "";
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public uint? BeforeAttributes { get; set; }
    public uint? AfterAttributes { get; set; }
}

public sealed class AppliedAccessibilityShortcutsRecord
{
    public bool Changed { get; set; }
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public int HiddenCount { get; set; }
    public int AlreadyHiddenCount { get; set; }
    public int MissingCount { get; set; }
    public int SkippedCustomCount { get; set; }
    public List<AppliedAccessibilityShortcutEntry> Files { get; set; } = [];
}

public sealed class ItemScanResult
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Risk { get; set; } = "low";
    public string Scope { get; set; } = "";
    public bool RequiresElevation { get; set; }
    public bool Eligible { get; set; }
    public List<string> EligibilityNotes { get; set; } = [];
    public bool Compliant { get; set; }
    public string RebootRequirement { get; set; } = "";
    public string RollbackMethod { get; set; } = "";
    public string RollbackNotes { get; set; } = "";
    public SourceProvenance? Source { get; set; }
    public List<RegistryOpScanResult>? Operations { get; set; }
    public List<ScheduledTaskScanResult>? TaskOperations { get; set; }
    public List<OptionalFeatureScanResult>? FeatureOperations { get; set; }
    public List<WindowsCapabilityScanResult>? CapabilityOperations { get; set; }
    public StartPinsState? StartPinsState { get; set; }
    public OneDriveState? OneDriveState { get; set; }
    public SystemFolderState? SystemFolderState { get; set; }
    public AccessibilityShortcutsState? AccessibilityShortcutsState { get; set; }
    public AppxItemState? AppxState { get; set; }
}

public sealed class ScanReport
{
    public string Action { get; set; } = "Scan";
    public string? Profile { get; set; }
    public string Timestamp { get; set; } = "";
    public OsInfo OS { get; set; } = new();
    public int TotalItems { get; set; }
    public int CompliantItems { get; set; }
    public int PendingItems { get; set; }
    public List<ItemScanResult> Items { get; set; } = [];
}

public sealed class PlanTarget
{
    public string ObjectType { get; set; } = "";
    public string Target { get; set; } = "";
    public string Action { get; set; } = "";
}

public sealed class PlanItemResult
{
    // Runtime authorization from this preview. Never infer it from localized target text.
    [JsonIgnore] internal AppxRemoval AppxRemoval { get; set; }
    [JsonIgnore] internal ItemScanResult? Preview { get; init; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Risk { get; set; } = "";
    public string Scope { get; set; } = "";
    public bool RequiresElevation { get; set; }
    public List<string> SupportedEditions { get; set; } = [];
    public int MinBuild { get; set; }
    public bool Eligible { get; set; }
    public List<string> EligibilityNotes { get; set; } = [];
    public bool WillChange { get; set; }
    public string RebootRequirement { get; set; } = "";
    public string RollbackMethod { get; set; } = "";
    public string RollbackNotes { get; set; } = "";
    public SourceProvenance? Source { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EligibleResidueFileCount { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EligibleResidueBytes { get; set; }
    public List<PlanTarget> Targets { get; set; } = [];
}

public sealed class PlanReport
{
    public string Action { get; set; } = "Plan";
    public string? Profile { get; set; }
    public string Timestamp { get; set; } = "";
    public OsInfo OS { get; set; } = new();
    public int TotalItems { get; set; }
    public int WillChangeItems { get; set; }
    public List<PlanItemResult> Items { get; set; } = [];
}

public sealed class AppliedRegistryOpRecord
{
    public string Hive { get; set; } = "";
    public string SubKey { get; set; } = "";
    public string FullPath { get; set; } = "";
    public string ValueName { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Changed { get; set; }
    public bool KeyExistedBefore { get; set; }
    public string ExistingAncestorSubKey { get; set; } = "";
    public bool ValueExistedBefore { get; set; }
    public string OriginalKind { get; set; } = "None";
    public string? OriginalValue { get; set; }
    public string AppliedKind { get; set; } = "None";
    public string? AppliedValue { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PcaServiceStopped { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PcaWasRunning { get; set; }
}

public sealed class AppliedItemRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Changed { get; set; }
    public string? Reason { get; set; }
    public List<AppliedRegistryOpRecord>? Operations { get; set; }
    public List<AppliedTaskOpRecord>? TaskOperations { get; set; }
    public List<AppliedFeatureOpRecord>? FeatureOperations { get; set; }
    public List<AppliedCapabilityOpRecord>? CapabilityOperations { get; set; }
    public AppliedStartPinsRecord? StartPinsRecord { get; set; }
    public AppliedOneDriveRecord? OneDriveRecord { get; set; }
    public AppliedSystemFolderRecord? SystemFolderRecord { get; set; }
    public AppliedAccessibilityShortcutsRecord? AccessibilityShortcutsRecord { get; set; }

    // Appx-specific
    public string? PackageName { get; set; }
    public string? StoreId { get; set; }
    public string? WinGetId { get; set; }
    public bool CurrentUserRemoved { get; set; }
    public bool ProvisionedRemoved { get; set; }
    public AppxItemState? Before { get; set; }
    public AppxItemState? After { get; set; }
}

public sealed class ApplyReport
{
    public int SchemaVersion { get; set; } = 1;
    public string Action { get; set; } = "Apply";
    public string? Profile { get; set; }
    public string RunId { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public OsInfo OS { get; set; } = new();
    public bool AnyChanged { get; set; }
    public bool HasFailures { get; set; }
    public int FailedCount { get; set; }
    public string SnapshotPath { get; set; } = "";
    public string SnapshotAction { get; set; } = "";
    public List<AppliedItemRecord> Items { get; set; } = [];
}

public sealed class RollbackOpResult
{
    public bool ForceBlocked { get; set; }
    public string FullPath { get; set; } = "";
    public string Status { get; set; } = "";
    public bool ConflictOverridden { get; set; }
    public string? ExpectedKind { get; set; }
    public string? ExpectedValue { get; set; }
    public bool ActualExists { get; set; }
    public string? ActualKind { get; set; }
    public string? ActualValue { get; set; }
    public bool RestoredExisted { get; set; }
    public string? RestoredKind { get; set; }
    public string? RestoredValue { get; set; }
    public bool DeletedEmptyKey { get; set; }
    public List<string> DeletedKeys { get; set; } = [];
    public string? Message { get; set; }
}

public sealed class RollbackItemResult
{
    public bool CanForce { get; set; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public List<RollbackOpResult>? Operations { get; set; }

    // Appx-specific
    public string? PackageName { get; set; }
    public string? RollbackMethod { get; set; }
    public bool CurrentUserRemoved { get; set; }
    public bool ProvisionedRemoved { get; set; }
    public bool CurrentUserInstalledNow { get; set; }
    public bool ProvisionedInstalledNow { get; set; }
    public bool ProvisioningUnknown { get; set; }
    public bool StagedForOfflineRegister { get; set; }
    public string? StoreId { get; set; }
    public string? WinGetId { get; set; }
    public string? ReinstallCommand { get; set; }
    public string? AppDataPath { get; set; }
    public bool AppDataExistedBefore { get; set; }
    public bool AppDataExistsNow { get; set; }
    public string? Note { get; set; }
}

public sealed class RollbackReport
{
    public string Action { get; set; } = "Rollback";
    public string RunId { get; set; } = "";
    public bool DryRun { get; set; }
    public bool Force { get; set; }
    public string Timestamp { get; set; } = "";
    public OsInfo OS { get; set; } = new();
    public int ConflictCount { get; set; }
    public List<RollbackItemResult> Items { get; set; } = [];
}

public sealed class RunSummary
{
    public bool Incomplete { get; set; }
    public string DisplayId => Incomplete ? $"{RunId} (incomplete)" : RunId;
    public string RunId { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string? Profile { get; set; }
    public string BuildString { get; set; } = "";
    public int TotalItems { get; set; }
    public int ChangedItems { get; set; }
    public string SnapshotPath { get; set; } = "";
}

// Internal DTO for batched PowerShell Appx query output
internal sealed class AppxQueryResultItem
{
    public string PackageName { get; set; } = "";
    public bool CurrentUserInstalled { get; set; }
    public string? CurrentUserFullName { get; set; }
    public string? CurrentUserFamilyName { get; set; }
    public string? CurrentUserVersion { get; set; }
    public string? CurrentUserLocation { get; set; }
    public bool ProvisionedInstalled { get; set; }
    public string? ProvisionedPackageName { get; set; }
    public string? ProvisionedVersion { get; set; }
    public bool StagedForAllUsers { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CatalogDocument))]
[JsonSerializable(typeof(ProfilesDocument))]
[JsonSerializable(typeof(PresetDocument))]
[JsonSerializable(typeof(ScanReport))]
[JsonSerializable(typeof(PlanReport))]
[JsonSerializable(typeof(ApplyReport))]
[JsonSerializable(typeof(RollbackReport))]
[JsonSerializable(typeof(List<RunSummary>))]
[JsonSerializable(typeof(List<AppxQueryResultItem>))]
[JsonSerializable(typeof(List<ScheduledTaskLiveInfo>))]
[JsonSerializable(typeof(List<OptionalFeatureLiveInfo>))]
[JsonSerializable(typeof(List<WindowsCapabilityLiveInfo>))]
[JsonSerializable(typeof(List<StartupAppEntry>))]
internal partial class JettisonJsonContext : JsonSerializerContext
{
}
