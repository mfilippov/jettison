using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace Jettison.Core;

public static class OneDriveEngine
{
    public const string UninstallSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string MachineUninstallSubKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string DefaultDisplayName = "Microsoft OneDrive";
    public const string LegacyUninstallKeyName = "OneDriveSetup.exe";
    public const string SetupExeFileName = "OneDriveSetup.exe";
    public const string DefaultWinGetId = "Microsoft.OneDrive";
    public const string DefaultReinstallCommand = "winget install --id Microsoft.OneDrive -e";
    public const string IrreversibleCacheRollbackMethod = "IrreversibleCacheCleanup";

    private static readonly string[] OneDriveClientProcessNames =
    [
        "OneDrive",
        "OneDriveStandaloneUpdater",
        "FileCoAuth",
        "OneDriveFileLauncher",
        "OneDrivePatcher"
    ];

    public static bool IsSetupLogsDirPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var trimmed = path.TrimEnd('\\', '/');
        return trimmed.EndsWith(@"\Microsoft\OneDrive\setup\logs", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetCurrentUserOneDriveExePath(string? localAppDataOverride = null)
    {
        var localAppData = string.IsNullOrWhiteSpace(localAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataOverride;
        return Path.Combine(localAppData, "Microsoft", "OneDrive", "OneDrive.exe");
    }

    public static string GetTrustedSetupExePath(string? systemDirectoryOverride = null)
    {
        var sysDir = string.IsNullOrWhiteSpace(systemDirectoryOverride)
            ? Environment.SystemDirectory
            : systemDirectoryOverride;
        return Path.Combine(Path.GetFullPath(sysDir), SetupExeFileName);
    }

    public static bool IsTrustedSystem32SetupPath(string? candidatePath, string? systemDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            var expected = GetTrustedSetupExePath(systemDirectoryOverride);
            var fullCandidate = Path.GetFullPath(candidatePath);
            return string.Equals(fullCandidate, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Found, string? KeyPath, string? DisplayVersion) FindCurrentUserUninstallEntry(
        RegistryKey? hkcuRootOverride = null,
        string? uninstallSubKeyOverride = null)
    {
        var root = hkcuRootOverride ?? Registry.CurrentUser;
        var subKeyPath = string.IsNullOrWhiteSpace(uninstallSubKeyOverride)
            ? UninstallSubKeyPath
            : uninstallSubKeyOverride.Trim('\\');

        return FindUninstallEntry(root, "HKCU", subKeyPath, failClosedOnError: false);
    }

    public static bool IsMachineOneDriveInstalled()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles)
            && OneDriveResidueEngine.PathExistsFailClosed(Path.Combine(programFiles, "Microsoft OneDrive", "OneDrive.exe")))
        {
            return true;
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86)
            && !string.Equals(programFilesX86, programFiles, StringComparison.OrdinalIgnoreCase)
            && OneDriveResidueEngine.PathExistsFailClosed(Path.Combine(programFilesX86, "Microsoft OneDrive", "OneDrive.exe")))
        {
            return true;
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                var (found, _, _) = FindUninstallEntry(baseKey, "HKLM", MachineUninstallSubKeyPath, failClosedOnError: true);
                if (found)
                    return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
            {
                // Fail closed if HKLM Uninstall cannot be verified.
                return true;
            }
        }

