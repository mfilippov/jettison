using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("Jettison.Tests")]

namespace Jettison.Core;

public static class SystemFolderEngine
{
    public static string FolderName(string id) => id switch
    {
        "dev.hide-inetpub" => "inetpub",
        "dev.hide-perflogs" => "PerfLogs",
        _ => throw new InvalidOperationException("Unknown system folder item.")
    };
    public static string DisplayPath(string id) => Path.Combine(@"%SystemDrive%", FolderName(id));
    public const string RollbackMethodName = "RestoreSystemFolderAttributes";

    private const uint FILE_LIST_DIRECTORY = 0x00000001;
    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_WRITE_ATTRIBUTES = 0x00000100;

    // Omit FILE_SHARE_DELETE so the directory cannot be deleted, renamed, or swapped while open.
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_NO_DELETE = FILE_SHARE_READ | FILE_SHARE_WRITE;

    private const uint OPEN_EXISTING = 3;

    private const uint FILE_ATTRIBUTE_READONLY = 0x00000001;
    private const uint FILE_ATTRIBUTE_HIDDEN = 0x00000002;
    private const uint FILE_ATTRIBUTE_SYSTEM = 0x00000004;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_ARCHIVE = 0x00000020;
    private const uint FILE_ATTRIBUTE_TEMPORARY = 0x00000100;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    private const uint FILE_ATTRIBUTE_OFFLINE = 0x00001000;
    private const uint FILE_ATTRIBUTE_NOT_CONTENT_INDEXED = 0x00002000;
    private const uint FILE_ATTRIBUTE_NO_SCRUB_DATA = 0x00020000;

    private const uint ModifiableAttributeMask =
        FILE_ATTRIBUTE_READONLY
        | FILE_ATTRIBUTE_HIDDEN
        | FILE_ATTRIBUTE_SYSTEM
        | FILE_ATTRIBUTE_ARCHIVE
        | FILE_ATTRIBUTE_TEMPORARY
        | FILE_ATTRIBUTE_OFFLINE
        | FILE_ATTRIBUTE_NOT_CONTENT_INDEXED
        | FILE_ATTRIBUTE_NO_SCRUB_DATA;

    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint OpenFlags = FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS;

    private const int FileBasicInfo = 0;
    private const int FileFullDirectoryInfo = 14;
    private const int FileFullDirectoryRestartInfo = 15;
    private const int FileIdInfo = 18;

    private const int ERROR_INVALID_FUNCTION = 1;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;
    private const int ERROR_ACCESS_DENIED = 5;
    private const int ERROR_INVALID_DATA = 13;
    private const int ERROR_NO_MORE_FILES = 18;
    private const int ERROR_NOT_SUPPORTED = 50;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const int ERROR_MORE_DATA = 234;

    public static string GetFolderPath(string id)
        => GetFolderPath(Environment.SystemDirectory, id);

