using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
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
    public string Risk => Scan.Risk.ToUpperInvariant();
    public string RebootRequirement => Scan.RebootRequirement;
    public string RollbackMethod => Scan.RollbackMethod;
    public string RollbackNotes => Scan.RollbackNotes;
    public bool Eligible => Scan.Eligible;
    public bool Compliant => Scan.Compliant;
    public bool RequiresElevation => Scan.RequiresElevation;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string StatusText => !Eligible ? "Ineligible" : Compliant ? "Applied" : "Pending";

    public Brush StatusBackground => !Eligible
        ? new SolidColorBrush(Color.FromRgb(110, 110, 110))
        : Compliant
            ? new SolidColorBrush(Color.FromRgb(16, 124, 16))
            : new SolidColorBrush(Color.FromRgb(0, 103, 192));

    public string SourceText => Scan.Source is null
        ? "Built-in"
        : $"{Scan.Source.Repo} ({Scan.Source.License}) — {Scan.Source.Path}";

    public string DetailsText
    {
        get
        {
            var lines = new List<string>();
            if (Scan.Operations is { Count: > 0 })
            {
                foreach (var o in Scan.Operations)
                {
                    var cur = o.ValueExists ? $"{o.CurrentKind}={o.CurrentValue}" : o.KeyExists ? "<value absent>" : "<key+value absent>";
                    var mark = o.Compliant ? "[OK]" : "[CHANGE]";
                    lines.Add($"{mark} {o.Path}  |  current: {cur}  ->  target: {o.DesiredKind}={o.DesiredValue}");
                }
            }
            else if (Scan.AppxState is not null)
            {
                var a = Scan.AppxState;
                lines.Add($"Package: {a.PackageName}");
                lines.Add($"CurrentUser: {(a.CurrentUserInstalled ? $"Installed ({a.CurrentUserVersion})" : "Not installed")}");
                lines.Add($"Provisioned (new users): {(a.ProvisionedInstalled ? $"Installed ({a.ProvisionedVersion})" : "Not provisioned")}");
                lines.Add($"Local AppData: {(a.AppDataExists ? $"Present ({a.AppDataPath})" : "Absent")}");
            }
            lines.Add($"Rollback: {RollbackMethod} — {RollbackNotes}");
            lines.Add($"Source: {SourceText}");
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
    public bool IsAppxReinstall => Item.Kind == "appx" && Item.Status == "ReinstallRequired" && !string.IsNullOrWhiteSpace(Item.WinGetId);
    public string? WinGetId => Item.WinGetId;
    public string? ReinstallCommand => Item.ReinstallCommand;

    public Brush StatusBackground => Status switch
    {
        "Conflict" => new SolidColorBrush(Color.FromRgb(196, 43, 28)),
        "WillRestore" or "Restored" or "RestoredForced" => new SolidColorBrush(Color.FromRgb(16, 124, 16)),
        "AlreadyRestored" or "SkippedUnchanged" or "Reinstalled" => new SolidColorBrush(Color.FromRgb(102, 102, 102)),
        "ReinstallRequired" => new SolidColorBrush(Color.FromRgb(157, 93, 0)),
        _ => new SolidColorBrush(Color.FromRgb(0, 103, 192))
    };

    public string SummaryLine
    {
        get
        {
            if (Item.Kind == "appx")
            {
                return $"Package={Item.PackageName} | CurrentUserNow={Item.CurrentUserInstalledNow} | ProvisionedNow={Item.ProvisionedInstalledNow} | AppDataBefore={Item.AppDataExistedBefore} -> Now={Item.AppDataExistsNow}";
            }
            if (Item.Operations is { Count: > 0 })
            {
                var conflicts = Item.Operations.Where(o => o.Status == "Conflict").ToList();
                if (conflicts.Count > 0)
                {
                    return string.Join(Environment.NewLine, conflicts.Select(c =>
                        $"CONFLICT {c.FullPath}: expected {c.ExpectedKind}={c.ExpectedValue}, actual exists={c.ActualExists} {c.ActualKind}={c.ActualValue}"));
                }
                int will = Item.Operations.Count(o => o.Status is "WillRestore" or "Restored" or "RestoredForced");
                int already = Item.Operations.Count(o => o.Status is "AlreadyRestored" or "SkippedUnchanged");
                return $"Registry operations: {will} to restore / restored, {already} unchanged or already restored.";
            }
            return Item.Note ?? "";
        }
    }
}

public sealed class ProfileButtonVm
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public int ItemCount { get; init; }
    public string Label => $"{Id} ({ItemCount})";
}

