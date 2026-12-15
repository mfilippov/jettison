using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Jettison.Core;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Jettison.Tests;

public sealed class ApplyJournalTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _stateDir;
    private readonly List<string> _junctions = [];

    public ApplyJournalTests()
    {
        var guid = Guid.NewGuid().ToString("N")[..10];
        _tempDir = Path.Combine(Path.GetTempPath(), $"jettison-journal-tests-{guid}");
        _stateDir = Path.Combine(_tempDir, "runs");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        for (int i = _junctions.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Directory.Exists(_junctions[i]))
                    Directory.Delete(_junctions[i], recursive: false);
            }
            catch { }
        }

        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData("run-20261215-182952")]
    [InlineData("unit-01")]
    [InlineData("v0.8.0-baseline")]
    [InlineData("run_01")]
    [InlineData("console")]
    [InlineData("nullify")]
    [InlineData("com10")]
    [InlineData("lpt10")]
    [InlineData("my run")]
    public void RunPath_ValidRunIds_ResolvesDirectChild(string runId)
    {
        var expected = Path.Combine(Path.GetFullPath(_stateDir), runId);

        Assert.Equal(expected, ApplyJournal.RunPath(_stateDir, runId));
        Assert.Equal(expected, ApplyJournal.RunPath(_stateDir + "\\", runId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("...")]
    [InlineData("../escape")]
    [InlineData(@"..\escape")]
    [InlineData("sub/run")]
    [InlineData(@"sub\run")]
    [InlineData("/run-1")]
    [InlineData(@"\run-1")]
    [InlineData(@"C:\run-1")]
    [InlineData("C:run-1")]
    [InlineData("run-1:stream")]
    [InlineData("run-1::$DATA")]
    [InlineData("run-1.")]
    [InlineData("run-1..")]
    [InlineData("run-1 ")]
    [InlineData(" run-1")]
    [InlineData("run-1\t")]
    [InlineData("run\r1")]
    [InlineData("run\n1")]
    [InlineData("run\0id")]
    [InlineData("run*1")]
    [InlineData("run?1")]
    [InlineData("run<1")]
    [InlineData("run>1")]
    [InlineData("run|1")]
    [InlineData("run\"1")]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("CON.json")]
    [InlineData("CON .txt")]
    [InlineData("PRN")]
    [InlineData("prn.log")]
    [InlineData("AUX")]
    [InlineData("NUL")]
    [InlineData("nul.json")]
    [InlineData("COM0")]
    [InlineData("COM1")]
    [InlineData("com9.txt")]
    [InlineData("COM\u00B9")]
    [InlineData("LPT0")]
    [InlineData("LPT1")]
    [InlineData("lpt9.bin")]
    [InlineData("LPT\u00B2")]
    [InlineData("CLOCK$")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    public void RunPath_InvalidRunIds_ThrowsArgumentException(string? runId)
    {
        Assert.Throws<ArgumentException>(() => ApplyJournal.RunPath(_stateDir, runId!));
    }

    [Fact]
    public void RunPath_OverlongRunId_ThrowsArgumentException()
    {
        var tooLong = new string('a', 129);
        Assert.Throws<ArgumentException>(() => ApplyJournal.RunPath(_stateDir, tooLong));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\server\share\runs")]
    [InlineData(@"\\?\C:\runs")]
    [InlineData(@"\\.\C:\runs")]
    [InlineData(@"\??\C:\runs")]
    [InlineData("C:")]
    [InlineData("C:relative")]
    [InlineData("runs\0bad")]
    public void RunPath_InvalidStateDir_ThrowsArgumentException(string? stateDir)
    {
        Assert.Throws<ArgumentException>(() => ApplyJournal.RunPath(stateDir!, "run-01"));
    }

    [Fact]
    public void RunPath_RejectsReparsePointsAndNonDirectories()
    {
        var realTarget = Path.Combine(_tempDir, "real-target");
        Directory.CreateDirectory(realTarget);

        // 1. Ancestor of stateDir is a junction
        var ancestorLink = Path.Combine(_tempDir, "ancestor-link");
        CreateDirectoryJunction(ancestorLink, realTarget);
        var stateUnderAncestorLink = Path.Combine(ancestorLink, "runs");
        Assert.Throws<IOException>(() => ApplyJournal.RunPath(stateUnderAncestorLink, "run-01"));

        // 2. stateDir itself is a junction
        var stateLink = Path.Combine(_tempDir, "state-link");
        CreateDirectoryJunction(stateLink, realTarget);
        Assert.Throws<IOException>(() => ApplyJournal.RunPath(stateLink, "run-01"));

        // 3. runDir itself is a junction (protects both ApplyJournal and standalone RunPath before LoadSnapshot)
        Directory.CreateDirectory(_stateDir);
        var runLink = Path.Combine(_stateDir, "run-link");
        CreateDirectoryJunction(runLink, realTarget);
        Assert.Throws<IOException>(() => ApplyJournal.RunPath(_stateDir, "run-link"));
        Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-link"));

        // 4. snapshot.json inside a normal runDir is a reparse point (junction)
        var runWithBadSnap = Path.Combine(_stateDir, "run-snap-link");
        Directory.CreateDirectory(runWithBadSnap);
        var snapJunction = Path.Combine(runWithBadSnap, ApplyJournal.SnapshotFileName);
        CreateDirectoryJunction(snapJunction, realTarget);
        Assert.Throws<IOException>(() => ApplyJournal.RunPath(_stateDir, "run-snap-link"));
        Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-snap-link"));

        // 5. snapshot.json as a file symlink when host privileges allow creating symlinks
        var runWithFileSymlink = Path.Combine(_stateDir, "run-snap-symlink");
        Directory.CreateDirectory(runWithFileSymlink);
        var targetFile = Path.Combine(realTarget, "outside.json");
        File.WriteAllText(targetFile, "{}");
        var snapSymlink = Path.Combine(runWithFileSymlink, ApplyJournal.SnapshotFileName);
        if (TryCreateFileSymbolicLink(snapSymlink, targetFile))
        {
            Assert.Throws<IOException>(() => ApplyJournal.RunPath(_stateDir, "run-snap-symlink"));
            Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-snap-symlink"));
        }

        // 6. runPath exists as a regular file instead of a directory
        var fileAtRunPath = Path.Combine(_stateDir, "run-file");
        File.WriteAllText(fileAtRunPath, "not-a-directory");
        Assert.Throws<IOException>(() => ApplyJournal.RunPath(_stateDir, "run-file"));
    }

    [Fact]
    public void Constructor_CreatesDirectory_HoldsExclusiveLock_AndReleasesOnDispose()
    {
        var expectedRunDir = Path.Combine(_stateDir, "run-lock-01");
        var lockPath = Path.Combine(expectedRunDir, ApplyJournal.LockFileName);

        Assert.False(Directory.Exists(_stateDir));

        using (var journal = new ApplyJournal(_stateDir, "run-lock-01"))
        {
            Assert.Equal(Path.GetFullPath(expectedRunDir), journal.RunDir);
            Assert.Equal(Path.Combine(journal.RunDir, ApplyJournal.SnapshotFileName), journal.SnapshotPath);
            Assert.True(Directory.Exists(journal.RunDir));
            Assert.False(journal.Existing);
            Assert.True(File.Exists(lockPath));

            // Exclusive lock blocks a second journal on the same run ID and raw file opens.
            Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-lock-01"));
            Assert.Throws<IOException>(() =>
            {
                using var _ = File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            });

            // Different run IDs in the same stateDir remain independently lockable.
            using var otherJournal = new ApplyJournal(_stateDir, "run-lock-02");
            Assert.False(otherJournal.Existing);
            Assert.True(Directory.Exists(otherJournal.RunDir));
        }

        // Lock file is deleted and released immediately on Dispose.
        Assert.False(File.Exists(lockPath));

        using var reopened = new ApplyJournal(_stateDir, "run-lock-01");
        Assert.False(reopened.Existing);
        reopened.Dispose();
        reopened.Dispose(); // Idempotent Dispose
        Assert.Throws<ObjectDisposedException>(() => reopened.Save(MakeReport("run-lock-01", reopened.SnapshotPath, false)));
    }

    [Fact]
    public void Constructor_RecoversFromUnheldStaleLockFile()
    {
        var runDir = Path.Combine(_stateDir, "run-stale-lock");
        var lockPath = Path.Combine(runDir, ApplyJournal.LockFileName);
        Directory.CreateDirectory(runDir);
        File.WriteAllText(lockPath, ""); // Simulate unheld lock file left after sudden power loss.

        using (var journal = new ApplyJournal(_stateDir, "run-stale-lock"))
        {
            Assert.False(journal.Existing);
            Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-stale-lock"));
        }

        Assert.False(File.Exists(lockPath));
    }

    [Fact]
    public void Constructor_RejectsReparsePointAtLockFile()
    {
        var realTarget = Path.Combine(_tempDir, "lock-target");
        var targetMarker = Path.Combine(realTarget, "keep.txt");
        Directory.CreateDirectory(realTarget);
        File.WriteAllText(targetMarker, "preserve");

        var runDir = Path.Combine(_stateDir, "run-bad-lock");
        Directory.CreateDirectory(runDir);
        var lockJunction = Path.Combine(runDir, ApplyJournal.LockFileName);
        CreateDirectoryJunction(lockJunction, realTarget);

        Assert.Throws<IOException>(() => new ApplyJournal(_stateDir, "run-bad-lock"));
        Assert.Equal("preserve", File.ReadAllText(targetMarker));
    }

    [Fact]
    public void Save_PersistsAtomically_AllowsMultipleSaves_KeepsExistingFalse_AndLeavesNoTempFiles()
    {
        string runDir;
        string snapPath;

        using (var journal = new ApplyJournal(_stateDir, "run-atomic-01"))
        {
            runDir = journal.RunDir;
            snapPath = journal.SnapshotPath;
            Assert.False(journal.Existing);

            var initialReport = MakeReport("run-atomic-01", snapPath, anyChanged: false, itemIds: ["item.first"]);
            journal.Save(initialReport);

            // Existing must remain false after Save so incremental/final saves in the same run succeed.
            Assert.False(journal.Existing);
            Assert.True(File.Exists(snapPath));
            Assert.Empty(Directory.GetFiles(runDir, "*.tmp"));

            var parsed1 = JsonSerializer.Deserialize(File.ReadAllText(snapPath), JettisonJsonContext.Default.ApplyReport);
            Assert.NotNull(parsed1);
            Assert.Equal("run-atomic-01", parsed1!.RunId);
            Assert.False(parsed1.AnyChanged);
            Assert.Single(parsed1.Items);
            Assert.Equal("item.first", parsed1.Items[0].Id);

            var finalReport = MakeReport("run-atomic-01", snapPath, anyChanged: true, itemIds: ["item.first", "item.second"]);
            journal.Save(finalReport);

            Assert.False(journal.Existing);
            Assert.Empty(Directory.GetFiles(runDir, "*.tmp"));

            var parsed2 = JsonSerializer.Deserialize(File.ReadAllText(snapPath), JettisonJsonContext.Default.ApplyReport);
            Assert.NotNull(parsed2);
            Assert.Equal("run-atomic-01", parsed2!.RunId);
            Assert.True(parsed2.AnyChanged);
            Assert.Equal(2, parsed2.Items.Count);
            Assert.Equal("item.second", parsed2.Items[1].Id);
        }

        // After Dispose, only snapshot.json remains in the run directory.
        var files = Directory.GetFiles(runDir);
        var singleFile = Assert.Single(files);
        Assert.Equal(snapPath, singleFile);
    }

    [Fact]
    public void ExistingSnapshot_SetsExistingTrue_AndSaveFailsClosedWithoutModifyingSnapshot()
    {
        string snapPath;
        using (var first = new ApplyJournal(_stateDir, "run-existing-01"))
        {
            snapPath = first.SnapshotPath;
            Assert.False(first.Existing);
            first.Save(MakeReport("run-existing-01", snapPath, anyChanged: true, itemIds: ["item.original"]));
        }

        var originalBytes = File.ReadAllBytes(snapPath);

        using (var second = new ApplyJournal(_stateDir, "run-existing-01"))
        {
            Assert.True(second.Existing);

            var overwriteAttempt = MakeReport("run-existing-01", snapPath, anyChanged: false, itemIds: ["item.different"]);
            Assert.Throws<InvalidOperationException>(() => second.Save(overwriteAttempt));
            Assert.True(second.Existing);
            Assert.Empty(Directory.GetFiles(second.RunDir, "*.tmp"));
        }

        Assert.Equal(originalBytes, File.ReadAllBytes(snapPath));
    }

    [Fact]
    public void Save_NullReport_ThrowsArgumentNullException()
    {
        using var journal = new ApplyJournal(_stateDir, "run-null-report");
        Assert.Throws<ArgumentNullException>(() => journal.Save(null!));
        Assert.False(journal.Existing);
        Assert.False(File.Exists(journal.SnapshotPath));
    }

    private static ApplyReport MakeReport(string runId, string snapshotPath, bool anyChanged, params string[] itemIds)
    {
        return new ApplyReport
        {
            SchemaVersion = 1,
            Action = "Apply",
            Profile = "recommended",
            RunId = runId,
            Timestamp = "2026-12-15T18:00:00+00:00",
            OS = new OsInfo
            {
                ProductName = "Windows 11 Pro",
                EditionId = "Professional",
                Build = 26300,
                UBR = 9457,
                BuildString = "26300.9457",
                Architecture = "Arm64"
            },
            AnyChanged = anyChanged,
            SnapshotPath = snapshotPath,
            SnapshotAction = "Created",
            Items = itemIds.Select(id => new AppliedItemRecord
            {
                Id = id,
                Title = id,
                Category = "ui",
                Kind = "registry",
                Scope = "CurrentUser",
                Status = anyChanged ? "Applied" : "AlreadyCompliant",
                Changed = anyChanged
            }).ToList()
        };
    }

    private static bool TryCreateFileSymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void CreateDirectoryJunction(string junctionPath, string targetDir)
    {
        Directory.CreateDirectory(junctionPath);
        _junctions.Add(junctionPath);

        var fullTarget = Path.GetFullPath(targetDir).TrimEnd('\\');
        var substituteName = @"\??\" + fullTarget;
        var printName = fullTarget;

        var subBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        ushort reparseDataLength = checked((ushort)(8 + subBytes.Length + 2 + printBytes.Length + 2));

        var buffer = new byte[8 + reparseDataLength];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 0xA0000003u); // IO_REPARSE_TAG_MOUNT_POINT
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), reparseDataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), checked((ushort)subBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), checked((ushort)(subBytes.Length + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_ALL = 0x00000007;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;

        using var handle = CreateFileW(
            junctionPath,
            GENERIC_WRITE,
            FILE_SHARE_ALL,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to open directory for junction: {junctionPath}");

        if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"FSCTL_SET_REPARSE_POINT failed for junction: {junctionPath}");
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
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
