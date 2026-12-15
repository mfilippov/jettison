using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Jettison.Core;

internal static class SessionShell
{
    private const string ExplorerProcessName = "explorer";
    private const int StopWaitMilliseconds = 3000;
    private const int RestartWaitMilliseconds = 1500;

    internal readonly record struct ProcessScope(int ProcessId, int? SessionId, string? OwnerSid);

    internal static void RestartExplorer()
    {
        if (!TryGetCurrentScope(out int currentSessionId, out string? currentUserSid) || currentUserSid is null)
            return;

        RestartExplorerCore(
            currentSessionId,
            currentUserSid,
            () => EnumerateExplorerProcesses(currentSessionId),
            pid => TryStop(pid, ExplorerProcessName, currentSessionId, currentUserSid),
            static () => Thread.Sleep(RestartWaitMilliseconds),
            StartExplorerProcess);
    }

    internal static bool IsMatchingProcess(ProcessScope candidate, int currentSessionId, string? currentUserSid)
    {
        if (currentSessionId < 0 || candidate.ProcessId <= 0 || string.IsNullOrWhiteSpace(currentUserSid))
            return false;

        if (!candidate.SessionId.HasValue || candidate.SessionId.Value != currentSessionId)
            return false;

        if (string.IsNullOrWhiteSpace(candidate.OwnerSid))
            return false;

        return string.Equals(candidate.OwnerSid.Trim(), currentUserSid.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ShouldStartExplorer(
        IEnumerable<ProcessScope> remainingCandidates,
        int currentSessionId,
        string? currentUserSid)
    {
        if (currentSessionId < 0 || string.IsNullOrWhiteSpace(currentUserSid))
            return false;

        foreach (var candidate in remainingCandidates)
        {
            if (IsMatchingProcess(candidate, currentSessionId, currentUserSid))
                return false;
        }

        return true;
    }

    internal static void RestartExplorerCore(
        int currentSessionId,
        string? currentUserSid,
        Func<IReadOnlyList<ProcessScope>?> enumerateExplorers,
        Action<int> stopProcess,
        Action waitAfterStop,
        Action startExplorer)
    {
        if (currentSessionId < 0 || string.IsNullOrWhiteSpace(currentUserSid))
            return;

        var initial = enumerateExplorers();
        if (initial is null)
            return;

        bool stoppedAny = false;
        foreach (var candidate in initial)
        {
            if (!IsMatchingProcess(candidate, currentSessionId, currentUserSid))
                continue;

            stoppedAny = true;
            try
            {
                stopProcess(candidate.ProcessId);
            }
            catch
            {
                // Ignore per-process stop failures so remaining matching processes and restart checks proceed safely.
            }
        }

        if (stoppedAny)
            waitAfterStop();

        var remaining = enumerateExplorers();
        if (remaining is not null && ShouldStartExplorer(remaining, currentSessionId, currentUserSid))
            startExplorer();
    }

    private static bool TryGetCurrentScope(out int sessionId, out string? userSid)
    {
        sessionId = -1;
        userSid = null;
        try
        {
            using var current = Process.GetCurrentProcess();
            sessionId = current.SessionId;
            using var identity = WindowsIdentity.GetCurrent();
            userSid = identity.User?.Value;
            return sessionId > 0 && !string.IsNullOrWhiteSpace(userSid);
        }
        catch
        {
            sessionId = -1;
            userSid = null;
            return false;
        }
    }

    private static IReadOnlyList<ProcessScope>? EnumerateExplorerProcesses(int targetSessionId)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(ExplorerProcessName);
        }
        catch
        {
            return null;
        }

        var results = new List<ProcessScope>(processes.Length);
        foreach (var process in processes)
        {
            using (process)
            {
                results.Add(ReadProcessScope(process, targetSessionId));
            }
        }

        return results;
    }

    private static ProcessScope ReadProcessScope(Process process, int targetSessionId)
    {
        int processId;
        int? sessionId;
        try
        {
            processId = process.Id;
            sessionId = process.SessionId;
        }
        catch
        {
            return new ProcessScope(-1, null, null);
        }

        if (sessionId != targetSessionId)
            return new ProcessScope(processId, sessionId, null);

        string? ownerSid = OwnerSid(process);
        return new ProcessScope(processId, sessionId, ownerSid);
    }

    private static void StartExplorerProcess()
    {
        try
        {
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorerPath = string.IsNullOrWhiteSpace(windowsDir)
                ? "explorer.exe"
                : Path.Combine(windowsDir, "explorer.exe");
            using var started = Process.Start(new ProcessStartInfo(explorerPath) { UseShellExecute = true });
        }
        catch
        {
            // Best-effort shell restart; do not propagate launch failures.
        }
    }

    // Check the token and terminate through the same Process handle. A PID
    // alone can be recycled between enumeration and the final check.
    internal static bool TryStop(int pid, string expectedName, int sessionId, string ownerSid)
    {
        if (pid <= 0 || pid == Environment.ProcessId || sessionId <= 0 || string.IsNullOrEmpty(ownerSid))
            return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!string.Equals(OwnerSid(process), ownerSid, StringComparison.OrdinalIgnoreCase) ||
                process.SessionId != sessionId ||
                !string.Equals(process.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
                return false;
            process.Kill();
            return process.WaitForExit(StopWaitMilliseconds);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static string? OwnerSid(Process process)
    {
        try
        {
            const int TokenQuery = 0x0008;
            if (!OpenProcessToken(process.SafeHandle, TokenQuery, out var token))
                return null;
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                return identity.User?.Value;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        int access, out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);
}
