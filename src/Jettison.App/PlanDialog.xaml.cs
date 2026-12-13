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
        WindowBackdropHelper.ApplyWin11Chrome(this);

        RunIdBox.Text = $"run-{DateTime.Now:yyyyMMdd-HHmmss}";
        int willChange = plan.WillChangeItems;
        int appxChanges = plan.Items.Count(i => i.WillChange && i.RollbackMethod == "ReinstallRequired");
        int capChanges = plan.Items.Count(i => i.WillChange && i.RollbackMethod == "ReinstallCapability");
        int taskChanges = plan.Items.Count(i => i.WillChange && (i.RollbackMethod == "RestoreTaskState" || i.RollbackMethod == "RestoreScheduledTaskSnapshot"));
        int featChanges = plan.Items.Count(i => i.WillChange && i.RollbackMethod == "RestoreOptionalFeature");
        int regChanges = willChange - appxChanges - capChanges - taskChanges - featChanges;

        var loc = AppStrings.Current;
        SummaryText.Text = loc.IsRussian
            ? $"Выбрано {plan.TotalItems} элементов: изменится {willChange} (реестр: {regChanges}, задачи: {taskChanges}, компоненты: {featChanges}, возможности: {capChanges}, Appx: {appxChanges}), уже применено или неприменимо: {plan.TotalItems - willChange}."
            : $"Selected {plan.TotalItems} item(s): {willChange} will change ({regChanges} registry, {taskChanges} tasks, {featChanges} features, {capChanges} capabilities, {appxChanges} Appx), {plan.TotalItems - willChange} already compliant or ineligible.";

        RollbackNotice.Text = loc.IsRussian
            ? "Полный снимок состояния до изменений будет сохранён в C:\\ProgramData\\Jettison\\runs\\<RunId>\\snapshot.json. Реестр, задачи и компоненты DISM поддерживают безопасный откат; удалённые Appx можно вернуть через Store / WinGet."
            : "A full pre-apply snapshot will be saved under C:\\ProgramData\\Jettison\\runs\\<RunId>\\snapshot.json. Registry, scheduled-task, and optional-feature tweaks support conflict-aware rollback; removed Appx packages can be reinstalled via Microsoft Store / WinGet.";

        var rows = plan.Items.Select(p => new PlanDialogRow
        {
            Header = $"[{p.Category.ToUpperInvariant()}] {p.Title} ({p.Id})",
            Meta = $"Scope: {p.Scope}  |  Reboot: {p.RebootRequirement}  |  Rollback: {p.RollbackMethod}",
            TargetsText = string.Join(Environment.NewLine, p.Targets.Select(t => $"  • [{t.ObjectType}] {t.Target}  =>  {t.Action}")),
            BadgeText = !p.Eligible ? loc.PlanBadgeIneligible : p.WillChange ? loc.PlanBadgeWillChange : loc.PlanBadgeNoOp,
            BadgeBrush = !p.Eligible
                ? new SolidColorBrush(Color.FromRgb(110, 110, 110))
                : p.WillChange
                    ? (p.RollbackMethod == "ReinstallRequired"
                        ? new SolidColorBrush(Color.FromRgb(157, 93, 0))
                        : new SolidColorBrush(Color.FromRgb(0, 103, 192)))
                    : new SolidColorBrush(Color.FromRgb(16, 124, 16))
        }).ToList();

        PlanList.ItemsSource = rows;
        ConfirmButton.IsEnabled = willChange > 0;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(RunIdBox.Text))
        {
            MessageBox.Show(this, "Please specify a Run ID for the snapshot.", "Jettison", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
