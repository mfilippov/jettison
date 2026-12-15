using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core;

public sealed record OneDriveResidueManifestEntry(string Sha256, long Size, string RelativePath);

public sealed class OneDriveResidueScanResult
{
    internal HashSet<string> EligiblePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string VersionDirPath { get; set; } = "";
    public bool VersionDirExists { get; set; }
    public int EligibleFileCount { get; set; }
    public long EligibleBytes { get; set; }
    public int PreservedMismatchCount { get; set; }
    public int RejectedReparsePointCount { get; set; }
    public List<string> Errors { get; set; } = [];
}

public sealed class OneDriveResidueCleanResult
{
    public string VersionDirPath { get; set; } = "";
    public bool VersionDirExistsBefore { get; set; }
    public int RemovedFileCount { get; set; }
    public long RemovedBytes { get; set; }
    public int PreservedMismatchCount { get; set; }
    public int FailedCount { get; set; }
    public List<string> Errors { get; set; } = [];
}

public sealed class OneDriveSetupLogsScanResult
{
    internal Dictionary<string, long> EligibleLogs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string LogsDirPath { get; set; } = "";
    public bool LogsDirExists { get; set; }
    public int EligibleFileCount { get; set; }
    public long EligibleBytes { get; set; }
    public int PreservedCount { get; set; }
    public int RejectedReparsePointCount { get; set; }
    public List<string> Errors { get; set; } = [];
}

public sealed class OneDriveSetupLogsCleanResult
{
    public string LogsDirPath { get; set; } = "";
    public bool LogsDirExistsBefore { get; set; }
    public int RemovedFileCount { get; set; }
    public long RemovedBytes { get; set; }
    public int PreservedCount { get; set; }
    public int FailedCount { get; set; }
    public List<string> Errors { get; set; } = [];
}

public static class OneDriveResidueEngine
{
    public const string ResidueVersion = "25.087.0506.0001";
    public const string EmbeddedManifestResourceName = "Jettison.Core.onedrive-25.087.0506.0001.tsv";

    private const uint FILE_READ_DATA = 0x00000001;
    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_WRITE_ATTRIBUTES = 0x00000100;
    private const uint DELETE = 0x00010000;

    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint FILE_SHARE_ALL = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;

    private const uint OPEN_EXISTING = 3;

    private const uint FILE_ATTRIBUTE_READONLY = 0x00000001;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;

    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;

    private const int FileBasicInfo = 0;
    private const int FileStandardInfo = 1;
    private const int FileDispositionInfo = 4;
    private const int FileStreamInfo = 7;
    private const int FileDispositionInfoEx = 21;

    private const uint FILE_DISPOSITION_FLAG_DELETE = 0x00000001;
    private const uint FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x00000002;

    private const int ERROR_INVALID_FUNCTION = 1;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;
    private const int ERROR_INVALID_DATA = 13;
    private const int ERROR_NOT_SUPPORTED = 50;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const int ERROR_DIR_NOT_EMPTY = 145;
    private const int ERROR_MORE_DATA = 234;

    private static readonly HashSet<string> ReservedDosNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly string[] VersionTrailingSegments = [ResidueVersion];
    private static readonly string[] SetupLogsTrailingSegments = ["Microsoft", "OneDrive", "setup", "logs"];

    // Windows OneDriveSetup.exe Install/Uninstall/Update log naming forms directly under LocalAppData\Microsoft\OneDrive\setup\logs.
    private static readonly Regex SetupOdlLogNameRegex = new(
        @"\A(?:Install(?:-PerUser)?|Uninstall(?:-PerUser|-PerMachine)?)-([0-9]{4}-[0-9]{2}-[0-9]{2})\.([0-9]{2})([0-9]{2})\.[0-9]{1,10}\.[0-9]{1,6}\.(?:odl|aodl)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SetupTextLogNameRegex = new(
        @"\A(?:Install(?:-PerUser)?|Uninstall(?:-PerUser|-PerMachine)?|Update)_([0-9]{4}-[0-9]{2}-[0-9]{2})_([0-9]{2})([0-9]{2})([0-9]{2})_[0-9]{1,10}-[0-9]{1,10}\.log\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly EnumerationOptions TopLevelAllEntriesOptions = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false
    };

    private static readonly Lazy<IReadOnlyList<OneDriveResidueManifestEntry>> EmbeddedManifest = new(ParseEmbeddedManifest);

    public static IReadOnlyList<OneDriveResidueManifestEntry> LoadEmbeddedManifest()
        => EmbeddedManifest.Value;

    public static string GetResidueVersionDirPath(string? localAppDataOverride = null, string? oneDriveExePathOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(localAppDataOverride))
            return Path.Combine(Path.GetFullPath(localAppDataOverride), "Microsoft", "OneDrive", ResidueVersion);

        if (!string.IsNullOrWhiteSpace(oneDriveExePathOverride))
        {
            var fullExe = Path.GetFullPath(oneDriveExePathOverride);
            var oneDriveDir = Path.GetDirectoryName(fullExe)
                ?? throw new InvalidOperationException($"Cannot determine OneDrive directory from '{oneDriveExePathOverride}'.");
            return Path.Combine(oneDriveDir, ResidueVersion);
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Microsoft", "OneDrive", ResidueVersion);
    }

    public static string GetSetupLogsDirPath(string? localAppDataOverride = null, string? oneDriveExePathOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(localAppDataOverride))
            return Path.Combine(Path.GetFullPath(localAppDataOverride), "Microsoft", "OneDrive", "setup", "logs");

        if (!string.IsNullOrWhiteSpace(oneDriveExePathOverride))
        {
            var fullExe = Path.GetFullPath(oneDriveExePathOverride);
            var oneDriveDir = Path.GetDirectoryName(fullExe)
                ?? throw new InvalidOperationException($"Cannot determine OneDrive directory from '{oneDriveExePathOverride}'.");
            return Path.Combine(oneDriveDir, "setup", "logs");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Microsoft", "OneDrive", "setup", "logs");
    }