public sealed class MainViewModel : ObservableObject
{
    private readonly DebloatEngine _engine = new();
    private List<CatalogItemVm> _allItems = [];
    private string _selectedCategory = "all";
    private string _searchText = "";
    private string _statusMessage = "Ready";
    private bool _isBusy;
    private int _progressValue;
    private int _progressMax = 100;
    private bool _progressIndeterminate;
    private string _osBanner = "Scanning OS...";
    private bool _isElevated;
    private int _totalCount;
    private int _appliedCount;
    private int _pendingCount;
    private int _selectedCount;
    private RunSummary? _selectedRun;
    private RollbackReport? _selectedRunPreview;
    private bool _rollbackRestartExplorer = true;

    public DebloatEngine Engine => _engine;

    public ObservableCollection<ProfileButtonVm> Profiles { get; } = [];
    public ObservableCollection<CatalogItemVm> VisibleItems { get; } = [];
    public ObservableCollection<RunSummary> Runs { get; } = [];
    public ObservableCollection<RollbackItemVm> RollbackItems { get; } = [];

    public string ThirdPartyNotices { get; }

    public MainViewModel()
    {
        ThirdPartyNotices = CatalogLoader.LoadThirdPartyNotices();
        foreach (var p in _engine.Profiles.Profiles)
        {
            Profiles.Add(new ProfileButtonVm
            {
                Id = p.Id,
                Title = p.Title,
                Description = p.Description,
                ItemCount = _engine.ResolveItems(p.Id).Count
            });
        }
    }

    public string OsBanner { get => _osBanner; set => SetField(ref _osBanner, value); }
    public bool IsElevated { get => _isElevated; set { if (SetField(ref _isElevated, value)) { Notify(nameof(NeedsElevationBanner)); Notify(nameof(ElevationBadgeText)); } } }
    public bool NeedsElevationBanner => !IsElevated;
    public string ElevationBadgeText => IsElevated ? "Administrator" : "Standard User";

    public string StatusMessage { get => _statusMessage; set => SetField(ref _statusMessage, value); }
    public bool IsBusy { get => _isBusy; set { if (SetField(ref _isBusy, value)) Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    public int ProgressValue { get => _progressValue; set => SetField(ref _progressValue, value); }
    public int ProgressMax { get => _progressMax; set => SetField(ref _progressMax, value); }
    public bool ProgressIndeterminate { get => _progressIndeterminate; set => SetField(ref _progressIndeterminate, value); }

    public int TotalCount { get => _totalCount; set => SetField(ref _totalCount, value); }
    public int AppliedCount { get => _appliedCount; set => SetField(ref _appliedCount, value); }
    public int PendingCount { get => _pendingCount; set => SetField(ref _pendingCount, value); }
    public int SelectedCount { get => _selectedCount; set => SetField(ref _selectedCount, value); }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set { if (SetField(ref _selectedCategory, value)) RefreshFilter(); }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (SetField(ref _searchText, value)) RefreshFilter(); }
    }

