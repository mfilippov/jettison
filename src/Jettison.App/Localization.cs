using System.ComponentModel;

namespace Jettison.App;

public sealed class AppStrings : INotifyPropertyChanged
{
    public static AppStrings Current { get; } = new();

    private bool _isRussian;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    public bool IsRussian => _isRussian;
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
    public string SidebarEdgeButton => "Microsoft Edge…";
    public string SidebarEdgeTip => T(
        "Guided Microsoft Edge browser removal (retains WebView2 Runtime) & reinstall options",
        "Пошаговое удаление браузера Microsoft Edge (с сохранением WebView2 Runtime) и способы переустановки");
    public string SidebarEdgeAutomationName => T(
        "Microsoft Edge browser removal and recovery options",
        "Удаление браузера Microsoft Edge и восстановление политики");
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
    public string FilterLocalOnly => T("Local Only", "Локально");
    public string SearchToolTip => T("Filter by title, item ID, registry path, or package name", "Поиск по названию, ID, пути реестра или пакету");
    public string ClearSearchToolTip => T("Clear search", "Очистить поиск");

    // Catalog Cards & Empty State
    public string MediumRiskBadge => T("Medium risk", "Средний риск");
    public string MediumRiskToolTip => T(
        "Medium-impact opt-in change. Check the recovery method and details before applying.",
        "Опциональное изменение среднего риска. Перед применением проверьте способ восстановления и подробности.");
    public string HighRiskBadge => T("High risk", "Высокий риск");
    public string HighRiskToolTip => T(
        "High-impact opt-in change. Check the recovery method and details before applying.",
        "Опциональное изменение высокого риска. Перед применением проверьте способ восстановления и подробности.");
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
    public string RollbackAccessibilityShortcuts => T("Reversible shortcut attributes", "Обратимые атрибуты ярлыков");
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
    public string PlanEmptySelectionError => T("Select at least one item or profile first.", "Сначала выберите хотя бы один элемент или профиль.");
    public string PlanSelectionChangedError => T(
        "Selection changed after the plan was generated. Please rebuild the plan before applying.",
        "Выбор элементов изменился после построения плана. Постройте план заново перед применением.");
    public string PlanBreakdownIrreversibleDataEffect => T("Recall data loss risk", "Риск потери снимков Recall");
    public string PlanRecallDataDeletionWarning => T(
        "Windows may permanently delete saved Recall snapshots. Rolling back the policy cannot restore them.",
        "Windows может удалить сохранённые снимки Recall. Откат политики не восстановит их.");
    public string PlanRecallMetaNotice => T(
        "Irreversible effect: may delete saved Recall snapshots",
        "Необратимый эффект: может удалить снимки Recall");

    public string FormatPlanRollbackNotice(int fullSnapshotRollback, int reinstall, int irreversibleDataEffects, bool hasIrreversibleOneDrive)
    {
        string baseNotice = T(
            $"Snapshot recovery covers {fullSnapshotRollback} changes. {reinstall} require reinstallation.",
            $"По снимку можно отменить {fullSnapshotRollback} изменений. Переустановка потребуется для {reinstall}.");
        if (irreversibleDataEffects > 0)
            baseNotice += T(" Deleted Recall snapshots cannot be restored.", " Удалённые снимки Recall вернуть нельзя.");
        if (hasIrreversibleOneDrive)
            baseNotice += T(" Deleted OneDrive residue cannot be restored.", " Удалённые остатки OneDrive восстановить нельзя.");
        baseNotice += T(
            @" Snapshots are saved in C:\ProgramData\Jettison\runs. Use a unique run ID.",
            @" Снимки хранятся в C:\ProgramData\Jettison\runs. Для нового запуска нужен уникальный ID.");
        return baseNotice;
    }

    // Microsoft Edge Guided Removal Dialog
    public string EdgeWindowTitle => T("Microsoft Edge — Jettison", "Microsoft Edge — Jettison");
    public string EdgeHeaderTitle => T("Microsoft Edge Browser", "Браузер Microsoft Edge");
    public string EdgeHeaderSubtitle => T(
        "Guided browser removal while keeping WebView2 Runtime intact",
        "Пошаговое удаление браузера с сохранением WebView2 Runtime");
    public string EdgeRefreshTip => T(
        "Re-inspect Microsoft Edge browser and Windows regional policy state",
        "Повторно проверить состояние браузера Microsoft Edge и региональной политики Windows");

