using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using Jettison.Core;

namespace Jettison.App;

public partial class EdgeWindow : Window
{
    private const string EdgeMsiDownloadUrl = "https://www.microsoft.com/edge/business/download";
    private const string EdgeWinGetCommand = "winget install --id Microsoft.Edge -e";
    private const string SettingsAppsUri = "ms-settings:appsfeatures";

    private static readonly TimeSpan MonitorPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MonitorTimeout = TimeSpan.FromMinutes(10);

    private static readonly SolidColorBrush BadgeNeutralBrush = Freeze(Color.FromRgb(110, 110, 110));
    private static readonly SolidColorBrush BadgeSuccessBrush = Freeze(Color.FromRgb(16, 124, 16));
    private static readonly SolidColorBrush BadgeAccentBrush = Freeze(Color.FromRgb(0, 103, 192));
    private static readonly SolidColorBrush BadgeCautionBrush = Freeze(Color.FromRgb(157, 93, 0));
    private static readonly SolidColorBrush BadgeCriticalBrush = Freeze(Color.FromRgb(196, 43, 28));

    private static readonly SolidColorBrush BannerInfoBg = Freeze(Color.FromArgb(30, 0, 120, 212));
    private static readonly SolidColorBrush BannerInfoBorder = Freeze(Color.FromArgb(90, 0, 120, 212));
    private static readonly SolidColorBrush BannerSuccessBg = Freeze(Color.FromArgb(30, 16, 124, 16));
    private static readonly SolidColorBrush BannerSuccessBorder = Freeze(Color.FromArgb(90, 16, 124, 16));
    private static readonly SolidColorBrush BannerCautionBg = Freeze(Color.FromArgb(36, 202, 80, 16));
    private static readonly SolidColorBrush BannerCautionBorder = Freeze(Color.FromArgb(110, 202, 80, 16));
    private static readonly SolidColorBrush BannerCriticalBg = Freeze(Color.FromArgb(36, 196, 43, 28));
    private static readonly SolidColorBrush BannerCriticalBorder = Freeze(Color.FromArgb(115, 196, 43, 28));

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private enum BannerKind
    {
        None,
        Info,
        Success,
        Caution,
        Critical
    }

    private readonly DispatcherTimer _monitorTimer;
    private readonly bool _isAdmin;

    private EdgeInfo? _lastInfo;
    private string? _lastInspectError;
    private bool _hasInspectedOnce;
    private bool _bannerIsInspectError;
    private bool _isBusy;
    private bool _isRestoring;
    private bool _isMonitoring;
    private bool _isTickChecking;
    private bool _overrideActive;
    private bool _cancelRequestedDuringPrepare;
    private bool _allowCloseWithoutRestore;
    private bool _isClosed;
    private DateTime _monitorStartedUtc;
    private string? _lastPollError;

    public EdgeWindow()
    {
        InitializeComponent();
        DataContext = AppStrings.Current;
        WindowBackdropHelper.ApplyWin11Chrome(this);

        _isAdmin = IsRunningAsAdministrator();

        var wa = SystemParameters.WorkArea;
        if (wa.Width > 0 && wa.Height > 0)
        {
            double maxW = Math.Max(360, wa.Width - 16);
            double maxH = Math.Max(320, wa.Height - 16);
            if (MinWidth > maxW) MinWidth = maxW;
            if (MinHeight > maxH) MinHeight = maxH;
            if (Width > maxW) Width = maxW;
            if (Height > maxH) Height = maxH;
        }

        _monitorTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = MonitorPollInterval
        };
        _monitorTimer.Tick += MonitorTimer_Tick;

