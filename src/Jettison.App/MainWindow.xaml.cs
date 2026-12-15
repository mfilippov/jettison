using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Jettison.App;

public partial class MainWindow : Window
{
    private const double ScreenshotWidth = 1200;
    private const double ScreenshotHeight = 800;
    private const double ScreenshotDpi = 192.0;

    private readonly MainViewModel _vm = new();
    private string? _screenshotOutPath;

    public MainWindow()
    {
        InitializeComponent();
        WindowBackdropHelper.ApplyWin11Chrome(this);
        DataContext = _vm;

        ApplyStartupUiArgs();
        if (!string.IsNullOrWhiteSpace(_screenshotOutPath))
        {
            ConfigureScreenshotWindow();
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
            if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
        }

        SourceInitialized += (_, _) => WindowBackdropHelper.SyncTitleBarTheme(this, _vm.CurrentForcedDarkMode);
        Loaded += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_screenshotOutPath) && Jettison.Core.EdgeRemoval.RecoveryPending)
                new EdgeWindow { Owner = this }.ShowDialog();
            await _vm.RefreshAllAsync();
            if (!string.IsNullOrWhiteSpace(_screenshotOutPath))
            {
                // Keep workstation and account names out of documentation screenshots.
                int userSeparator = _vm.OsBanner.LastIndexOf("  ·  ", StringComparison.Ordinal);
                if (userSeparator >= 0) _vm.OsBanner = _vm.OsBanner[..userSeparator];
                await Task.Delay(350);
                try
                {
                    Jettison.Core.CliCommandParser.ValidateOutputPathSafety(_screenshotOutPath, "--ui-screenshot");
                    RenderWindowToPng(_screenshotOutPath);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    Application.Current.Shutdown(1);
                    return;
                }
                Close();
                return;
            }

            if (_vm.SelectionTransferError is not null)
            {
                var msg = AppStrings.Current.IsRussian
                    ? $"Переданный при перезапуске список выбранных элементов отклонён как некорректный ({_vm.SelectionTransferError}).\n\nВыбор оставлен пустым (отката к рекомендуемому профилю не было). Выберите нужные элементы вручную."
                    : $"The transferred selection arguments were rejected as invalid ({_vm.SelectionTransferError}).\n\nSelection was left empty (did not fall back to the Recommended profile). Please select items manually.";
                MessageBox.Show(this, msg, "Jettison", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (_vm.ConsumePendingElevationPlanPrompt())
            {
                var ids = _vm.GetSelectedIds();
                if (ids.Count > 0)
                    await RunPlanAndApplyInteractiveAsync(ids);
            }
        };
    }

    private void ConfigureScreenshotWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -8000;
        Top = -8000;
        MinWidth = ScreenshotWidth + 40;
        MinHeight = ScreenshotHeight + 40;
        Width = ScreenshotWidth + 40;
        Height = ScreenshotHeight + 40;

        if (Content is FrameworkElement root)
        {
            root.Width = ScreenshotWidth;
            root.Height = ScreenshotHeight;
            root.HorizontalAlignment = HorizontalAlignment.Left;
            root.VerticalAlignment = VerticalAlignment.Top;
        }
    }

    private void ApplyStartupUiArgs()
    {
        IReadOnlyList<string> args = App.StartupArgs.Count > 0
            ? App.StartupArgs
            : Environment.GetCommandLineArgs().Skip(1).ToArray();

        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--ui-theme", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                _vm.SetThemeMode(args[++i]);
            else if (args[i].Equals("--ui-lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                _vm.SetLanguage(args[++i]);
            else if (args[i].Equals("--ui-search", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
                _vm.SearchText = args[++i];
            else if (args[i].Equals("--ui-section", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                var sec = args[++i].ToLowerInvariant();
                if (sec is "catalog" or "startup" or "history" or "about")
                    _vm.ActiveSection = sec;
            }
            else if (args[i].Equals("--ui-screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                _screenshotOutPath = args[++i];
            }
        }

        _vm.ApplyStartupSelectionTransferArgs(args);
    }

    private void RenderWindowToPng(string outPath)
    {
        if (Content is not FrameworkElement root) return;

        root.Width = ScreenshotWidth;
        root.Height = ScreenshotHeight;
        root.HorizontalAlignment = HorizontalAlignment.Left;
        root.VerticalAlignment = VerticalAlignment.Top;
        UpdateLayout();

        var offset = VisualTreeHelper.GetOffset(root);
        if (Math.Abs(root.ActualWidth - ScreenshotWidth) > 0.5 ||
            Math.Abs(root.ActualHeight - ScreenshotHeight) > 0.5 ||
            Math.Abs(offset.X) > 0.5 ||
            Math.Abs(offset.Y) > 0.5 ||
            LayoutInformation.GetLayoutClip(root) is not null)
        {
            var targetSize = new Size(ScreenshotWidth, ScreenshotHeight);
            root.Measure(targetSize);
            root.Arrange(new Rect(targetSize));
        }

        const double dipW = ScreenshotWidth;
        const double dipH = ScreenshotHeight;
        const double dpiScale = ScreenshotDpi / 96.0;
        int pixW = (int)Math.Ceiling(dipW * dpiScale);
        int pixH = (int)Math.Ceiling(dipH * dpiScale);

        var dvBg = new DrawingVisual();
        using (var dc = dvBg.RenderOpen())
        {
            Brush? bg = Background;
            if (bg is null || (bg is SolidColorBrush scb && scb.Color.A == 0))
            {
                bg = (_vm.CurrentForcedDarkMode ?? WindowBackdropHelper.IsSystemDarkMode())
                    ? new SolidColorBrush(Color.FromRgb(32, 32, 32))
                    : new SolidColorBrush(Color.FromRgb(243, 243, 243));
            }
            dc.DrawRectangle(bg, null, new Rect(0, 0, dipW, dipH));
        }

        var rtb = new RenderTargetBitmap(pixW, pixH, ScreenshotDpi, ScreenshotDpi, PixelFormats.Pbgra32);
        rtb.Render(dvBg);
        rtb.Render(root);

        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }

    private void NavSection_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string section })
            _vm.ActiveSection = section;
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        try
        {
            var selectedIds = _vm.GetSelectedIds();
            if (!_vm.TryRelaunchAsAdministrator(selectedIds, promptPlan: false))
            {
                _vm.StatusMessage = AppStrings.Current.IsRussian
                    ? "Запуск от имени администратора отменён. Текущий выбор сохранён."
                    : "Administrator elevation was cancelled. Current selection preserved.";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not relaunch elevated: {ex.Message}", "Jettison", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        await _vm.RefreshAllAsync();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        var dlg = new SaveFileDialog
        {
            Title = "Export Jettison Audit Report",
            FileName = $"jettison-audit-{DateTime.Now:yyyyMMdd-HHmmss}.md",
            Filter = "Markdown Report (*.md)|*.md|JSON Report (*.json)|*.json",
            DefaultExt = ".md"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _vm.ExportAuditReport(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Export Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        if (sender is Button { Tag: string profileId })
            _vm.SelectProfile(profileId);
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        _vm.SelectAll(true);
    }

    private void ClearAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        _vm.SelectAll(false);
    }

    private void ToggleLanguageButton_Click(object sender, RoutedEventArgs e) => _vm.ToggleLanguage();

    private void EdgeToolsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        try
        {
            var dlg = new EdgeWindow { Owner = this };
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SavePresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        if (_vm.GetSelectedIds().Count == 0)
        {
            MessageBox.Show(
                this,
                AppStrings.Current.IsRussian ? "Выберите хотя бы один твик перед сохранением пресета." : "Select at least one tweak before saving a preset.",
                "Jettison",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = AppStrings.Current.IsRussian ? "Сохранить пресет Jettison" : "Save Jettison Preset",
            FileName = $"jettison-preset-{DateTime.Now:yyyyMMdd}.json",
            Filter = "Jettison Preset (*.json)|*.json",
            DefaultExt = ".json"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _vm.SavePreset(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        var dlg = new OpenFileDialog
        {
            Title = AppStrings.Current.IsRussian ? "Загрузить пресет Jettison" : "Load Jettison Preset",
            Filter = "Jettison Preset (*.json)|*.json|All Files (*.*)|*.*",
            DefaultExt = ".json"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var (preset, count, unknown) = _vm.LoadPreset(dlg.FileName);
            if (unknown > 0)
            {
                MessageBox.Show(
                    this,
                    AppStrings.Current.FormatPresetLoaded(preset.Name, count, unknown),
                    "Jettison",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CycleThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.CycleThemeMode();
        WindowBackdropHelper.SyncTitleBarTheme(this, _vm.CurrentForcedDarkMode);
    }
    private void ClearSearchButton_Click(object sender, RoutedEventArgs e) => _vm.SearchText = "";
    private void ClearStartupSearchButton_Click(object sender, RoutedEventArgs e) => _vm.StartupSearchText = "";
    private void RefreshStartupButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        _vm.RefreshStartupApps();
    }

    private void ToggleStartupAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        if (sender is not Button { Tag: StartupAppVm item }) return;
        try
        {
            _vm.ToggleStartupApp(item);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Startup Apps", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CategoryFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string cat })
            _vm.SelectedCategory = cat;
    }

    private async void PlanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;

        var ids = _vm.GetSelectedIds();
        if (ids.Count == 0)
        {
            MessageBox.Show(this, AppStrings.Current.PlanEmptySelectionError, "Jettison", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!_vm.IsElevated && _vm.SelectionRequiresElevation(ids))
        {
            var promptText = AppStrings.Current.IsRussian
                ? "Один или несколько выбранных твиков требуют прав администратора (политики HKLM, службы, задачи, компоненты DISM или подготовленные приложения).\n\nПерезапустить Jettison от имени администратора? Выбранные ID будут переданы, после повторного сканирования под учётной записью администратора откроется новый предпросмотр плана для подтверждения (изменения не применяются автоматически)."
                : "One or more selected tweaks require Administrator privileges (HKLM policies, services, tasks, DISM features, or provisioned apps).\n\nRestart Jettison as Administrator now? Selected item IDs will be preserved, rescanned under the elevated account, and a fresh plan will be shown for confirmation (nothing is applied automatically).";
            var promptTitle = AppStrings.Current.IsRussian
                ? "Требуются права администратора"
                : "Administrator Elevation Required";
            var ans = MessageBox.Show(
                this,
                promptText,
                promptTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans == MessageBoxResult.Yes)
            {
                try
                {
                    if (!_vm.TryRelaunchAsAdministrator(ids, promptPlan: true))
                    {
                        _vm.StatusMessage = AppStrings.Current.IsRussian
                            ? "Запуск от имени администратора отменён. Текущий выбор сохранён."
                            : "Administrator elevation was cancelled. Current selection preserved.";
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not relaunch elevated: {ex.Message}", "Jettison", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            return;
        }

        await RunPlanAndApplyInteractiveAsync(ids);
    }

    private async Task RunPlanAndApplyInteractiveAsync(IReadOnlyList<string> ids)
    {
        try
        {
            var prepared = await _vm.BuildPlanAsync(ids);
            if (prepared is null) return;

            var dlg = new PlanDialog(prepared.Report) { Owner = this };
            if (dlg.ShowDialog() != true)
            {
                _vm.InvalidatePlan();
                return;
            }

            var apply = await _vm.ApplyPlanAsync(prepared, dlg.SelectedRunId, dlg.RestartExplorer);
            if (apply is null) return;

            int applied = apply.Items.Count(i => i.Status == "Applied");
            int already = apply.Items.Count(i => i.Status is "AlreadyCompliant" or "SkippedByPlan");
            int skipped = apply.Items.Count(i => i.Status is "SkippedIneligible" or "SkippedMdmManaged");
            var failedItems = apply.Items.Where(i => i.Status == "Failed").ToList();
            var summary = $"Apply {(failedItems.Count > 0 ? "completed with errors" : "complete")} (RunId: {apply.RunId}).\nApplied: {applied}\nNo action needed in plan: {already}";
            if (skipped > 0)
                summary += $"\nSkipped: {skipped}\n" + string.Join("\n", apply.Items
                    .Where(i => i.Status is "SkippedIneligible" or "SkippedMdmManaged")
                    .Select(i => $"  • {i.Id}: {i.Reason}"));
            if (failedItems.Count > 0)
                summary += $"\nFailed: {failedItems.Count}\n" + string.Join("\n", failedItems.Select(f => $"  • {f.Id}: {f.Reason}"));
            summary += $"\nSnapshot: {apply.SnapshotPath}";
            MessageBox.Show(
                this,
                summary,
                "Jettison",
                MessageBoxButton.OK,
                failedItems.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _vm.InvalidatePlan();
            MessageBox.Show(this, ex.Message, "Jettison Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RollbackSafeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanRollbackSafe) return;
        var expectedRunId = _vm.SelectedRunPreview?.RunId;
        if (string.IsNullOrWhiteSpace(expectedRunId)) return;

        try
        {
            var report = await _vm.ExecuteRollbackAsync(force: false, expectedRunId: expectedRunId);
            if (report is null) return;

            var failedItems = MainViewModel.GetFailedRollbackItems(report);
            int conflicts = MainViewModel.CountRollbackConflicts(report);
            int restored = report.Items.Count(i => i.Status is "Restored" or "RestoredForced");

            string msg;
            MessageBoxImage icon;
            if (failedItems.Count > 0 && conflicts > 0)
            {
                msg = $"Rollback for '{report.RunId}' completed with {conflicts} conflict(s) skipped and {failedItems.Count} failed item(s) (Restored: {restored}).\n"
                    + "Review the affected items. Force cannot recreate missing tasks or features.\n\n"
                    + "Failed:\n" + string.Join("\n", failedItems.Select(f => $"  • {f.Id}: {f.Note ?? "Rollback failed."}"));
                icon = MessageBoxImage.Warning;
            }
            else if (failedItems.Count > 0)
            {
                msg = $"Rollback for '{report.RunId}' completed with {failedItems.Count} failed item(s) and 0 conflicts (Restored: {restored}).\n\n"
                    + "Failed:\n" + string.Join("\n", failedItems.Select(f => $"  • {f.Id}: {f.Note ?? "Rollback failed."}"));
                icon = MessageBoxImage.Warning;
            }
            else if (conflicts > 0)
            {
                msg = $"Rollback for '{report.RunId}' skipped {conflicts} conflict(s).\nReview the details. Force cannot recreate missing tasks or features.";
                icon = MessageBoxImage.Warning;
            }
            else
            {
                msg = $"Rollback for '{report.RunId}' completed cleanly with 0 conflicts and 0 failures (Restored: {restored}).";
                icon = MessageBoxImage.Information;
            }

            MessageBox.Show(this, msg, "Jettison Rollback", MessageBoxButton.OK, icon);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison Rollback Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void RollbackForceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanRollbackForce) return;
        var expectedRunId = _vm.SelectedRunPreview?.RunId;
        if (string.IsNullOrWhiteSpace(expectedRunId)) return;

        var confirm = MessageBox.Show(
            this,
            $"Force Rollback will overwrite values in '{expectedRunId}' that were modified externally after Apply. Continue?",
            "Confirm Force Rollback",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        if (!_vm.CanRollbackForce) return;

        try
        {
            var report = await _vm.ExecuteRollbackAsync(force: true, expectedRunId: expectedRunId);
            if (report is null) return;

            var failedItems = MainViewModel.GetFailedRollbackItems(report);
            int conflicts = MainViewModel.CountRollbackConflicts(report);
            int restored = report.Items.Count(i => i.Status is "Restored" or "RestoredForced");

            string msg;
            MessageBoxImage icon;
            if (failedItems.Count > 0 || conflicts > 0)
            {
                msg = $"Forced rollback for '{report.RunId}' completed with issues (Restored: {restored}, Conflicts remaining: {conflicts}, Failed: {failedItems.Count}).";
                if (conflicts > 0)
                {
                    var conflictItems = report.Items
                        .Where(i => string.Equals(i.Status, "Conflict", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (conflictItems.Count > 0)
                        msg += "\n\nRemaining conflicts:\n" + string.Join("\n", conflictItems.Select(c => $"  • {c.Id}: {c.Note ?? "Conflict could not be overwritten."}"));
                }
                if (failedItems.Count > 0)
                    msg += "\n\nFailed:\n" + string.Join("\n", failedItems.Select(f => $"  • {f.Id}: {f.Note ?? "Rollback failed."}"));
                icon = MessageBoxImage.Warning;
            }
            else
            {
                msg = $"Forced rollback for '{report.RunId}' completed cleanly (Restored: {restored}, Conflicts: 0, Failed: 0).";
                icon = MessageBoxImage.Information;
            }

            MessageBox.Show(this, msg, "Jettison Rollback", MessageBoxButton.OK, icon);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Jettison Rollback Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ReinstallAppxButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsIdle) return;
        if (sender is not Button { Tag: RollbackItemVm item } || string.IsNullOrWhiteSpace(item.WinGetId)) return;
        try
        {
            var result = await _vm.ReinstallAppxAsync(
                item.WinGetId,
                item.Item.PackageName,
                item.Item.Kind,
                displayName: item.Title,
                provisionedRemoved: item.Item.ProvisionedRemoved);
            if (result is null) return;
            MessageBox.Show(
                this,
                ReinstallVerifier.FormatDialogMessage(result, AppStrings.Current.IsRussian),
                AppStrings.Current.IsRussian ? "Переустановка Jettison" : "Jettison Reinstall",
                MessageBoxButton.OK,
                result.IsConfirmedCurrentUserRecovery ? MessageBoxImage.Information : MessageBoxImage.Warning);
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