        return false;
    }

    public static OneDriveState Scan(
        string? oneDriveExePathOverride = null,
        string? systemDirectoryOverride = null,
        RegistryKey? hkcuRootOverride = null,
        string? uninstallSubKeyOverride = null,
        Func<bool>? isSetupRunningOverride = null,
        string? localAppDataOverride = null,
        Func<bool>? isClientRunningOverride = null,
        Func<bool>? isMachineInstalledOverride = null,
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride = null)
    {
        bool setupRunning = (isSetupRunningOverride ?? IsOneDriveSetupRunningInCurrentSession)();
        var (keyPresent, keyPath, version) = FindCurrentUserUninstallEntry(hkcuRootOverride, uninstallSubKeyOverride);
        var exePath = !string.IsNullOrWhiteSpace(oneDriveExePathOverride)
            ? oneDriveExePathOverride
            : GetCurrentUserOneDriveExePath(localAppDataOverride);
        bool exeExists = OneDriveResidueEngine.PathExistsFailClosed(exePath, returnFalseOnAncestorReparsePoint: true);

        var setupPath = GetTrustedSetupExePath(systemDirectoryOverride);
        bool setupExists = File.Exists(setupPath);
        bool installed = keyPresent || exeExists;

        var residueDirPath = OneDriveResidueEngine.GetResidueVersionDirPath(localAppDataOverride, oneDriveExePathOverride);
        var setupLogsDirPath = OneDriveResidueEngine.GetSetupLogsDirPath(localAppDataOverride, oneDriveExePathOverride);
        var versionProbe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(residueDirPath);
        var logsProbe = OneDriveResidueEngine.ProbeSetupLogsDirectoryNoFollow(setupLogsDirPath);

        bool clientRunning = false;
        bool machineInstalled = false;
        bool versionDirExists = versionProbe.Exists;
        HashSet<string> eligiblePaths = [];
        Dictionary<string, long> eligibleLogs = [];
        int versionEligibleFileCount = 0;
        long versionEligibleBytes = 0;
        int versionPreservedCount = 0;
        string? versionError = null;
        bool logsDirExists = logsProbe.Exists;
        int logsEligibleFileCount = 0;
        long logsEligibleBytes = 0;
        int logsPreservedCount = 0;
        string? logsError = null;
        string? residueBlockedReason = null;
        bool compliant;

        if (installed || setupRunning)
        {
            clientRunning = isClientRunningOverride is not null && isClientRunningOverride();
            machineInstalled = isMachineInstalledOverride is not null && isMachineInstalledOverride();
            compliant = false;
        }
        else if (!versionProbe.Exists && versionProbe.UnsafeError is null
                 && !logsProbe.Exists && logsProbe.UnsafeError is null)
        {
            clientRunning = isClientRunningOverride is not null && isClientRunningOverride();
            machineInstalled = isMachineInstalledOverride is not null && isMachineInstalledOverride();
            compliant = true;
        }
        else
        {
            if (versionProbe.UnsafeError is not null)
            {
                versionDirExists = true;
                versionError = versionProbe.UnsafeError;
            }

            if (logsProbe.UnsafeError is not null)
            {
                logsDirExists = true;
                logsError = logsProbe.UnsafeError;
            }

            bool hasSafeVersionDir = versionProbe.Exists && versionProbe.UnsafeError is null;
            bool hasSafeLogsDir = logsProbe.Exists && logsProbe.UnsafeError is null;

            if (hasSafeVersionDir || hasSafeLogsDir)
            {
                clientRunning = (isClientRunningOverride ?? IsOneDriveClientRunningInCurrentSession)();
                machineInstalled = (isMachineInstalledOverride ?? IsMachineOneDriveInstalled)();

                if (machineInstalled)
                {
                    residueBlockedReason = !hasSafeVersionDir && hasSafeLogsDir
                        ? "Per-machine Microsoft OneDrive installation detected; refusing current-user OneDrive setup log cleanup."
                        : "Per-machine Microsoft OneDrive installation detected; refusing current-user residual cleanup.";
                }
                else if (clientRunning)
                {
                    residueBlockedReason = !hasSafeVersionDir && hasSafeLogsDir
                        ? "Microsoft OneDrive client process is running; refusing OneDrive setup log cleanup until it exits."
                        : "Microsoft OneDrive client process is running; refusing residual cleanup until it exits.";
                }
                else
                {
                    if (hasSafeVersionDir)
                    {
                        var resScan = OneDriveResidueEngine.Scan(residueDirPath, residueManifestOverride);
                        eligiblePaths = resScan.EligiblePaths;
                        versionDirExists = resScan.VersionDirExists;
                        versionEligibleFileCount = resScan.EligibleFileCount;
                        versionEligibleBytes = resScan.EligibleBytes;
                        versionPreservedCount = resScan.PreservedMismatchCount;
                        if (resScan.Errors.Count > 0)
                            versionError = string.Join("; ", resScan.Errors);
                    }

                    if (hasSafeLogsDir)
                    {
                        var logsScan = OneDriveResidueEngine.ScanSetupLogs(setupLogsDirPath);
                        eligibleLogs = logsScan.EligibleLogs;
                        logsDirExists = logsScan.LogsDirExists;
                        logsEligibleFileCount = logsScan.EligibleFileCount;
                        logsEligibleBytes = logsScan.EligibleBytes;
                        logsPreservedCount = logsScan.PreservedCount;
                        if (logsScan.Errors.Count > 0)
                            logsError = string.Join("; ", logsScan.Errors);
                    }
                }
            }

            compliant = residueBlockedReason is null
                && versionError is null
                && logsError is null
                && versionEligibleFileCount == 0
                && logsEligibleFileCount == 0;
        }

        string? residueError = JoinNonEmpty("; ", versionError, logsError);
        return new OneDriveState
        {
            UninstallKeyPresent = keyPresent,
            UninstallKeyPath = keyPath,
            InstalledVersion = version,
            OneDriveExePath = exePath,
            OneDriveExeExists = exeExists,
            SetupExePath = setupPath,
            SetupExeExists = setupExists,
            SetupRunning = setupRunning,
            ClientRunning = clientRunning,
            MachineInstalled = machineInstalled,
            Installed = installed,
            ResidueDirPath = residueDirPath,
            ResidueDirExists = versionDirExists || logsDirExists,
            ResidueEligibleFileCount = versionEligibleFileCount + logsEligibleFileCount,
            ResidueEligibleBytes = versionEligibleBytes + logsEligibleBytes,
            ResiduePreservedMismatchCount = versionPreservedCount + logsPreservedCount,
            ResidueBlockedReason = residueBlockedReason,
            ResidueError = residueError,
            Compliant = compliant,
            ScanBreakdown = new OneDriveScanBreakdown
            {
                EligiblePaths = eligiblePaths,
                EligibleLogs = eligibleLogs,
                VersionDirExists = versionDirExists,
                VersionEligibleFileCount = versionEligibleFileCount,
                VersionEligibleBytes = versionEligibleBytes,
                VersionError = versionError,
                SetupLogsDirPath = setupLogsDirPath,
                SetupLogsDirExists = logsDirExists,
                SetupLogsEligibleFileCount = logsEligibleFileCount,
                SetupLogsEligibleBytes = logsEligibleBytes,
                SetupLogsError = logsError
            }
        };
    }

    public static AppliedOneDriveRecord Apply(
        string? oneDriveExePathOverride = null,
        string? systemDirectoryOverride = null,
        RegistryKey? hkcuRootOverride = null,
        string? uninstallSubKeyOverride = null,
        Func<string, string, int>? runSetupOverride = null,
        Func<bool>? isSetupRunningOverride = null,
        int verifyTimeoutMs = 90_000,
        int pollIntervalMs = 500,
        int? setupWaitTimeoutMs = null,
        string? localAppDataOverride = null,
        Func<bool>? isClientRunningOverride = null,
        Func<bool>? isMachineInstalledOverride = null,
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride = null,
        Action<AppliedOneDriveRecord>? beforeChange = null,
        OneDriveState? confirmedPreview = null)
    {
        var checkSetupRunning = isSetupRunningOverride ?? IsOneDriveSetupRunningInCurrentSession;
        var checkClientRunning = isClientRunningOverride ?? IsOneDriveClientRunningInCurrentSession;
        var checkMachineInstalled = isMachineInstalledOverride ?? IsMachineOneDriveInstalled;
        int sleepMs = Math.Clamp(pollIntervalMs, 10, 2000);
        int preWaitTimeoutMs = Math.Max(0, setupWaitTimeoutMs ?? verifyTimeoutMs);

        bool setupRunning = checkSetupRunning();
        if (setupRunning)
        {
            var waitSw = Stopwatch.StartNew();
            while (setupRunning && waitSw.ElapsedMilliseconds < preWaitTimeoutMs)
            {
                Thread.Sleep(sleepMs);
                setupRunning = checkSetupRunning();
            }
        }

        var before = Scan(
            oneDriveExePathOverride,
            systemDirectoryOverride,
            hkcuRootOverride,
            uninstallSubKeyOverride,
            isSetupRunningOverride: () => setupRunning,
            localAppDataOverride: localAppDataOverride,
            isClientRunningOverride: isClientRunningOverride,
            isMachineInstalledOverride: isMachineInstalledOverride,
            residueManifestOverride: residueManifestOverride);

        if (before.SetupRunning)
        {
            throw new TimeoutException(
                $"Current-session OneDriveSetup.exe did not finish within {preWaitTimeoutMs}ms; refusing to report compliant or start a concurrent uninstall.");
        }

        if (!before.Installed)
        {
            if (before.ResidueDirExists && before.MachineInstalled)
            {
                var blockedDirPath = before.ScanBreakdown is { VersionDirExists: false, VersionError: null, SetupLogsDirExists: true }
                    ? before.ScanBreakdown.SetupLogsDirPath
                    : before.ResidueDirPath;
                return new AppliedOneDriveRecord
                {
                    Changed = false,
                    Status = "SkippedIneligible",
                    Reason = before.ResidueBlockedReason,
                    Uninstalled = false,
                    ResidueCleaned = false,
                    SetupExePath = before.SetupExePath,
                    ResidueDirPath = blockedDirPath,
                    ResidueSkippedReason = before.ResidueBlockedReason,
                    Before = before,
                    After = before,
                    WinGetId = DefaultWinGetId,
                    ReinstallCommand = DefaultReinstallCommand
                };
            }

            if (before.Compliant)
            {
                return new AppliedOneDriveRecord
                {
                    Changed = false,
                    Status = "AlreadyCompliant",
                    Uninstalled = false,
                    ResidueCleaned = false,
                    SetupExePath = before.SetupExePath,
                    ResidueDirPath = before.ResidueDirPath,
                    ResiduePreservedFileCount = before.ResiduePreservedMismatchCount,
                    Before = before,
                    After = before,
                    WinGetId = DefaultWinGetId,
                    ReinstallCommand = DefaultReinstallCommand
                };
            }

            // Orphan-only residual cleanup path (OneDrive already uninstalled for current user).
            if (before.ClientRunning)
            {
                var clientWaitSw = Stopwatch.StartNew();
                while (checkClientRunning() && clientWaitSw.ElapsedMilliseconds < preWaitTimeoutMs)
                {
                    Thread.Sleep(sleepMs);
                }
            }

            if (confirmedPreview is not null && before.ClientRunning)
                before = Scan(oneDriveExePathOverride, systemDirectoryOverride, hkcuRootOverride, uninstallSubKeyOverride,
                    checkSetupRunning, localAppDataOverride, checkClientRunning, checkMachineInstalled, residueManifestOverride);
            var cleanupDirPath = before.ScanBreakdown is { VersionDirExists: false, VersionError: null, SetupLogsDirExists: true }
                ? before.ScanBreakdown.SetupLogsDirPath
                : before.ResidueDirPath;
            beforeChange?.Invoke(new AppliedOneDriveRecord
            {
                Changed = true,
                Before = before,
                Status = "PendingVerification",
                ResidueDirPath = cleanupDirPath
            });
            return ExecuteVerifiedResidualCleanup(
                before,
                didUninstall: false,
                setupExitCode: null,
                oneDriveExePathOverride,
                systemDirectoryOverride,
                hkcuRootOverride,
                uninstallSubKeyOverride,
                checkSetupRunning,
                checkClientRunning,
                checkMachineInstalled,
                localAppDataOverride,
                isClientRunningOverride,
                isMachineInstalledOverride,
                residueManifestOverride,
                confirmedPreview is not null
                    ? confirmedPreview.ScanBreakdown ?? new OneDriveScanBreakdown() : null);
        }

        if (!IsTrustedSystem32SetupPath(before.SetupExePath, systemDirectoryOverride))
            throw new InvalidOperationException($"Refusing to execute untrusted OneDriveSetup path: '{before.SetupExePath}'.");

        if (!before.SetupExeExists)
        {
            return new AppliedOneDriveRecord
            {
                Changed = false,
                Status = "SkippedIneligible",
                Reason = $"Trusted Windows System32 OneDriveSetup.exe was not found at '{before.SetupExePath}'. Refusing to execute uninstaller from user directories.",
                Uninstalled = false,
                ResidueCleaned = false,
                SetupExePath = before.SetupExePath,
                ResidueDirPath = before.ResidueDirPath,
                Before = before,
                After = before,
                WinGetId = DefaultWinGetId,
                ReinstallCommand = DefaultReinstallCommand
            };
        }

        beforeChange?.Invoke(new AppliedOneDriveRecord { Changed = true, Before = before, Status = "PendingVerification" });
        const string uninstallArg = "/uninstall";
        int exitCode = runSetupOverride is not null
            ? runSetupOverride(before.SetupExePath, uninstallArg)
            : RunTrustedSetupUninstall(before.SetupExePath, timeoutMs: 120_000);

        var sw = Stopwatch.StartNew();
        bool stillKeyPresent;
        string? stillKeyPath;
        bool stillExeExists;
        bool stillSetupRunning;

        var setupLogsDirPath = OneDriveResidueEngine.GetSetupLogsDirPath(localAppDataOverride, oneDriveExePathOverride);

        while (true)
        {
            stillSetupRunning = checkSetupRunning();
            (stillKeyPresent, stillKeyPath, _) = FindCurrentUserUninstallEntry(hkcuRootOverride, uninstallSubKeyOverride);
            stillExeExists = OneDriveResidueEngine.PathExistsFailClosed(before.OneDriveExePath, returnFalseOnAncestorReparsePoint: true);

            bool uninstallDone = !stillKeyPresent && !stillExeExists && !stillSetupRunning;
            if (uninstallDone)
            {
                var postProbe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(before.ResidueDirPath);
                var postLogsProbe = OneDriveResidueEngine.ProbeSetupLogsDirectoryNoFollow(setupLogsDirPath);
                bool anyCleanupDir = postProbe.Exists || postLogsProbe.Exists;
                bool anyUnsafe = postProbe.UnsafeError is not null || postLogsProbe.UnsafeError is not null;
                if (!anyCleanupDir || anyUnsafe || !checkClientRunning())
                    break;
            }

            if (sw.ElapsedMilliseconds >= verifyTimeoutMs)
                break;

            Thread.Sleep(sleepMs);
        }

        if (stillKeyPresent || stillExeExists || stillSetupRunning)
        {
            var remaining = new List<string>();
            if (stillKeyPresent) remaining.Add($"HKCU uninstall key ({stillKeyPath})");
            if (stillExeExists) remaining.Add($"OneDrive.exe ({before.OneDriveExePath})");
            if (stillSetupRunning) remaining.Add("running current-session OneDriveSetup.exe");
            throw new InvalidOperationException(
                $"Microsoft OneDrive uninstall verification failed (OneDriveSetup.exe exit code {exitCode}): still detected {string.Join(" and ", remaining)}.");
        }

        // Uninstall is verified for current user; now safely clean verified residual 25.087.0506.0001 binaries and setup logs if present.
        var residueProbe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(before.ResidueDirPath);
        var logsProbe = OneDriveResidueEngine.ProbeSetupLogsDirectoryNoFollow(setupLogsDirPath);
        if (!residueProbe.Exists && residueProbe.UnsafeError is null
            && !logsProbe.Exists && logsProbe.UnsafeError is null)
        {
            var afterClean = Scan(
                oneDriveExePathOverride,
                systemDirectoryOverride,
                hkcuRootOverride,
                uninstallSubKeyOverride,
                isSetupRunningOverride: checkSetupRunning,
                localAppDataOverride: localAppDataOverride,
                isClientRunningOverride: isClientRunningOverride,
                isMachineInstalledOverride: isMachineInstalledOverride,
                residueManifestOverride: residueManifestOverride);

            return new AppliedOneDriveRecord
            {
                Changed = true,
                Status = "Applied",
                Uninstalled = true,
                ResidueCleaned = false,
                SetupExePath = before.SetupExePath,
                SetupExitCode = exitCode,
                ResidueDirPath = before.ResidueDirPath,
                Before = before,
                After = afterClean,
                WinGetId = DefaultWinGetId,
                ReinstallCommand = DefaultReinstallCommand
            };
        }

        return ExecuteVerifiedResidualCleanup(
            before,
            didUninstall: true,
            setupExitCode: exitCode,
            oneDriveExePathOverride,
            systemDirectoryOverride,
            hkcuRootOverride,
            uninstallSubKeyOverride,
            checkSetupRunning,
            checkClientRunning,
            checkMachineInstalled,
            localAppDataOverride,
            isClientRunningOverride,
            isMachineInstalledOverride,
            residueManifestOverride);
    }

    public static RollbackItemResult Rollback(
        AppliedItemRecord rec,
        string? oneDriveExePathOverride = null,
        string? systemDirectoryOverride = null,
        RegistryKey? hkcuRootOverride = null,
        string? uninstallSubKeyOverride = null,
        Func<bool>? isSetupRunningOverride = null,
        string? localAppDataOverride = null,
        Func<bool>? isClientRunningOverride = null,
        Func<bool>? isMachineInstalledOverride = null,
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride = null)
    {
        if (!rec.Changed)
        {
            var note = rec.Status switch
            {
                "SkippedIneligible" => rec.Reason ?? "Microsoft OneDrive uninstall/cleanup was skipped because prerequisites were not met.",
                "Failed" => rec.Reason ?? "Microsoft OneDrive uninstall/cleanup failed during Apply; nothing to roll back.",
                _ => "Microsoft OneDrive was already absent and clean for the current user before Apply."
            };
            return new RollbackItemResult
            {
                Id = rec.Id,
                Title = rec.Title,
                Category = rec.Category,
                Kind = "onedrive-uninstall",
                Status = "SkippedUnchanged",
                Note = note
            };
        }

        var live = Scan(
            oneDriveExePathOverride,
            systemDirectoryOverride,
            hkcuRootOverride,
            uninstallSubKeyOverride,
            isSetupRunningOverride,
            localAppDataOverride,
            isClientRunningOverride,
            isMachineInstalledOverride,
            residueManifestOverride);

        var od = rec.OneDriveRecord;
        bool wasUninstalled = od is null
            || od.Uninstalled
            || od.SetupExitCode.HasValue
            || (od.Before?.Installed ?? false);
        bool residueCleaned = od?.ResidueCleaned == true || (od?.ResidueRemovedFileCount ?? 0) > 0;
        bool logsOnly = IsSetupLogsDirPath(od?.ResidueDirPath);

        if (!wasUninstalled && od is not null && (residueCleaned || od.Before is { Installed: false }))
        {
            string note;
            if (residueCleaned)
            {
                var cleanupSummary = logsOnly
                    ? $"OneDrive setup log cleanup ({od.ResidueRemovedFileCount} file(s), {od.ResidueRemovedBytes} bytes)"
                    : $"Orphaned OneDrive {OneDriveResidueEngine.ResidueVersion} binary cache / setup log cleanup ({od.ResidueRemovedFileCount} file(s), {od.ResidueRemovedBytes} bytes)";
                note = $"{cleanupSummary} is irreversible; Microsoft OneDrive was already uninstalled before Apply, so OneDrive reinstall is not required (local user data was never touched).";
            }
            else
            {
                var cleanupTarget = logsOnly
                    ? "OneDrive setup log cleanup"
                    : $"Orphaned OneDrive {OneDriveResidueEngine.ResidueVersion} binary cache / setup log cleanup";
                note = $"{cleanupTarget} was interrupted before completion, so cleanup progress is unknown and any completed deletions are irreversible; Microsoft OneDrive was already uninstalled before Apply, so OneDrive reinstall is not required (local user data was never touched).";
            }

            return new RollbackItemResult
            {
                Id = rec.Id,
                Title = rec.Title,
                Category = rec.Category,
                Kind = "onedrive-uninstall",
                PackageName = DefaultDisplayName,
                Status = "NotReversible",
                RollbackMethod = IrreversibleCacheRollbackMethod,
                CurrentUserRemoved = false,
                CurrentUserInstalledNow = live.Installed,
                WinGetId = null,
                ReinstallCommand = null,
                Note = note
            };
        }

        const string wingetId = DefaultWinGetId;
        const string reinstallCmd = DefaultReinstallCommand;

        bool verified = live.OneDriveExeExists && !live.SetupRunning;
        bool incomplete = !verified && (live.SetupRunning || live.Installed);
        var noteText = incomplete
            ? "OneDrive installation is incomplete or still in progress. Check again after setup finishes."
            : verified
            ? "Microsoft OneDrive is installed again for the current user."
            : residueCleaned
                ? logsOnly
                    ? $"Uninstalled current-user Microsoft OneDrive requires explicit reinstall via WinGet (also cleaned {od!.ResidueRemovedFileCount} OneDrive setup log file(s), {od.ResidueRemovedBytes} bytes; local user data was never deleted)."
                    : $"Uninstalled current-user Microsoft OneDrive requires explicit reinstall via WinGet (also cleaned {od!.ResidueRemovedFileCount} orphaned {OneDriveResidueEngine.ResidueVersion} cache / setup log file(s), {od.ResidueRemovedBytes} bytes; local user data was never deleted)."
                : "Uninstalled current-user Microsoft OneDrive requires explicit reinstall via WinGet (local user data was never deleted).";

        return new RollbackItemResult
        {
            Id = rec.Id,
            Title = rec.Title,
            Category = rec.Category,
            Kind = "onedrive-uninstall",
            PackageName = DefaultDisplayName,
            Status = incomplete ? "PendingVerification" : verified ? "Reinstalled" : "ReinstallRequired",
            RollbackMethod = "ReinstallRequired",
            CurrentUserRemoved = true,
            CurrentUserInstalledNow = verified,
            WinGetId = incomplete ? null : wingetId,
            ReinstallCommand = incomplete ? null : reinstallCmd,
            Note = noteText
        };
    }

    public static (int ExitCode, string Output) ReinstallViaWinGet(string wingetId = DefaultWinGetId)
    {
        var id = string.IsNullOrWhiteSpace(wingetId) ? DefaultWinGetId : wingetId.Trim();
        var psi = new ProcessStartInfo
        {
            FileName = "winget.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("install");
        psi.ArgumentList.Add("--id");
        psi.ArgumentList.Add(id);
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add("--accept-package-agreements");
        psi.ArgumentList.Add("--accept-source-agreements");

        return AppxEngine.RunCombinedOutputProcess(psi, 240_000, "WinGet OneDrive reinstall");
    }

    private static AppliedOneDriveRecord ExecuteVerifiedResidualCleanup(
        OneDriveState before,
        bool didUninstall,
        int? setupExitCode,
        string? oneDriveExePathOverride,
        string? systemDirectoryOverride,
        RegistryKey? hkcuRootOverride,
        string? uninstallSubKeyOverride,
        Func<bool> checkSetupRunning,
        Func<bool> checkClientRunning,
        Func<bool> checkMachineInstalled,
        string? localAppDataOverride,
        Func<bool>? isClientRunningOverride,
        Func<bool>? isMachineInstalledOverride,
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride,
        OneDriveScanBreakdown? approvedCleanup = null)
    {
        OneDriveState Rescan() => Scan(
            oneDriveExePathOverride,
            systemDirectoryOverride,
            hkcuRootOverride,
            uninstallSubKeyOverride,
            isSetupRunningOverride: checkSetupRunning,
            localAppDataOverride: localAppDataOverride,
            isClientRunningOverride: isClientRunningOverride,
            isMachineInstalledOverride: isMachineInstalledOverride,
            residueManifestOverride: residueManifestOverride);

        var setupLogsDirPath = OneDriveResidueEngine.GetSetupLogsDirPath(localAppDataOverride, oneDriveExePathOverride);
        bool logsOnlyBefore = before.ScanBreakdown is { VersionDirExists: false, VersionError: null, SetupLogsDirExists: true };

        // Enforce strict preconditions right before any file deletion.
        var (stillKey, _, _) = FindCurrentUserUninstallEntry(hkcuRootOverride, uninstallSubKeyOverride);
        bool stillExe = OneDriveResidueEngine.PathExistsFailClosed(before.OneDriveExePath, returnFalseOnAncestorReparsePoint: true);
        if (stillKey || stillExe)
        {
            var msg = logsOnlyBefore
                ? "Current-user Microsoft OneDrive installation detected concurrently; refusing OneDrive setup log cleanup."
                : "Current-user Microsoft OneDrive installation detected concurrently; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg, logsOnlyBefore, logsOnlyBefore ? setupLogsDirPath : null);
        }

        if (checkSetupRunning())
        {
            var msg = logsOnlyBefore
                ? "Current-session OneDriveSetup.exe is running; refusing OneDrive setup log cleanup."
                : "Current-session OneDriveSetup.exe is running; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg, logsOnlyBefore, logsOnlyBefore ? setupLogsDirPath : null);
        }

        if (checkMachineInstalled())
        {
            var skipMsg = logsOnlyBefore
                ? "Per-machine Microsoft OneDrive installation detected; skipped current-user OneDrive setup log cleanup."
                : "Per-machine Microsoft OneDrive installation detected; skipped current-user residual cleanup.";
            return new AppliedOneDriveRecord
            {
                Changed = didUninstall,
                Status = didUninstall ? "Applied" : "SkippedIneligible",
                Reason = didUninstall ? null : skipMsg,
                Uninstalled = didUninstall,
                ResidueCleaned = false,
                SetupExePath = before.SetupExePath,
                SetupExitCode = setupExitCode,
                ResidueDirPath = logsOnlyBefore ? setupLogsDirPath : before.ResidueDirPath,
                ResidueSkippedReason = skipMsg,
                Before = before,
                After = Rescan(),
                WinGetId = DefaultWinGetId,
                ReinstallCommand = DefaultReinstallCommand
            };
        }

        if (checkClientRunning())
        {
            var msg = logsOnlyBefore
                ? "Microsoft OneDrive client process is running; refusing OneDrive setup log cleanup."
                : "Microsoft OneDrive client process is running; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg, logsOnlyBefore, logsOnlyBefore ? setupLogsDirPath : null);
        }

        var clean = OneDriveResidueEngine.Clean(before.ResidueDirPath, residueManifestOverride, approvedCleanup?.EligiblePaths);
        var logsClean = OneDriveResidueEngine.CleanSetupLogs(setupLogsDirPath, approvedCleanup?.EligibleLogs);
        var after = Rescan();

        var combinedErrors = new List<string>(clean.Errors.Count + logsClean.Errors.Count);
        combinedErrors.AddRange(clean.Errors);
        combinedErrors.AddRange(logsClean.Errors);

        int removedFileCount = clean.RemovedFileCount + logsClean.RemovedFileCount;
        long removedBytes = clean.RemovedBytes + logsClean.RemovedBytes;
        int preservedCount = clean.PreservedMismatchCount + logsClean.PreservedCount;
        int failedCount = clean.FailedCount + logsClean.FailedCount;

        bool versionHadActivity = clean.RemovedFileCount > 0 || clean.FailedCount > 0 || clean.Errors.Count > 0;
        bool logsHadActivity = logsClean.RemovedFileCount > 0 || logsClean.FailedCount > 0 || logsClean.Errors.Count > 0;
        bool logsOnly = !versionHadActivity && logsHadActivity;

        bool hasErrors = failedCount > 0 || combinedErrors.Count > 0;
        bool residueCleaned = removedFileCount > 0;
        bool changed = didUninstall || residueCleaned;

        string status = hasErrors
            ? "Failed"
            : changed
                ? "Applied"
                : "AlreadyCompliant";

        string? reason = null;
        if (hasErrors)
        {
            var cleanupNoun = logsOnly ? "setup log cleanup" : "residual cleanup";
            var errSummary = combinedErrors.Count > 0
                ? string.Join("; ", combinedErrors)
                : $"{failedCount} {cleanupNoun} failure(s)";
            reason = didUninstall
                ? $"OneDrive was uninstalled, but {cleanupNoun} failed: {errSummary}"
                : logsOnly
                    ? $"OneDrive setup log cleanup failed: {errSummary}"
                    : $"Residual OneDrive cleanup failed: {errSummary}";
        }

        return new AppliedOneDriveRecord
        {
            Changed = changed,
            Status = status,
            Reason = reason,
            Uninstalled = didUninstall,
            ResidueCleaned = residueCleaned,
            SetupExePath = before.SetupExePath,
            SetupExitCode = setupExitCode,
            ResidueDirPath = logsOnly ? setupLogsDirPath : before.ResidueDirPath,
            ResidueRemovedFileCount = removedFileCount,
            ResidueRemovedBytes = removedBytes,
            ResiduePreservedFileCount = preservedCount,
            ResidueFailedCount = failedCount,
            ResidueErrors = combinedErrors.Count > 0 ? combinedErrors : null,
            Before = before,
            After = after,
            WinGetId = DefaultWinGetId,
            ReinstallCommand = DefaultReinstallCommand
        };
    }

    private static AppliedOneDriveRecord BuildResidualFailureRecord(
        OneDriveState before,
        OneDriveState after,
        bool didUninstall,
        int? setupExitCode,
        string errorMessage,
        bool logsOnly = false,
        string? residueDirPathOverride = null)
    {
        var fullReason = didUninstall
            ? logsOnly
                ? $"OneDrive was uninstalled, but setup log cleanup failed: {errorMessage}"
                : $"OneDrive was uninstalled, but residual cleanup failed: {errorMessage}"
            : logsOnly
                ? $"OneDrive setup log cleanup failed: {errorMessage}"
                : $"Residual OneDrive cleanup failed: {errorMessage}";

        return new AppliedOneDriveRecord
        {
            Changed = didUninstall,
            Status = "Failed",
            Reason = fullReason,
            Uninstalled = didUninstall,
            ResidueCleaned = false,
            SetupExePath = before.SetupExePath,
            SetupExitCode = setupExitCode,
            ResidueDirPath = residueDirPathOverride ?? before.ResidueDirPath,
            ResidueFailedCount = 1,
            ResidueErrors = [errorMessage],
            Before = before,
            After = after,
            WinGetId = DefaultWinGetId,
            ReinstallCommand = DefaultReinstallCommand
        };
    }

    private static (bool Found, string? KeyPath, string? DisplayVersion) FindUninstallEntry(
        RegistryKey root,
        string hiveLabel,
        string subKeyPath,
        bool failClosedOnError)
    {
        RegistryKey? uninstallKey;
        try
        {
            uninstallKey = root.OpenSubKey(subKeyPath, writable: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return failClosedOnError ? (true, $@"{hiveLabel}:\{subKeyPath}", null) : (false, null, null);
        }

        using (uninstallKey)
        {
            if (uninstallKey is null)
                return (false, null, null);

            foreach (var childName in uninstallKey.GetSubKeyNames())
            {
                bool nameSuggestsOneDrive =
                    string.Equals(childName, DefaultDisplayName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(childName, LegacyUninstallKeyName, StringComparison.OrdinalIgnoreCase);

                try
                {
                    using var child = uninstallKey.OpenSubKey(childName, writable: false);
                    if (child is null) continue;

                    var displayName = (child.GetValue("DisplayName", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim();
                    bool isMatch =
                        string.Equals(displayName, DefaultDisplayName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(childName, DefaultDisplayName, StringComparison.OrdinalIgnoreCase)
                        || (string.Equals(childName, LegacyUninstallKeyName, StringComparison.OrdinalIgnoreCase)
                            && (string.IsNullOrEmpty(displayName)
                                || displayName.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)));

                    if (isMatch)
                    {
                        var version = (child.GetValue("DisplayVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim();
                        return (true, $@"{hiveLabel}:\{subKeyPath}\{childName}", string.IsNullOrWhiteSpace(version) ? null : version);
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
                {
                    if (failClosedOnError && nameSuggestsOneDrive)
                        return (true, $@"{hiveLabel}:\{subKeyPath}\{childName}", null);
                }
            }
        }

        return (false, null, null);
    }

    private static int RunTrustedSetupUninstall(string setupExePath, int timeoutMs)
    {
        if (!IsTrustedSystem32SetupPath(setupExePath))
            throw new InvalidOperationException($"Refusing to execute untrusted OneDriveSetup path: '{setupExePath}'.");

        var psi = new ProcessStartInfo
        {
            FileName = setupExePath,
            WorkingDirectory = Path.GetDirectoryName(setupExePath) ?? Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("/uninstall");

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start '{setupExePath}'.");

        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"OneDriveSetup.exe /uninstall timed out after {timeoutMs / 1000}s.");
        }

        return proc.ExitCode;
    }

    private static bool IsOneDriveSetupRunningInCurrentSession()
        => AreAnyProcessesRunningInCurrentSession(["OneDriveSetup"]);

    private static bool IsOneDriveClientRunningInCurrentSession()
        => AreAnyProcessesRunningInCurrentSession(OneDriveClientProcessNames);

    private static bool AreAnyProcessesRunningInCurrentSession(string[] processNames)
    {
        using var current = Process.GetCurrentProcess();
        int currentSession = current.SessionId;

        foreach (var procName in processNames)
        {
            var procs = Process.GetProcessesByName(procName);
            try
            {
                foreach (var p in procs)
                {
                    try
                    {
                        if (p.SessionId != currentSession)
                            continue;
                        if (!p.HasExited)
                            return true;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                    {
                        // Process exited between enumeration and inspection.
                    }
                    catch
                    {
                        // Unable to inspect matching process (e.g., elevated/protected in our session): fail closed.
                        return true;
                    }
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }

        return false;
    }

    private static string? JoinNonEmpty(string separator, string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first))
            return string.IsNullOrWhiteSpace(second) ? null : second;
        if (string.IsNullOrWhiteSpace(second))
            return first;
        return first + separator + second;
    }
}
