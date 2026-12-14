using System.ComponentModel;

namespace Jettison.App;

public sealed class AppStrings : INotifyPropertyChanged
{
    public static AppStrings Current { get; } = new();

    private bool _isRussian;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    public bool IsRussian => _isRussian;
    public string LanguageCode => _isRussian ? "ru" : "en";
    public string LanguageButtonText => _isRussian ? "RU" : "EN";
    public string LanguageToolTip => _isRussian ? "Переключить язык интерфейса (RU / EN)" : "Switch interface language (EN / RU)";

    public void SetLanguage(string lang)
    {
        bool ru = lang.Equals("ru", StringComparison.OrdinalIgnoreCase);
        if (_isRussian == ru) return;
        _isRussian = ru;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke();
    }

    public void ToggleLanguage() => SetLanguage(_isRussian ? "en" : "ru");

    private string T(string en, string ru) => _isRussian ? ru : en;

    // Window & Brand
    public string WindowTitle => T("Jettison — Reversible Windows 11 Audit & Cleanup", "Jettison — Обратимый аудит и очистка Windows 11");
    public string BrandSubtitle => T("Windows 11 Audit & Cleanup", "Аудит и очистка Windows 11");

    // Left Navigation Rail
    public string NavCatalog => T("Catalog & Audit", "Каталог и аудит");
    public string NavStartup => T("Startup Apps", "Автозагрузка");
    public string NavHistory => T("History & Rollback", "История и откат");
    public string NavAbout => T("About", "О программе");
    public string ProfilesHeader => T("PROFILES", "ПРОФИЛИ");

    // Sidebar Bottom Controls
    public string SavePreset => T("Save Preset", "Сохр. пресет");
    public string LoadPreset => T("Load Preset", "Загр. пресет");
    public string SavePresetTip => T("Save current checkbox selection to a portable JSON preset", "Сохранить текущий выбор твиков в JSON-пресет");
    public string LoadPresetTip => T("Load a saved JSON preset file", "Загрузить ранее сохранённый JSON-пресет");
    public string SelectAll => T("Select All", "Выбрать все");
    public string Clear => T("Clear", "Сбросить");
    public string ThemeToolTip => T("Switch between System, Light, and Dark Fluent themes", "Переключить тему: Системная, Светлая, Тёмная");

    // Top Command Bar
    public string RestartAsAdmin => T("Restart as Admin", "От имени админа");
    public string Export => T("Export", "Экспорт");
    public string ExportToolTip => T("Export live audit report as Markdown or JSON", "Экспортировать отчёт аудита в Markdown или JSON");
    public string Rescan => T("Rescan", "Сканировать");
    public string RescanToolTip => T("Re-scan live registry, tasks, features, and Appx state", "Пересканировать реестр, задачи, компоненты и Appx");
    public string ElevationAdmin => T("Administrator", "Администратор");
    public string ElevationStandard => T("Standard User", "Обычный пользователь");

    // KPI Cards (Catalog)
    public string KpiCatalog => T("CATALOG", "КАТАЛОГ");
    public string KpiApplied => T("APPLIED", "ПРИМЕНЕНО");
    public string KpiPending => T("PENDING", "ОЖИДАЕТ");
    public string KpiSelected => T("SELECTED", "ВЫБРАНО");

    // Filter Pills
    public string FilterAll => T("All", "Все");
    public string FilterUi => T("UI", "Интерфейс");
    public string FilterPrivacy => T("Privacy", "Приватность");
    public string FilterEdge => T("Edge", "Edge");
    public string FilterTasks => T("Tasks", "Задачи");
    public string FilterFeatures => T("Features", "Компоненты");
    public string FilterCapabilities => T("Capabilities", "Возможности");
    public string FilterHardening => T("Hardening", "Защита");
    public string FilterDev => T("Dev", "Разраб.");
    public string FilterApps => T("Apps", "Приложения");
    public string FilterSystem => T("System", "Система");
    public string FilterOptional => T("Optional", "Опционально");
    public string FilterXbox => T("Xbox", "Xbox");
    public string FilterMedia => T("Media", "Медиа");
    public string FilterOneDrive => T("OneDrive", "OneDrive");
    public string SearchToolTip => T("Filter by title, item ID, registry path, or package name", "Поиск по названию, ID, пути реестра или пакету");
    public string ClearSearchToolTip => T("Clear search", "Очистить поиск");

