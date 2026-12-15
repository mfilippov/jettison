using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Jettison.Core;

namespace Jettison.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Notify([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CatalogItemVm : ObservableObject
{
    private bool _isSelected;

    public CatalogItemVm(ItemScanResult scan)
    {
        Scan = scan;
        _isSelected = scan.Eligible && !scan.Compliant;
    }

    public ItemScanResult Scan { get; }
    public string Id => Scan.Id;
    public string Title => Scan.Title;
    public string Category => Scan.Category.ToUpperInvariant();
    public string CategoryLower => Scan.Category;
    public string Scope => Scan.Scope;
    public string ScopeLabel => Scan.Scope switch
    {
        "CurrentUser" => AppStrings.Current.ScopeCurrentUser,
        "Machine" => AppStrings.Current.ScopeMachine,
        "CurrentUser+Provisioned" => AppStrings.Current.ScopeUserAndProv,
        _ => Scan.Scope
    };
    public string Risk => Scan.Risk.ToUpperInvariant();
    public bool IsMediumRisk => string.Equals(Scan.Risk, "medium", StringComparison.OrdinalIgnoreCase);
    public bool IsHighRisk => string.Equals(Scan.Risk, "high", StringComparison.OrdinalIgnoreCase);
    public string RiskBadgeText => IsHighRisk
        ? AppStrings.Current.HighRiskBadge
        : IsMediumRisk
            ? AppStrings.Current.MediumRiskBadge
            : "";
    public string RiskBadgeToolTip => IsHighRisk
        ? AppStrings.Current.HighRiskToolTip
        : IsMediumRisk
            ? AppStrings.Current.MediumRiskToolTip
            : "";
    public string RebootRequirement => Scan.RebootRequirement;
    public string RollbackMethod => Scan.RollbackMethod;
    public string RollbackLabel => Scan.RollbackMethod switch
    {
        OneDriveEngine.IrreversibleCacheRollbackMethod => AppStrings.Current.IsRussian ? "Безвозвратная очистка" : "Irreversible cleanup",
        "RestoreRegistrySnapshot" when Scan.Id == PlanImpactSummary.RecallPolicyItemId =>
            AppStrings.Current.IsRussian ? "Откат не вернёт снимки Recall" : "Rollback cannot restore Recall snapshots",
        "RestoreRegistrySnapshot" => AppStrings.Current.RollbackRegistry,
        "RestoreSystemFolderAttributes" => AppStrings.Current.IsRussian ? "Возврат атрибутов папки" : "Restore folder attributes",
        "RestoreTaskState" or "RestoreScheduledTaskSnapshot" => AppStrings.Current.RollbackTask,
        "RestoreOptionalFeature" => AppStrings.Current.RollbackFeature,
        "RestoreStartPinsBackup" => AppStrings.Current.RollbackStartPins,
        "RestoreAccessibilityShortcuts" => AppStrings.Current.RollbackAccessibilityShortcuts,
        "ReinstallCapability" => AppStrings.Current.RollbackCapability,
        "ReinstallRequired" => Scan.Kind == "onedrive-uninstall"
            ? AppStrings.Current.RollbackWinGet
            : AppStrings.Current.RollbackAppx,
        _ => Scan.RollbackMethod
    };
    public string RollbackNotes => Scan.RollbackNotes;
    public bool Eligible => Scan.Eligible;
    public bool Compliant => Scan.Compliant;
    public bool RequiresElevation => Scan.RequiresElevation;
    public bool FeatureNeedsAdmin =>
        (Scan.FeatureOperations is { Count: > 0 } && Scan.FeatureOperations.Any(f => f.CurrentState == "RequiresAdmin"))
        || (Scan.CapabilityOperations is { Count: > 0 } && Scan.CapabilityOperations.Any(c => c.CurrentState == "RequiresAdmin"));

    public string CategoryGlyph => Scan.Category.ToLowerInvariant() switch
    {
        "ui" => "\uE7F4",            // TVMonitor / Desktop UI
        "privacy" => "\uE72E",       // Lock / Privacy
        "edge" => "\uE774",          // Globe / Edge
        "tasks" => "\uE823",         // Clock / Scheduled Tasks
        "features" => "\uE950",      // Component / Optional Features
        "capabilities" => "\uE7B8",  // Package / Windows Capabilities
        "hardening" => "\uE83D",     // Shield / Hardening & Power
        "dev" => "\uE943",           // Code / Power & Dev
        "appx" => "\uE71D",          // AllApps
        "system" => "\uE713",        // Settings / System
        "appx-optional" => "\uE74C", // Package / Optional Apps
        "appx-xbox" => "\uE7FC",     // Game / Xbox
        "appx-media" => "\uE8B2",    // Photo/Video / Media Apps
        "onedrive" => "\uE753",      // Cloud / OneDrive
        "local-only" => "\uE770",    // ThisPC / Local Only
        _ => "\uE946"
    };

    public Brush CategoryAccentBrush => Scan.Category.ToLowerInvariant() switch
    {
        "ui" => new SolidColorBrush(Color.FromArgb(36, 0, 120, 212)),
        "privacy" => new SolidColorBrush(Color.FromArgb(36, 16, 124, 16)),
        "edge" => new SolidColorBrush(Color.FromArgb(36, 0, 153, 188)),
        "tasks" => new SolidColorBrush(Color.FromArgb(36, 0, 130, 114)),
        "features" => new SolidColorBrush(Color.FromArgb(36, 116, 77, 169)),
        "capabilities" => new SolidColorBrush(Color.FromArgb(36, 177, 70, 194)),
        "hardening" => new SolidColorBrush(Color.FromArgb(36, 196, 43, 28)),
        "dev" => new SolidColorBrush(Color.FromArgb(36, 0, 120, 212)),
        "appx" => new SolidColorBrush(Color.FromArgb(36, 135, 100, 184)),
        "system" => new SolidColorBrush(Color.FromArgb(36, 202, 80, 16)),
        "appx-optional" => new SolidColorBrush(Color.FromArgb(36, 157, 93, 0)),
        "appx-xbox" => new SolidColorBrush(Color.FromArgb(36, 16, 124, 16)),
        "appx-media" => new SolidColorBrush(Color.FromArgb(36, 194, 57, 179)),
        "onedrive" => new SolidColorBrush(Color.FromArgb(36, 0, 120, 212)),
        "local-only" => new SolidColorBrush(Color.FromArgb(36, 105, 121, 126)),
        _ => new SolidColorBrush(Color.FromArgb(32, 128, 128, 128))
    };

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string StatusText => !Eligible
        ? AppStrings.Current.StatusIneligible
        : FeatureNeedsAdmin
            ? AppStrings.Current.StatusNeedsAdmin
            : Compliant
                ? AppStrings.Current.StatusApplied
                : AppStrings.Current.StatusPending;

    public void RefreshLocalizedStrings()
    {
        Notify(nameof(ScopeLabel));
        Notify(nameof(RollbackLabel));
        Notify(nameof(StatusText));
        Notify(nameof(RiskBadgeText));
        Notify(nameof(RiskBadgeToolTip));
    }

    public Brush StatusBackground => !Eligible
        ? new SolidColorBrush(Color.FromRgb(110, 110, 110))
        : FeatureNeedsAdmin
            ? new SolidColorBrush(Color.FromRgb(157, 93, 0))
            : Compliant
                ? new SolidColorBrush(Color.FromRgb(16, 124, 16))
                : new SolidColorBrush(Color.FromRgb(0, 103, 192));

    public string DetailsText
    {
        get
        {
            var lines = new List<string> { $"Item ID: {Id}" };
            if (Scan.Operations is { Count: > 0 })
            {
                foreach (var o in Scan.Operations)
                {
                    var cur = o.ValueExists ? $"{o.CurrentKind}={o.CurrentValue}" : o.KeyExists ? "<value absent>" : "<key+value absent>";
                    var mark = o.ManagedByMdm ? "[MDM]" : o.Compliant ? "[OK]" : "[CHANGE]";
                    var suffix = o.ManagedByMdm ? $"  (managed by MDM provider {o.MdmProvider}; skipped)" : "";
                    lines.Add($"{mark} {o.Path}  |  current: {cur}  ->  target: {o.DesiredKind}={o.DesiredValue}{suffix}");
                }
            }
            else if (Scan.TaskOperations is { Count: > 0 })
            {
                foreach (var t in Scan.TaskOperations)
                {
                    var mark = t.Compliant ? "[OK]" : "[CHANGE]";
                    lines.Add($"{mark} {t.FullPath}  |  current: {t.CurrentState}  ->  target: {t.DesiredState}");
                }
            }
            else if (Scan.FeatureOperations is { Count: > 0 })
            {
                foreach (var f in Scan.FeatureOperations)
                {
                    var mark = f.CurrentState == "RequiresAdmin" ? "[ADMIN]" : f.Compliant ? "[OK]" : "[CHANGE]";
                    lines.Add($"{mark} DISM Feature: {f.FeatureName}  |  current: {f.CurrentState}  ->  target: {f.DesiredState}");
                }
            }
            else if (Scan.CapabilityOperations is { Count: > 0 })
            {
                foreach (var c in Scan.CapabilityOperations)
                {
                    var mark = c.CurrentState == "RequiresAdmin" ? "[ADMIN]" : c.Compliant ? "[OK]" : "[CHANGE]";
                    lines.Add($"{mark} Windows Capability: {c.FullName}  |  current: {c.CurrentState}  ->  target: {c.DesiredState}");
                }
            }
            else if (Scan.SystemFolderState is { } folder)
            {
                lines.Add($"{SystemFolderEngine.DisplayPath(Scan.Id)} · {folder.Note}");
            }
            else if (Scan.AccessibilityShortcutsState is { } acc)
            {
                lines.Add($"{AccessibilityShortcutsEngine.DisplayDirectoryPath} · {acc.Note}");
                foreach (var f in acc.Files)
                {
                    var mark = f.Status switch
                    {
                        "AlreadyHidden" or "Missing" => "[OK]",
                        "SkippedCustom" => "[SKIP]",
                        "ReadyToHide" => "[CHANGE]",
                        _ => "[BLOCKED]"
                    };
                    var detail = f.Status switch
                    {
                        "ReadyToHide" => "visible -> set Hidden",
                        "AlreadyHidden" => "already hidden",
                        "Missing" => "absent",
                        "SkippedCustom" => f.Note ?? "custom user shortcut (skipped)",
                        _ => f.Note ?? f.Status
                    };
                    lines.Add($"{mark} {f.FileName}  |  {detail}");
                }
            }
            else if (Scan.StartPinsState is not null)
            {
                var sp = Scan.StartPinsState;
                lines.Add($"Start Menu Layout: {sp.UserStartBinPath} ({(sp.UserStartBinExists ? $"{sp.UserStartBinSize} bytes" : "Absent")})");
                lines.Add($"Default Profile Layout: {(sp.DefaultStartBinExists ? "Present" : "Not set")} | ConfigureStartPins Policy: {(sp.PolicyConfigured ? "Configured" : "Not set")}");
            }
            else if (Scan.OneDriveState is not null)
            {
                var od = Scan.OneDriveState;
                lines.Add($"CurrentUser OneDrive: {(od.Installed ? "Installed" : od.SetupRunning ? "Setup in progress" : "Not installed")}");
                lines.Add($"Current-session OneDriveSetup.exe: {(od.SetupRunning ? "Running" : "Not running")}");
                lines.Add($"HKCU Uninstall Key: {(od.UninstallKeyPresent ? $"{od.UninstallKeyPath} (v{od.InstalledVersion ?? "unknown"})" : "Absent")}");
                lines.Add($"OneDrive.exe: {(od.OneDriveExeExists ? $"Present ({od.OneDriveExePath})" : $"Absent ({od.OneDriveExePath})")}");
                lines.Add($"Trusted Uninstaller: {od.SetupExePath} ({(od.SetupExeExists ? "Present" : "Not found")})");
            }
            else if (Scan.AppxState is not null)
            {
                var a = Scan.AppxState;
                lines.Add($"Package: {a.PackageName}");
                lines.Add($"CurrentUser: {(a.CurrentUserInstalled ? $"Installed ({a.CurrentUserVersion})" : "Not installed")}");
                lines.Add($"Provisioned (new users): {(a.ProvisioningUnknown ? "Unknown (run as administrator to check provisioning)" : a.ProvisionedInstalled ? $"Installed ({a.ProvisionedVersion})" : "Not provisioned")}");
                lines.Add($"Local AppData: {(a.AppDataExists ? $"Present ({a.AppDataPath})" : "Absent")}");
            }
            lines.Add($"Rollback: {RollbackNotes}");
            return string.Join(Environment.NewLine, lines);
        }
    }
}

public sealed class RollbackItemVm
{
    public RollbackItemVm(RollbackItemResult item)
    {
        Item = item;
    }

    public RollbackItemResult Item { get; }
    public string Id => Item.Id;
    public string Title => string.IsNullOrWhiteSpace(Item.Title) ? Item.Id : Item.Title;
    public string Category => Item.Category.ToUpperInvariant();
    public string Status => Item.Status;
    public bool IsAppxReinstall => Item.Kind is "appx" or "onedrive-uninstall" && Item.Status == "ReinstallRequired" && !string.IsNullOrWhiteSpace(Item.WinGetId);
    public string? WinGetId => Item.WinGetId;
    public string? ReinstallCommand => Item.ReinstallCommand;

    public Brush StatusBackground => Status switch
    {
        "Conflict" or "Failed" => new SolidColorBrush(Color.FromRgb(196, 43, 28)),
        "WillRestore" or "Restored" or "RestoredForced" => new SolidColorBrush(Color.FromRgb(16, 124, 16)),
        "AlreadyRestored" or "SkippedUnchanged" or "Reinstalled" => new SolidColorBrush(Color.FromRgb(102, 102, 102)),
        "ReinstallRequired" or "ProvisioningRequired" => new SolidColorBrush(Color.FromRgb(157, 93, 0)),
        _ => new SolidColorBrush(Color.FromRgb(0, 103, 192))
    };

    public string SummaryLine
    {
        get
        {
            if (string.Equals(Item.Status, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(Item.Note))
                    return Item.Note;
                var failedOps = Item.Operations?
                    .Where(o => string.Equals(o.Status, "Failed", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (failedOps is { Count: > 0 })
                {
                    return string.Join(Environment.NewLine, failedOps.Select(f =>
                        $"FAILED {f.FullPath}: {f.Message ?? "Operation failed."}"));
                }
                return AppStrings.Current.IsRussian ? "Ошибка отката элемента." : "Item rollback failed.";
            }
            if (Item.Kind == "appx")
            {
                if (Item.Status == "SkippedUnchanged")
                    return AppStrings.Current.IsRussian ? "Пакет не изменялся." : "Package was unchanged.";
                if (Item.ProvisionedRemoved && !Item.ProvisionedInstalledNow && Item.Note is not null)
                    return Item.Note;
                var provisioning = Item.ProvisioningUnknown ? "Unknown" : Item.ProvisionedInstalledNow.ToString();
                return $"Package={Item.PackageName} | CurrentUserNow={Item.CurrentUserInstalledNow} | ProvisionedNow={provisioning} | AppDataBefore={Item.AppDataExistedBefore} -> Now={Item.AppDataExistsNow}";
            }
            if (Item.Kind == "onedrive-uninstall")
            {
                return Item.Status == "ReinstallRequired" && !string.IsNullOrWhiteSpace(Item.ReinstallCommand)
                    ? $"CurrentUserInstalledNow={Item.CurrentUserInstalledNow} | Reinstall: {Item.ReinstallCommand}"
                    : Item.Note ?? $"CurrentUserInstalledNow={Item.CurrentUserInstalledNow}";
            }
            if (Item.Kind == "windows-capability" || Item.RollbackMethod == "ReinstallCapability")
            {
                return !string.IsNullOrWhiteSpace(Item.ReinstallCommand)
                    ? $"Reinstall (requires Windows Update): {Item.ReinstallCommand}"
                    : Item.Note ?? "No capability changes.";
            }
            if (Item.Operations is { Count: > 0 })
            {
                var conflicts = Item.Operations.Where(o => o.Status == "Conflict").ToList();
                if (conflicts.Count > 0)
                {
                    return string.Join(Environment.NewLine, conflicts.Select(c =>
                        c.ExpectedKind is null && !string.IsNullOrWhiteSpace(c.Message)
                            ? $"CONFLICT {c.FullPath}: {c.Message}"
                            : $"CONFLICT {c.FullPath}: expected {c.ExpectedKind}={c.ExpectedValue}, actual exists={c.ActualExists} {c.ActualKind}={c.ActualValue} {c.Message}".TrimEnd()));
                }
                if (string.Equals(Item.Status, "Conflict", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Item.Note))
                    return Item.Note;
                int will = Item.Operations.Count(o => o.Status is "WillRestore" or "Restored" or "RestoredForced");
                int already = Item.Operations.Count(o => o.Status is "AlreadyRestored" or "SkippedUnchanged");
                var kindLabel = Item.Kind switch
                {
                    "scheduled-task" => "Scheduled task operations",
                    "optional-feature" => "Windows Optional Feature operations",
                    AccessibilityShortcutsEngine.ItemKind => AppStrings.Current.IsRussian
                        ? "Ярлыки специальных возможностей"
                        : "Accessibility shortcut operations",
                    _ => "Registry operations"
                };
                return $"{kindLabel}: {will} to restore / restored, {already} unchanged or already restored.";
            }
            return Item.Note ?? "";
        }
    }
}

public sealed class ProfileButtonVm : ObservableObject
{
    private bool _isActive;

    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public int ItemCount { get; init; }
    public string CountText => ItemCount.ToString();

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetField(ref _isActive, value))
                Notify(nameof(BorderAccent));
        }
    }

    public Brush BorderAccent => IsActive
        ? new SolidColorBrush(Color.FromRgb(0, 103, 192))
        : new SolidColorBrush(Color.FromArgb(38, 128, 128, 128));
}

public sealed class StartupAppVm : ObservableObject
{
    public StartupAppVm(StartupAppEntry entry)
    {
        Entry = entry;
    }

    public StartupAppEntry Entry { get; }
    public string Id => Entry.Id;
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string LocationLabel => Entry.LocationLabel;
    public bool RequiresElevation => Entry.RequiresElevation;
    public bool IsSystemEntry => Entry.IsSystemEntry;

    public bool Enabled
    {
        get => Entry.Enabled;
        set
        {
            if (Entry.Enabled == value) return;
            Entry.Enabled = value;
            Notify();
            Notify(nameof(StatusText));
            Notify(nameof(StatusBackground));
            Notify(nameof(ToggleButtonText));
        }
    }

    public string StatusText => Enabled ? AppStrings.Current.StartupEnabled : AppStrings.Current.StartupDisabled;
    public string ToggleButtonText => Enabled ? AppStrings.Current.StartupDisableBtn : AppStrings.Current.StartupEnableBtn;

    public void RefreshLocalizedStrings()
    {
        Notify(nameof(StatusText));
        Notify(nameof(ToggleButtonText));
    }

    public Brush StatusBackground => Enabled
        ? new SolidColorBrush(Color.FromRgb(16, 124, 16))
        : new SolidColorBrush(Color.FromRgb(110, 110, 110));

    public string IconGlyph => Entry.Location.Contains("Folder", StringComparison.OrdinalIgnoreCase)
        ? "\uE8B7"
        : Entry.RequiresElevation ? "\uE7F4" : "\uE77B";

    public Brush IconAccentBrush => Entry.RequiresElevation
        ? new SolidColorBrush(Color.FromArgb(36, 135, 100, 184))
        : new SolidColorBrush(Color.FromArgb(36, 0, 120, 212));
}

public sealed record PreparedPlan(
    PlanReport Report,
    IReadOnlyList<string> ItemIds,
    int SelectionVersion);

public sealed class MainViewModel : ObservableObject
{
    private readonly DebloatEngine _engine;
    private List<CatalogItemVm> _allItems = [];
    private List<StartupAppVm> _allStartupApps = [];
    private ScanReport? _lastScanReport;
    private string _selectedCategory = "all";
    private string _searchText = "";
    private string _startupSearchText = "";
    private string _activeSection = "catalog";
    private string _activeProfileId = "recommended";
    private string _themeLabel = "Theme: System";
    private int _themeModeIndex; // 0 = System, 1 = Light, 2 = Dark
    private string _statusMessage = "Ready";
    private bool _isActionBusy;
    private bool _isPreviewLoading;
    private bool _isRefreshingRuns;
    private bool _suppressItemSelectionEvents;
    private long _previewRequestId;
    private string? _rollbackPreviewError;
    private string? _scanError;
    private string? _historyLoadError;
    private string? _startupLoadError;
    private string? _selectionTransferError;
    private SelectionTransferParseResult _startupSelectionTransfer = SelectionTransferParseResult.None();
    private bool _startupSelectionApplied;
    private bool _promptPlanAfterInitialScan;
    private int _selectionVersion;
    private PreparedPlan? _activePlan;
    private int _progressValue;
    private int _progressMax = 100;
    private bool _progressIndeterminate;
    private string _osBanner = "Scanning OS...";
    private bool _isElevated;
    private int _totalCount;
    private int _appliedCount;
    private int _pendingCount;
    private int _selectedCount;
    private int _startupTotalCount;
    private int _startupEnabledCount;
    private int _startupDisabledCount;
    private RunSummary? _selectedRun;
    private RollbackReport? _selectedRunPreview;
    private bool _rollbackRestartExplorer = true;

    internal Func<ScanReport> ScanFunc { get; init; }
    internal Func<List<RunSummary>> ListRunsFunc { get; init; }
    internal Func<List<StartupAppEntry>> ListStartupsFunc { get; init; }
    internal Func<string, bool, bool, bool, RollbackReport> RollbackFunc { get; init; }
    internal Func<OsInfo> GetOsInfoFunc { get; init; }
    internal Func<string, (int ExitCode, string Output)> ReinstallAppxFunc { get; init; }
    internal Func<string, (int ExitCode, string Output)> ReinstallOneDriveFunc { get; init; }
    internal Func<string, AppxBatchQueryResult> VerifyAppxQueryFunc { get; init; }
    internal Func<OneDriveState> VerifyOneDriveScanFunc { get; init; }
    internal Func<ProcessStartInfo, bool>? StartElevatedProcessFunc { get; init; }

    public DebloatEngine Engine => _engine;
    public AppStrings Loc => AppStrings.Current;

    public ObservableCollection<ProfileButtonVm> Profiles { get; } = [];
    public ObservableCollection<CatalogItemVm> VisibleItems { get; } = [];
    public ObservableCollection<StartupAppVm> VisibleStartupApps { get; } = [];
    public ObservableCollection<RunSummary> Runs { get; } = [];
    public ObservableCollection<RollbackItemVm> RollbackItems { get; } = [];

    public string ThirdPartyNotices { get; }
    public string AppVersion { get; }

    public MainViewModel()
        : this(new DebloatEngine() { IncludeSystemTasks = true })
    {
    }

    internal MainViewModel(DebloatEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
        ScanFunc = () => _engine.Scan();
        ListRunsFunc = () => _engine.ListRuns();
        ListStartupsFunc = StartupAppsEngine.ListAll;
        RollbackFunc = (runId, force, dryRun, restartExplorer) =>
            _engine.Rollback(runId: runId, force: force, dryRun: dryRun, restartExplorer: restartExplorer);
        GetOsInfoFunc = DebloatEngine.GetOsInfo;
        ReinstallAppxFunc = AppxEngine.ReinstallViaWinGet;
        ReinstallOneDriveFunc = OneDriveEngine.ReinstallViaWinGet;
        VerifyAppxQueryFunc = QueryAppxForReinstallVerification;
        VerifyOneDriveScanFunc = () => OneDriveEngine.Scan();

        ThirdPartyNotices = CatalogLoader.LoadThirdPartyNotices();
        AppVersion = "v" + CliCommandParser.ResolveVersion(Assembly.GetExecutingAssembly());
        try
        {
            IsElevated = GetOsInfoFunc().IsElevated;
        }
        catch
        {
            IsElevated = false;
        }

        foreach (var p in _engine.Profiles.Profiles)
        {
            Profiles.Add(new ProfileButtonVm
            {
                Id = p.Id,
                Title = p.Title,
                Description = p.Description,
                ItemCount = _engine.ResolveItems(p.Id).Count,
                IsActive = p.Id.Equals("recommended", StringComparison.OrdinalIgnoreCase)
            });
        }

        AppStrings.Current.LanguageChanged += OnLanguageChanged;
        ThemeLabel = AppStrings.Current.FormatTheme(_themeModeIndex);
    }

    private void OnLanguageChanged()
    {
        ThemeLabel = AppStrings.Current.FormatTheme(_themeModeIndex);
        Notify(nameof(ElevationBadgeText));
        Notify(nameof(PlanApplyButtonText));
        Notify(nameof(RollbackBannerText));
        foreach (var it in _allItems) it.RefreshLocalizedStrings();
        foreach (var st in _allStartupApps) st.RefreshLocalizedStrings();
        if (IsIdle && (_lastScanReport is not null || HasRefreshErrors))
            StatusMessage = BuildRefreshStatusMessage();
    }

    public void SetLanguage(string lang) => AppStrings.Current.SetLanguage(lang);
    public void ToggleLanguage() => AppStrings.Current.ToggleLanguage();

    public string ActiveSection
    {
        get => _activeSection;
        set
        {
            if (SetField(ref _activeSection, value))
            {
                Notify(nameof(IsCatalogSection));
                Notify(nameof(IsStartupSection));
                Notify(nameof(IsHistorySection));
                Notify(nameof(IsAboutSection));
            }
        }
    }

    public bool IsCatalogSection => ActiveSection == "catalog";
    public bool IsStartupSection => ActiveSection == "startup";
    public bool IsHistorySection => ActiveSection == "history";
    public bool IsAboutSection => ActiveSection == "about";

    public int StartupTotalCount { get => _startupTotalCount; set => SetField(ref _startupTotalCount, value); }
    public int StartupEnabledCount { get => _startupEnabledCount; set => SetField(ref _startupEnabledCount, value); }
    public int StartupDisabledCount { get => _startupDisabledCount; set => SetField(ref _startupDisabledCount, value); }
    public bool HasStartupSearchText => !string.IsNullOrEmpty(_startupSearchText);
    public bool HasNoVisibleStartupApps => VisibleStartupApps.Count == 0;

    public string StartupSearchText
    {
        get => _startupSearchText;
        set
        {
            if (SetField(ref _startupSearchText, value))
            {
                Notify(nameof(HasStartupSearchText));
                RefreshStartupFilter();
            }
        }
    }

    public string ThemeLabel { get => _themeLabel; set => SetField(ref _themeLabel, value); }
    public string OsBanner { get => _osBanner; set => SetField(ref _osBanner, value); }
    public bool IsElevated
    {
        get => _isElevated;
        set
        {
            if (SetField(ref _isElevated, value))
            {
                Notify(nameof(NeedsElevationBanner));
                Notify(nameof(ElevationBadgeText));
                Notify(nameof(ElevationBadgeBrush));
            }
        }
    }

    public bool NeedsElevationBanner => !IsElevated;
    public string ElevationBadgeText => IsElevated ? AppStrings.Current.ElevationAdmin : AppStrings.Current.ElevationStandard;
    public Brush ElevationBadgeBrush => IsElevated
        ? new SolidColorBrush(Color.FromArgb(34, 16, 124, 16))
        : new SolidColorBrush(Color.FromArgb(40, 157, 93, 0));

    public string StatusMessage { get => _statusMessage; set => SetField(ref _statusMessage, value); }
    public bool IsBusy => _isActionBusy || _isPreviewLoading;
    public bool IsIdle => !IsBusy;
    public bool IsActionIdle => !_isActionBusy;
    public int ProgressValue { get => _progressValue; set => SetField(ref _progressValue, value); }
    public int ProgressMax { get => _progressMax; set => SetField(ref _progressMax, value); }
    public bool ProgressIndeterminate { get => _progressIndeterminate; set => SetField(ref _progressIndeterminate, value); }

    public int TotalCount { get => _totalCount; set => SetField(ref _totalCount, value); }
    public int AppliedCount { get => _appliedCount; set => SetField(ref _appliedCount, value); }
    public int PendingCount { get => _pendingCount; set => SetField(ref _pendingCount, value); }
    public int SelectedCount
    {
        get => _selectedCount;
        set
        {
            if (SetField(ref _selectedCount, value))
                Notify(nameof(PlanApplyButtonText));
        }
    }

    public string PlanApplyButtonText => AppStrings.Current.FormatPlanApply(SelectedCount);
    public int RunsCount => Runs.Count;
    public bool HasNoRuns => Runs.Count == 0;
    public bool HasSearchText => !string.IsNullOrEmpty(_searchText);
    public bool HasNoVisibleItems => _allItems.Count > 0 && VisibleItems.Count == 0;

    public string SelectedCategory
    {
        get => _selectedCategory;
        set { if (SetField(ref _selectedCategory, value)) RefreshFilter(); }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
            {
                Notify(nameof(HasSearchText));
                RefreshFilter();
            }
        }
    }

    public RunSummary? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (_isRefreshingRuns)
            {
                SetField(ref _selectedRun, value);
                return;
            }
            if (_isActionBusy)
            {
                Notify(nameof(SelectedRun));
                return;
            }
            if (SetField(ref _selectedRun, value))
            {
                BeginRollbackPreviewForSelectedRun();
            }
        }
    }

    public RollbackReport? SelectedRunPreview
    {
        get => _selectedRunPreview;
        private set
        {
            if (SetField(ref _selectedRunPreview, value))
                NotifyRollbackState();
        }
    }

    public bool HasMatchingPreview =>
        SelectedRun is not null &&
        SelectedRunPreview is not null &&
        string.Equals(SelectedRunPreview.RunId, SelectedRun.RunId, StringComparison.OrdinalIgnoreCase);

    public bool HasSelectedRun => HasMatchingPreview;
    public bool HasRollbackConflicts => HasMatchingPreview && CountRollbackConflicts(SelectedRunPreview!) > 0;
    public bool HasRollbackFailures => HasMatchingPreview && CountFailedRollbackItems(SelectedRunPreview!) > 0;
    public bool CanRollbackSafe => IsIdle && HasMatchingPreview;
    public bool CanRollbackForce => CanRollbackSafe && HasOverridableConflict(SelectedRunPreview!);

    private static bool HasOverridableConflict(RollbackReport report) =>
        report.Items.Any(i => i.CanForce);
    public bool RollbackRestartExplorer { get => _rollbackRestartExplorer; set => SetField(ref _rollbackRestartExplorer, value); }

    public string? ScanError
    {
        get => _scanError;
        private set
        {
            if (SetField(ref _scanError, value))
                Notify(nameof(HasScanError));
        }
    }

    public bool HasScanError => !string.IsNullOrWhiteSpace(_scanError);

    public string? HistoryLoadError
    {
        get => _historyLoadError;
        private set
        {
            if (SetField(ref _historyLoadError, value))
            {
                Notify(nameof(HasHistoryLoadError));
                NotifyRollbackState();
            }
        }
    }

    public bool HasHistoryLoadError => !string.IsNullOrWhiteSpace(_historyLoadError);

    public string? StartupLoadError
    {
        get => _startupLoadError;
        private set
        {
            if (SetField(ref _startupLoadError, value))
                Notify(nameof(HasStartupLoadError));
        }
    }

    public bool HasStartupLoadError => !string.IsNullOrWhiteSpace(_startupLoadError);

    public string? SelectionTransferError
    {
        get => _selectionTransferError;
        private set
        {
            if (SetField(ref _selectionTransferError, value))
                Notify(nameof(HasSelectionTransferError));
        }
    }

    public bool HasSelectionTransferError => !string.IsNullOrWhiteSpace(_selectionTransferError);

    public bool HasRefreshErrors =>
        HasScanError || HasHistoryLoadError || HasStartupLoadError || HasSelectionTransferError;

    public string RollbackBannerGlyph
    {
        get
        {
            if (_isPreviewLoading) return "\uE946";
            if (_historyLoadError is not null || _rollbackPreviewError is not null) return "\uEA39";
            if (!HasMatchingPreview) return "\uE946";
            if (HasRollbackConflicts) return "\uE7BA";
            if (HasRollbackFailures) return "\uEA39";
            return "\uE73E";
        }
    }

    public Brush RollbackBannerBrush
    {
        get
        {
            if (_isPreviewLoading)
                return new SolidColorBrush(Color.FromArgb(24, 0, 120, 212));
            if (_historyLoadError is not null || _rollbackPreviewError is not null || HasRollbackConflicts || HasRollbackFailures)
                return new SolidColorBrush(Color.FromArgb(36, 196, 43, 28));
            if (!HasMatchingPreview)
                return new SolidColorBrush(Color.FromArgb(24, 0, 120, 212));
            return new SolidColorBrush(Color.FromArgb(30, 16, 124, 16));
        }
    }

    public string RollbackBannerText
    {
        get
        {
            if (_isPreviewLoading && SelectedRun is not null)
                return AppStrings.Current.FormatRollbackBannerLoading(SelectedRun.RunId);
            if (_historyLoadError is not null)
                return AppStrings.Current.IsRussian
                    ? $"Не удалось загрузить историю снимков: {_historyLoadError}"
                    : $"Could not load snapshot history: {_historyLoadError}";
            if (_rollbackPreviewError is not null && SelectedRun is not null)
                return AppStrings.Current.FormatRollbackBannerError(SelectedRun.RunId, _rollbackPreviewError);
            if (!HasMatchingPreview)
                return AppStrings.Current.FormatRollbackBannerEmpty();

            var preview = SelectedRunPreview!;
            int conflicts = CountRollbackConflicts(preview);
            int failed = CountFailedRollbackItems(preview);
            int willRestore = preview.Items.Count(i => i.Status == "WillRestore");
            int reinstall = preview.Items.Count(i => i.Status is "ReinstallRequired" or "ProvisioningRequired");

            if (conflicts > 0 && failed > 0)
                return AppStrings.Current.FormatRollbackBannerConflictsAndFailures(conflicts, failed, willRestore, reinstall);
            if (failed > 0)
                return AppStrings.Current.FormatRollbackBannerFailures(failed, willRestore, reinstall);
            if (conflicts > 0)
                return AppStrings.Current.FormatRollbackBannerConflicts(conflicts, willRestore, reinstall);
            return AppStrings.Current.FormatRollbackBannerClean(willRestore, reinstall);
        }
    }

    public static IReadOnlyList<RollbackItemResult> GetFailedRollbackItems(RollbackReport report)
        => report.Items
            .Where(i => string.Equals(i.Status, "Failed", StringComparison.OrdinalIgnoreCase))
            .ToList();

    public static int CountFailedRollbackItems(RollbackReport report)
        => report.Items.Count(i => string.Equals(i.Status, "Failed", StringComparison.OrdinalIgnoreCase));

    public static int CountRollbackConflicts(RollbackReport report) => report.ConflictCount;

    private void SetActionBusy(bool busy)
    {
        if (_isActionBusy == busy) return;
        bool prevBusy = IsBusy;
        _isActionBusy = busy;
        Notify(nameof(IsActionIdle));
        if (prevBusy != IsBusy)
        {
            Notify(nameof(IsBusy));
            Notify(nameof(IsIdle));
        }
        Notify(nameof(CanRollbackSafe));
        Notify(nameof(CanRollbackForce));
    }

    private void SetPreviewLoading(bool loading)
    {
        if (_isPreviewLoading == loading) return;
        bool prevBusy = IsBusy;
        _isPreviewLoading = loading;
        if (prevBusy != IsBusy)
        {
            Notify(nameof(IsBusy));
            Notify(nameof(IsIdle));
        }
        Notify(nameof(CanRollbackSafe));
        Notify(nameof(CanRollbackForce));
        Notify(nameof(RollbackBannerText));
        Notify(nameof(RollbackBannerBrush));
        Notify(nameof(RollbackBannerGlyph));
    }

    private void NotifyRollbackState()
    {
        Notify(nameof(SelectedRunPreview));
        Notify(nameof(HasMatchingPreview));
        Notify(nameof(HasSelectedRun));
        Notify(nameof(HasRollbackConflicts));
        Notify(nameof(HasRollbackFailures));
        Notify(nameof(CanRollbackSafe));
        Notify(nameof(CanRollbackForce));
        Notify(nameof(RollbackBannerText));
        Notify(nameof(RollbackBannerBrush));
        Notify(nameof(RollbackBannerGlyph));
    }

    private long ClearRollbackPreviewState()
    {
        long reqId = ++_previewRequestId;
        RollbackItems.Clear();
        _rollbackPreviewError = null;
        _selectedRunPreview = null;
        NotifyRollbackState();
        return reqId;
    }

    private void CancelInFlightPreview()
    {
        _previewRequestId++;
        if (_isPreviewLoading)
            SetPreviewLoading(false);
    }

    public bool? CurrentForcedDarkMode => _themeModeIndex switch
    {
        1 => false,
        2 => true,
        _ => null
    };

    public void SetThemeMode(string modeName)
    {
        _themeModeIndex = modeName.ToLowerInvariant() switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0
        };
        ApplyThemeIndex();
    }

    public void CycleThemeMode()
    {
        _themeModeIndex = (_themeModeIndex + 1) % 3;
        ApplyThemeIndex();
        StatusMessage = $"Switched appearance to {ThemeLabel}.";
    }

    private void ApplyThemeIndex()
    {
#pragma warning disable WPF0001
        var mode = _themeModeIndex switch
        {
            1 => ThemeMode.Light,
            2 => ThemeMode.Dark,
            _ => ThemeMode.System
        };
        ThemeLabel = AppStrings.Current.FormatTheme(_themeModeIndex);
        if (Application.Current is not null)
        {
            Application.Current.ThemeMode = mode;
        }
#pragma warning restore WPF0001
    }

    public void ExportAuditReport(string filePath)
    {
        if (!IsIdle)
            throw new InvalidOperationException("Wait for the current operation to finish before exporting an audit report.");
        if (_lastScanReport is null)
            throw new InvalidOperationException("Run a scan first before exporting an audit report.");

        CliCommandParser.ValidateOutputPathSafety(filePath, "audit report export", _engine.StateDir);

        if (filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(filePath, DebloatEngine.SerializeJson(_lastScanReport), Encoding.UTF8);
        }
        else
        {
            var sb = new StringBuilder();
            var r = _lastScanReport;
            sb.AppendLine($"# Jettison Audit Report ({AppVersion})");
            sb.AppendLine();
            sb.AppendLine($"- **Generated:** {r.Timestamp}");
            sb.AppendLine($"- **OS:** Windows 11 {r.OS.EditionId} ({r.OS.DisplayVersion}), Build `{r.OS.BuildString}`, {r.OS.Architecture}");
            sb.AppendLine($"- **User:** `{r.OS.User}` (Elevated: {r.OS.IsElevated})");
            sb.AppendLine($"- **Summary:** {r.CompliantItems}/{r.TotalItems} compliant, {r.PendingItems} pending");
            sb.AppendLine();
            sb.AppendLine("| Status | Category | Item ID | Title | Scope | Rollback |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var it in r.Items)
            {
                var st = !it.Eligible ? "Ineligible" : it.Compliant ? "Applied" : "Pending";
                sb.AppendLine($"| {st} | `{it.Category}` | `{it.Id}` | {it.Title} | {it.Scope} | {it.RollbackMethod} |");
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        StatusMessage = $"Exported audit report to {filePath}";
    }

    public string CurrentThemeModeName => _themeModeIndex switch
    {
        1 => "light",
        2 => "dark",
        _ => "system"
    };

    public SelectionTransferParseResult ApplyStartupSelectionTransferArgs(IReadOnlyList<string> args)
    {
        var knownIds = _engine.Catalog.Items.Select(i => i.Id).ToList();
        var parsed = ElevationSelectionTransfer.ParseArgs(args, knownIds);
        _startupSelectionTransfer = parsed;
        _startupSelectionApplied = false;

        if (parsed.IsValid)
        {
            SelectionTransferError = null;
            _promptPlanAfterInitialScan = parsed.PromptPlan;
            _activeProfileId = "";
            foreach (var p in Profiles) p.IsActive = false;
        }
        else if (parsed.IsInvalid)
        {
            SelectionTransferError = parsed.ErrorMessage;
            _promptPlanAfterInitialScan = false;
            _activeProfileId = "";
            foreach (var p in Profiles) p.IsActive = false;
        }
        else
        {
            SelectionTransferError = null;
            _promptPlanAfterInitialScan = false;
        }

        return parsed;
    }

    public bool ConsumePendingElevationPlanPrompt()
    {
        if (!_promptPlanAfterInitialScan)
            return false;

        _promptPlanAfterInitialScan = false;
        return IsElevated
            && _startupSelectionTransfer.IsValid
            && _startupSelectionApplied
            && ScanError is null
            && SelectionTransferError is null
            && IsIdle;
    }

    public async Task RefreshAllAsync()
    {
        if (_isActionBusy) return;
        CancelInFlightPreview();
        SetActionBusy(true);
        try
        {
            await RefreshAllCoreAsync();
        }
        finally
        {
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    public async Task RefreshHistoryAsync(string? preferredRunId = null)
    {
        if (_isActionBusy) return;
        CancelInFlightPreview();
        SetActionBusy(true);
        ProgressIndeterminate = true;
        try
        {
            var (runs, runsEx) = await Task.Run(() => RunSafe(ListRunsFunc));
            await ApplyHistoryRefreshResultAsync(runs, runsEx, preferredRunId);
            StatusMessage = HistoryLoadError is not null
                ? (AppStrings.Current.IsRussian
                    ? $"Ошибка загрузки истории снимков: {HistoryLoadError}"
                    : $"History load error: {HistoryLoadError}")
                : (AppStrings.Current.IsRussian
                    ? $"История обновлена: снимков {Runs.Count}."
                    : $"History refreshed: {Runs.Count} saved snapshot(s).");
        }
        finally
        {
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    private static (T? Value, Exception? Error) RunSafe<T>(Func<T> action) where T : class
    {
        try
        {
            return (action(), null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    private async Task RefreshAllCoreAsync(string? preferredRunId = null)
    {
        ProgressIndeterminate = true;
        StatusMessage = AppStrings.Current.IsRussian
            ? "Сканирование реестра, задач, Appx и истории снимков..."
            : "Scanning Windows registry, scheduled tasks, Appx & snapshot history...";

        var prevSelection = _allItems.ToDictionary(i => i.Id, i => i.IsSelected, StringComparer.OrdinalIgnoreCase);
        bool hadPrev = prevSelection.Count > 0;

        // Run inventory scan, snapshot history loading, and startup enumeration independently
        // so a failed inventory never blocks access to recovery history.
        var scanTask = Task.Run(() => RunSafe(ScanFunc));
        var runsTask = Task.Run(() => RunSafe(ListRunsFunc));
        var startupsTask = Task.Run(() => RunSafe(ListStartupsFunc));

        await Task.WhenAll(scanTask, runsTask, startupsTask);

        var (scan, scanEx) = scanTask.Result;
        var (runs, runsEx) = runsTask.Result;
        var (startups, startupsEx) = startupsTask.Result;

        if (startups is not null)
        {
            StartupLoadError = null;
            _allStartupApps = startups.Select(s => new StartupAppVm(s)).ToList();
            UpdateStartupCounts();
            RefreshStartupFilter();
        }
        else
        {
            StartupLoadError = startupsEx?.Message ?? "Failed to enumerate startup apps.";
        }

        if (scan is not null)
        {
            ScanError = null;
            _lastScanReport = scan;

            OsBanner = $"Windows 11 {scan.OS.EditionId} ({scan.OS.DisplayVersion})  ·  Build {scan.OS.BuildString}  ·  {scan.OS.Architecture}  ·  {scan.OS.User}";
            IsElevated = scan.OS.IsElevated;

            HashSet<string>? initialSelectedIds = null;
            bool applyExplicitTransfer = false;
            bool leaveEmptyForInvalidTransfer = false;

            if (!hadPrev)
            {
                if (_startupSelectionTransfer.IsValid && !_startupSelectionApplied)
                {
                    initialSelectedIds = _startupSelectionTransfer.ItemIds
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    applyExplicitTransfer = true;
                    if (scan.Items.Count > 0)
                        _startupSelectionApplied = true;
                    _activeProfileId = "";
                    foreach (var p in Profiles) p.IsActive = false;
                }
                else if (_startupSelectionTransfer.IsInvalid && !_startupSelectionApplied)
                {
                    // Never fall back to the Recommended profile on a bad selection transfer.
                    leaveEmptyForInvalidTransfer = true;
                    if (scan.Items.Count > 0)
                        _startupSelectionApplied = true;
                    _activeProfileId = "";
                    foreach (var p in Profiles) p.IsActive = false;
                }
                else
                {
                    initialSelectedIds = _engine.ResolveItems("recommended")
                        .Where(i => i.Risk.Equals("low", StringComparison.OrdinalIgnoreCase))
                        .Select(i => i.Id)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }

            _allItems = scan.Items.Select(s =>
            {
                var vm = new CatalogItemVm(s);
                if (hadPrev && prevSelection.TryGetValue(s.Id, out var wasSel))
                    vm.IsSelected = wasSel;
                else if (hadPrev)
                    vm.IsSelected = false;
                else if (applyExplicitTransfer)
                    vm.IsSelected = initialSelectedIds!.Contains(s.Id);
                else if (leaveEmptyForInvalidTransfer)
                    vm.IsSelected = false;
                else
                    vm.IsSelected = s.Eligible && !s.Compliant && initialSelectedIds!.Contains(s.Id);
                vm.PropertyChanged += OnCatalogItemPropertyChanged;
                return vm;
            }).ToList();

            MarkSelectionChanged();

            TotalCount = scan.TotalItems;
            AppliedCount = scan.CompliantItems;
            PendingCount = scan.PendingItems;
            RefreshFilter();
            UpdateCounts();
        }
        else
        {
            ScanError = scanEx?.Message ?? "Inventory scan failed.";
            _lastScanReport = null;
            InvalidatePlan();
            if (_allItems.Count == 0)
            {
                try
                {
                    var os = GetOsInfoFunc();
                    OsBanner = $"Windows 11 {os.EditionId} ({os.DisplayVersion})  ·  Build {os.BuildString}  ·  {os.Architecture}  ·  {os.User}";
                    IsElevated = os.IsElevated;
                }
                catch
                {
                    // Preserve existing banner/elevation if OS info query also fails.
                }
            }
        }

        await ApplyHistoryRefreshResultAsync(runs, runsEx, preferredRunId);
        StatusMessage = BuildRefreshStatusMessage();
    }

    private async Task ApplyHistoryRefreshResultAsync(
        List<RunSummary>? runs,
        Exception? runsEx,
        string? preferredRunId)
    {
        if (runs is not null)
        {
            HistoryLoadError = null;
            var prevRunId = SelectedRun?.RunId;
            _isRefreshingRuns = true;
            try
            {
                Runs.Clear();
                foreach (var r in runs) Runs.Add(r);
                Notify(nameof(RunsCount));
                Notify(nameof(HasNoRuns));

                RunSummary? nextRun = null;
                if (!string.IsNullOrWhiteSpace(preferredRunId))
                {
                    nextRun = Runs.FirstOrDefault(r =>
                        string.Equals(r.RunId, preferredRunId, StringComparison.OrdinalIgnoreCase));
                }
                nextRun ??= Runs.FirstOrDefault(r =>
                    string.Equals(r.RunId, prevRunId, StringComparison.OrdinalIgnoreCase));
                nextRun ??= Runs.FirstOrDefault();

                SetField(ref _selectedRun, nextRun, nameof(SelectedRun));
            }
            finally
            {
                _isRefreshingRuns = false;
            }

            long reqId = ClearRollbackPreviewState();
            if (_selectedRun is not null)
            {
                await LoadRollbackPreviewInternalAsync(_selectedRun, reqId, isPartOfAction: true);
            }
        }
        else
        {
            HistoryLoadError = runsEx?.Message ?? "Failed to load saved snapshot history.";
            _isRefreshingRuns = true;
            try
            {
                Runs.Clear();
                Notify(nameof(RunsCount));
                Notify(nameof(HasNoRuns));
                SetField(ref _selectedRun, null, nameof(SelectedRun));
            }
            finally
            {
                _isRefreshingRuns = false;
            }

            ClearRollbackPreviewState();
        }
    }

    private string BuildRefreshStatusMessage()
    {
        bool ru = AppStrings.Current.IsRussian;
        if (!HasRefreshErrors)
            return AppStrings.Current.FormatScanComplete(AppliedCount, TotalCount, PendingCount, Runs.Count);

        var parts = new List<string>();
        if (HasSelectionTransferError)
        {
            parts.Add(ru
                ? $"Переданный выбор отклонён ({SelectionTransferError}); выбор очищен"
                : $"Transferred selection rejected ({SelectionTransferError}); selection left empty");
        }

        if (HasScanError)
        {
            parts.Add(HasHistoryLoadError
                ? (ru ? $"Ошибка сканирования: {ScanError}" : $"Scan error: {ScanError}")
                : (ru
                    ? $"Ошибка сканирования: {ScanError} (в «Истории» доступно снимков: {Runs.Count})"
                    : $"Scan error: {ScanError} ({Runs.Count} snapshot(s) available in History)"));
        }
        else if (_lastScanReport is not null)
        {
            parts.Add(ru
                ? $"Скан завершён: применено {AppliedCount}/{TotalCount}, ожидает {PendingCount}"
                : $"Scan complete: {AppliedCount}/{TotalCount} compliant, {PendingCount} pending");
        }

        if (HasHistoryLoadError)
        {
            parts.Add(ru
                ? $"Ошибка истории: {HistoryLoadError}"
                : $"History error: {HistoryLoadError}");
        }

        if (HasStartupLoadError)
        {
            parts.Add(ru
                ? $"Ошибка автозагрузки: {StartupLoadError}"
                : $"Startup error: {StartupLoadError}");
        }

        return string.Join(" | ", parts);
    }

    private void OnCatalogItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_suppressItemSelectionEvents && args.PropertyName == nameof(CatalogItemVm.IsSelected))
        {
            MarkSelectionChanged();
            UpdateCounts();
        }
    }

    private void MarkSelectionChanged()
    {
        _selectionVersion++;
        _activePlan = null;
    }

    public void InvalidatePlan() => _activePlan = null;

    public bool IsPlanCurrent(PreparedPlan? plan) =>
        plan is not null &&
        ReferenceEquals(_activePlan, plan) &&
        plan.SelectionVersion == _selectionVersion &&
        plan.ItemIds.Count > 0;

    public void SelectProfile(string profileId)
    {
        if (!IsIdle) return;
        _activeProfileId = profileId;
        foreach (var p in Profiles)
            p.IsActive = p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase);

        var ids = _engine.ResolveItems(profileId).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _suppressItemSelectionEvents = true;
        try
        {
            foreach (var item in _allItems)
                item.IsSelected = ids.Contains(item.Id);
        }
        finally
        {
            _suppressItemSelectionEvents = false;
        }
        MarkSelectionChanged();
        UpdateCounts();
        ActiveSection = "catalog";
        StatusMessage = $"Selected profile '{profileId}' ({SelectedCount} items).";
    }

    public void SelectAll(bool selected)
    {
        if (!IsIdle) return;
        _activeProfileId = "";
        foreach (var p in Profiles) p.IsActive = false;
        _suppressItemSelectionEvents = true;
        try
        {
            foreach (var item in _allItems)
                item.IsSelected = selected;
        }
        finally
        {
            _suppressItemSelectionEvents = false;
        }
        MarkSelectionChanged();
        UpdateCounts();
    }

    public PresetDocument SavePreset(string filePath)
    {
        if (!IsIdle)
            throw new InvalidOperationException("Wait for the current operation to finish before saving a preset.");
        var ids = GetSelectedIds();
        if (ids.Count == 0)
            throw new InvalidOperationException(AppStrings.Current.IsRussian
                ? "Выберите хотя бы один твик перед сохранением пресета."
                : "Select at least one tweak before saving a preset.");
        var name = Path.GetFileNameWithoutExtension(filePath);
        var saved = _engine.SavePreset(filePath, name, ids, $"Saved from Jettison {AppVersion} ({ids.Count} items)");
        StatusMessage = AppStrings.Current.FormatPresetSaved(saved.Name, saved.ItemIds.Count, filePath);
        return saved;
    }

    public (PresetDocument Preset, int SelectedItems, int UnknownCount) LoadPreset(string filePath)
    {
        if (!IsIdle)
            throw new InvalidOperationException("Wait for the current operation to finish before loading a preset.");
        var (preset, validIds, unknownIds) = _engine.LoadPreset(filePath);
        if (validIds.Count == 0)
            throw new InvalidOperationException(AppStrings.Current.IsRussian
                ? "Пресет не содержит известных ID из текущего каталога."
                : "Preset does not match any known catalog item IDs.");

        _activeProfileId = "";
        foreach (var p in Profiles) p.IsActive = false;
        var set = validIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _suppressItemSelectionEvents = true;
        try
        {
            foreach (var item in _allItems)
                item.IsSelected = set.Contains(item.Id);
        }
        finally
        {
            _suppressItemSelectionEvents = false;
        }
        MarkSelectionChanged();
        UpdateCounts();
        ActiveSection = "catalog";
        StatusMessage = AppStrings.Current.FormatPresetLoaded(preset.Name, SelectedCount, unknownIds.Count);
        return (preset, SelectedCount, unknownIds.Count);
    }

    public List<string> GetSelectedIds()
        => _allItems
            .Where(i => i.IsSelected)
            .Select(i => i.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool SelectionRequiresElevation(IReadOnlyCollection<string> itemIds)
    {
        if (itemIds.Count == 0) return false;
        var idSet = new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        return _allItems.Any(i => idSet.Contains(i.Id) && i.RequiresElevation);
    }

    public async Task<PreparedPlan?> BuildPlanAsync(IReadOnlyList<string> itemIds)
    {
        if (_isActionBusy || _isPreviewLoading) return null;
        var capturedIds = itemIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (capturedIds.Count == 0)
            throw new InvalidOperationException(AppStrings.Current.PlanEmptySelectionError);

        int versionAtStart = _selectionVersion;
        _activePlan = null;
        CancelInFlightPreview();
        SetActionBusy(true);
        ProgressIndeterminate = true;
        StatusMessage = $"Computing plan for {capturedIds.Count} selected item(s)...";
        try
        {
            var report = await Task.Run(() => _engine.Plan(itemIds: capturedIds));
            if (_selectionVersion != versionAtStart)
            {
                _activePlan = null;
                throw new InvalidOperationException(AppStrings.Current.PlanSelectionChangedError);
            }

            var prepared = new PreparedPlan(report, capturedIds, versionAtStart);
            _activePlan = prepared;
            return prepared;
        }
        finally
        {
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    public async Task<ApplyReport?> ApplyPlanAsync(PreparedPlan plan, string runId, bool restartExplorer)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (_isActionBusy || _isPreviewLoading) return null;
        if (!IsPlanCurrent(plan))
            throw new InvalidOperationException(AppStrings.Current.PlanSelectionChangedError);
        if (plan.ItemIds.Count == 0)
            throw new InvalidOperationException(AppStrings.Current.PlanEmptySelectionError);

        var capturedIds = plan.ItemIds;
        _activePlan = null;
        CancelInFlightPreview();
        SetActionBusy(true);
        ProgressIndeterminate = false;
        ProgressMax = Math.Max(1, capturedIds.Count);
        ProgressValue = 0;
        StatusMessage = $"Applying {capturedIds.Count} item(s)...";
        try
        {
            var report = await Task.Run(() => _engine.Apply(
                itemIds: capturedIds,
                confirmedPlan: plan.Report,
                runId: runId,
                restartExplorer: restartExplorer,
                progress: (title, cur, total) =>
                {
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        ProgressMax = total;
                        ProgressValue = cur;
                        StatusMessage = $"Applying ({cur}/{total}): {title}";
                    });
                }));
            StatusMessage = report.HasFailures
                ? $"Apply finished with {report.FailedCount} failure(s) (RunId={report.RunId}, Snapshot={report.SnapshotAction})."
                : $"Apply finished (RunId={report.RunId}, Snapshot={report.SnapshotAction}).";
            return report;
        }
        finally
        {
            await RefreshAllCoreAsync(preferredRunId: runId);
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    private void BeginRollbackPreviewForSelectedRun()
    {
        long reqId = ClearRollbackPreviewState();
        if (_selectedRun is null)
        {
            ProgressIndeterminate = false;
            SetPreviewLoading(false);
            return;
        }

        _ = LoadRollbackPreviewInternalAsync(_selectedRun, reqId, isPartOfAction: false);
    }

    public Task LoadRollbackPreviewAsync()
    {
        if (_isActionBusy) return Task.CompletedTask;
        long reqId = ClearRollbackPreviewState();
        if (_selectedRun is null)
        {
            ProgressIndeterminate = false;
            SetPreviewLoading(false);
            return Task.CompletedTask;
        }

        return LoadRollbackPreviewInternalAsync(_selectedRun, reqId, isPartOfAction: false);
    }

    private async Task LoadRollbackPreviewInternalAsync(RunSummary run, long requestId, bool isPartOfAction)
    {
        var runId = run.RunId;
        if (!isPartOfAction)
        {
            SetPreviewLoading(true);
            ProgressIndeterminate = true;
            StatusMessage = AppStrings.Current.FormatRollbackChecking(runId);
        }

        try
        {
            var preview = await Task.Run(() => RollbackFunc(runId, false, true, false));

            if (requestId != _previewRequestId ||
                (!isPartOfAction && _isActionBusy) ||
                _selectedRun is null ||
                !string.Equals(_selectedRun.RunId, runId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(preview.RunId, runId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RollbackItems.Clear();
            foreach (var it in preview.Items)
                RollbackItems.Add(new RollbackItemVm(it));

            _rollbackPreviewError = null;
            _selectedRunPreview = preview;
            if (!isPartOfAction)
            {
                int conflicts = CountRollbackConflicts(preview);
                int failed = CountFailedRollbackItems(preview);
                StatusMessage = failed > 0
                    ? $"Rollback preview ready for '{runId}' ({conflicts} conflict(s), {failed} failed)."
                    : $"Rollback preview ready for '{runId}' ({conflicts} conflict(s)).";
            }
        }
        catch (Exception ex)
        {
            if (requestId != _previewRequestId || (!isPartOfAction && _isActionBusy))
                return;

            RollbackItems.Clear();
            _selectedRunPreview = null;
            _rollbackPreviewError = ex.Message;
            if (!isPartOfAction)
                StatusMessage = $"Rollback preview error: {ex.Message}";
        }
        finally
        {
            if (!isPartOfAction && requestId == _previewRequestId)
            {
                ProgressIndeterminate = false;
                SetPreviewLoading(false);
            }
            if (requestId == _previewRequestId)
                NotifyRollbackState();
        }
    }

    public async Task<RollbackReport?> ExecuteRollbackAsync(bool force, string? expectedRunId = null)
    {
        if (_isActionBusy || _isPreviewLoading) return null;
        if (!HasMatchingPreview) return null;

        var preview = SelectedRunPreview!;
        if (!string.IsNullOrWhiteSpace(expectedRunId) &&
            !string.Equals(preview.RunId, expectedRunId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (force && !HasOverridableConflict(preview))
            return null;

        var runId = preview.RunId;
        CancelInFlightPreview();
        SetActionBusy(true);
        ProgressIndeterminate = true;
        StatusMessage = force ? $"Force rolling back '{runId}'..." : $"Rolling back '{runId}' (preserving conflicts)...";
        try
        {
            var report = await Task.Run(() => RollbackFunc(
                runId,
                force,
                false,
                RollbackRestartExplorer));
            int conflicts = CountRollbackConflicts(report);
            int failed = CountFailedRollbackItems(report);
            StatusMessage = failed > 0
                ? $"Rollback finished for '{runId}': {conflicts} conflict(s), {failed} failed."
                : $"Rollback finished for '{runId}': {conflicts} conflict(s) remaining.";
            return report;
        }
        finally
        {
            await RefreshAllCoreAsync(preferredRunId: runId);
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    private static AppxBatchQueryResult QueryAppxForReinstallVerification(string packageName)
    {
        return AppxEngine.QueryBatchDetailed(
            [packageName],
            options: new AppxQueryOptions
            {
                QueryCurrentUser = true,
                RequireCurrentUser = true,
                QueryProvisioned = true,
                RequireProvisioned = false,
                QueryAllUsers = false,
                RequireAllUsers = false
            });
    }

    public async Task<ReinstallVerificationResult?> ReinstallAppxAsync(
        string wingetId,
        string? packageName,
        string kind = "appx",
        string? displayName = null,
        bool provisionedRemoved = false)
    {
        if (_isActionBusy || _isPreviewLoading) return null;
        CancelInFlightPreview();
        SetActionBusy(true);
        ProgressIndeterminate = true;
        bool isOneDrive = kind.Equals("onedrive-uninstall", StringComparison.OrdinalIgnoreCase);
        var targetName = !string.IsNullOrWhiteSpace(packageName)
            ? packageName
            : !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : wingetId;
        StatusMessage = isOneDrive
            ? $"Reinstalling {targetName} ({wingetId}) via WinGet..."
            : $"Reinstalling {targetName} ({wingetId}) via WinGet msstore...";

        ReinstallVerificationResult? verification = null;
        try
        {
            verification = await Task.Run(() =>
            {
                var res = isOneDrive
                    ? ReinstallOneDriveFunc(wingetId)
                    : ReinstallAppxFunc(wingetId);

                return isOneDrive
                    ? ReinstallVerifier.VerifyOneDrive(
                        targetName,
                        res.ExitCode,
                        res.Output,
                        VerifyOneDriveScanFunc)
                    : ReinstallVerifier.VerifyAppx(
                        targetName,
                        packageName,
                        provisionedRemoved,
                        res.ExitCode,
                        res.Output,
                        VerifyAppxQueryFunc);
            });

            return verification;
        }
        finally
        {
            await RefreshAllCoreAsync();
            if (verification is not null)
            {
                var verdictMessage = ReinstallVerifier.FormatStatusMessage(verification, AppStrings.Current.IsRussian);
                StatusMessage = HasRefreshErrors
                    ? $"{verdictMessage} ({BuildRefreshStatusMessage()})"
                    : verdictMessage;
            }
            ProgressIndeterminate = false;
            SetActionBusy(false);
        }
    }

    public bool TryRelaunchAsAdministrator(IReadOnlyList<string>? selectedIds = null, bool promptPlan = false)
    {
        var knownIds = _engine.Catalog.Items.Select(i => i.Id).ToList();
        var lang = AppStrings.Current.IsRussian ? "ru" : "en";
        var args = ElevationSelectionTransfer.BuildRelaunchArgs(
            selectedIds,
            knownIds,
            promptPlan: promptPlan,
            themeMode: CurrentThemeModeName,
            language: lang);

        return RelaunchProcessAsAdministrator(args, swallowCancel: true, StartElevatedProcessFunc);
    }

    public static void RelaunchAsAdministrator()
    {
        RelaunchProcessAsAdministrator(args: null, swallowCancel: false, startProcessOverride: null);
    }

    private static bool RelaunchProcessAsAdministrator(
        IReadOnlyList<string>? args,
        bool swallowCancel,
        Func<ProcessStartInfo, bool>? startProcessOverride)
    {
        var exe = Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException("Could not determine the Jettison executable path.");

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        if (args is not null)
        {
            foreach (var a in args)
                psi.ArgumentList.Add(a);
        }

        try
        {
            if (startProcessOverride is not null)
                return startProcessOverride(psi);

            using var proc = Process.Start(psi);
            if (proc is null)
                throw new InvalidOperationException("Elevated Jettison process failed to start.");
        }
        catch (Win32Exception ex) when (swallowCancel && ElevationSelectionTransfer.IsUacCancelled(ex))
        {
            return false;
        }

        Application.Current?.Shutdown();
        return true;
    }

    public void ToggleStartupApp(StartupAppVm vm)
    {
        if (!IsIdle) return;
        if (vm.RequiresElevation && !IsElevated)
            throw new UnauthorizedAccessException($"'{vm.Name}' is an all-users startup entry. Click 'Restart as Admin' in the top bar to change it.");

        bool nextState = !vm.Enabled;
        StartupAppsEngine.SetEnabled(vm.Entry, nextState);
        vm.Enabled = nextState;
        UpdateStartupCounts();
        StatusMessage = $"{(nextState ? "Enabled" : "Disabled")} startup app '{vm.Name}' ({vm.LocationLabel}).";
    }

    public void RefreshStartupApps()
    {
        if (!IsIdle) return;
        _allStartupApps = StartupAppsEngine.ListAll().Select(s => new StartupAppVm(s)).ToList();
        UpdateStartupCounts();
        RefreshStartupFilter();
        StatusMessage = $"Refreshed Startup Apps: {StartupEnabledCount} enabled, {StartupDisabledCount} disabled.";
    }

    private void RefreshStartupFilter()
    {
        VisibleStartupApps.Clear();
        var q = _startupSearchText.Trim();
        foreach (var item in _allStartupApps)
        {
            if (!string.IsNullOrEmpty(q) &&
                !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Command.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.LocationLabel.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            VisibleStartupApps.Add(item);
        }
        Notify(nameof(HasNoVisibleStartupApps));
    }

    private void UpdateStartupCounts()
    {
        StartupTotalCount = _allStartupApps.Count;
        StartupEnabledCount = _allStartupApps.Count(s => s.Enabled);
        StartupDisabledCount = StartupTotalCount - StartupEnabledCount;
    }

    private void RefreshFilter()
    {
        VisibleItems.Clear();
        var q = _searchText.Trim();
        foreach (var item in _allItems)
        {
            if (_selectedCategory != "all" && !item.CategoryLower.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrEmpty(q) &&
                !item.Title.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Id.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.DetailsText.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            VisibleItems.Add(item);
        }
        Notify(nameof(HasNoVisibleItems));
    }

    private void UpdateCounts()
    {
        SelectedCount = _allItems.Count(i => i.IsSelected);
    }
}
