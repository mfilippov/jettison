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
        int willChange = plan.WillChangeItems;
        int appChanges = plan.Items.Count(i => i.WillChange && (i.Kind == "appx" || i.RollbackMethod == "ReinstallRequired"));
        int irreversible = plan.Items.Count(i => i.WillChange && i.RollbackMethod == OneDriveEngine.IrreversibleCacheRollbackMethod);
        int capChanges = plan.Items.Count(i => i.WillChange && i.RollbackMethod == "ReinstallCapability");
        int taskChanges = plan.Items.Count(i => i.WillChange && (i.RollbackMethod == "RestoreTaskState" || i.RollbackMethod == "RestoreScheduledTaskSnapshot"));
        int featChanges = plan.Items.Count(i => i.WillChange && i.RollbackMethod == "RestoreOptionalFeature");
        int folderChanges = plan.Items.Count(i => i.WillChange && i.Kind == "system-folder");
        int shortcutChanges = plan.Items.Count(i => i.WillChange && i.Kind == AccessibilityShortcutsEngine.ItemKind);
        int regChanges = plan.Items.Count(i => i.WillChange && i.Kind == "registry");
        int reinstallChanges = appChanges + capChanges;
        int snapshotRollbackChanges = Math.Max(0, willChange - reinstallChanges - irreversible);

        var loc = AppStrings.Current;
        var breakdown = new List<string>();
        void AddCount(int count, string en, string ru)
        {
            if (count > 0) breakdown.Add($"{(loc.IsRussian ? ru : en)} {count}");
        }
        AddCount(regChanges, "Registry", "Реестр");
        AddCount(taskChanges, "Tasks", "Задачи");
        AddCount(featChanges, "Features", "Компоненты");
        AddCount(capChanges, "Capabilities", "Возможности");
        AddCount(appChanges, "Apps", "Приложения");
        AddCount(irreversible, "Irreversible cleanup", "Безвозвратная очистка");
        AddCount(folderChanges, "Folders", "Папки");
        AddCount(shortcutChanges, "Shortcuts", "Ярлыки");
        AddCount(plan.Items.Count(i => i.WillChange && i.Kind == "start-pins"), "Start layout", "Меню «Пуск»");
        SummaryText.Text = loc.IsRussian
            ? $"Выбрано {plan.TotalItems} · Изменится {willChange} · Без отдельных изменений {plan.TotalItems - willChange}"
            : $"Selected {plan.TotalItems} · Will change {willChange} · No separate action {plan.TotalItems - willChange}";
        if (breakdown.Count > 0)
            SummaryText.Text += Environment.NewLine + string.Join(" · ", breakdown);

        string baseNotice = loc.IsRussian
            ? $"Откат по снимку доступен для {snapshotRollbackChanges} изменений. Потребуют переустановки {reinstallChanges}."
            : $"Snapshot recovery covers {snapshotRollbackChanges} changes. {reinstallChanges} require reinstallation.";
        if (irreversible > 0 || plan.Items.Any(i => i.WillChange && i.Kind == "onedrive-uninstall"))
            baseNotice += loc.IsRussian ? " Удалённые остатки OneDrive восстановить нельзя." : " Deleted OneDrive residue cannot be restored.";
        var breakdownNotice = loc.IsRussian
            ? @" Снимки хранятся в C:\ProgramData\Jettison\runs. Для нового запуска нужен уникальный ID."
            : @" Snapshots are saved in C:\ProgramData\Jettison\runs. Use a unique run ID.";
        RollbackNotice.Text = baseNotice + breakdownNotice;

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
        var rows = plan.Items.Select(p => new PlanDialogRow
        {
            Header = $"[{p.Category.ToUpperInvariant()}] {p.Title} ({p.Id})",
            Meta = $"Scope: {p.Scope}  |  Reboot: {p.RebootRequirement}  |  Rollback: {p.RollbackMethod}",
            TargetsText = string.Join(Environment.NewLine, p.EligibilityNotes.Concat(
                p.Targets.Select(t => $"  • [{t.ObjectType}] {t.Target}  =>  {t.Action}"))),
            BadgeText = !p.Eligible ? loc.PlanBadgeIneligible : p.WillChange ? loc.PlanBadgeWillChange : loc.PlanBadgeNoOp,
            BadgeBrush = !p.Eligible
                ? new SolidColorBrush(Color.FromRgb(110, 110, 110))
                : p.WillChange
                    ? (p.Kind is "appx" or "onedrive-uninstall" || p.RollbackMethod == "ReinstallRequired"
                        ? new SolidColorBrush(Color.FromRgb(157, 93, 0))
                        : new SolidColorBrush(Color.FromRgb(0, 103, 192)))
                    : new SolidColorBrush(Color.FromRgb(16, 124, 16))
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
