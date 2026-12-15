using System.IO;
using System.Windows;
using System.Windows.Media;
using Jettison.Core;

namespace Jettison.App;

public sealed class PlanDialogRow
{
    public string Header { get; init; } = "";
    public string Meta { get; init; } = "";
    public string TargetsText { get; init; } = "";
    public string BadgeText { get; init; } = "";
    public Brush BadgeBrush { get; init; } = Brushes.Gray;
}

public partial class PlanDialog : Window
{
    public string SelectedRunId => RunIdBox.Text.Trim();
    public bool RestartExplorer => RestartExplorerCheck.IsChecked == true;

    public PlanDialog(PlanReport plan)
    {
        InitializeComponent();
        DataContext = AppStrings.Current;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        WindowBackdropHelper.ApplyWin11Chrome(this);

        RunIdBox.Text = $"run-{DateTime.Now:yyyyMMdd-HHmmss}";
        var summary = PlanImpactSummary.FromPlan(plan);
        int willChange = summary.WillChangeItems;
        int folderChanges = summary.FolderChanges;
        int shortcutChanges = summary.ShortcutChanges;

        var loc = AppStrings.Current;
        var breakdown = new List<string>();
        void AddCount(int count, string en, string ru)
        {
            if (count > 0) breakdown.Add($"{(loc.IsRussian ? ru : en)} {count}");
        }
        AddCount(summary.ReversibleRegistryChanges, "Registry", "Реестр");
        AddCount(summary.TaskChanges, "Tasks", "Задачи");
        AddCount(summary.FeatureChanges, "Features", "Компоненты");
        AddCount(summary.CapabilityChanges, "Capabilities", "Возможности");
        AddCount(summary.AppChanges, "Apps", "Приложения");
        AddCount(summary.IrreversibleCleanupChanges, "Irreversible cleanup", "Безвозвратная очистка");
        if (summary.IrreversibleDataEffectChanges > 0)
            breakdown.Add($"{loc.PlanBreakdownIrreversibleDataEffect} {summary.IrreversibleDataEffectChanges}");
        AddCount(folderChanges, "Folders", "Папки");
        AddCount(shortcutChanges, "Shortcuts", "Ярлыки");
        AddCount(summary.StartPinsChanges, "Start layout", "Меню «Пуск»");
        SummaryText.Text = loc.IsRussian
            ? $"Выбрано {plan.TotalItems} · Изменится {willChange} · Без отдельных изменений {plan.TotalItems - willChange}"
            : $"Selected {plan.TotalItems} · Will change {willChange} · No separate action {plan.TotalItems - willChange}";
        if (breakdown.Count > 0)
            SummaryText.Text += Environment.NewLine + string.Join(" · ", breakdown);

        bool hasIrreversibleOneDrive = summary.IrreversibleCleanupChanges > 0
            || plan.Items.Any(i => i.WillChange && i.Kind == "onedrive-uninstall");
        RollbackNotice.Text = loc.FormatPlanRollbackNotice(
            summary.SnapshotRollbackChanges,
            summary.ReinstallChanges,
            summary.IrreversibleDataEffectChanges,
            hasIrreversibleOneDrive);

        if (summary.RecallDataDeletionChanges > 0)
            PlanWarnings.Text += "\n" + loc.PlanRecallDataDeletionWarning;
        if (folderChanges > 0)
            PlanWarnings.Text += loc.IsRussian
                ? $"\nСкрытых папок добавится {folderChanges}. Они останутся видны, если включён показ скрытых файлов."
                : $"\nFolders marked Hidden: {folderChanges}. Explorer still displays them when Show hidden items is on.";
        if (shortcutChanges > 0)
            PlanWarnings.Text += loc.IsRussian
                ? "\nАтрибут «Скрытый» будет установлен только для 5 встроенных ярлыков специальных возможностей в меню «Пуск» текущего пользователя (отсутствующие и пользовательские ярлыки пропускаются). Системные средства, горячие клавиши и экран входа не изменяются."
                : "\nOnly the five built-in current-user Start menu Accessibility .lnk shortcuts targeting System32 tools will be marked Hidden (absent, already-hidden, and custom shortcuts are skipped). OS tools, hotkeys, and sign-in accessibility remain untouched.";
        if (plan.Items.Any(p => p.WillChange && p.Id == "capabilities.remove-legacy-player"))
            PlanWarnings.Text += loc.IsRussian
                ? "\nДля возврата старого проигрывателя потребуется переустановка через Центр обновления Windows или с установочного носителя."
                : "\nRestoring Legacy Player requires reinstallation through Windows Update or matching installation media.";
        if (plan.Items.Any(p => p.WillChange && p.Id == "dev.unpin-store"))
            PlanWarnings.Text += loc.IsRussian
                ? "\nПосле отката Microsoft Store придётся закрепить заново вручную."
                : "\nAfter rollback, pin Microsoft Store again manually.";
        if (plan.Items.Any(p => p.WillChange && p.Scope == "LocalSystem"))
            PlanWarnings.Text += loc.IsRussian
                ? "\nЗащищённые задания будут изменены через временное задание LocalSystem. Остальные изменения выполняются от вашего имени."
                : "\nProtected tasks will be changed through a temporary LocalSystem task. Other changes run under your account.";
        if (plan.Items.Any(p => p.WillChange && p.Category == "local-only"))
            PlanWarnings.Text += loc.IsRussian
                ? "\nПроверьте Local Only. Удаление кодеков может повлиять на HEIC и запись видео. Для возврата кодеков и OpenSSH потребуется переустановка."
                : "\nReview Local Only. Codec removal may affect HEIC and recording. Removed codecs and OpenSSH require reinstallation.";

        PlanWarnings.Text = PlanWarnings.Text.Trim();
        if (PlanWarnings.Text.Length == 0) PlanWarnings.Visibility = Visibility.Collapsed;
        var rows = plan.Items.Select(p =>
        {
            bool recallDataDeletion = PlanImpactSummary.HasPendingRecallDataDeletion(p);
            var meta = $"Scope: {p.Scope}  |  Reboot: {p.RebootRequirement}  |  Rollback: {p.RollbackMethod}";
            if (recallDataDeletion)
                meta += $"  |  {loc.PlanRecallMetaNotice}";
            return new PlanDialogRow
            {
                Header = $"[{p.Category.ToUpperInvariant()}] {p.Title} ({p.Id})",
                Meta = meta,
                TargetsText = string.Join(Environment.NewLine, p.EligibilityNotes.Concat(
                    p.Targets.Select(t => $"  • [{t.ObjectType}] {t.Target}  =>  {t.Action}"))),
                BadgeText = !p.Eligible ? loc.PlanBadgeIneligible : p.WillChange ? loc.PlanBadgeWillChange : loc.PlanBadgeNoOp,
                BadgeBrush = !p.Eligible
                    ? new SolidColorBrush(Color.FromRgb(110, 110, 110))
                    : p.WillChange
                        ? (recallDataDeletion
                            ? new SolidColorBrush(Color.FromRgb(196, 43, 28))
                            : (p.Kind is "appx" or "onedrive-uninstall" || p.RollbackMethod == "ReinstallRequired" || p.RollbackMethod == OneDriveEngine.IrreversibleCacheRollbackMethod
                                ? new SolidColorBrush(Color.FromRgb(157, 93, 0))
                                : new SolidColorBrush(Color.FromRgb(0, 103, 192))))
                        : new SolidColorBrush(Color.FromRgb(16, 124, 16))
            };
        }).ToList();

        PlanList.ItemsSource = rows;
        ConfirmButton.IsEnabled = willChange > 0;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        var runId = SelectedRunId;
        if (string.IsNullOrWhiteSpace(runId))
        {
            MessageBox.Show(
                this,
                AppStrings.Current.IsRussian ? "Укажите ID снимка (Run ID)." : "Please specify a Run ID for the snapshot.",
                "Jettison",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        if (runId is "." or ".." || runId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(
                this,
                AppStrings.Current.IsRussian
                    ? "ID снимка (Run ID) содержит недопустимые символы имени папки."
                    : "Run ID contains invalid folder name characters.",
                "Jettison",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