    internal static string GetFolderPath(string systemDirectory, string id)
    {
        if (string.IsNullOrWhiteSpace(systemDirectory))
            throw new InvalidOperationException("System directory path is unavailable.");

        var full = Path.GetFullPath(systemDirectory);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)
            || root.Length != 3
            || !char.IsAsciiLetter(root[0])
            || root[1] != ':'
            || root[2] != '\\')
        {
            throw new InvalidOperationException($"Cannot determine local system drive root from '{systemDirectory}'.");
        }

        return Path.Combine(root, FolderName(id));
    }

    public static SystemFolderState Scan(string id)
        => ScanPath(GetFolderPath(id));

    internal static SystemFolderState ScanPath(string targetPath)
    {
        var extPath = ToExtendedPath(targetPath);
        using var handle = CreateFileW(
            extPath,
            FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES,
            FILE_SHARE_NO_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            OpenFlags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
            {
                return new SystemFolderState
                {
                    Status = "Missing",
                    Exists = false,
                    Compliant = true,
                    Note = "System target directory does not exist (safe no-op)."
                };
            }

            if (err == ERROR_ACCESS_DENIED)
                return ScanMetadataOnlyFallback(extPath, err);

            return new SystemFolderState
            {
                Status = "Error",
                Exists = true,
                Compliant = false,
                Note = $"Cannot open target directory (Win32 error {err})."
            };
        }

        if (!TryGetBasicInfo(handle, out var basicInfo, out int basicErr))
        {
            return new SystemFolderState
            {
                Status = "Error",
                Exists = true,
                Compliant = false,
                Note = $"Cannot query target attributes (Win32 error {basicErr})."
            };
        }

        uint attrs = basicInfo.FileAttributes;
        bool isReparse = (attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        bool isDir = (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
        bool isHidden = (attrs & FILE_ATTRIBUTE_HIDDEN) != 0;

        if (isReparse)
        {
            return new SystemFolderState
            {
                Status = "ReparsePoint",
                Exists = true,
                IsDirectory = isDir,
                IsReparsePoint = true,
                IsHidden = isHidden,
                Attributes = attrs,
                Compliant = true,
                Note = "Target is a reparse point (junction or symlink); refusing to modify (safe no-op)."
            };
        }

        if (!isDir)
        {
            return new SystemFolderState
            {
                Status = "NotADirectory",
                Exists = true,
                IsDirectory = false,
                IsReparsePoint = false,
                IsHidden = isHidden,
                Attributes = attrs,
                Compliant = true,
                Note = "Target is not a directory; refusing to modify (safe no-op)."
            };
        }

        if (!TryGetFileIdentity(handle, out var volSerial, out var fileId, out int idErr))
        {
            return new SystemFolderState
            {
                Status = "Error",
                Exists = true,
                IsDirectory = true,
                IsHidden = isHidden,
                Attributes = attrs,
                Compliant = false,
                Note = $"Cannot query target file identity (Win32 error {idErr})."
            };
        }

        if (!TryIsDirectoryEmpty(handle, out bool isEmpty, out int enumErr))
        {
            return new SystemFolderState
            {
                Status = "Error",
                Exists = true,
                IsDirectory = true,
                IsHidden = isHidden,
                Attributes = attrs,
                VolumeSerialNumber = volSerial,
                FileId = fileId,
                CreationTimeUtcTicks = basicInfo.CreationTime,
                Compliant = false,
                Note = $"Cannot inspect target directory contents (Win32 error {enumErr})."
            };
        }

        if (isHidden)
        {
            return new SystemFolderState
            {
                Status = "AlreadyHidden",
                Exists = true,
                IsDirectory = true,
                IsReparsePoint = false,
                IsEmpty = isEmpty,
                IsHidden = true,
                Attributes = attrs,
                VolumeSerialNumber = volSerial,
                FileId = fileId,
                CreationTimeUtcTicks = basicInfo.CreationTime,
                Compliant = true,
                Note = isEmpty
                    ? "Empty target directory is already hidden (safe no-op)."
                    : "Non-empty target directory is already hidden (safe no-op)."
            };
        }

        if (!isEmpty)
        {
            return new SystemFolderState
            {
                Status = "NonEmpty",
                Exists = true,
                IsDirectory = true,
                IsReparsePoint = false,
                IsEmpty = false,
                IsHidden = false,
                Attributes = attrs,
                VolumeSerialNumber = volSerial,
                FileId = fileId,
                CreationTimeUtcTicks = basicInfo.CreationTime,
                Compliant = true,
                Note = "Directory is not empty (possible IIS content); refusing to modify (safe no-op)."
            };
        }

        return new SystemFolderState
        {
            Status = "ReadyToHide",
            Exists = true,
            IsDirectory = true,
            IsReparsePoint = false,
            IsEmpty = true,
            IsHidden = false,
            Attributes = attrs,
            VolumeSerialNumber = volSerial,
            FileId = fileId,
            CreationTimeUtcTicks = basicInfo.CreationTime,
            Compliant = false,
            Note = "Empty system target directory is visible and ready to be marked Hidden."
        };
    }

    public static AppliedSystemFolderRecord Apply(string id, Action<AppliedSystemFolderRecord>? beforeChange = null)
        => ApplyPath(GetFolderPath(id), beforeChange);

    internal static AppliedSystemFolderRecord ApplyPath(string targetPath, Action<AppliedSystemFolderRecord>? beforeChange = null)
    {
        var extPath = ToExtendedPath(targetPath);
        using var handle = CreateFileW(
            extPath,
            FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES,
            FILE_SHARE_NO_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            OpenFlags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
            {
                return new AppliedSystemFolderRecord
                {
                    Changed = false,
                    Status = "Missing",
                    Reason = "System target directory does not exist (safe no-op)."
                };
            }

            if (err == ERROR_ACCESS_DENIED)
            {
                var probe = ScanPath(targetPath);
                if (probe.Status is "Missing" or "AlreadyHidden" or "NonEmpty" or "ReparsePoint" or "NotADirectory")
                {
                    return new AppliedSystemFolderRecord
                    {
                        Changed = false,
                        Status = probe.Status,
                        Reason = probe.Note,
                        BeforeAttributes = probe.Attributes,
                        AfterAttributes = probe.Attributes,
                        VolumeSerialNumber = probe.VolumeSerialNumber,
                        FileId = probe.FileId,
                        CreationTimeUtcTicks = probe.CreationTimeUtcTicks
                    };
                }

                throw new UnauthorizedAccessException($"Access denied modifying target directory attributes (Win32 error {err}).");
            }

            throw new Win32Exception(err, $"Cannot open target directory (Win32 error {err}).");
        }

        if (!TryGetBasicInfo(handle, out var beforeBasic, out int basicErr))
            throw new Win32Exception(basicErr, $"Cannot query target attributes (Win32 error {basicErr}).");

        uint beforeAttrs = beforeBasic.FileAttributes;

        if ((beforeAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            return new AppliedSystemFolderRecord
            {
                Changed = false,
                Status = "ReparsePoint",
                Reason = "Target is a reparse point (junction or symlink); refusing to modify (safe no-op).",
                BeforeAttributes = beforeAttrs,
                AfterAttributes = beforeAttrs
            };
        }

        if ((beforeAttrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            return new AppliedSystemFolderRecord
            {
                Changed = false,
                Status = "NotADirectory",
                Reason = "Target is not a directory; refusing to modify (safe no-op).",
                BeforeAttributes = beforeAttrs,
                AfterAttributes = beforeAttrs
            };
        }

        if (!TryGetFileIdentity(handle, out var volSerial, out var fileId, out int idErr))
            throw new Win32Exception(idErr, $"Cannot query target file identity (Win32 error {idErr}).");

        if ((beforeAttrs & FILE_ATTRIBUTE_HIDDEN) != 0)
        {
            return new AppliedSystemFolderRecord
            {
                Changed = false,
                Status = "AlreadyHidden",
                Reason = "Directory is already hidden (safe no-op).",
                BeforeAttributes = beforeAttrs,
                AfterAttributes = beforeAttrs,
                VolumeSerialNumber = volSerial,
                FileId = fileId,
                CreationTimeUtcTicks = beforeBasic.CreationTime
            };
        }

        if (!TryIsDirectoryEmpty(handle, out bool isEmpty, out int enumErr))
            throw new Win32Exception(enumErr, $"Cannot inspect target directory contents (Win32 error {enumErr}).");

        if (!isEmpty)
        {
            return new AppliedSystemFolderRecord
            {
                Changed = false,
                Status = "NonEmpty",
                Reason = "Directory is not empty (possible IIS content); refusing to modify (safe no-op).",
                BeforeAttributes = beforeAttrs,
                AfterAttributes = beforeAttrs,
                VolumeSerialNumber = volSerial,
                FileId = fileId,
                CreationTimeUtcTicks = beforeBasic.CreationTime
            };
        }

        // Only add FileAttributes.Hidden on the open handle; never add SYSTEM or alter timestamps.
        uint desiredAttrs = beforeAttrs | FILE_ATTRIBUTE_HIDDEN;
        beforeChange?.Invoke(new AppliedSystemFolderRecord
        {
            Changed = true,
            Status = "PendingVerification",
            BeforeAttributes = beforeAttrs,
            AfterAttributes = desiredAttrs,
            VolumeSerialNumber = volSerial,
            FileId = fileId,
            CreationTimeUtcTicks = beforeBasic.CreationTime
        });
        var update = new FILE_BASIC_INFO
        {
            CreationTime = 0,
            LastAccessTime = 0,
            LastWriteTime = 0,
            ChangeTime = 0,
            FileAttributes = desiredAttrs
        };

        if (!SetFileInformationByHandle(handle, FileBasicInfo, ref update, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            int setErr = Marshal.GetLastWin32Error();
            throw new Win32Exception(setErr, $"Failed to set Hidden attribute on target directory (Win32 error {setErr}).");
        }

        if (!TryGetBasicInfo(handle, out var afterBasic, out int afterErr))
            throw new Win32Exception(afterErr, $"Failed to verify target attributes after update (Win32 error {afterErr}).");

        if ((afterBasic.FileAttributes & FILE_ATTRIBUTE_HIDDEN) == 0)
            throw new InvalidOperationException("Verification failed: Hidden attribute was not set on target directory.");

        return new AppliedSystemFolderRecord
        {
            Changed = true,
            Status = "Applied",
            BeforeAttributes = beforeAttrs,
            AfterAttributes = afterBasic.FileAttributes,
            VolumeSerialNumber = volSerial,
            FileId = fileId,
            CreationTimeUtcTicks = beforeBasic.CreationTime
        };
    }

    public static RollbackItemResult Rollback(AppliedItemRecord rec, bool dryRun, bool force = false)
        => RollbackPath(rec, GetFolderPath(rec.Id), dryRun, force);

    internal static RollbackItemResult RollbackPath(AppliedItemRecord rec, string targetPath, bool dryRun, bool force = false)
    {
        var snap = rec.SystemFolderRecord;
        if (!rec.Changed)
        {
            return MakeRollbackResult(
                rec,
                "SkippedUnchanged",
                snap?.Reason ?? rec.Reason ?? "System target directory was not modified during Apply.");
        }

        if (snap is null || !snap.Changed || !snap.BeforeAttributes.HasValue
            || !snap.AfterAttributes.HasValue
            || string.IsNullOrWhiteSpace(snap.VolumeSerialNumber)
            || string.IsNullOrWhiteSpace(snap.FileId)
            || !snap.CreationTimeUtcTicks.HasValue)
        {
            return MakeRollbackResult(
                rec,
                "Conflict",
                "Snapshot is missing recorded target attributes or file identity; refusing to modify even with --force.");
        }

        var extPath = ToExtendedPath(targetPath);
        uint access = dryRun ? FILE_READ_ATTRIBUTES : (FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES);
        using var handle = CreateFileW(
            extPath,
            access,
            FILE_SHARE_NO_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            OpenFlags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
            {
                return MakeRollbackResult(
                    rec,
                    "Conflict",
                    "System target directory no longer exists (removed after Apply); refusing to recreate even with --force.");
            }

            if (!dryRun && err == ERROR_ACCESS_DENIED)
            {
                var probeResult = ProbeRollbackOnAccessDenied(rec, snap, extPath);
                if (probeResult is not null)
                    return probeResult;

                throw new UnauthorizedAccessException($"Access denied restoring target directory attributes (Win32 error {err}).");
            }

            throw new Win32Exception(err, $"Cannot open target directory for rollback (Win32 error {err}).");
        }

        if (!TryGetBasicInfo(handle, out var liveBasic, out int basicErr))
            throw new Win32Exception(basicErr, $"Cannot query target attributes for rollback (Win32 error {basicErr}).");

        uint liveAttrs = liveBasic.FileAttributes;

        // Hard safety guards: never alter reparse points, non-directories, or replaced objects even with --force.
        if ((liveAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            return MakeRollbackResult(
                rec,
                "Conflict",
                "Target is now a reparse point (junction or symlink); refusing to modify even with --force.");
        }

        if ((liveAttrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            return MakeRollbackResult(
                rec,
                "Conflict",
                "Target is no longer a directory; refusing to modify even with --force.");
        }

        if (!TryGetFileIdentity(handle, out var liveVolSerial, out var liveFileId, out int idErr))
            throw new Win32Exception(idErr, $"Cannot query target file identity for rollback (Win32 error {idErr}).");

        if (!IsSameFileIdentity(snap, liveVolSerial, liveFileId, liveBasic.CreationTime))
        {
            return MakeRollbackResult(
                rec,
                "Conflict",
                "System target directory was replaced by a different filesystem object after Apply; refusing to modify even with --force.");
        }

        uint beforeAttrs = snap.BeforeAttributes.Value;
        uint afterAttrs = snap.AfterAttributes.Value;
        if ((beforeAttrs ^ afterAttrs) != FILE_ATTRIBUTE_HIDDEN || (beforeAttrs & FILE_ATTRIBUTE_HIDDEN) != 0)
            return MakeRollbackResult(rec, "Conflict", "Snapshot does not describe adding only Hidden.");
        bool matchesApplied = liveAttrs == afterAttrs;
        bool matchesOriginal = liveAttrs == beforeAttrs;

        if (matchesOriginal && !matchesApplied)
        {
            return MakeRollbackResult(
                rec,
                "AlreadyRestored",
                "System target directory attributes already match the pre-apply snapshot.");
        }

        if (!matchesApplied && !force)
        {
            return MakeRollbackResult(
                rec,
                "Conflict",
                $"System target directory attributes changed externally after Apply (expected 0x{afterAttrs:X}, actual 0x{liveAttrs:X}); refusing to overwrite without --force.", canForce: true);
        }

        bool overridden = !matchesApplied && force;
        if (dryRun)
        {
            return MakeRollbackResult(
                rec,
                "WillRestore",
                overridden
                    ? $"Will force-restore system target directory attributes from 0x{liveAttrs:X} to 0x{beforeAttrs:X}."
                    : $"Will restore system target directory attributes from 0x{afterAttrs:X} to 0x{beforeAttrs:X}.");
        }

        uint targetAttrs = beforeAttrs & ~FILE_ATTRIBUTE_HIDDEN;
        if ((targetAttrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
            targetAttrs |= FILE_ATTRIBUTE_DIRECTORY;

        var restoreInfo = new FILE_BASIC_INFO
        {
            CreationTime = 0,
            LastAccessTime = 0,
            LastWriteTime = 0,
            ChangeTime = 0,
            FileAttributes = targetAttrs
        };

        if (!SetFileInformationByHandle(handle, FileBasicInfo, ref restoreInfo, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            int setErr = Marshal.GetLastWin32Error();
            throw new Win32Exception(setErr, $"Failed to restore target directory attributes (Win32 error {setErr}).");
        }

        if (!TryGetBasicInfo(handle, out var verifiedBasic, out int verifyErr))
            throw new Win32Exception(verifyErr, $"Failed to verify restored target attributes (Win32 error {verifyErr}).");

        if (((verifiedBasic.FileAttributes ^ targetAttrs) & ModifiableAttributeMask) != 0)
        {
            throw new InvalidOperationException(
                $"Rollback verification failed for target directory attributes (expected 0x{targetAttrs:X}, actual 0x{verifiedBasic.FileAttributes:X}).");
        }

        return MakeRollbackResult(
            rec,
            overridden ? "RestoredForced" : "Restored",
            $"Restored system target directory attributes to 0x{verifiedBasic.FileAttributes:X} (Hidden cleared).");
    }

    private static SystemFolderState ScanMetadataOnlyFallback(string extPath, int originalErr)
    {
        using var handle = CreateFileW(
            extPath,
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_NO_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            OpenFlags,
            IntPtr.Zero);

        if (handle.IsInvalid || !TryGetBasicInfo(handle, out var basicInfo, out _))
        {
            return new SystemFolderState
            {
                Status = "Error",
                Exists = true,
                Compliant = false,
                Note = $"Access denied inspecting target directory (Win32 error {originalErr})."
            };
        }

        uint attrs = basicInfo.FileAttributes;
        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            return new SystemFolderState
            {
                Status = "ReparsePoint",
                Exists = true,
                IsDirectory = (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0,
                IsReparsePoint = true,
                IsHidden = (attrs & FILE_ATTRIBUTE_HIDDEN) != 0,
                Attributes = attrs,
                Compliant = true,
                Note = "Target is a reparse point (junction or symlink); refusing to modify (safe no-op)."
            };
        }

        if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            return new SystemFolderState
            {
                Status = "NotADirectory",
                Exists = true,
                IsDirectory = false,
                IsHidden = (attrs & FILE_ATTRIBUTE_HIDDEN) != 0,
                Attributes = attrs,
                Compliant = true,
                Note = "Target is not a directory; refusing to modify (safe no-op)."
            };
        }

        if ((attrs & FILE_ATTRIBUTE_HIDDEN) != 0)
        {
            return new SystemFolderState
            {
                Status = "AlreadyHidden",
                Exists = true,
                IsDirectory = true,
                IsHidden = true,
                Attributes = attrs,
                Compliant = true,
                Note = "Directory is already hidden (safe no-op)."
            };
        }

        return new SystemFolderState
        {
            Status = "Error",
            Exists = true,
            IsDirectory = true,
            Attributes = attrs,
            Compliant = false,
            Note = $"Access denied inspecting target directory contents (Win32 error {originalErr})."
        };
    }

    private static RollbackItemResult? ProbeRollbackOnAccessDenied(AppliedItemRecord rec, AppliedSystemFolderRecord snap, string extPath)
    {
        using var handle = CreateFileW(
            extPath,
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_NO_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            OpenFlags,
            IntPtr.Zero);

        if (handle.IsInvalid || !TryGetBasicInfo(handle, out var liveBasic, out _))
            return null;

        uint liveAttrs = liveBasic.FileAttributes;
        if ((liveAttrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            return MakeRollbackResult(rec, "Conflict", "Target is now a reparse point (junction or symlink); refusing to modify even with --force.");

        if ((liveAttrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
            return MakeRollbackResult(rec, "Conflict", "Target is no longer a directory; refusing to modify even with --force.");

        if (TryGetFileIdentity(handle, out var liveVolSerial, out var liveFileId, out _))
        {
            if (!IsSameFileIdentity(snap, liveVolSerial, liveFileId, liveBasic.CreationTime))
                return MakeRollbackResult(rec, "Conflict", "System target directory was replaced by a different filesystem object after Apply; refusing to modify even with --force.");

            if (liveAttrs == snap.BeforeAttributes!.Value && liveAttrs != snap.AfterAttributes!.Value)
                return MakeRollbackResult(rec, "AlreadyRestored", "System target directory attributes already match the pre-apply snapshot.");
        }

        return null;
    }

    private static bool IsSameFileIdentity(AppliedSystemFolderRecord snap, string liveVolSerial, string liveFileId, long liveCreationTime)
        => string.Equals(liveVolSerial, snap.VolumeSerialNumber, StringComparison.OrdinalIgnoreCase)
           && string.Equals(liveFileId, snap.FileId, StringComparison.OrdinalIgnoreCase)
           && liveCreationTime == snap.CreationTimeUtcTicks!.Value;

    private static RollbackItemResult MakeRollbackResult(AppliedItemRecord rec, string status, string note, bool canForce = false)
        => new()
        {
            CanForce = canForce,
            Id = rec.Id,
            Title = rec.Title,
            Category = rec.Category,
            Kind = "system-folder",
            RollbackMethod = RollbackMethodName,
            Status = status,
            Note = note
        };

    private static bool TryGetBasicInfo(SafeFileHandle handle, out FILE_BASIC_INFO info, out int win32Error)
    {
        if (GetFileInformationByHandleEx(handle, FileBasicInfo, out info, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static bool TryGetFileIdentity(SafeFileHandle handle, out string volumeSerialNumber, out string fileId, out int win32Error)
    {
        if (GetFileInformationByHandleEx(handle, FileIdInfo, out FILE_ID_INFO idInfo, (uint)Unsafe.SizeOf<FILE_ID_INFO>()))
        {
            volumeSerialNumber = idInfo.VolumeSerialNumber.ToString("X16");
            fileId = $"{idInfo.FileIdHigh:X16}{idInfo.FileIdLow:X16}";
            win32Error = 0;
            return true;
        }

        int err = Marshal.GetLastWin32Error();
        if (err is ERROR_INVALID_PARAMETER or ERROR_NOT_SUPPORTED or ERROR_INVALID_FUNCTION)
        {
            if (GetFileInformationByHandle(handle, out var byHandle))
            {
                volumeSerialNumber = byHandle.dwVolumeSerialNumber.ToString("X8");
                fileId = $"{byHandle.nFileIndexHigh:X8}{byHandle.nFileIndexLow:X8}";
                win32Error = 0;
                return true;
            }

            err = Marshal.GetLastWin32Error();
        }

        volumeSerialNumber = "";
        fileId = "";
        win32Error = err;
        return false;
    }

    private static bool TryIsDirectoryEmpty(SafeFileHandle handle, out bool isEmpty, out int win32Error)
    {
        isEmpty = false;
        win32Error = 0;

        const int headerSize = 68;
        const int initialBufferSize = 4096;
        const int maxBufferSize = 65536;
        int bufferSize = initialBufferSize;
        int infoClass = FileFullDirectoryRestartInfo;

        while (true)
        {
            var buffer = new byte[bufferSize];
            if (!GetFileInformationByHandleEx(handle, infoClass, buffer, (uint)buffer.Length))
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_NO_MORE_FILES or ERROR_FILE_NOT_FOUND)
                {
                    isEmpty = true;
                    win32Error = 0;
                    return true;
                }

                if (err is ERROR_MORE_DATA or ERROR_INSUFFICIENT_BUFFER && bufferSize < maxBufferSize)
                {
                    bufferSize = Math.Min(bufferSize * 2, maxBufferSize);
                    continue;
                }

                win32Error = err;
                return false;
            }

            infoClass = FileFullDirectoryInfo;

            int offset = 0;
            while (true)
            {
                if (offset < 0 || buffer.Length - offset < headerSize)
                {
                    win32Error = ERROR_INVALID_DATA;
                    return false;
                }

                uint nextEntryOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4));
                uint fileNameLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 60, 4));

                if (fileNameLength == 0
                    || (fileNameLength & 1) != 0
                    || fileNameLength > (uint)(buffer.Length - offset - headerSize))
                {
                    win32Error = ERROR_INVALID_DATA;
                    return false;
                }

                var name = Encoding.Unicode.GetString(buffer, offset + headerSize, (int)fileNameLength);
                if (!string.Equals(name, ".", StringComparison.Ordinal)
                    && !string.Equals(name, "..", StringComparison.Ordinal))
                {
                    isEmpty = false;
                    win32Error = 0;
                    return true;
                }

                if (nextEntryOffset == 0)
                    break;

                uint minNextOffset = (uint)(headerSize + (int)fileNameLength);
                if (nextEntryOffset < minNextOffset || nextEntryOffset > (uint)(buffer.Length - offset))
                {
                    win32Error = ERROR_INVALID_DATA;
                    return false;
                }

                offset += (int)nextEntryOffset;
            }
        }
    }

    private static string ToExtendedPath(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (full.Length == 2 && full[1] == ':')
            full += "\\";
        return full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full : @"\\?\" + full;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public uint ftCreationTimeLow;
        public uint ftCreationTimeHigh;
        public uint ftLastAccessTimeLow;
        public uint ftLastAccessTimeHigh;
        public uint ftLastWriteTimeLow;
        public uint ftLastWriteTimeHigh;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        out FILE_ID_INFO lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        [Out] byte[] lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FILE_BASIC_INFO lpFileInformation,
        uint dwBufferSize);
}