    public static bool IsAllowedSetupLogFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName) || fileName.Length > 128)
            return false;

        var odlMatch = SetupOdlLogNameRegex.Match(fileName);
        if (odlMatch.Success)
        {
            return DateOnly.TryParseExact(odlMatch.Groups[1].ValueSpan, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && int.TryParse(odlMatch.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int hour) && hour <= 23
                && int.TryParse(odlMatch.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int minute) && minute <= 59;
        }

        var logMatch = SetupTextLogNameRegex.Match(fileName);
        if (logMatch.Success)
        {
            return DateOnly.TryParseExact(logMatch.Groups[1].ValueSpan, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                && int.TryParse(logMatch.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int hour) && hour <= 23
                && int.TryParse(logMatch.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int minute) && minute <= 59
                && int.TryParse(logMatch.Groups[4].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int second) && second <= 59;
        }

        return false;
    }

    public static bool PathExistsFailClosed(string? path, bool returnFalseOnAncestorReparsePoint = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
                return true;

            if (full.Length < 4 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
                return true;

            var segments = full[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return true;

            // Walk ancestors without following any reparse point.
            var current = full[..2];
            for (int i = 0; i < segments.Length - 1; i++)
            {
                current = current + "\\" + segments[i];
                using var ancestorHandle = CreateFileW(
                    ToExtendedPath(current),
                    FILE_READ_ATTRIBUTES,
                    FILE_SHARE_ALL,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
                    IntPtr.Zero);

                if (ancestorHandle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                        return false;
                    return true;
                }

                if (!TryGetBasicInfo(ancestorHandle, out var ancestorInfo, out _))
                    return true;

                if ((ancestorInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    return !returnFalseOnAncestorReparsePoint;

                if ((ancestorInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                    return false;
            }

            using var handle = CreateFileW(
                ToExtendedPath(full),
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (!handle.IsInvalid)
                return true;

            int leafErr = Marshal.GetLastWin32Error();
            return leafErr is not ERROR_FILE_NOT_FOUND and not ERROR_PATH_NOT_FOUND;
        }
        catch
        {
            return true;
        }
    }

    public static (bool Exists, string? UnsafeError) ProbeVersionDirectoryNoFollow(string versionDirPath)
    {
        var open = TryOpenVerifiedVersionDirectory(versionDirPath);
        using (open.Handle)
        {
            return (open.Exists, open.Error);
        }
    }

    public static (bool Exists, string? UnsafeError) ProbeSetupLogsDirectoryNoFollow(string setupLogsDirPath)
    {
        var open = TryOpenVerifiedSetupLogsDirectory(setupLogsDirPath);
        using (open.Handle)
        {
            return (open.Exists, open.Error);
        }
    }

    public static OneDriveSetupLogsScanResult ScanSetupLogs(string setupLogsDirPath)
    {
        var result = new OneDriveSetupLogsScanResult { LogsDirPath = setupLogsDirPath };

        var open = TryOpenVerifiedSetupLogsDirectory(setupLogsDirPath);
        using var logsDirHandle = open.Handle;
        result.LogsDirExists = open.Exists;

        if (open.Error is not null)
        {
            result.Errors.Add(open.Error);
            if (open.Error.Contains("reparse point", StringComparison.OrdinalIgnoreCase))
                result.RejectedReparsePointCount++;
            return result;
        }

        if (!open.Exists || logsDirHandle is null || open.CanonicalPath is null)
            return result;

        var canonicalLogsDir = open.CanonicalPath;
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(canonicalLogsDir, "*", TopLevelAllEntriesOptions).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add($"Cannot enumerate OneDrive setup logs directory '{setupLogsDirPath}': {ex.Message}");
            return result;
        }

        foreach (var entryPath in entries)
        {
            var fileName = Path.GetFileName(entryPath);
            if (!IsAllowedSetupLogFileName(fileName))
                continue;

            var expectedFilePath = canonicalLogsDir + "\\" + fileName;
            using var fileHandle = CreateFileW(
                expectedFilePath,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (fileHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    continue;
                result.Errors.Add($"Cannot inspect OneDrive setup log '{fileName}' (Win32 error {err}).");
                continue;
            }

            if (!TryGetBasicInfo(fileHandle, out var basicInfo, out int basicErr))
            {
                result.Errors.Add($"Cannot query attributes for OneDrive setup log '{fileName}' (Win32 error {basicErr}).");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                result.RejectedReparsePointCount++;
                result.Errors.Add($"Refusing OneDrive setup log '{fileName}': entry is a reparse point.");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                result.PreservedCount++;
                continue;
            }

            if (!TryGetFinalPathName(fileHandle, out var actualFinalPath, out int finalErr))
            {
                result.Errors.Add($"Cannot verify final path for OneDrive setup log '{fileName}' (Win32 error {finalErr}).");
                continue;
            }

            if (!string.Equals(actualFinalPath, expectedFilePath, StringComparison.OrdinalIgnoreCase))
            {
                result.RejectedReparsePointCount++;
                result.Errors.Add($"Refusing OneDrive setup log '{fileName}': resolved path mismatch (possible link or path race).");
                continue;
            }

            if (!TryGetStandardInfo(fileHandle, out var stdInfo, out int stdErr))
            {
                result.Errors.Add($"Cannot query metadata for OneDrive setup log '{fileName}' (Win32 error {stdErr}).");
                continue;
            }

            if (stdInfo.Directory != 0 || stdInfo.NumberOfLinks != 1)
            {
                result.PreservedCount++;
                continue;
            }

            if (!TryCheckOnlyDefaultDataStream(fileHandle, out bool hasExtraStreams, out int streamErr))
            {
                result.Errors.Add($"Cannot query NTFS streams for OneDrive setup log '{fileName}' (Win32 error {streamErr}).");
                continue;
            }

            if (hasExtraStreams)
            {
                result.PreservedCount++;
                continue;
            }

            result.EligibleFileCount++;
            result.EligibleLogs[fileName] = stdInfo.EndOfFile;
            result.EligibleBytes += stdInfo.EndOfFile;
        }

        return result;
    }

    public static OneDriveSetupLogsCleanResult CleanSetupLogs(string setupLogsDirPath,
        IReadOnlyDictionary<string, long>? approvedLogs = null)
    {
        var result = new OneDriveSetupLogsCleanResult { LogsDirPath = setupLogsDirPath };

        var open = TryOpenVerifiedSetupLogsDirectory(setupLogsDirPath);
        using var logsDirHandle = open.Handle;
        result.LogsDirExistsBefore = open.Exists;

        if (open.Error is not null)
        {
            result.FailedCount++;
            result.Errors.Add(open.Error);
            return result;
        }

        if (!open.Exists || logsDirHandle is null || open.CanonicalPath is null)
            return result;

        var canonicalLogsDir = open.CanonicalPath;
        List<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(canonicalLogsDir, "*", TopLevelAllEntriesOptions).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.FailedCount++;
            result.Errors.Add($"Cannot enumerate OneDrive setup logs directory '{setupLogsDirPath}': {ex.Message}");
            return result;
        }

        // Never recurse and never delete the setup\logs directory itself.
        foreach (var entryPath in entries)
        {
            var fileName = Path.GetFileName(entryPath);
            if (!IsAllowedSetupLogFileName(fileName))
                continue;

            var expectedFilePath = canonicalLogsDir + "\\" + fileName;
            using var fileHandle = CreateFileW(
                expectedFilePath,
                FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | DELETE,
                0,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (fileHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    continue;
                result.FailedCount++;
                result.Errors.Add($"Cannot open OneDrive setup log '{fileName}' exclusively for deletion (Win32 error {err}).");
                continue;
            }

            if (!TryGetBasicInfo(fileHandle, out var basicInfo, out int basicErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Cannot query attributes for OneDrive setup log '{fileName}' (Win32 error {basicErr}).");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                result.FailedCount++;
                result.Errors.Add($"Refusing OneDrive setup log '{fileName}': entry is a reparse point.");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                result.PreservedCount++;
                continue;
            }

            if (!TryGetFinalPathName(fileHandle, out var actualFinalPath, out int finalErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Cannot verify final path for OneDrive setup log '{fileName}' (Win32 error {finalErr}).");
                continue;
            }

            if (!string.Equals(actualFinalPath, expectedFilePath, StringComparison.OrdinalIgnoreCase))
            {
                result.FailedCount++;
                result.Errors.Add($"Refusing OneDrive setup log '{fileName}': resolved path mismatch (possible link or path race).");
                continue;
            }

            if (!TryGetStandardInfo(fileHandle, out var stdInfo, out int stdErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Cannot query metadata for OneDrive setup log '{fileName}' (Win32 error {stdErr}).");
                continue;
            }

            if (stdInfo.Directory != 0 || stdInfo.NumberOfLinks != 1)
            {
                result.PreservedCount++;
                continue;
            }

            if (!TryCheckOnlyDefaultDataStream(fileHandle, out bool hasExtraStreams, out int streamErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Cannot query NTFS streams for OneDrive setup log '{fileName}' (Win32 error {streamErr}).");
                continue;
            }

            if (hasExtraStreams)
            {
                result.PreservedCount++;
                continue;
            }

            if (approvedLogs != null && (!approvedLogs.TryGetValue(fileName, out var size) || size != stdInfo.EndOfFile))
            {
                result.FailedCount++;
                result.Errors.Add($"Setup log {fileName} changed after preview. Review a new plan.");
                continue;
            }
            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_READONLY) != 0
                && !TryClearReadOnlyAttribute(fileHandle, basicInfo.FileAttributes, out int roErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Cannot clear read-only attribute on OneDrive setup log '{fileName}' (Win32 error {roErr}).");
                continue;
            }

            if (!TryDeleteOpenHandle(fileHandle, out int delErr))
            {
                result.FailedCount++;
                result.Errors.Add($"Failed to delete OneDrive setup log '{fileName}' (Win32 error {delErr}).");
                continue;
            }

            result.RemovedFileCount++;
            result.RemovedBytes += stdInfo.EndOfFile;
        }

        return result;
    }

    public static OneDriveResidueScanResult Scan(
        string versionDirPath,
        IReadOnlyList<OneDriveResidueManifestEntry>? manifestOverride = null)
    {
        var result = new OneDriveResidueScanResult { VersionDirPath = versionDirPath };
        var manifest = ValidateManifest(manifestOverride ?? LoadEmbeddedManifest());

        var open = TryOpenVerifiedVersionDirectory(versionDirPath);
        using var versionDirHandle = open.Handle;
        result.VersionDirExists = open.Exists;

        if (open.Error is not null)
        {
            result.Errors.Add(open.Error);
            if (open.Error.Contains("reparse point", StringComparison.OrdinalIgnoreCase))
                result.RejectedReparsePointCount++;
            return result;
        }

        if (!open.Exists || versionDirHandle is null || open.CanonicalPath is null)
            return result;

        var canonicalVersionDir = open.CanonicalPath;
        var buffer = new byte[64 * 1024];

        foreach (var entry in manifest)
        {
            var parts = entry.RelativePath.Split('/');
            var subCheck = VerifyIntermediateSubdirectories(canonicalVersionDir, parts, entry.RelativePath);
            if (subCheck.NotFound)
                continue;
            if (subCheck.Error is not null)
            {
                result.Errors.Add(subCheck.Error);
                if (subCheck.IsReparsePoint)
                    result.RejectedReparsePointCount++;
                continue;
            }
            if (subCheck.NonDirectoryEncountered)
            {
                result.PreservedMismatchCount++;
                continue;
            }

            var expectedFilePath = subCheck.CanonicalParentPath! + "\\" + parts[^1];
            using var fileHandle = CreateFileW(
                expectedFilePath,
                FILE_READ_DATA | FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_SEQUENTIAL_SCAN,
                IntPtr.Zero);

            if (fileHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    continue;
                result.Errors.Add($"Cannot inspect residual OneDrive file '{entry.RelativePath}' (Win32 error {err}).");
                continue;
            }

            if (!TryGetBasicInfo(fileHandle, out var basicInfo, out int basicErr))
            {
                result.Errors.Add($"Cannot query attributes for residual OneDrive file '{entry.RelativePath}' (Win32 error {basicErr}).");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                result.RejectedReparsePointCount++;
                result.Errors.Add($"Refusing residual OneDrive file '{entry.RelativePath}': file is a reparse point.");
                continue;
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                result.PreservedMismatchCount++;
                continue;
            }

            if (!TryGetFinalPathName(fileHandle, out var actualFinalPath, out int finalErr))
            {
                result.Errors.Add($"Cannot verify final path for residual OneDrive file '{entry.RelativePath}' (Win32 error {finalErr}).");
                continue;
            }

            if (!string.Equals(actualFinalPath, expectedFilePath, StringComparison.OrdinalIgnoreCase))
            {
                result.RejectedReparsePointCount++;
                result.Errors.Add($"Refusing residual OneDrive file '{entry.RelativePath}': resolved path mismatch (possible link or path race).");
                continue;
            }

            if (!TryGetStandardInfo(fileHandle, out var stdInfo, out int stdErr))
            {
                result.Errors.Add($"Cannot query size for residual OneDrive file '{entry.RelativePath}' (Win32 error {stdErr}).");
                continue;
            }

            if (stdInfo.Directory != 0 || stdInfo.NumberOfLinks != 1 || stdInfo.EndOfFile != entry.Size)
            {
                result.PreservedMismatchCount++;
                continue;
            }

            string? actualSha;
            try
            {
                actualSha = ComputeExactSha256FromHandle(fileHandle, entry.Size, buffer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Errors.Add($"Failed reading residual OneDrive file '{entry.RelativePath}': {ex.Message}");
                continue;
            }

            if (!string.Equals(actualSha, entry.Sha256, StringComparison.Ordinal))
            {
                result.PreservedMismatchCount++;
                continue;
            }

            if (!TryCheckOnlyDefaultDataStream(fileHandle, out bool hasExtraStreams, out int streamErr))
            {
                result.Errors.Add($"Cannot query NTFS streams for residual OneDrive file '{entry.RelativePath}' (Win32 error {streamErr}).");
                continue;
            }

            if (hasExtraStreams)
            {
                result.PreservedMismatchCount++;
                continue;
            }

            result.EligibleFileCount++;
            result.EligiblePaths.Add(entry.RelativePath);
            result.EligibleBytes += entry.Size;
        }

        return result;
    }

    public static OneDriveResidueCleanResult Clean(
        string versionDirPath,
        IReadOnlyList<OneDriveResidueManifestEntry>? manifestOverride = null,
        IReadOnlySet<string>? approvedPaths = null)
    {
        var result = new OneDriveResidueCleanResult { VersionDirPath = versionDirPath };
        var manifest = ValidateManifest(manifestOverride ?? LoadEmbeddedManifest());

        var open = TryOpenVerifiedVersionDirectory(versionDirPath);
        result.VersionDirExistsBefore = open.Exists;

        if (open.Error is not null)
        {
            open.Handle?.Dispose();
            result.FailedCount++;
            result.Errors.Add(open.Error);
            return result;
        }

        if (!open.Exists || open.Handle is null || open.CanonicalPath is null)
        {
            open.Handle?.Dispose();
            return result;
        }

        var canonicalVersionDir = open.CanonicalPath;
        var touchedSubDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[64 * 1024];

        using (var versionDirHandle = open.Handle)
        {
            foreach (var entry in manifest)
            {
                if (approvedPaths != null && !approvedPaths.Contains(entry.RelativePath)) continue;
                var parts = entry.RelativePath.Split('/');
                var subCheck = VerifyIntermediateSubdirectories(canonicalVersionDir, parts, entry.RelativePath);
                if (subCheck.NotFound)
                    continue;
                if (subCheck.Error is not null)
                {
                    result.FailedCount++;
                    result.Errors.Add(subCheck.Error);
                    continue;
                }
                if (subCheck.NonDirectoryEncountered)
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                var expectedFilePath = subCheck.CanonicalParentPath! + "\\" + parts[^1];

                // Single exclusive handle for attribute check, final-path verification, size/SHA-256 verification, and deletion.
                using var fileHandle = CreateFileW(
                    expectedFilePath,
                    FILE_READ_DATA | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | DELETE,
                    0,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_SEQUENTIAL_SCAN,
                    IntPtr.Zero);

                if (fileHandle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                        continue;
                    result.FailedCount++;
                    result.Errors.Add($"Cannot open residual OneDrive file '{entry.RelativePath}' exclusively for verification/deletion (Win32 error {err}).");
                    continue;
                }

                if (!TryGetBasicInfo(fileHandle, out var basicInfo, out int basicErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot query attributes for residual OneDrive file '{entry.RelativePath}' (Win32 error {basicErr}).");
                    continue;
                }

                if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    result.FailedCount++;
                    result.Errors.Add($"Refusing residual OneDrive file '{entry.RelativePath}': file is a reparse point.");
                    continue;
                }

                if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                if (!TryGetFinalPathName(fileHandle, out var actualFinalPath, out int finalErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot verify final path for residual OneDrive file '{entry.RelativePath}' (Win32 error {finalErr}).");
                    continue;
                }

                if (!string.Equals(actualFinalPath, expectedFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Refusing residual OneDrive file '{entry.RelativePath}': resolved path mismatch (possible link or path race).");
                    continue;
                }

                if (!TryGetStandardInfo(fileHandle, out var stdInfo, out int stdErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot query size for residual OneDrive file '{entry.RelativePath}' (Win32 error {stdErr}).");
                    continue;
                }

                if (stdInfo.Directory != 0 || stdInfo.NumberOfLinks != 1 || stdInfo.EndOfFile != entry.Size)
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                string? actualSha;
                try
                {
                    actualSha = ComputeExactSha256FromHandle(fileHandle, entry.Size, buffer);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.FailedCount++;
                    result.Errors.Add($"Failed reading residual OneDrive file '{entry.RelativePath}': {ex.Message}");
                    continue;
                }

                if (!string.Equals(actualSha, entry.Sha256, StringComparison.Ordinal))
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                // Re-verify canonical path, link count, and NTFS streams right before clearing attributes or deleting.
                if (!TryGetFinalPathName(fileHandle, out var recheckFinalPath, out int recheckErr)
                    || !string.Equals(recheckFinalPath, expectedFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Refusing deletion of residual OneDrive file '{entry.RelativePath}': path changed during verification (Win32 error {recheckErr}).");
                    continue;
                }

                if (!TryGetStandardInfo(fileHandle, out var recheckStdInfo, out int recheckStdErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot re-verify standard info for residual OneDrive file '{entry.RelativePath}' (Win32 error {recheckStdErr}).");
                    continue;
                }

                if (recheckStdInfo.Directory != 0 || recheckStdInfo.NumberOfLinks != 1 || recheckStdInfo.EndOfFile != entry.Size)
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                if (!TryCheckOnlyDefaultDataStream(fileHandle, out bool hasExtraStreams, out int streamErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot query NTFS streams for residual OneDrive file '{entry.RelativePath}' (Win32 error {streamErr}).");
                    continue;
                }

                if (hasExtraStreams)
                {
                    result.PreservedMismatchCount++;
                    continue;
                }

                if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_READONLY) != 0
                    && !TryClearReadOnlyAttribute(fileHandle, basicInfo.FileAttributes, out int roErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Cannot clear read-only attribute on verified residual OneDrive file '{entry.RelativePath}' (Win32 error {roErr}).");
                    continue;
                }

                if (!TryDeleteOpenHandle(fileHandle, out int delErr))
                {
                    result.FailedCount++;
                    result.Errors.Add($"Failed to delete verified residual OneDrive file '{entry.RelativePath}' (Win32 error {delErr}).");
                    continue;
                }

                result.RemovedFileCount++;
                result.RemovedBytes += entry.Size;

                for (int depth = 1; depth < parts.Length; depth++)
                {
                    touchedSubDirs.Add(string.Join('/', parts, 0, depth));
                }
            }

            // Non-recursively prune now-empty known parent subdirectories of deleted files (deepest first).
            if (result.RemovedFileCount > 0 && touchedSubDirs.Count > 0)
            {
                var orderedDirs = touchedSubDirs
                    .OrderByDescending(d => d.Count(c => c == '/'))
                    .ThenByDescending(d => d.Length)
                    .ToList();

                foreach (var subRel in orderedDirs)
                {
                    var expectedSubPath = canonicalVersionDir + "\\" + subRel.Replace('/', '\\');
                    TryDeleteEmptyVerifiedDirectory(expectedSubPath);
                }
            }
        }

        // Non-recursively prune the 25.087.0506.0001 version directory itself ONLY if we removed files and it is now empty.
        // Never touches parent Microsoft\OneDrive or any non-empty directory.
        if (result.RemovedFileCount > 0)
        {
            TryDeleteEmptyVerifiedDirectory(canonicalVersionDir);
        }

        return result;
    }

    internal static IReadOnlyList<OneDriveResidueManifestEntry> ParseManifestText(string text)
    {
        var entries = new List<OneDriveResidueManifestEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StringReader(text);
        int lineNumber = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (string.IsNullOrEmpty(line))
                continue;

            var parts = line.Split('\t');
            if (parts.Length != 3)
                throw new InvalidDataException($"Malformed OneDrive residue manifest line {lineNumber}: expected 3 tab-separated fields.");

            var sha256 = parts[0];
            if (!IsValidUppercaseSha256(sha256))
                throw new InvalidDataException($"Invalid SHA-256 on OneDrive residue manifest line {lineNumber}.");

            if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long size) || size < 0)
                throw new InvalidDataException($"Invalid byte size on OneDrive residue manifest line {lineNumber}.");

            var relPath = parts[2];
            ValidateManifestRelativePath(relPath);

            if (!seenPaths.Add(relPath))
                throw new InvalidDataException($"Duplicate relative path '{relPath}' on OneDrive residue manifest line {lineNumber}.");

            entries.Add(new OneDriveResidueManifestEntry(sha256, size, relPath));
        }

        if (entries.Count == 0)
            throw new InvalidDataException("OneDrive residue manifest is empty.");

        return entries;
    }

    private static IReadOnlyList<OneDriveResidueManifestEntry> ParseEmbeddedManifest()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(EmbeddedManifestResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedManifestResourceName}' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ParseManifestText(reader.ReadToEnd());
    }

    private static IReadOnlyList<OneDriveResidueManifestEntry> ValidateManifest(IReadOnlyList<OneDriveResidueManifestEntry> entries)
    {
        if (entries.Count == 0)
            throw new InvalidDataException("OneDrive residue manifest is empty.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!IsValidUppercaseSha256(e.Sha256))
                throw new InvalidDataException($"Invalid SHA-256 in OneDrive residue manifest for '{e.RelativePath}'.");
            if (e.Size < 0)
                throw new InvalidDataException($"Invalid negative byte size in OneDrive residue manifest for '{e.RelativePath}'.");
            ValidateManifestRelativePath(e.RelativePath);
            if (!seen.Add(e.RelativePath))
                throw new InvalidDataException($"Duplicate relative path '{e.RelativePath}' in OneDrive residue manifest.");
        }

        return entries;
    }

    private static bool IsValidUppercaseSha256(string sha256)
    {
        if (string.IsNullOrEmpty(sha256) || sha256.Length != 64)
            return false;

        foreach (char c in sha256)
        {
            bool isHexUpper = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
            if (!isHexUpper)
                return false;
        }
        return true;
    }

    private static void ValidateManifestRelativePath(string relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            throw new InvalidDataException("Manifest relative path cannot be empty.");
        if (relPath.StartsWith('/') || relPath.EndsWith('/') || relPath.Contains('\\') || relPath.Contains(':') || relPath.Contains('\0'))
            throw new InvalidDataException($"Unsafe manifest relative path: '{relPath}'.");

        var invalidChars = Path.GetInvalidFileNameChars();
        var segments = relPath.Split('/');
        foreach (var seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..")
                throw new InvalidDataException($"Unsafe path segment in manifest path: '{relPath}'.");
            if (seg.EndsWith(' ') || seg.EndsWith('.'))
                throw new InvalidDataException($"Unsafe trailing dot/space in manifest path: '{relPath}'.");
            if (seg.IndexOfAny(invalidChars) >= 0)
                throw new InvalidDataException($"Invalid filename character in manifest path: '{relPath}'.");

            var stem = seg.Split('.')[0];
            if (ReservedDosNames.Contains(stem))
                throw new InvalidDataException($"Reserved DOS device name in manifest path: '{relPath}'.");
        }
    }

    private readonly record struct OpenVersionDirResult(bool Exists, SafeFileHandle? Handle, string? CanonicalPath, string? Error);

    private static OpenVersionDirResult TryOpenVerifiedVersionDirectory(string versionDirPath)
        => TryOpenVerifiedDirectory(versionDirPath, VersionTrailingSegments, minSegmentCount: 1, "residual OneDrive cleanup", rejectTraversalSegments: false);

    private static OpenVersionDirResult TryOpenVerifiedSetupLogsDirectory(string setupLogsDirPath)
        => TryOpenVerifiedDirectory(setupLogsDirPath, SetupLogsTrailingSegments, minSegmentCount: 5, "OneDrive setup log cleanup", rejectTraversalSegments: true);

    private static OpenVersionDirResult TryOpenVerifiedDirectory(
        string dirPath,
        string[] requiredTrailingSegments,
        int minSegmentCount,
        string operationLabel,
        bool rejectTraversalSegments)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return new OpenVersionDirResult(false, null, null, $"Target directory path for {operationLabel} is empty.");

        if (dirPath.StartsWith(@"\\", StringComparison.Ordinal))
            return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel} on UNC/device path '{dirPath}'.");

        if (rejectTraversalSegments)
        {
            if (dirPath.Length < 4 || !char.IsAsciiLetter(dirPath[0]) || dirPath[1] != ':' || dirPath[2] != '\\' || dirPath.Contains('/'))
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel} on unsafe or relative path '{dirPath}'.");

            foreach (var rawSeg in dirPath[3..].TrimEnd('\\').Split('\\'))
            {
                if (string.IsNullOrEmpty(rawSeg) || rawSeg == "." || rawSeg == "..")
                    return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel} on unsafe path '{dirPath}'.");
            }
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(dirPath).TrimEnd('\\');
        }
        catch (Exception ex)
        {
            return new OpenVersionDirResult(true, null, null, $"Invalid directory path for {operationLabel} '{dirPath}': {ex.Message}");
        }

        if (fullPath.Length < 4 || !char.IsAsciiLetter(fullPath[0]) || fullPath[1] != ':' || fullPath[2] != '\\')
            return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel} on non-drive path '{fullPath}'.");

        var segments = fullPath[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (!HasRequiredTrailingSegments(segments, requiredTrailingSegments, minSegmentCount))
        {
            var expectedSuffix = string.Join('\\', requiredTrailingSegments);
            return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: target folder must be '{expectedSuffix}', got '{fullPath}'.");
        }

        // Verify drive root first.
        var driveRoot = fullPath[..3];
        string prevCanonical;
        using (var rootHandle = CreateFileW(
            ToExtendedPath(driveRoot),
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero))
        {
            if (rootHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    return new OpenVersionDirResult(false, null, null, null);
                return new OpenVersionDirResult(true, null, null, $"Cannot inspect drive root '{driveRoot}' (Win32 error {err}).");
            }

            if (!TryGetBasicInfo(rootHandle, out var rootInfo, out int rootInfoErr))
                return new OpenVersionDirResult(true, null, null, $"Cannot query drive root '{driveRoot}' attributes (Win32 error {rootInfoErr}).");

            if ((rootInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: reparse point detected at '{driveRoot}'.");

            if ((rootInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: expected directory at '{driveRoot}'.");

            if (!TryGetFinalPathName(rootHandle, out var rootCanonical, out int rootFpErr))
                return new OpenVersionDirResult(true, null, null, $"Cannot verify canonical path of '{driveRoot}' (Win32 error {rootFpErr}).");

            prevCanonical = rootCanonical.TrimEnd('\\');
        }

        // Walk every ancestor component down to the target directory without ever following a reparse point.
        var displayPath = fullPath[..2];
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            displayPath = displayPath + "\\" + seg;
            var candidatePath = prevCanonical + "\\" + seg;

            var handle = CreateFileW(
                candidatePath,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    return new OpenVersionDirResult(false, null, null, null);
                return new OpenVersionDirResult(true, null, null, $"Cannot inspect directory '{displayPath}' (Win32 error {err}).");
            }

            if (!TryGetBasicInfo(handle, out var basicInfo, out int basicErr))
            {
                handle.Dispose();
                return new OpenVersionDirResult(true, null, null, $"Cannot query attributes of '{displayPath}' (Win32 error {basicErr}).");
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                handle.Dispose();
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: reparse point detected at '{displayPath}'.");
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                handle.Dispose();
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: expected directory at '{displayPath}'.");
            }

            if (!TryGetFinalPathName(handle, out var curCanonicalRaw, out int fpErr))
            {
                handle.Dispose();
                return new OpenVersionDirResult(true, null, null, $"Cannot verify canonical path of '{displayPath}' (Win32 error {fpErr}).");
            }

            var curCanonical = curCanonicalRaw.TrimEnd('\\');
            int lastSlash = curCanonical.LastIndexOf('\\');
            if (lastSlash <= 0 || !string.Equals(curCanonical[..lastSlash], prevCanonical, StringComparison.OrdinalIgnoreCase))
            {
                handle.Dispose();
                return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: resolved path mismatch at '{displayPath}' (possible link or path race).");
            }

            if (i == segments.Length - 1)
            {
                var canonicalWithoutPrefix = curCanonical.StartsWith(@"\\?\", StringComparison.Ordinal) ? curCanonical[4..] : curCanonical;
                var canonicalSegments = canonicalWithoutPrefix.Length > 3
                    ? canonicalWithoutPrefix[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries)
                    : [];
                if (!HasRequiredTrailingSegments(canonicalSegments, requiredTrailingSegments, minSegmentCount))
                {
                    handle.Dispose();
                    var expectedSuffix = string.Join('\\', requiredTrailingSegments);
                    return new OpenVersionDirResult(true, null, null, $"Refusing {operationLabel}: canonical target folder '{curCanonical}' does not match '{expectedSuffix}'.");
                }

                return new OpenVersionDirResult(true, handle, curCanonical, null);
            }

            handle.Dispose();
            prevCanonical = curCanonical;
        }

        return new OpenVersionDirResult(false, null, null, null);
    }

    private static bool HasRequiredTrailingSegments(string[] segments, string[] requiredTrailingSegments, int minSegmentCount)
    {
        if (segments.Length < minSegmentCount || segments.Length < requiredTrailingSegments.Length)
            return false;

        int offset = segments.Length - requiredTrailingSegments.Length;
        for (int i = 0; i < requiredTrailingSegments.Length; i++)
        {
            if (!string.Equals(segments[offset + i], requiredTrailingSegments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private readonly record struct SubdirCheckResult(bool NotFound, bool NonDirectoryEncountered, bool IsReparsePoint, string? CanonicalParentPath, string? Error);

    private static SubdirCheckResult VerifyIntermediateSubdirectories(string canonicalVersionDir, string[] pathParts, string entryRelativePath)
    {
        var currentCanonical = canonicalVersionDir;
        var currentRel = "";

        for (int i = 0; i < pathParts.Length - 1; i++)
        {
            var seg = pathParts[i];
            currentRel = string.IsNullOrEmpty(currentRel) ? seg : currentRel + "/" + seg;
            var expectedSubPath = currentCanonical + "\\" + seg;

            using var subHandle = CreateFileW(
                expectedSubPath,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_ALL,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (subHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)
                    return new SubdirCheckResult(NotFound: true, NonDirectoryEncountered: false, IsReparsePoint: false, null, null);

                return new SubdirCheckResult(false, false, false, null,
                    $"Cannot inspect residual OneDrive subdirectory '{currentRel}' for '{entryRelativePath}' (Win32 error {err}).");
            }

            if (!TryGetBasicInfo(subHandle, out var basicInfo, out int basicErr))
            {
                return new SubdirCheckResult(false, false, false, null,
                    $"Cannot query attributes of residual OneDrive subdirectory '{currentRel}' (Win32 error {basicErr}).");
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                return new SubdirCheckResult(false, false, IsReparsePoint: true, null,
                    $"Refusing residual OneDrive path '{entryRelativePath}': reparse point detected at subdirectory '{currentRel}'.");
            }

            if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
            {
                return new SubdirCheckResult(false, NonDirectoryEncountered: true, false, null, null);
            }

            if (!TryGetFinalPathName(subHandle, out var actualSubCanonicalRaw, out int fpErr))
            {
                return new SubdirCheckResult(false, false, false, null,
                    $"Cannot verify canonical path of residual OneDrive subdirectory '{currentRel}' (Win32 error {fpErr}).");
            }

            var actualSubCanonical = actualSubCanonicalRaw.TrimEnd('\\');
            if (!string.Equals(actualSubCanonical, expectedSubPath, StringComparison.OrdinalIgnoreCase))
            {
                return new SubdirCheckResult(false, false, IsReparsePoint: true, null,
                    $"Refusing residual OneDrive path '{entryRelativePath}': subdirectory '{currentRel}' resolved path mismatch (possible link or path race).");
            }

            currentCanonical = actualSubCanonical;
        }

        return new SubdirCheckResult(false, false, false, currentCanonical, null);
    }

    private static string? ComputeExactSha256FromHandle(SafeFileHandle handle, long expectedSize, byte[] buffer)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long offset = 0;

        while (offset < expectedSize)
        {
            int toRead = (int)Math.Min(buffer.Length, expectedSize - offset);
            int read = RandomAccess.Read(handle, buffer.AsSpan(0, toRead), offset);
            if (read <= 0)
                return null; // File is shorter than expectedSize

            hasher.AppendData(buffer, 0, read);
            offset += read;
        }

        // Verify exact EOF (file did not grow past expectedSize).
        Span<byte> eofProbe = stackalloc byte[1];
        if (RandomAccess.Read(handle, eofProbe, offset) != 0)
            return null;

        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    private static void TryDeleteEmptyVerifiedDirectory(string expectedCanonicalDirPath)
    {
        using var dirHandle = CreateFileW(
            expectedCanonicalDirPath,
            FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | DELETE,
            0,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (dirHandle.IsInvalid)
            return;

        if (!TryGetBasicInfo(dirHandle, out var basicInfo, out _))
            return;

        if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            return;

        if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
            return;

        if (!TryGetFinalPathName(dirHandle, out var actualFinalRaw, out _))
            return;

        if (!string.Equals(actualFinalRaw.TrimEnd('\\'), expectedCanonicalDirPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return;

        if ((basicInfo.FileAttributes & FILE_ATTRIBUTE_READONLY) != 0)
            TryClearReadOnlyAttribute(dirHandle, basicInfo.FileAttributes, out _);

        // Non-recursive delete via open handle; kernel returns ERROR_DIR_NOT_EMPTY if any file/subdir remains.
        if (!TryDeleteOpenHandle(dirHandle, out int err) && err == ERROR_DIR_NOT_EMPTY)
            return;
    }

    private static bool TryClearReadOnlyAttribute(SafeFileHandle handle, uint currentAttributes, out int win32Error)
    {
        uint newAttrs = currentAttributes & ~FILE_ATTRIBUTE_READONLY;
        if (newAttrs == 0)
            newAttrs = FILE_ATTRIBUTE_NORMAL;

        var update = new FILE_BASIC_INFO
        {
            CreationTime = 0,
            LastAccessTime = 0,
            LastWriteTime = 0,
            ChangeTime = 0,
            FileAttributes = newAttrs
        };

        if (SetFileInformationByHandle(handle, FileBasicInfo, ref update, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static bool TryDeleteOpenHandle(SafeFileHandle handle, out int win32Error)
    {
        var dispEx = new FILE_DISPOSITION_INFO_EX
        {
            Flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
        };

        if (SetFileInformationByHandle(handle, FileDispositionInfoEx, ref dispEx, (uint)Unsafe.SizeOf<FILE_DISPOSITION_INFO_EX>()))
        {
            win32Error = 0;
            return true;
        }

        int exErr = Marshal.GetLastWin32Error();
        if (exErr is not ERROR_INVALID_PARAMETER and not ERROR_NOT_SUPPORTED and not ERROR_INVALID_FUNCTION)
        {
            win32Error = exErr;
            return false;
        }

        var disp = new FILE_DISPOSITION_INFO { DeleteFile = 1 };
        if (SetFileInformationByHandle(handle, FileDispositionInfo, ref disp, (uint)Unsafe.SizeOf<FILE_DISPOSITION_INFO>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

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

    private static bool TryGetStandardInfo(SafeFileHandle handle, out FILE_STANDARD_INFO info, out int win32Error)
    {
        if (GetFileInformationByHandleEx(handle, FileStandardInfo, out info, (uint)Unsafe.SizeOf<FILE_STANDARD_INFO>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static bool TryCheckOnlyDefaultDataStream(SafeFileHandle handle, out bool hasExtraStreams, out int win32Error)
    {
        hasExtraStreams = false;
        const int initialBufferSize = 4096;
        const int maxBufferSize = 1024 * 1024;
        int bufferSize = initialBufferSize;

        while (true)
        {
            var buffer = new byte[bufferSize];
            if (!GetFileInformationByHandleEx(handle, FileStreamInfo, buffer, (uint)buffer.Length))
            {
                int err = Marshal.GetLastWin32Error();
                if (err is ERROR_MORE_DATA or ERROR_INSUFFICIENT_BUFFER && bufferSize < maxBufferSize)
                {
                    bufferSize = Math.Min(bufferSize * 2, maxBufferSize);
                    continue;
                }

                win32Error = err;
                return false;
            }

            return TryParseStreamInfoBuffer(buffer, out hasExtraStreams, out win32Error);
        }
    }

    private static bool TryParseStreamInfoBuffer(byte[] buffer, out bool hasExtraStreams, out int win32Error)
    {
        hasExtraStreams = false;
        const int headerSize = 24;
        int offset = 0;
        int defaultDataStreamCount = 0;

        while (true)
        {
            if (offset < 0 || buffer.Length - offset < headerSize)
            {
                win32Error = ERROR_INVALID_DATA;
                return false;
            }

            uint nextEntryOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4));
            uint streamNameLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 4, 4));

            if (streamNameLength == 0 || (streamNameLength & 1) != 0 || streamNameLength > (uint)(buffer.Length - offset - headerSize))
            {
                win32Error = ERROR_INVALID_DATA;
                return false;
            }

            var streamName = Encoding.Unicode.GetString(buffer, offset + headerSize, (int)streamNameLength);
            if (!string.Equals(streamName, "::$DATA", StringComparison.OrdinalIgnoreCase))
            {
                hasExtraStreams = true;
                win32Error = 0;
                return true;
            }

            defaultDataStreamCount++;
            if (defaultDataStreamCount > 1)
            {
                hasExtraStreams = true;
                win32Error = 0;
                return true;
            }

            if (nextEntryOffset == 0)
                break;

            uint minNextOffset = (uint)(headerSize + (int)streamNameLength);
            if (nextEntryOffset < minNextOffset || nextEntryOffset > (uint)(buffer.Length - offset))
            {
                win32Error = ERROR_INVALID_DATA;
                return false;
            }

            offset += (int)nextEntryOffset;
        }

        if (defaultDataStreamCount != 1)
        {
            win32Error = ERROR_INVALID_DATA;
            return false;
        }

        win32Error = 0;
        return true;
    }

    private static bool TryGetFinalPathName(SafeFileHandle handle, out string finalPath, out int win32Error)
    {
        var buffer = new char[512];
        uint len = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (len == 0)
        {
            win32Error = Marshal.GetLastWin32Error();
            finalPath = "";
            return false;
        }

        if (len >= buffer.Length)
        {
            buffer = new char[len + 1];
            len = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (len == 0 || len >= buffer.Length)
            {
                win32Error = Marshal.GetLastWin32Error();
                finalPath = "";
                return false;
            }
        }

        win32Error = 0;
        finalPath = new string(buffer, 0, (int)len);
        return true;
    }

    private static string ToExtendedPath(string fullDrivePath)
        => fullDrivePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullDrivePath : @"\\?\" + fullDrivePath;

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
    private struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_DISPOSITION_INFO
    {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_DISPOSITION_INFO_EX
    {
        public uint Flags;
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
        out FILE_STANDARD_INFO lpFileInformation,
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
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FILE_BASIC_INFO lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FILE_DISPOSITION_INFO lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FILE_DISPOSITION_INFO_EX lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);
}