    // Edge Status Card
    public string EdgeStatusBrowserLabel => T("Microsoft Edge browser:", "Браузер Microsoft Edge:");
    public string EdgeStatusRegionLabel => T("Region / Mode:", "Регион / режим:");
    public string EdgeStatusPolicyLabel => T("Windows policy:", "Политика Windows:");
    public string EdgeStatusReasonLabel => T("Details:", "Подробности:");
    public string EdgeWebView2RetainedNote => T(
        "WebView2 Runtime and Microsoft Edge Update are never removed by Jettison.",
        "WebView2 Runtime и Microsoft Edge Update не удаляются Jettison и остаются в системе.");
    public string EdgeStateChecking => T("Inspecting…", "Проверка…");
    public string EdgeStateInstalled => T("Installed", "Установлен");
    public string EdgeStateNotInstalled => T("Not installed", "Не установлен");
    public string EdgeStateUnknown => T("Unknown", "Неизвестно");
    public string EdgePolicyStandard => T("Standard (no override pending)", "Стандартная (изменений нет)");
    public string EdgePolicyActive => T("Temporary override active", "Временное исключение активно");
    public string EdgePolicyPending => T("Recovery pending — restore recommended", "Требуется восстановление политики");
    public string EdgePolicyUnknown => T("Unknown (inspection failed)", "Неизвестно (ошибка проверки)");
    public string EdgeModeAlreadyRemoved => T("Browser is not installed", "Браузер не установлен");
    public string EdgeModeDirectSettings => T("Direct uninstall via Windows Settings (no override required)", "Прямое удаление через Параметры Windows (обход не требуется)");
    public string EdgeModeNeedsOverride => T("Requires temporary regional policy override (experimental)", "Требуется временное изменение региональной политики (экспериментально)");
    public string EdgeModeOverrideUnavailable => T("Automatic override unavailable on this system", "Автоматическое изменение недоступно в этой системе");

    // Edge Guidance Card
    public string EdgeGuideHeader => T("How to uninstall Microsoft Edge safely", "Как безопасно удалить Microsoft Edge");
    public string EdgeGuideStep1 => T(
        "1. Open Windows Settings → Installed apps (ms-settings:appsfeatures).",
        "1. Откройте Параметры Windows → Установленные приложения (ms-settings:appsfeatures).");
    public string EdgeGuideStep2 => T(
        "2. Locate \"Microsoft Edge\" and click Uninstall. Windows displays and owns the uninstall confirmation.",
        "2. Найдите «Microsoft Edge» и нажмите «Удалить». Подтверждение удаления выполняет сама Windows.");
    public string EdgeGuideStep3 => T(
        "3. Uninstall ONLY \"Microsoft Edge\". Do NOT remove \"Microsoft Edge WebView2 Runtime\" or \"Microsoft Edge Update\".",
        "3. Удаляйте ТОЛЬКО «Microsoft Edge». НЕ удаляйте «Microsoft Edge WebView2 Runtime» и «Microsoft Edge Update».");
    public string EdgeGuideStep4Override => T(
        "4. Keep this dialog open while uninstalling: Jettison watches for Edge removal and automatically restores Windows policy (also on Cancel/Close or after 10 minutes).",
        "4. Не закрывайте это окно во время удаления: Jettison отследит удаление Edge и автоматически восстановит политику Windows (а также при отмене/закрытии или через 10 минут).");
    public string EdgeGuideStep4Direct => T(
        "4. After uninstalling in Windows Settings, click Refresh above to verify browser status.",
        "4. После удаления в Параметрах Windows нажмите «Обновить» выше, чтобы проверить статус браузера.");