    public RunSummary? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (SetField(ref _selectedRun, value))
            {
                _ = LoadRollbackPreviewAsync();
            }
        }
    }

    public RollbackReport? SelectedRunPreview
    {
        get => _selectedRunPreview;
        set
        {
            if (SetField(ref _selectedRunPreview, value))
            {
                Notify(nameof(RollbackBannerText));
                Notify(nameof(HasRollbackConflicts));
                Notify(nameof(HasSelectedRun));
            }
        }
    }

    public bool HasSelectedRun => SelectedRunPreview is not null;
    public bool HasRollbackConflicts => (SelectedRunPreview?.ConflictCount ?? 0) > 0;
    public bool RollbackRestartExplorer { get => _rollbackRestartExplorer; set => SetField(ref _rollbackRestartExplorer, value); }

    public string RollbackBannerText
    {
        get
        {
            if (SelectedRunPreview is null) return "Select a saved run to inspect live rollback status and conflicts.";
            int conflicts = SelectedRunPreview.ConflictCount;
            int willRestore = SelectedRunPreview.Items.Count(i => i.Status == "WillRestore");
            int reinstall = SelectedRunPreview.Items.Count(i => i.Status == "ReinstallRequired");
            if (conflicts > 0)
                return $"Warning: {conflicts} registry conflict(s) detected (external edits after Apply). Safe rollback will skip conflicts; Force rollback will overwrite them. ({willRestore} clean to restore, {reinstall} Appx require reinstall.)";
            return $"Ready to restore cleanly: {willRestore} registry item(s) will be restored, {reinstall} Appx item(s) marked ReinstallRequired.";
        }
    }

    public async Task RefreshAllAsync()
    {
        IsBusy = true;
        ProgressIndeterminate = true;
        StatusMessage = "Scanning Windows registry & Appx state...";
        try
        {
            var prevSelection = _allItems.ToDictionary(i => i.Id, i => i.IsSelected, StringComparer.OrdinalIgnoreCase);
            bool hadPrev = prevSelection.Count > 0;

            var (scan, runs) = await Task.Run(() => (_engine.Scan(), _engine.ListRuns()));

            OsBanner = $"Windows 11 {scan.OS.EditionId} ({scan.OS.DisplayVersion})  ·  Build {scan.OS.BuildString}  ·  {scan.OS.Architecture}  ·  {scan.OS.User}";
            IsElevated = scan.OS.IsElevated;

            var recommendedIds = _engine.ResolveItems("recommended")
                .Select(i => i.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _allItems = scan.Items.Select(s =>
            {
                var vm = new CatalogItemVm(s);
                if (hadPrev && prevSelection.TryGetValue(s.Id, out var wasSel))
                    vm.IsSelected = wasSel;
                else if (!hadPrev)
                    vm.IsSelected = s.Eligible && !s.Compliant && recommendedIds.Contains(s.Id);
                vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(CatalogItemVm.IsSelected)) UpdateCounts(); };
                return vm;
            }).ToList();

            TotalCount = scan.TotalItems;
            AppliedCount = scan.CompliantItems;
            PendingCount = scan.PendingItems;
            RefreshFilter();
            UpdateCounts();

            var prevRunId = SelectedRun?.RunId;
            Runs.Clear();
            foreach (var r in runs) Runs.Add(r);
            SelectedRun = Runs.FirstOrDefault(r => r.RunId == prevRunId) ?? Runs.FirstOrDefault();

            StatusMessage = $"Scan complete: {AppliedCount}/{TotalCount} compliant, {PendingCount} pending ({Runs.Count} saved run(s)).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Scan error: {ex.Message}";
        }
        finally
        {
            ProgressIndeterminate = false;
            IsBusy = false;
        }
    }

    public void SelectProfile(string profileId)
    {
        var ids = _engine.ResolveItems(profileId).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allItems)
            item.IsSelected = ids.Contains(item.Id);
        UpdateCounts();
        StatusMessage = $"Selected profile '{profileId}' ({SelectedCount} items).";
    }

    public void SelectAll(bool selected)
    {
        foreach (var item in _allItems)
            item.IsSelected = selected;
        UpdateCounts();
    }

    public List<string> GetSelectedIds()
        => _allItems.Where(i => i.IsSelected).Select(i => i.Id).ToList();

    public async Task<PlanReport> BuildPlanForSelectedAsync()
    {
        var ids = GetSelectedIds();
        IsBusy = true;
        ProgressIndeterminate = true;
        StatusMessage = $"Computing plan for {ids.Count} selected item(s)...";
        try
        {
            return await Task.Run(() => _engine.Plan(itemIds: ids));
        }
        finally
        {
            ProgressIndeterminate = false;
            IsBusy = false;
        }
    }

    public async Task<ApplyReport> ApplySelectedAsync(string runId, bool restartExplorer)
    {
        var ids = GetSelectedIds();
        IsBusy = true;
        ProgressIndeterminate = false;
        ProgressMax = Math.Max(1, ids.Count);
        ProgressValue = 0;
        StatusMessage = $"Applying {ids.Count} item(s)...";
        try
        {
            var report = await Task.Run(() => _engine.Apply(
                itemIds: ids,
                runId: runId,
                restartExplorer: restartExplorer,
                progress: (title, cur, total) =>
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        ProgressMax = total;
                        ProgressValue = cur;
                        StatusMessage = $"Applying ({cur}/{total}): {title}";
                    });
                }));
            StatusMessage = $"Apply finished (RunId={report.RunId}, Snapshot={report.SnapshotAction}).";
            return report;
        }
        finally
        {
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    public async Task LoadRollbackPreviewAsync()
    {
        RollbackItems.Clear();
        if (SelectedRun is null)
        {
            SelectedRunPreview = null;
            return;
        }
        IsBusy = true;
        ProgressIndeterminate = true;
        StatusMessage = $"Checking live rollback status & conflicts for '{SelectedRun.RunId}'...";
        try
        {
            var runId = SelectedRun.RunId;
            var preview = await Task.Run(() => _engine.Rollback(runId: runId, force: false, dryRun: true));
            SelectedRunPreview = preview;
            foreach (var it in preview.Items)
                RollbackItems.Add(new RollbackItemVm(it));
            StatusMessage = $"Rollback preview ready for '{runId}' ({preview.ConflictCount} conflict(s)).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Rollback preview error: {ex.Message}";
        }
        finally
        {
            ProgressIndeterminate = false;
            IsBusy = false;
        }
    }

    public async Task<RollbackReport?> ExecuteRollbackAsync(bool force)
    {
        if (SelectedRun is null) return null;
        var runId = SelectedRun.RunId;
        IsBusy = true;
        ProgressIndeterminate = true;
        StatusMessage = force ? $"Force rolling back '{runId}'..." : $"Rolling back '{runId}' (preserving conflicts)...";
        try
        {
            var report = await Task.Run(() => _engine.Rollback(
                runId: runId,
                force: force,
                dryRun: false,
                restartExplorer: RollbackRestartExplorer));
            StatusMessage = $"Rollback finished for '{runId}': {report.ConflictCount} conflict(s) remaining.";
            return report;
        }
        finally
        {
            ProgressIndeterminate = false;
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    public async Task<(int ExitCode, string Output)> ReinstallAppxAsync(string wingetId, string packageName)
    {
        IsBusy = true;
        ProgressIndeterminate = true;
        StatusMessage = $"Reinstalling {packageName} ({wingetId}) via WinGet msstore...";
        try
        {
            var res = await Task.Run(() => AppxEngine.ReinstallViaWinGet(wingetId));
            StatusMessage = res.ExitCode == 0
                ? $"Reinstalled {packageName} cleanly."
                : $"WinGet reinstall exited with code {res.ExitCode}.";
            return res;
        }
        finally
        {
            ProgressIndeterminate = false;
            IsBusy = false;
            await RefreshAllAsync();
        }
    }

    public static void RelaunchAsAdministrator()
    {
        var exe = Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exe)) return;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
        Application.Current.Shutdown();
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
                !item.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            VisibleItems.Add(item);
        }
    }

    private void UpdateCounts()
    {
        SelectedCount = _allItems.Count(i => i.IsSelected);
    }
}