    // Catalog Cards & Empty State
    public string OptInBadge => T("Opt-in", "Опция");
    public string OptInToolTip => T("Opt-in medium-impact tweak (fully reversible)", "Опциональный твик среднего влияния (полностью обратимый)");
    public string AdminRequiredToolTip => T("Requires Administrator elevation", "Требуются права администратора");
    public string DetailsHeader => T("Details & targets", "Детали и цели");
    public string EmptyCatalogTitle => T("No tweaks match the current filter.", "Нет твиков по текущему фильтру.");
    public string EmptyCatalogSubtitle => T("Try clearing the search box or switching to 'All'.", "Попробуйте очистить поиск или выбрать «Все».");

    // Scope, Rollback & Status Labels
    public string ScopeCurrentUser => T("Current user", "Текущий пользователь");
    public string ScopeMachine => T("System", "Система");
    public string ScopeUserAndProv => T("Current user & new users", "Текущий и новые польз.");
    public string RollbackRegistry => T("Reversible snapshot", "Обратимый снимок");
    public string RollbackTask => T("Reversible task state", "Обратимое сост. задачи");
    public string RollbackFeature => T("Reversible Windows feature", "Обратимый компонент");
    public string RollbackStartPins => T("Reversible start2.bin backup", "Обратимый бэкап start2.bin");
    public string RollbackCapability => T("Reinstall via Windows Update", "Переустановка через WU");
    public string RollbackAppx => T("Reinstall via Store / WinGet", "Переустановка через Store / WinGet");
    public string RollbackWinGet => T("Reinstall via WinGet", "Переустановка через WinGet");
    public string StatusApplied => T("Applied", "Применено");
    public string StatusPending => T("Pending", "Ожидает");
    public string StatusNeedsAdmin => T("Needs Admin", "Нужен Админ");
    public string StatusIneligible => T("Ineligible", "Неприменимо");

    // Startup Apps Tab
    public string KpiStartupTotal => T("STARTUP ENTRIES", "ЗАПИСИ АВТОЗАГРУЗКИ");
    public string KpiStartupEnabled => T("ENABLED", "ВКЛЮЧЕНО");
    public string KpiStartupDisabled => T("DISABLED", "ОТКЛЮЧЕНО");
    public string StartupHint => T("Reversible Windows Task Manager StartupApproved control (entries are never deleted).", "Безопасное управление через StartupApproved Диспетчера задач (записи не удаляются).");
    public string StartupSearchToolTip => T("Filter startup apps by name, location, or command", "Поиск по имени, расположению или команде");
    public string Refresh => T("Refresh", "Обновить");
    public string RefreshStartupToolTip => T("Re-read Run keys and Startup folders", "Перечитать ветки Run и папки автозагрузки");
    public string SystemBadge => T("System", "Система");
    public string SystemEntryToolTip => T("System / security tray component", "Системный компонент или компонент безопасности");
    public string StartupAdminToolTip => T("Requires Administrator elevation to modify", "Для изменения требуются права администратора");
    public string StartupEnabled => T("Enabled", "Включено");
    public string StartupDisabled => T("Disabled", "Отключено");
    public string StartupEnableBtn => T("Enable", "Включить");
    public string StartupDisableBtn => T("Disable", "Отключить");
    public string EmptyStartupTitle => T("No startup entries found.", "Записи автозагрузки не найдены.");
    public string EmptyStartupSubtitle => T("Try clearing the search box or clicking Refresh.", "Попробуйте очистить поиск или нажать «Обновить».");

    // History & Rollback Tab
    public string SavedSnapshots => T("Saved Snapshots", "Сохранённые снимки");
    public string NoSnapshotsTitle => T("No snapshots yet", "Снимков пока нет");
    public string NoSnapshotsBody => T(
        "Run Plan & Apply to create your first reversible pre-apply snapshot under C:\\ProgramData\\Jettison\\runs\\.",
        "Нажмите «Применить», чтобы создать первый обратимый снимок в C:\\ProgramData\\Jettison\\runs\\.");
    public string RunProfilePrefix => T("Profile: ", "Профиль: ");
    public string RunChangedPrefix => T("  ·  Changed: ", "  ·  Изменено: ");
    public string ReinstallViaWinGet => T("Reinstall via WinGet", "Установить через WinGet");
    public string CopyCommand => T("Copy Command", "Копировать");
    public string RestartExplorer => T("Restart File Explorer", "Перезапустить Проводник");
    public string RollbackSafe => T("Rollback Safe", "Безопасный откат");
    public string RollbackForce => T("Force Rollback (Overwrite Conflicts)", "Принудительный откат");