    // Edge Experimental Warning & Consent Card
    public string EdgeWarningTitle => T(
        "Experimental temporary change to Windows policy",
        "Экспериментальное временное изменение политики Windows");
    public string EdgeWarningBullet1 => T(
        "• Jettison temporarily adds your device region to the Edge uninstall rule and clears NoRemove. Microsoft does not support this change. Edge may still refuse removal.",
        "• Jettison временно добавит регион устройства в правило удаления Edge и снимет флаг NoRemove. Microsoft не поддерживает этот способ. Edge может отказать в удалении.");
    public string EdgeWarningBullet2 => T(
        "• Reinstall is required to get the Microsoft Edge browser back — restoring Windows policy reverts system changes only, NOT the browser.",
        "• Для возврата браузера Microsoft Edge потребуется переустановка — восстановление политики Windows откатывает только системные изменения, НЕ сам браузер.");
    public string EdgeWarningBullet3 => T(
        "• Impacts Windows Widgets, Progressive Web Apps (PWAs), and features that depend on the Edge browser (WebView2 Runtime remains intact).",
        "• Влияет на Виджеты Windows, PWA-приложения и функции, зависящие от браузера Edge (WebView2 Runtime сохраняется).");
    public string EdgeWarningBullet4 => T(
        "• Keep Jettison open until removal finishes. If interrupted, reopen Jettison as administrator to restore the policy.",
        "• Не закрывайте Jettison до завершения удаления. Если работа прервалась, откройте Jettison от имени администратора и восстановите политику.");
    public string EdgeAdminRequiredNote => T(
        "Administrator privileges are required for the experimental temporary policy change and policy restoration.",
        "Для экспериментального временного изменения и восстановления политики требуются права администратора.");
    public string EdgeConsentCheckText => T(
        "I understand this makes an unsupported temporary change to protected Windows regional policy, impacts Widgets/PWAs, and requires reinstalling Microsoft Edge later.",
        "Я согласен временно изменить политику Windows. Чтобы вернуть Edge, мне придётся установить его заново.");
    public string EdgeConsentAutomationName => T(
        "Consent to experimental temporary Windows regional policy change",
        "Согласие на экспериментальное временное изменение региональной политики Windows");
    public string EdgeIneligibleNote => T(
        "This system is not eligible for the automatic temporary regional override. See the details above.",
        "Эта система не подходит для автоматического временного регионального исключения. Подробности указаны выше.");

    // Edge Pending Recovery Banner
    public string EdgeRecoveryPendingTitle => T(
        "Pending Windows policy restoration detected",
        "Обнаружено незавершённое восстановление политики Windows");
    public string EdgeRecoveryPendingBody => T(
        "Temporary regional policy changes are still active. Click \"Restore Windows policy\" to revert system changes (this does NOT reinstall or modify the browser).",
        "Временные изменения региональной политики всё ещё активны. Нажмите «Восстановить политику Windows», чтобы вернуть системные настройки (это НЕ переустанавливает и не изменяет браузер).");

    // Edge Reinstall Card
    public string EdgeReinstallTitle => T("Reinstall Microsoft Edge", "Переустановка Microsoft Edge");
    public string EdgeReinstallSubtitle => T(
        "Restoring Windows policy does not restore the browser. Use the official Microsoft Edge Enterprise MSI page or WinGet anytime:",
        "Восстановление политики Windows не возвращает браузер. Используйте официальную страницу MSI или команду WinGet в любой момент:");
    public string EdgeMsiLabel => T("Official Microsoft Edge MSI download:", "Официальная загрузка MSI Microsoft Edge:");
    public string EdgeOpenDownloadLink => T("Open official download page", "Открыть официальную страницу загрузки");
    public string EdgeCopyUrl => T("Copy URL", "Копировать URL");
    public string EdgeWinGetLabel => T("WinGet install command:", "Команда установки WinGet:");
    public string EdgeCopiedUrl => T("Copied official MSI URL to clipboard.", "Ссылка на официальный MSI скопирована в буфер обмена.");
    public string EdgeCopiedWinGet => T("Copied WinGet command to clipboard.", "Команда WinGet скопирована в буфер обмена.");

    // Edge Footer Buttons
    public string EdgeBtnOpenSettings => T("Open Windows Settings", "Открыть Параметры Windows");
    public string EdgeBtnPrepareAndOpen => T("Prepare & Open Settings", "Подготовить и открыть Параметры");
    public string EdgeBtnWaitingUninstall => T("Waiting for uninstall…", "Ожидание удаления…");
    public string EdgeBtnRestorePolicy => T("Restore Windows policy", "Восстановить политику Windows");
    public string EdgeBtnCancelAndRestore => T("Cancel & Restore", "Отмена и возврат");
    public string EdgeBtnClose => T("Close", "Закрыть");

    // Edge Dynamic Messages
    public string FormatEdgeInstalledWithVersion(string version) =>
        string.IsNullOrWhiteSpace(version)
            ? EdgeStateInstalled
            : T($"Installed (v{version})", $"Установлен (v{version})");

