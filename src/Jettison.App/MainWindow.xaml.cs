using System.Windows;
using System.Windows.Controls;

namespace Jettison.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
        if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.RefreshAllAsync();
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            MainViewModel.RelaunchAsAdministrator();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not relaunch elevated: {ex.Message}", "Jettison", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
        => await _vm.RefreshAllAsync();

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string profileId })
            _vm.SelectProfile(profileId);
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e) => _vm.SelectAll(true);
    private void ClearAllButton_Click(object sender, RoutedEventArgs e) => _vm.SelectAll(false);

    private void CategoryFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string cat })
            _vm.SelectedCategory = cat;
    }

    private async void PlanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var ids = _vm.GetSelectedIds();
        if (ids.Count == 0)
        {
            MessageBox.Show(this, "Select at least one item or profile first.", "Jettison", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var plan = await _vm.BuildPlanForSelectedAsync();
            var dlg = new PlanDialog(plan) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                var apply = await _vm.ApplySelectedAsync(dlg.SelectedRunId, dlg.RestartExplorer);
                int applied = apply.Items.Count(i => i.Status == "Applied");
                int already = apply.Items.Count(i => i.Status == "AlreadyCompliant");
                MessageBox.Show(
                    this,
                    $"Apply complete (RunId: {apply.RunId}).\nApplied: {applied}\nAlready compliant: {already}\nSnapshot: {apply.SnapshotPath}",
                    "Jettison",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RollbackSafeButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var report = await _vm.ExecuteRollbackAsync(force: false);
            if (report is null) return;
            var msg = report.ConflictCount > 0
                ? $"Rollback completed with {report.ConflictCount} conflict(s) skipped (external edits were preserved).\nUse 'Force Rollback' if you want to overwrite those values."
                : $"Rollback for '{report.RunId}' completed cleanly with 0 conflicts.";
            MessageBox.Show(this, msg, "Jettison Rollback", MessageBoxButton.OK,
                report.ConflictCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison Rollback Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RollbackForceButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "Force Rollback will overwrite registry values that were modified externally after Apply. Continue?",
            "Confirm Force Rollback",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var report = await _vm.ExecuteRollbackAsync(force: true);
            if (report is not null)
            {
                MessageBox.Show(this, $"Forced rollback for '{report.RunId}' finished (Conflicts: {report.ConflictCount}).",
                    "Jettison Rollback", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison Rollback Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ReinstallAppxButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RollbackItemVm item } || string.IsNullOrWhiteSpace(item.WinGetId)) return;
        try
        {
            var (rc, output) = await _vm.ReinstallAppxAsync(item.WinGetId, item.Item.PackageName ?? item.Title);
            MessageBox.Show(
                this,
                rc == 0
                    ? $"Successfully reinstalled {item.Item.PackageName}."
                    : $"WinGet exited with code {rc}:\n\n{output}",
                "Jettison Reinstall",
                MessageBoxButton.OK,
                rc == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Reinstall Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyCommandButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string cmd } && !string.IsNullOrWhiteSpace(cmd))
        {
            Clipboard.SetText(cmd);
            _vm.StatusMessage = $"Copied to clipboard: {cmd}";
        }
    }
}
