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
        var probe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(residueDirPath);

        bool clientRunning = false;
        bool machineInstalled = false;
        bool residueDirExists = probe.Exists;
        int residueEligibleFileCount = 0;
        long residueEligibleBytes = 0;
        int residuePreservedMismatchCount = 0;
        string? residueBlockedReason = null;
        string? residueError = null;
        bool compliant;

        if (installed || setupRunning)
        {
            clientRunning = isClientRunningOverride is not null && isClientRunningOverride();
            machineInstalled = isMachineInstalledOverride is not null && isMachineInstalledOverride();
            compliant = false;
        }
        else if (probe.UnsafeError is not null)
        {
            residueDirExists = true;
            residueError = probe.UnsafeError;
            compliant = false;
        }
        else if (!probe.Exists)
        {
            clientRunning = isClientRunningOverride is not null && isClientRunningOverride();
            machineInstalled = isMachineInstalledOverride is not null && isMachineInstalledOverride();
            compliant = true;
        }
        else
        {
            clientRunning = (isClientRunningOverride ?? IsOneDriveClientRunningInCurrentSession)();
            machineInstalled = (isMachineInstalledOverride ?? IsMachineOneDriveInstalled)();

            if (machineInstalled)
            {
                residueBlockedReason = "Per-machine Microsoft OneDrive installation detected; refusing current-user residual cleanup.";
                compliant = false;
            }
            else if (clientRunning)
            {
                residueBlockedReason = "Microsoft OneDrive client process is running; refusing residual cleanup until it exits.";
                compliant = false;
            }
            else
            {
                var resScan = OneDriveResidueEngine.Scan(residueDirPath, residueManifestOverride);
                residueDirExists = resScan.VersionDirExists;
                residueEligibleFileCount = resScan.EligibleFileCount;
                residueEligibleBytes = resScan.EligibleBytes;
                residuePreservedMismatchCount = resScan.PreservedMismatchCount;
                if (resScan.Errors.Count > 0)
                    residueError = string.Join("; ", resScan.Errors);
                compliant = residueEligibleFileCount == 0 && residueError is null;
            }
        }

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
            ResidueDirExists = residueDirExists,
            ResidueEligibleFileCount = residueEligibleFileCount,
            ResidueEligibleBytes = residueEligibleBytes,
            ResiduePreservedMismatchCount = residuePreservedMismatchCount,
            ResidueBlockedReason = residueBlockedReason,
            ResidueError = residueError,
            Compliant = compliant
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
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride = null)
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
                return new AppliedOneDriveRecord
                {
                    Changed = false,
                    Status = "SkippedIneligible",
                    Reason = before.ResidueBlockedReason,
                    Uninstalled = false,
                    ResidueCleaned = false,
                    SetupExePath = before.SetupExePath,
                    ResidueDirPath = before.ResidueDirPath,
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
                residueManifestOverride);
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

        const string uninstallArg = "/uninstall";
        int exitCode = runSetupOverride is not null
            ? runSetupOverride(before.SetupExePath, uninstallArg)
            : RunTrustedSetupUninstall(before.SetupExePath, timeoutMs: 120_000);

        var sw = Stopwatch.StartNew();
        bool stillKeyPresent;
        string? stillKeyPath;
        bool stillExeExists;
        bool stillSetupRunning;

        while (true)
        {
            stillSetupRunning = checkSetupRunning();
            (stillKeyPresent, stillKeyPath, _) = FindCurrentUserUninstallEntry(hkcuRootOverride, uninstallSubKeyOverride);
            stillExeExists = OneDriveResidueEngine.PathExistsFailClosed(before.OneDriveExePath, returnFalseOnAncestorReparsePoint: true);

            bool uninstallDone = !stillKeyPresent && !stillExeExists && !stillSetupRunning;
            if (uninstallDone)
            {
                var postProbe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(before.ResidueDirPath);
                if (!postProbe.Exists || postProbe.UnsafeError is not null || !checkClientRunning())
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

        // Uninstall is verified for current user; now safely clean verified residual 25.087.0506.0001 binaries if present.
        var residueProbe = OneDriveResidueEngine.ProbeVersionDirectoryNoFollow(before.ResidueDirPath);
        if (!residueProbe.Exists && residueProbe.UnsafeError is null)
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

        if (!wasUninstalled && residueCleaned)
        {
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
                Note = $"Orphaned OneDrive {OneDriveResidueEngine.ResidueVersion} binary cache cleanup ({od!.ResidueRemovedFileCount} file(s), {od.ResidueRemovedBytes} bytes) is irreversible; Microsoft OneDrive was already uninstalled before Apply, so OneDrive reinstall is not required (local user data was never touched)."
            };
        }

        var wingetId = !string.IsNullOrWhiteSpace(od?.WinGetId)
            ? od!.WinGetId
            : !string.IsNullOrWhiteSpace(rec.WinGetId)
                ? rec.WinGetId
                : DefaultWinGetId;
        var reinstallCmd = !string.IsNullOrWhiteSpace(od?.ReinstallCommand)
            ? od!.ReinstallCommand
            : DefaultReinstallCommand;

        var noteText = live.Installed
            ? "Microsoft OneDrive is installed again for the current user."
            : residueCleaned
                ? $"Uninstalled current-user Microsoft OneDrive requires explicit reinstall via WinGet (also cleaned {od!.ResidueRemovedFileCount} orphaned {OneDriveResidueEngine.ResidueVersion} cache file(s), {od.ResidueRemovedBytes} bytes; local user data was never deleted)."
                : "Uninstalled current-user Microsoft OneDrive requires explicit reinstall via WinGet (local user data was never deleted).";

        return new RollbackItemResult
        {
            Id = rec.Id,
            Title = rec.Title,
            Category = rec.Category,
            Kind = "onedrive-uninstall",
            PackageName = DefaultDisplayName,
            Status = live.Installed ? "Reinstalled" : "ReinstallRequired",
            RollbackMethod = "ReinstallRequired",
            CurrentUserRemoved = true,
            CurrentUserInstalledNow = live.Installed,
            WinGetId = wingetId,
            ReinstallCommand = reinstallCmd,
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start winget.exe.");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(240_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("WinGet OneDrive reinstall timed out after 240s.");
        }
        Task.WaitAll(outTask, errTask);
        return (proc.ExitCode, (outTask.Result + "\n" + errTask.Result).Trim());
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
        IReadOnlyList<OneDriveResidueManifestEntry>? residueManifestOverride)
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

        // Enforce strict preconditions right before any file deletion.
        var (stillKey, _, _) = FindCurrentUserUninstallEntry(hkcuRootOverride, uninstallSubKeyOverride);
        bool stillExe = OneDriveResidueEngine.PathExistsFailClosed(before.OneDriveExePath, returnFalseOnAncestorReparsePoint: true);
        if (stillKey || stillExe)
        {
            const string msg = "Current-user Microsoft OneDrive installation detected concurrently; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg);
        }

        if (checkSetupRunning())
        {
            const string msg = "Current-session OneDriveSetup.exe is running; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg);
        }

        if (checkMachineInstalled())
        {
            const string skipMsg = "Per-machine Microsoft OneDrive installation detected; skipped current-user residual cleanup.";
            return new AppliedOneDriveRecord
            {
                Changed = didUninstall,
                Status = didUninstall ? "Applied" : "SkippedIneligible",
                Reason = didUninstall ? null : skipMsg,
                Uninstalled = didUninstall,
                ResidueCleaned = false,
                SetupExePath = before.SetupExePath,
                SetupExitCode = setupExitCode,
                ResidueDirPath = before.ResidueDirPath,
                ResidueSkippedReason = skipMsg,
                Before = before,
                After = Rescan(),
                WinGetId = DefaultWinGetId,
                ReinstallCommand = DefaultReinstallCommand
            };
        }

        if (checkClientRunning())
        {
            const string msg = "Microsoft OneDrive client process is running; refusing residual cleanup.";
            return BuildResidualFailureRecord(before, Rescan(), didUninstall, setupExitCode, msg);
        }

        var clean = OneDriveResidueEngine.Clean(before.ResidueDirPath, residueManifestOverride);
        var after = Rescan();

        bool hasErrors = clean.FailedCount > 0 || clean.Errors.Count > 0;
        bool residueCleaned = clean.RemovedFileCount > 0;
        bool changed = didUninstall || residueCleaned;

        string status = hasErrors
            ? "Failed"
            : changed
                ? "Applied"
                : "AlreadyCompliant";

        string? reason = null;
        if (hasErrors)
        {
            var errSummary = clean.Errors.Count > 0
                ? string.Join("; ", clean.Errors)
                : $"{clean.FailedCount} residual cleanup failure(s)";
            reason = didUninstall
                ? $"OneDrive was uninstalled, but residual cleanup failed: {errSummary}"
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
            ResidueDirPath = before.ResidueDirPath,
            ResidueRemovedFileCount = clean.RemovedFileCount,
            ResidueRemovedBytes = clean.RemovedBytes,
            ResiduePreservedFileCount = clean.PreservedMismatchCount,
            ResidueFailedCount = clean.FailedCount,
            ResidueErrors = clean.Errors.Count > 0 ? clean.Errors : null,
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
        string errorMessage)
    {
        var fullReason = didUninstall
            ? $"OneDrive was uninstalled, but residual cleanup failed: {errorMessage}"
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
            ResidueDirPath = before.ResidueDirPath,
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
}