    // About Tab
    public string AboutDescription => T(
        "Single-file, offline-capable Windows 11 ARM64 & x64 cleanup and audit tool with exact pre-apply registry, scheduled-task, and DISM snapshots, external-edit conflict detection, custom presets, and honest CurrentUser vs Provisioned Appx tracking. Never disables Windows Update, Microsoft Store, or Windows Defender.",
        "Однофайловый офлайн-инструмент аудита и очистки Windows 11 (ARM64 и x64) с точными снимками реестра, задач и DISM-компонентов, проверкой конфликтов при откате, экспортом/импортом пресетов и честным учётом Appx. Никогда не отключает Windows Update, Microsoft Store и Windows Defender.");
    public string AboutRepoLine => T(
        "Repository: https://github.com/mfilippov/jettison  ·  License: MIT",
        "Репозиторий: https://github.com/mfilippov/jettison  ·  Лицензия: MIT");
    public string AboutCard1Title => T("Single Portable Binary", "Один портативный EXE");
    public string AboutCard1Body => T("Self-contained .NET 10 runtime, GUI, CLI, and catalog inside one exe.", "Автономный .NET 10, GUI, CLI и весь каталог внутри одного файла.");
    public string AboutCard2Title => T("Conflict-Aware Rollback", "Безопасный откат");
    public string AboutCard2Body => T("Detects external registry edits before restoring and prunes empty created keys.", "Обнаруживает внешние правки перед откатом и удаляет пустые созданные ключи.");
    public string AboutCard3Title => T("Core OS Preserved", "Ядро ОС защищено");
    public string AboutCard3Body => T("Windows Update, Store, Defender, Secure Boot, and TPM stay intact.", "Windows Update, Store, Defender, Secure Boot и TPM остаются нетронутыми.");

    // Plan Dialog
    public string PlanWindowTitle => T("Plan Preview — Jettison", "Предпросмотр плана — Jettison");
    public string PlanHeader => T("Execution Plan Preview", "Предпросмотр плана изменений");
    public string SnapshotRunIdLabel => T("Snapshot Run ID:", "ID снимка:");
    public string RestartExplorerAfterApply => T("Restart File Explorer after apply", "Перезапустить Проводник после применения");
    public string Cancel => T("Cancel", "Отмена");
    public string ApplyChanges => T("Apply Changes", "Применить изменения");
    public string PlanBadgeWillChange => T("Will Change", "Изменится");
    public string PlanBadgeNoOp => T("No-Op", "Без изм.");
    public string PlanBadgeIneligible => T("Ineligible", "Неприменимо");

    // Dynamic Helpers
    public string FormatTheme(int modeIndex) => modeIndex switch
    {
        1 => T("Theme: Light", "Тема: Светлая"),
        2 => T("Theme: Dark", "Тема: Тёмная"),
        _ => T("Theme: System", "Тема: Сист.")
    };

    public string FormatPlanApply(int selectedCount) => selectedCount > 0
        ? T($"Plan & Apply ({selectedCount})", $"Применить ({selectedCount})")
        : T("Plan & Apply...", "Применить...");

    public string FormatRollbackBannerEmpty() => T(
        "Select a saved snapshot on the left to inspect live rollback status and detect external registry edits.",
        "Выберите сохранённый снимок слева, чтобы проверить статус отката и внешние изменения.");

    public string FormatRollbackBannerConflicts(int conflicts, int willRestore, int reinstall) => T(
        $"{conflicts} conflict(s) detected (modified externally after Apply). Safe Rollback preserves conflicts; Force Rollback overwrites them. ({willRestore} clean to restore, {reinstall} item(s) require reinstall.)",
        $"Обнаружено конфликтов: {conflicts} (изменено извне после применения). Безопасный откат сохранит их; принудительный перезапишет. (Готово к откату: {willRestore}, требуют переустановки: {reinstall}.)");

    public string FormatRollbackBannerClean(int willRestore, int reinstall) => T(
        $"Clean rollback ready: {willRestore} item(s) will be restored with 0 conflicts; {reinstall} item(s) marked ReinstallRequired.",
        $"Готово к чистому откату: будет восстановлено {willRestore} без конфликтов; требуют переустановки: {reinstall}.");

    public string FormatScanComplete(int applied, int total, int pending, int runs) => T(
        $"Scan complete: {applied}/{total} compliant, {pending} pending ({runs} saved snapshot(s)).",
        $"Скан завершён: применено {applied}/{total}, ожидает {pending} (снимков: {runs}).");

    public string FormatPresetSaved(string name, int count, string path) => T(
        $"Saved preset '{name}' ({count} items) to {path}",
        $"Пресет «{name}» ({count} шт.) сохранён в {path}");

    public string FormatPresetLoaded(string name, int count, int unknownCount) => unknownCount > 0
        ? T($"Loaded preset '{name}' ({count} items selected; {unknownCount} unknown ID(s) skipped).",
            $"Загружен пресет «{name}» (выбрано {count}; пропущено неизвестных ID: {unknownCount}).")
        : T($"Loaded preset '{name}' ({count} items selected).",
            $"Загружен пресет «{name}» (выбрано {count} шт.).");
}
