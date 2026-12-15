using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core;

internal sealed class ApplyJournal : IDisposable
{
    public const string SnapshotFileName = "snapshot.json";
    internal const string LockFileName = ".apply.lock";
    private const int MaxRunIdLength = 128;

    private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;

    private const uint DELETE = 0x00010000;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_NONE = 0x00000000;
    private const uint OPEN_ALWAYS = 4;

    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_DELETE_ON_CLOSE = 0x04000000;

    private const uint MOVEFILE_REPLACE_EXISTING = 0x00000001;
    private const uint MOVEFILE_WRITE_THROUGH = 0x00000008;

    private const int FileBasicInfo = 0;

    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;
    private const int ERROR_SHARING_VIOLATION = 32;
    private const int ERROR_LOCK_VIOLATION = 33;

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT\u00B9", "LPT\u00B2", "LPT\u00B3"
    };

    private readonly SafeFileHandle _lockHandle;
    private bool _disposed;

    public string RunDir { get; }
    public string SnapshotPath { get; }
    public bool Existing { get; }

    public ApplyJournal(string stateDir, string runId)
    {
        RunDir = RunPath(stateDir, runId);
        SnapshotPath = Path.Combine(RunDir, SnapshotFileName);
        var lockPath = Path.Combine(RunDir, LockFileName);

        Directory.CreateDirectory(RunDir);
        InspectPathTree(RunDir, mustExist: true);

        _lockHandle = AcquireExclusiveLock(lockPath, runId);
        try
        {
            Existing = InspectSnapshotExists(SnapshotPath);
        }
        catch
        {
            _lockHandle.Dispose();
            throw;
        }
    }

    public static string RunPath(string stateDir, string runId)
    {
        var fullStateDir = NormalizeStateDir(stateDir);
        ValidateRunId(runId);

        string fullRunPath;
        try
        {
            fullRunPath = Path.GetFullPath(Path.Combine(fullStateDir, runId));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Invalid run path for run ID '{runId}': {ex.Message}", nameof(runId), ex);
        }

        var parentDir = Path.GetDirectoryName(fullRunPath);
        var leafName = Path.GetFileName(fullRunPath);
        if (parentDir is null
            || !string.Equals(Path.TrimEndingDirectorySeparator(parentDir), fullStateDir, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(leafName, runId, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Run ID '{runId}' must resolve to a single direct child of state directory.", nameof(runId));
        }

        if (InspectPathTree(fullRunPath, mustExist: false))
        {
            _ = InspectSnapshotExists(Path.Combine(fullRunPath, SnapshotFileName));
        }

        return fullRunPath;
    }

    public void Save(ApplyReport report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(report);

        if (Existing)
            throw new InvalidOperationException($"Refusing to overwrite existing snapshot '{SnapshotPath}'.");

        InspectPathTree(RunDir, mustExist: true);
        _ = InspectSnapshotExists(SnapshotPath);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(report, JettisonJsonContext.Default.ApplyReport);
        var tempPath = Path.Combine(RunDir, $".{SnapshotFileName}.{Guid.NewGuid():N}.tmp");
        bool moved = false;

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(jsonBytes, 0, jsonBytes.Length);
                fs.Flush(flushToDisk: true);
            }

            if (!MoveFileExW(
                    ToExtendedPath(tempPath),
                    ToExtendedPath(SnapshotPath),
                    MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException(
                    $"Failed to atomically commit snapshot '{SnapshotPath}' (Win32 error {err}).",
                    new Win32Exception(err));
            }

            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lockHandle.Dispose();
    }

    private static string NormalizeStateDir(string stateDir)
    {
        if (string.IsNullOrWhiteSpace(stateDir))
            throw new ArgumentException("State directory cannot be null or whitespace.", nameof(stateDir));

        foreach (char c in stateDir)
        {
            if (c == '\0' || char.IsControl(c))
                throw new ArgumentException("State directory contains invalid control characters.", nameof(stateDir));
        }

        if (stateDir.StartsWith(@"\\", StringComparison.Ordinal)
            || stateDir.StartsWith("//", StringComparison.Ordinal)
            || stateDir.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            throw new ArgumentException("UNC and device paths are not allowed for state directory.", nameof(stateDir));
        }

        if (stateDir.Length >= 2 && stateDir[1] == ':'
            && (stateDir.Length == 2 || (stateDir[2] != '\\' && stateDir[2] != '/')))
        {
            throw new ArgumentException("Drive-relative paths are not allowed for state directory.", nameof(stateDir));
        }

        string fullStateDir;
        try
        {
            fullStateDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stateDir));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Invalid state directory '{stateDir}': {ex.Message}", nameof(stateDir), ex);
        }

        if (fullStateDir.Length < 3
            || !char.IsAsciiLetter(fullStateDir[0])
            || fullStateDir[1] != ':'
            || fullStateDir[2] != '\\')
        {
            throw new ArgumentException($"State directory '{stateDir}' must resolve to a local drive path.", nameof(stateDir));
        }

        return fullStateDir;
    }

    private static void ValidateRunId(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
            throw new ArgumentException("Run ID cannot be null or whitespace.", nameof(runId));

        if (runId.Length > MaxRunIdLength)
            throw new ArgumentException($"Run ID exceeds maximum length of {MaxRunIdLength} characters.", nameof(runId));

        if (runId is "." or "..")
            throw new ArgumentException("Run ID cannot be a relative directory traversal segment.", nameof(runId));

        if (char.IsWhiteSpace(runId[0]) || char.IsWhiteSpace(runId[^1]) || runId[^1] == '.')
            throw new ArgumentException("Run ID cannot begin or end with whitespace or end with a period.", nameof(runId));

        foreach (char c in runId)
        {
            if (c is '\\' or '/' or ':' or '\0'
                || char.IsControl(c)
                || Array.IndexOf(InvalidFileNameChars, c) >= 0)
            {
                throw new ArgumentException($"Run ID '{runId}' contains invalid path characters.", nameof(runId));
            }
        }

        if (Path.IsPathRooted(runId))
            throw new ArgumentException($"Run ID '{runId}' cannot be a rooted path.", nameof(runId));

        int dotIndex = runId.IndexOf('.');
        var stem = (dotIndex >= 0 ? runId[..dotIndex] : runId).TrimEnd(' ');
        if (ReservedDeviceNames.Contains(stem))
            throw new ArgumentException($"Run ID '{runId}' uses a reserved Windows device name.", nameof(runId));
    }

    private static bool InspectPathTree(string fullDirPath, bool mustExist)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(fullDirPath);
        var segments = trimmed[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = trimmed[..2];

        for (int i = 0; i < segments.Length; i++)
        {
            current = current + "\\" + segments[i];
            uint attrs = GetFileAttributesW(ToExtendedPath(current));
            if (attrs == INVALID_FILE_ATTRIBUTES)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                {
                    if (mustExist)
                        throw new IOException($"Expected run directory '{current}' does not exist.");
                    return false;
                }

                throw new IOException(
                    $"Cannot inspect path segment '{current}' (Win32 error {err}).",
                    new Win32Exception(err));
            }

            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                throw new IOException($"Refusing to traverse reparse point at '{current}'.");

            if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
                throw new IOException($"Expected directory at '{current}', found a non-directory entry.");
        }

        return true;
    }

    private static bool InspectSnapshotExists(string snapshotPath)
    {
        uint attrs = GetFileAttributesW(ToExtendedPath(snapshotPath));
        if (attrs == INVALID_FILE_ATTRIBUTES)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                return false;

            throw new IOException(
                $"Cannot inspect snapshot path '{snapshotPath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            throw new IOException($"Refusing to use reparse point at '{snapshotPath}'.");

        if ((attrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
            throw new IOException($"Snapshot path '{snapshotPath}' is a directory.");

        return true;
    }

    private static SafeFileHandle AcquireExclusiveLock(string lockPath, string runId)
    {
        var extLockPath = ToExtendedPath(lockPath);
        uint preAttrs = GetFileAttributesW(extLockPath);
        if (preAttrs != INVALID_FILE_ATTRIBUTES)
        {
            if ((preAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                throw new IOException($"Refusing to use reparse point at lock file '{lockPath}'.");
            if ((preAttrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
                throw new IOException($"Lock path '{lockPath}' is a directory.");
        }
        else
        {
            int preErr = Marshal.GetLastWin32Error();
            if (preErr is not (ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND))
            {
                throw new IOException(
                    $"Cannot inspect lock file '{lockPath}' (Win32 error {preErr}).",
                    new Win32Exception(preErr));
            }
        }

        var handle = CreateFileW(
            extLockPath,
            GENERIC_READ | GENERIC_WRITE | DELETE,
            FILE_SHARE_NONE,
            IntPtr.Zero,
            OPEN_ALWAYS,
            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_DELETE_ON_CLOSE,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION)
                throw new IOException($"Run '{runId}' is already locked by another active operation.");

            throw new IOException(
                $"Cannot acquire exclusive run lock '{lockPath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if (!GetFileInformationByHandleEx(handle, FileBasicInfo, out var basic, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException(
                $"Cannot verify lock file attributes for '{lockPath}' (Win32 error {err}).",
                new Win32Exception(err));
        }

        if ((basic.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            handle.Dispose();
            throw new IOException($"Refusing to use reparse point at lock file '{lockPath}'.");
        }

        if ((basic.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        {
            handle.Dispose();
            throw new IOException($"Lock path '{lockPath}' is a directory.");
        }

        return handle;
    }

    private static string ToExtendedPath(string fullPath)
        => fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullPath : @"\\?\" + fullPath;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        out FILE_BASIC_INFO lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(
        string lpExistingFileName,
        string lpNewFileName,
        uint dwFlags);
}