    public string FormatEdgeBrowserSummary(bool? installed, string? version) => installed switch
    {
        true => string.IsNullOrWhiteSpace(version)
            ? T("Browser status: Microsoft Edge is still installed.", "Статус браузера: Microsoft Edge всё ещё установлен.")
            : T($"Browser status: Microsoft Edge (v{version}) is still installed.", $"Статус браузера: Microsoft Edge (v{version}) всё ещё установлен."),
        false => T("Browser status: Microsoft Edge is not installed (WebView2 Runtime preserved).", "Статус браузера: Microsoft Edge не установлен (WebView2 Runtime сохранён)."),
        null => T("Browser status: Unknown (re-inspection failed).", "Статус браузера: неизвестно (ошибка повторной проверки).")
    };

    public string FormatEdgeInspectError(string error) => T(
        $"Could not inspect Microsoft Edge state: {error}",
        $"Не удалось проверить состояние Microsoft Edge: {error}");

    public string FormatEdgePreparing() => T(
        "Preparing temporary regional policy exception and clearing NoRemove flag…",
        "Подготовка временного регионального исключения и снятие флага NoRemove…");

    public string FormatEdgeRestoring() => T(
        "Restoring Windows regional policy (browser is not affected)…",
        "Восстановление региональной политики Windows (браузер не затрагивается)…");

    public string FormatEdgeMonitoring(TimeSpan remaining, string? pollError)
    {
        var clamped = remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        var mmss = $"{(int)clamped.TotalMinutes:D2}:{clamped.Seconds:D2}";
        var baseText = T(
            $"Keep Jettison open. Uninstall ONLY \"Microsoft Edge\" in Windows Settings (keep WebView2 Runtime & Edge Update). Auto-restore active — {mmss} remaining.",
            $"Не закрывайте Jettison. Удалите ТОЛЬКО «Microsoft Edge» в Параметрах Windows (не трогайте WebView2 Runtime и Edge Update). Автовозврат активен — осталось {mmss}.");
        if (string.IsNullOrWhiteSpace(pollError)) return baseText;
        return baseText + " " + T($"(Last check error: {pollError})", $"(Ошибка последней проверки: {pollError})");
    }

    public string FormatEdgePlainSettingsOpened() => T(
        "Opened Windows Settings → Installed apps. Uninstall ONLY \"Microsoft Edge\" (keep WebView2 Runtime and Edge Update), then click Refresh to verify browser status.",
        "Открыты Параметры Windows → Установленные приложения. Удалите ТОЛЬКО «Microsoft Edge» (оставьте WebView2 Runtime и Edge Update), затем нажмите «Обновить» для проверки статуса браузера.");

    public string FormatEdgeSettingsLaunchError(string error) => T(
        $"Could not open Windows Settings (ms-settings:appsfeatures): {error}",
        $"Не удалось открыть Параметры Windows (ms-settings:appsfeatures): {error}");

    public string FormatEdgeLinkLaunchError(string error) => T(
        $"Could not open browser for download URL ({error}). Copy the plain URL below instead.",
        $"Не удалось открыть ссылку в браузере ({error}). Скопируйте URL вручную ниже.");

    public string FormatEdgeClipboardError(string error) => T(
        $"Could not copy to clipboard: {error}",
        $"Не удалось скопировать в буфер обмена: {error}");

    public string FormatEdgePrepareFailed(string prepareError, bool restoreSucceeded, string? restoreError, bool? installed, string? version)
    {
        var policyPart = restoreSucceeded
            ? T("Automatic Windows policy restore succeeded.", "Автоматическое восстановление политики Windows выполнено.")
            : T($"Automatic Windows policy restore ALSO failed: {restoreError}", $"Автоматическое восстановление политики Windows ТАКЖЕ завершилось ошибкой: {restoreError}");
        return T(
            $"Preparation failed: {prepareError}. {policyPart} {FormatEdgeBrowserSummary(installed, version)}",
            $"Ошибка подготовки: {prepareError}. {policyPart} {FormatEdgeBrowserSummary(installed, version)}");
    }

    public string FormatEdgeLaunchFailedAfterPrepare(string launchError, bool restoreSucceeded, string? restoreError, bool? installed, string? version)
    {
        var policyPart = restoreSucceeded
            ? T("Temporary Windows policy changes were automatically restored.", "Временные изменения политики Windows автоматически отменены.")
            : T($"Automatic Windows policy restore failed: {restoreError}. Use \"Restore Windows policy\".", $"Автоматическое восстановление политики Windows не удалось: {restoreError}. Нажмите «Восстановить политику Windows».");
        return T(
            $"Failed to launch Windows Settings: {launchError}. {policyPart} {FormatEdgeBrowserSummary(installed, version)}",
            $"Не удалось открыть Параметры Windows: {launchError}. {policyPart} {FormatEdgeBrowserSummary(installed, version)}");
    }

