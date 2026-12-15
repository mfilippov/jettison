using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Jettison.Core;

internal static class PcaService
{
    public const string TargetItemId = "system.disable-health-and-insights-services";
    public const string ServiceName = "PcaSvc";
    public const string TargetHive = "HKLM";
    public const string TargetSubKey = @"SYSTEM\CurrentControlSet\Services\PcaSvc";
    public const string TargetValueName = "Start";

    private const long AutoStartValue = 2;
    private const long DemandStartValue = 3;
    private const long DisabledStartValue = 4;

    private const int DefaultServiceTimeoutMs = 15_000;
    private const int DefaultPollIntervalMs = 200;

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;

    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    internal const uint SERVICE_STOPPED = 0x00000001;
    internal const uint SERVICE_START_PENDING = 0x00000002;
    internal const uint SERVICE_STOP_PENDING = 0x00000003;
    internal const uint SERVICE_RUNNING = 0x00000004;
    internal const uint SERVICE_CONTINUE_PENDING = 0x00000005;
    internal const uint SERVICE_PAUSE_PENDING = 0x00000006;
    internal const uint SERVICE_PAUSED = 0x00000007;

    private const uint SERVICE_ACCEPT_STOP = 0x00000001;

    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;

    public static bool IsTarget(string itemId, string hive, string subKey, string valueName,
        string appliedKind, string? appliedValue, string originalKind, string? originalValue)
        => IsTargetPath(itemId, hive, subKey, valueName)
           && IsDWordValue(appliedKind, appliedValue, DisabledStartValue)
           && (IsDWordValue(originalKind, originalValue, AutoStartValue)
               || IsDWordValue(originalKind, originalValue, DemandStartValue));