        AppStrings.Current.LanguageChanged += OnLanguageChanged;
        UpdateUi();
    }

    private static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private async void EdgeWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshStateAsync();
    }

    private void EdgeWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowCloseWithoutRestore)
        {
            StopMonitoring();
            return;
        }

        if (_isRestoring)
        {
            e.Cancel = true;
            return;
        }

        if (_isBusy)
        {
            // Preparation or inspection in progress: defer close so Prepare cannot leave an un-restored override.
            _cancelRequestedDuringPrepare = true;
            e.Cancel = true;
            return;
        }

        bool needsAutoRestore = _isMonitoring || _overrideActive;
        if (needsAutoRestore)
        {
            e.Cancel = true;
            StopMonitoring();
            _ = Dispatcher.BeginInvoke(async () => await HandleCloseWithAutoRestoreAsync());
        }
    }

    private void EdgeWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        StopMonitoring();
        _monitorTimer.Tick -= MonitorTimer_Tick;
        AppStrings.Current.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        if (_isClosed) return;
        if (_isMonitoring)
        {
            var remaining = MonitorTimeout - (DateTime.UtcNow - _monitorStartedUtc);
            SetBanner(BannerKind.Info, AppStrings.Current.FormatEdgeMonitoring(remaining, _lastPollError), showProgress: true);
        }
        UpdateUi();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isRestoring || _isMonitoring) return;
        await RefreshStateAsync();
    }

    private async Task RefreshStateAsync()
    {
        if (_isClosed || _isBusy || _isRestoring || _isMonitoring) return;

        _isBusy = true;
        UpdateUi();

        var (info, error) = await SafeInspectAsync();
        if (_isClosed) return;

        _isBusy = false;
        _hasInspectedOnce = true;
        if (info is not null)
        {
            _lastInfo = info;
            _lastInspectError = null;
            if (!info.RecoveryPending && !_isMonitoring)
                _overrideActive = false;
            if (_bannerIsInspectError)
            {
                _bannerIsInspectError = false;
                SetBanner(BannerKind.None, "", showProgress: false);
            }
        }
        else
        {
            _lastInfo = null;
            _lastInspectError = error ?? "Unknown error";
            SetBanner(BannerKind.Critical, AppStrings.Current.FormatEdgeInspectError(_lastInspectError), showProgress: false);
            _bannerIsInspectError = true;
        }

        UpdateUi();

        if (_cancelRequestedDuringPrepare)
        {
            _cancelRequestedDuringPrepare = false;
            Close();
        }
    }

    private void ConsentCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateActionButtons();
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isRestoring || _isMonitoring || _overrideActive) return;

        try
        {
            MainViewModel.RelaunchAsAdministrator();
        }
        catch (Exception ex)
        {
            SetBanner(BannerKind.Critical, AppStrings.Current.FormatEdgeRelaunchError(ex.Message), showProgress: false);
        }
    }

    private async void PrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _isBusy || _isRestoring || _isMonitoring || _lastInfo is null || !_lastInfo.Installed)
            return;

        if (_lastInfo.RecoveryPending) return;
        if (!_lastInfo.NeedsOverride || !_lastInfo.CanPrepare)
        {
            LaunchPlainSettings();
            return;
        }

        // Experimental override path requires administrator, eligibility, no pending recovery, and explicit consent.
        if (!_isAdmin || !_lastInfo.CanPrepare || _lastInfo.RecoveryPending || ConsentCheckBox.IsChecked != true)
            return;

        await PrepareAndOpenSettingsAsync();
    }

    private void LaunchPlainSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo(SettingsAppsUri) { UseShellExecute = true });
            SetBanner(BannerKind.Info, AppStrings.Current.FormatEdgePlainSettingsOpened(), showProgress: false);
        }
        catch (Exception ex)
        {
            SetBanner(BannerKind.Critical, AppStrings.Current.FormatEdgeSettingsLaunchError(ex.Message), showProgress: false);
        }
    }

    private async Task PrepareAndOpenSettingsAsync()
    {
        var loc = AppStrings.Current;
        _isBusy = true;
        _cancelRequestedDuringPrepare = false;
        SetBanner(BannerKind.Info, loc.FormatEdgePreparing(), showProgress: true);
        UpdateUi();

        string? prepareError = null;
        try
        {
            await Task.Run(() => EdgeRemoval.Prepare());
        }
        catch (Exception ex)
        {
            prepareError = ex.Message;
        }

        if (_isClosed) return;

        if (prepareError is not null)
        {
            _isBusy = false;
            var (info, inspectErr) = await SafeInspectAsync();
            if (_isClosed) return;
            ApplyInspectResult(info, inspectErr);
            bool restoreOk = info?.RecoveryPending == false;
            string? restoreErr = inspectErr;
            ConsentCheckBox.IsChecked = false;

            SetBanner(
                BannerKind.Critical,
                loc.FormatEdgePrepareFailed(prepareError, restoreOk, restoreErr, info?.Installed, info?.Version),
                showProgress: false);
            UpdateUi();

            if (_cancelRequestedDuringPrepare)
            {
                _cancelRequestedDuringPrepare = false;
                if (restoreOk && _lastInfo?.RecoveryPending != true)
                {
                    _allowCloseWithoutRestore = true;
                    Close();
                }
            }
            return;
        }

        _overrideActive = true;

        if (_cancelRequestedDuringPrepare)
        {
            _cancelRequestedDuringPrepare = false;
            _isBusy = false;
            await HandleCloseWithAutoRestoreAsync();
            return;
        }

        string? launchError = null;
        try
        {
            Process.Start(new ProcessStartInfo(SettingsAppsUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            launchError = ex.Message;
        }

        if (launchError is not null)
        {
            // Settings launch failed after Prepare succeeded: automatically restore immediately.
            _isBusy = false;
            _isRestoring = true;
            SetBanner(BannerKind.Caution, loc.FormatEdgeRestoring(), showProgress: true);
            UpdateUi();

            var (restoreOk, restoreErr) = await SafeRestoreAsync();
            var (info, inspectErr) = await SafeInspectAsync();
            if (_isClosed) return;

            ApplyInspectResult(info, inspectErr);
            _overrideActive = !restoreOk || (_lastInfo?.RecoveryPending == true);
            _isRestoring = false;
            ConsentCheckBox.IsChecked = false;

            SetBanner(
                BannerKind.Critical,
                loc.FormatEdgeLaunchFailedAfterPrepare(launchError, restoreOk, restoreErr, info?.Installed, info?.Version),
                showProgress: false);
            UpdateUi();
            return;
        }

        // Start DispatcherTimer monitoring for browser disappearance (auto-restore on disappearance or 10 min timeout).
        _isBusy = false;
        _isMonitoring = true;
        _monitorStartedUtc = DateTime.UtcNow;
        _lastPollError = null;
        SetBanner(BannerKind.Info, loc.FormatEdgeMonitoring(MonitorTimeout, null), showProgress: true);
        UpdateUi();
        _monitorTimer.Start();
    }

    private async void MonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosed || !_isMonitoring || _isRestoring || _isTickChecking)
            return;

        _isTickChecking = true;
        try
        {
            var elapsed = DateTime.UtcNow - _monitorStartedUtc;
            var remaining = MonitorTimeout - elapsed;

            var (info, inspectErr) = await SafeInspectAsync();
            if (_isClosed || !_isMonitoring || _isRestoring)
                return;

            if (info is not null)
            {
                _lastInfo = info;
                _lastInspectError = null;
                _lastPollError = null;

                if (!info.Installed)
                {
                    StopMonitoring();
                    await ExecuteRestoreAsync("removed");
                    return;
                }
            }
            else
            {
                // Never silently assume Edge was removed if Inspect failed.
                _lastPollError = inspectErr ?? "Unknown error";
            }

            if (elapsed >= MonitorTimeout)
            {
                StopMonitoring();
                await ExecuteRestoreAsync("timeout");
                return;
            }

            SetBanner(
                _lastPollError is null ? BannerKind.Info : BannerKind.Caution,
                AppStrings.Current.FormatEdgeMonitoring(remaining, _lastPollError),
                showProgress: true);
            UpdateUi();
        }
        finally
        {
            _isTickChecking = false;
        }
    }

    private async void RestorePolicyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _isBusy || _isRestoring || !_isAdmin) return;
        string trigger = _isMonitoring ? "cancel" : "manual";
        await ExecuteRestoreAsync(trigger);
    }

    private async Task ExecuteRestoreAsync(string triggerKey)
    {
        if (_isClosed || _isRestoring) return;

        var loc = AppStrings.Current;
        StopMonitoring();
        _isRestoring = true;
        SetBanner(BannerKind.Info, loc.FormatEdgeRestoring(), showProgress: true);
        UpdateUi();

        var (restoreOk, restoreErr) = await SafeRestoreAsync();
        var (info, inspectErr) = await SafeInspectAsync();
        if (_isClosed) return;

        ApplyInspectResult(info, inspectErr);
        _overrideActive = !restoreOk || (_lastInfo?.RecoveryPending == true);
        _isRestoring = false;
        ConsentCheckBox.IsChecked = false;

        BannerKind kind;
        if (!restoreOk)
            kind = BannerKind.Critical;
        else if (inspectErr is not null || info?.RecoveryPending == true || triggerKey == "timeout")
            kind = BannerKind.Caution;
        else if (info?.Installed == false)
            kind = BannerKind.Success;
        else
            kind = BannerKind.Info;

        SetBanner(
            kind,
            loc.FormatEdgeRestoreOutcome(triggerKey, restoreOk, restoreErr, info?.RecoveryPending, info?.Installed, info?.Version),
            showProgress: false);
        UpdateUi();
    }

    private async Task HandleCloseWithAutoRestoreAsync()
    {
        if (_isClosed || _isRestoring) return;

        var loc = AppStrings.Current;
        StopMonitoring();
        _isRestoring = true;
        SetBanner(BannerKind.Info, loc.FormatEdgeRestoring(), showProgress: true);
        UpdateUi();

        var (restoreOk, restoreErr) = await SafeRestoreAsync();
        var (info, inspectErr) = await SafeInspectAsync();
        if (_isClosed) return;

        ApplyInspectResult(info, inspectErr);
        bool stillPending = !restoreOk || info?.RecoveryPending == true || inspectErr is not null;
        _overrideActive = !restoreOk || (_lastInfo?.RecoveryPending == true);
        _isRestoring = false;
        ConsentCheckBox.IsChecked = false;

        if (!stillPending)
        {
            _allowCloseWithoutRestore = true;
            Close();
            return;
        }

        string details = !restoreOk
            ? (restoreErr ?? "Unknown error")
            : inspectErr is not null
                ? loc.FormatEdgeInspectError(inspectErr)
                : loc.EdgePolicyPending;

        SetBanner(
            restoreOk ? BannerKind.Caution : BannerKind.Critical,
            loc.FormatEdgeRestoreOutcome("cancel", restoreOk, restoreErr, info?.RecoveryPending, info?.Installed, info?.Version),
            showProgress: false);
        UpdateUi();

        var answer = MessageBox.Show(
            this,
            loc.FormatEdgeCloseRestoreFailedPrompt(details),
            loc.EdgeWindowTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
        {
            _allowCloseWithoutRestore = true;
            Close();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void EdgeMsiLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(EdgeMsiDownloadUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowReinstallFeedback(AppStrings.Current.FormatEdgeLinkLaunchError(ex.Message), isError: true);
        }
    }

    private void CopyMsiUrlButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(EdgeMsiDownloadUrl);
            ShowReinstallFeedback(AppStrings.Current.EdgeCopiedUrl, isError: false);
        }
        catch (Exception ex)
        {
            ShowReinstallFeedback(AppStrings.Current.FormatEdgeClipboardError(ex.Message), isError: true);
        }
    }

    private void CopyWinGetButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(EdgeWinGetCommand);
            ShowReinstallFeedback(AppStrings.Current.EdgeCopiedWinGet, isError: false);
        }
        catch (Exception ex)
        {
            ShowReinstallFeedback(AppStrings.Current.FormatEdgeClipboardError(ex.Message), isError: true);
        }
    }

    private void ShowReinstallFeedback(string message, bool isError)
    {
        ReinstallFeedbackText.Text = message;
        ReinstallFeedbackText.Foreground = isError
            ? BadgeCriticalBrush
            : (Brush?)TryFindResource("SystemFillColorSuccessBrush") ?? BadgeSuccessBrush;
        ReinstallFeedbackText.Visibility = Visibility.Visible;
    }

    private void StopMonitoring()
    {
        _isMonitoring = false;
        _monitorTimer.Stop();
    }

    private void ApplyInspectResult(EdgeInfo? info, string? inspectError)
    {
        if (info is not null)
        {
            _lastInfo = info;
            _lastInspectError = null;
        }
        else
        {
            _lastInfo = null;
            _lastInspectError = inspectError ?? "Unknown error";
        }
    }

    private static async Task<(EdgeInfo? Info, string? Error)> SafeInspectAsync()
    {
        try
        {
            var info = await Task.Run(() => EdgeRemoval.Inspect());
            return info is not null
                ? (info, null)
                : (null, "EdgeRemoval.Inspect() returned null.");
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<(bool Succeeded, string? Error)> SafeRestoreAsync()
    {
        try
        {
            await Task.Run(() => EdgeRemoval.Restore());
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private void SetBanner(BannerKind kind, string text, bool showProgress)
    {
        _bannerIsInspectError = false;
        if (kind == BannerKind.None || string.IsNullOrWhiteSpace(text))
        {
            ActivityBanner.Visibility = Visibility.Collapsed;
            ActivityProgressBar.Visibility = Visibility.Collapsed;
            return;
        }

        ActivityBanner.Visibility = Visibility.Visible;
        ActivityBanner.BringIntoView();
        ActivityBannerText.Text = text;
        ActivityProgressBar.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;

        switch (kind)
        {
            case BannerKind.Success:
                ActivityBanner.Background = BannerSuccessBg;
                ActivityBanner.BorderBrush = BannerSuccessBorder;
                ActivityBannerIcon.Text = "\uE73E";
                break;
            case BannerKind.Caution:
                ActivityBanner.Background = BannerCautionBg;
                ActivityBanner.BorderBrush = BannerCautionBorder;
                ActivityBannerIcon.Text = "\uE7BA";
                break;
            case BannerKind.Critical:
                ActivityBanner.Background = BannerCriticalBg;
                ActivityBanner.BorderBrush = BannerCriticalBorder;
                ActivityBannerIcon.Text = "\uEA39";
                break;
            default:
                ActivityBanner.Background = BannerInfoBg;
                ActivityBanner.BorderBrush = BannerInfoBorder;
                ActivityBannerIcon.Text = "\uE946";
                break;
        }
    }

    private void UpdateUi()
    {
        var loc = AppStrings.Current;
        var info = _lastInfo;

        // 1. Browser status (always reported separately from Windows policy)
        if (!_hasInspectedOnce || (_isBusy && info is null && _lastInspectError is null))
        {
            BrowserStatusText.Text = loc.EdgeStateChecking;
            BrowserStatusBadge.Background = BadgeNeutralBrush;
        }
        else if (info is null)
        {
            BrowserStatusText.Text = loc.EdgeStateUnknown;
            BrowserStatusBadge.Background = BadgeCriticalBrush;
        }
        else if (info.Installed)
        {
            BrowserStatusText.Text = loc.FormatEdgeInstalledWithVersion(info.Version);
            BrowserStatusBadge.Background = BadgeAccentBrush;
        }
        else
        {
            BrowserStatusText.Text = loc.EdgeStateNotInstalled;
            BrowserStatusBadge.Background = BadgeSuccessBrush;
        }

        // 2. Windows policy status
        bool policyPending = _overrideActive || _isMonitoring || info?.RecoveryPending == true;
        if (!_hasInspectedOnce || (_isBusy && info is null && _lastInspectError is null))
        {
            PolicyStatusText.Text = loc.EdgeStateChecking;
            PolicyStatusBadge.Background = BadgeNeutralBrush;
        }
        else if (_isMonitoring || _overrideActive)
        {
            PolicyStatusText.Text = loc.EdgePolicyActive;
            PolicyStatusBadge.Background = BadgeCautionBrush;
        }
        else if (info is null)
        {
            PolicyStatusText.Text = loc.EdgePolicyUnknown;
            PolicyStatusBadge.Background = BadgeCriticalBrush;
        }
        else if (info.RecoveryPending)
        {
            PolicyStatusText.Text = loc.EdgePolicyPending;
            PolicyStatusBadge.Background = BadgeCautionBrush;
        }
        else
        {
            PolicyStatusText.Text = loc.EdgePolicyStandard;
            PolicyStatusBadge.Background = BadgeSuccessBrush;
        }

        // 3. Region / mode & Core Reason
        if (info is null)
        {
            RegionModeText.Text = "—";
            ReasonLabel.Visibility = Visibility.Collapsed;
            ReasonText.Visibility = Visibility.Collapsed;
        }
        else
        {
            var region = string.IsNullOrWhiteSpace(info.Region) ? "—" : info.Region;
            var modeText = policyPending ? PolicyStatusText.Text : !info.Installed
                ? loc.EdgeModeAlreadyRemoved
                : !info.NeedsOverride
                    ? loc.EdgeModeDirectSettings
                    : info.CanPrepare
                        ? loc.EdgeModeNeedsOverride
                        : loc.EdgeModeOverrideUnavailable;
            RegionModeText.Text = $"{region}  ·  {modeText}";

            if (!policyPending && info.Installed && info.NeedsOverride && !info.CanPrepare && !string.IsNullOrWhiteSpace(info.Reason))
            {
                ReasonText.Text = info.Reason;
                ReasonLabel.Visibility = Visibility.Visible;
                ReasonText.Visibility = Visibility.Visible;
            }
            else
            {
                ReasonLabel.Visibility = Visibility.Collapsed;
                ReasonText.Visibility = Visibility.Collapsed;
            }
        }

        // 4. Pending Recovery card (shown when RecoveryPending is true outside active monitoring)
        bool showRecoveryCard = !_isMonitoring && (info?.RecoveryPending == true || _overrideActive);
        PendingRecoveryCard.Visibility = showRecoveryCard ? Visibility.Visible : Visibility.Collapsed;
        RecoveryAdminNotice.Visibility = showRecoveryCard && !_isAdmin ? Visibility.Visible : Visibility.Collapsed;

        // 5. Guidance card
        GuidanceCard.Visibility = !showRecoveryCard && info is { Installed: true } ? Visibility.Visible : Visibility.Collapsed;
        GuideStep4Text.Text = policyPending || info is { CanPrepare: true }
            ? loc.EdgeGuideStep4Override
            : loc.EdgeGuideStep4Direct;

        // 6. Experimental warning & consent card
        bool showExperimental = !policyPending && info is { Installed: true, NeedsOverride: true };
        ExperimentalCard.Visibility = showExperimental ? Visibility.Visible : Visibility.Collapsed;
        if (showExperimental && info is not null)
        {
            bool eligible = info.CanPrepare;
            IneligibleText.Visibility = eligible ? Visibility.Collapsed : Visibility.Visible;
            ExperimentalAdminPanel.Visibility = eligible && !_isAdmin ? Visibility.Visible : Visibility.Collapsed;
            ConsentCheckBox.Visibility = eligible ? Visibility.Visible : Visibility.Collapsed;
            ConsentCheckBox.IsEnabled = eligible && _isAdmin && !_isBusy && !_isRestoring && !_isMonitoring && !policyPending;
        }

        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var loc = AppStrings.Current;
        var info = _lastInfo;
        bool busyOrRestoring = _isBusy || _isRestoring;
        bool policyPending = _overrideActive || _isMonitoring || info?.RecoveryPending == true;

        RefreshButton.IsEnabled = !busyOrRestoring && !_isMonitoring;

        // Restore Windows policy button (visible whenever recovery is pending or override is active)
        RestorePolicyButton.Visibility = policyPending ? Visibility.Visible : Visibility.Collapsed;
        RestorePolicyButton.IsEnabled = policyPending && !busyOrRestoring && _isAdmin;

        // Primary action button
        if (info is null || !info.Installed || policyPending)
        {
            PrimaryActionButton.Visibility = Visibility.Collapsed;
        }
        else if (!info.NeedsOverride || !info.CanPrepare)
        {
            PrimaryActionButton.Visibility = Visibility.Visible;
            PrimaryActionButton.Content = loc.EdgeBtnOpenSettings;
            PrimaryActionButton.IsEnabled = !busyOrRestoring;
        }
        else
        {
            PrimaryActionButton.Visibility = Visibility.Visible;
            PrimaryActionButton.Content = _isMonitoring ? loc.EdgeBtnWaitingUninstall : loc.EdgeBtnPrepareAndOpen;
            PrimaryActionButton.IsEnabled = !busyOrRestoring
                && !_isMonitoring
                && info.CanPrepare
                && !policyPending
                && _isAdmin
                && ConsentCheckBox.IsChecked == true;
        }

        // Close / Cancel button
        bool willAutoRestoreOnClose = _isMonitoring || _overrideActive;
        CloseButton.Content = willAutoRestoreOnClose
            ? loc.EdgeBtnCancelAndRestore
            : loc.EdgeBtnClose;
        CloseButton.IsEnabled = !busyOrRestoring;
    }
}