    public string FormatEdgeRestoreOutcome(string triggerKey, bool restoreSucceeded, string? restoreError, bool? recoveryStillPending, bool? installed, string? version)
    {
        string triggerPrefix = triggerKey switch
        {
            "removed" => T("Microsoft Edge disappearance detected.", "Обнаружено удаление Microsoft Edge."),
            "timeout" => T("10-minute monitoring window timed out.", "Истекло 10-минутное ожидание удаления."),
            "cancel" => T("Operation cancelled.", "Операция отменена."),
            _ => T("Policy restore requested.", "Запрошено восстановление политики.")
        };

        string policyPart;
        if (!restoreSucceeded)
        {
            policyPart = T(
                $"Windows policy restore failed: {restoreError}.",
                $"Ошибка восстановления политики Windows: {restoreError}.");
        }
        else if (recoveryStillPending == true)
        {
            policyPart = T(
                "Restore ran, but Windows policy recovery is still reported as pending.",
                "Восстановление выполнено, но система всё ещё сообщает о незавершённом восстановлении политики.");
        }
        else if (recoveryStillPending == false)
        {
            policyPart = T(
                "Windows regional policy were restored (this does not reinstall the browser).",
                "Региональная политика Windows восстановлена (браузер при этом не переустанавливается).");
        }
        else
        {
            policyPart = T(
                "Restore completed, but post-restore inspection could not verify policy state.",
                "Восстановление выполнено, но не удалось повторно проверить состояние политики.");
        }

        return $"{triggerPrefix} {policyPart} {FormatEdgeBrowserSummary(installed, version)}";
    }

    public string FormatEdgeCloseRestoreFailedPrompt(string error) => T(
        $"Automatic restoration of Windows regional policy failed or remains pending:\n\n{error}\n\nClose this window anyway? (Temporary policy changes will remain pending until restored.)",
        $"Автоматическое восстановление региональной политики Windows завершилось с ошибкой или не завершено:\n\n{error}\n\nВсё равно закрыть это окно? (Временные изменения политики останутся активными до восстановления.)");

    public string FormatEdgeRelaunchError(string error) => T(
        $"Could not relaunch as Administrator: {error}",
        $"Не удалось перезапустить от имени администратора: {error}");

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

    public string FormatRollbackChecking(string runId) => T(
        $"Checking live rollback status & conflicts for '{runId}'...",
        $"Проверка статуса отката и конфликтов для «{runId}»...");

    public string FormatRollbackBannerLoading(string runId) => T(
        $"Checking live rollback status and external edits for '{runId}'...",
        $"Проверка статуса отката и внешних изменений для «{runId}»...");

    public string FormatRollbackBannerError(string runId, string error) => T(
        $"Could not load rollback preview for '{runId}': {error} Rollback is disabled until a valid preview loads.",
        $"Не удалось загрузить предпросмотр отката для «{runId}»: {error} Откат отключён до успешной проверки снимка.");

    public string FormatRollbackBannerConflicts(int conflicts, int willRestore, int reinstall) => T(
        $"{conflicts} conflict(s). Force can overwrite external edits but cannot recreate missing tasks or features. Ready to restore {willRestore}. Reinstallation required for {reinstall}.",
        $"Конфликтов {conflicts}. Принудительный откат может перезаписать правки, но не воссоздаст отсутствующие задания или компоненты. Готово к откату {willRestore}, требуют переустановки {reinstall}.");

    public string FormatRollbackBannerFailures(int failed, int willRestore, int reinstall) => T(
        $"{failed} item(s) failed rollback inspection (I/O or permission error; Force Rollback will not fix these). ({willRestore} ready to restore, {reinstall} item(s) require reinstall.)",
        $"Ошибок проверки отката: {failed} (ошибка ввода-вывода или доступа; принудительный откат их не исправит). (Готово к откату: {willRestore}, требуют переустановки: {reinstall}.)");

    public string FormatRollbackBannerConflictsAndFailures(int conflicts, int failed, int willRestore, int reinstall) => T(
        $"{conflicts} conflict(s) and {failed} failed checks. Force cannot fix access errors or recreate missing tasks or features. Ready to restore {willRestore}. Reinstallation required for {reinstall}.",
        $"Конфликтов {conflicts}, ошибок проверки {failed}. Принудительный откат не исправит ошибки доступа и не воссоздаст отсутствующие задания или компоненты. Готово к откату {willRestore}, требуют переустановки {reinstall}.");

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