    // Update the live SCM database as well as Start. Leave delayed start and other settings alone.
    public static void Configure(string start)
    {
        const uint SERVICE_CHANGE_CONFIG = 2;
        uint mode = start switch { "2" => 2, "3" => 3, "4" => 4, _ => throw new ArgumentOutOfRangeException(nameof(start)) };
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_CHANGE_CONFIG);
            if (service == IntPtr.Zero || !ChangeServiceConfigW(service, uint.MaxValue, mode, uint.MaxValue,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception();
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(IntPtr service, uint type, uint start, uint errorControl,
        IntPtr binaryPath, IntPtr group, IntPtr tag, IntPtr dependencies, IntPtr account, IntPtr password, IntPtr displayName);

    internal static bool IsRunning()
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            return WaitForStableRunningState(
                () =>
                {
                    if (!QueryServiceStatus(service, out var status))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return status.dwCurrentState;
                },
                DefaultServiceTimeoutMs,
                DefaultPollIntervalMs);
        }
        finally
        {
            if (service != IntPtr.Zero)
                CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    internal static bool WaitForStableRunningState(
        Func<uint> queryState,
        int timeoutMs = DefaultServiceTimeoutMs,
        int pollIntervalMs = DefaultPollIntervalMs,
        Action<int>? sleep = null,
        Func<long>? getElapsedMs = null)
    {
        ArgumentNullException.ThrowIfNull(queryState);

        int boundedTimeout = Math.Clamp(timeoutMs, 100, 30_000);
        int sleepMs = Math.Clamp(pollIntervalMs, 50, 1_000);
        Stopwatch? sw = getElapsedMs is null ? Stopwatch.StartNew() : null;

        uint state = queryState();
        while (IsPendingState(state))
        {
            long elapsedMs = getElapsedMs is not null ? getElapsedMs() : sw!.ElapsedMilliseconds;
            if (elapsedMs >= boundedTimeout)
                throw new InvalidOperationException($"Timed out waiting for {ServiceName} to reach a stable state (last state: {state}).");

            if (sleep is not null)
                sleep(sleepMs);
            else
                Thread.Sleep(sleepMs);

            state = queryState();
        }

        return state switch
        {
            SERVICE_RUNNING => true,
            SERVICE_STOPPED or SERVICE_PAUSED => false,
            _ => throw new InvalidOperationException($"Unexpected {ServiceName} service state: {state}.")
        };
    }

    internal static bool RestoreRunning(bool dryRun, Func<bool>? isRunning = null, Func<bool>? start = null)
    {
        bool running = isRunning is not null ? isRunning() : IsRunning();
        if (running)
            return false;

        if (dryRun)
            return true;

        bool started = start is not null ? start() : TryStartIfStopped();
        if (!started)
            throw new InvalidOperationException("PcaSvc running state could not be confirmed after restart.");

        return true;
    }

    private static bool IsPendingState(uint state)
        => state is SERVICE_START_PENDING
            or SERVICE_STOP_PENDING
            or SERVICE_CONTINUE_PENDING
            or SERVICE_PAUSE_PENDING;

    public static bool TryStopIfRunning(int timeoutMs = DefaultServiceTimeoutMs, int pollIntervalMs = DefaultPollIntervalMs)
    {
        IntPtr scm = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        try
        {
            scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
                return false;

            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS | SERVICE_STOP);
            if (service == IntPtr.Zero)
                return false;

            if (!QueryServiceStatus(service, out var status))
                return false;

            if (status.dwCurrentState != SERVICE_RUNNING)
                return false;

            if ((status.dwControlsAccepted & SERVICE_ACCEPT_STOP) == 0)
                return false;

            if (!ControlService(service, SERVICE_CONTROL_STOP, out status))
                return false;

            if (status.dwCurrentState == SERVICE_STOPPED)
                return true;

            int boundedTimeout = Math.Clamp(timeoutMs, 100, 30_000);
            int sleepMs = Math.Clamp(pollIntervalMs, 50, 1_000);
            var sw = Stopwatch.StartNew();
            while ((status.dwCurrentState == SERVICE_STOP_PENDING || status.dwCurrentState == SERVICE_RUNNING)
                   && sw.ElapsedMilliseconds < boundedTimeout)
            {
                Thread.Sleep(sleepMs);
                if (!QueryServiceStatus(service, out status))
                    return false;
                if (status.dwCurrentState == SERVICE_STOPPED)
                    return true;
            }

            return status.dwCurrentState == SERVICE_STOPPED;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (service != IntPtr.Zero)
                CloseServiceHandle(service);
            if (scm != IntPtr.Zero)
                CloseServiceHandle(scm);
        }
    }

    public static bool TryStartIfStopped(int timeoutMs = DefaultServiceTimeoutMs, int pollIntervalMs = DefaultPollIntervalMs)
    {
        IntPtr scm = IntPtr.Zero;
        IntPtr service = IntPtr.Zero;
        try
        {
            scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
                return false;

            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS | SERVICE_START);
            if (service == IntPtr.Zero)
                return false;

            if (!QueryServiceStatus(service, out var status))
                return false;

            if (status.dwCurrentState == SERVICE_RUNNING)
                return true;

            if (status.dwCurrentState == SERVICE_STOPPED)
            {
                if (!StartServiceW(service, 0, IntPtr.Zero))
                    return Marshal.GetLastWin32Error() == ERROR_SERVICE_ALREADY_RUNNING;

                if (!QueryServiceStatus(service, out status))
                    return false;
                if (status.dwCurrentState == SERVICE_RUNNING)
                    return true;
            }
            else if (status.dwCurrentState != SERVICE_START_PENDING)
            {
                return false;
            }

            int boundedTimeout = Math.Clamp(timeoutMs, 100, 30_000);
            int sleepMs = Math.Clamp(pollIntervalMs, 50, 1_000);
            var sw = Stopwatch.StartNew();
            while (status.dwCurrentState == SERVICE_START_PENDING && sw.ElapsedMilliseconds < boundedTimeout)
            {
                Thread.Sleep(sleepMs);
                if (!QueryServiceStatus(service, out status))
                    return false;
                if (status.dwCurrentState == SERVICE_RUNNING)
                    return true;
            }

            return status.dwCurrentState == SERVICE_RUNNING;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (service != IntPtr.Zero)
                CloseServiceHandle(service);
            if (scm != IntPtr.Zero)
                CloseServiceHandle(scm);
        }
    }

    private static bool IsTargetPath(string? itemId, string? hive, string? subKey, string? valueName)
        => string.Equals(itemId, TargetItemId, StringComparison.OrdinalIgnoreCase)
           && string.Equals(hive, TargetHive, StringComparison.OrdinalIgnoreCase)
           && string.Equals(subKey?.Trim('\\'), TargetSubKey, StringComparison.OrdinalIgnoreCase)
           && string.Equals(valueName, TargetValueName, StringComparison.OrdinalIgnoreCase);

    private static bool IsDWordValue(string? valueKind, string? serializedValue, long expected)
        => string.Equals(valueKind, "DWord", StringComparison.OrdinalIgnoreCase)
           && long.TryParse(serializedValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
           && value == expected;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}
