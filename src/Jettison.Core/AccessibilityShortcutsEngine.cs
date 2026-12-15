using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core;

public static class AccessibilityShortcutsEngine
{
    public const string ItemId = "ui.hide-accessibility-shortcuts";
    public const string ItemKind = "accessibility-shortcuts";
    public const string RollbackMethodName = "RestoreAccessibilityShortcuts";
    public const string DisplayDirectoryPath = @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Accessibility";
    public const int MaxShortcutFileBytes = 256 * 1024;

    public static readonly IReadOnlyList<string> TargetFileNames =
    [
        "LiveCaptions.lnk",
        "Magnify.lnk",
        "Narrator.lnk",
        "On-Screen Keyboard.lnk",
        "VoiceAccess.lnk"
    ];

    private static readonly Dictionary<string, (string CanonicalName, string System32Exe)> TargetSpecs =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["LiveCaptions.lnk"] = ("LiveCaptions.lnk", "LiveCaptions.exe"),
            ["Magnify.lnk"] = ("Magnify.lnk", "magnify.exe"),
            ["Narrator.lnk"] = ("Narrator.lnk", "narrator.exe"),
            ["On-Screen Keyboard.lnk"] = ("On-Screen Keyboard.lnk", "osk.exe"),
            ["VoiceAccess.lnk"] = ("VoiceAccess.lnk", "VoiceAccess.exe")
        };

    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    private const uint FILE_READ_DATA = 0x00000001, FILE_READ_ATTRIBUTES = 0x00000080, FILE_WRITE_ATTRIBUTES = 0x00000100;
    private const uint FILE_SHARE_READ = 0x00000001, FILE_SHARE_NO_DELETE = 0x00000003, FILE_SHARE_ALL = 0x00000007;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_HIDDEN = 0x00000002, FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080, FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    private const uint ModifiableAttributeMask = 0x00023127; // RO|Hidden|System|Archive|Temp|Offline|NotContentIndexed|NoScrubData
    private const uint OpenNoFollowFlags = 0x02200000; // FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT
    private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
    private const int FileBasicInfo = 0, FileStandardInfo = 1;
    private const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3;
    private const uint SLGP_RAWPATH = 0x00000004, LnkFlagHasDarwinId = 0x00001000;

    public static string DisplayFilePath(string fileName) => Path.Combine(DisplayDirectoryPath, fileName);

    public static string GetAccessibilityDirPath()
        => GetAccessibilityDirPath(Environment.GetFolderPath(Environment.SpecialFolder.Programs));

    internal static string GetAccessibilityDirPath(string programsDirectory)
    {
        if (string.IsNullOrWhiteSpace(programsDirectory))
            throw new InvalidOperationException("Current user's Start Menu Programs directory path is unavailable.");
        if (programsDirectory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing UNC or device path for Start Menu Programs directory.");

        var full = Path.GetFullPath(programsDirectory).TrimEnd('\\');
        if (full.Length < 4 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            throw new InvalidOperationException("Start Menu Programs directory must reside on a local drive.");

        return Path.Combine(full, "Accessibility");
    }

    public static bool TryGetCanonicalTargetFileName(string? fileName, out string canonicalName)
    {
        canonicalName = "";
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.IndexOfAny(['\\', '/', ':', '\0']) >= 0
            || !TargetSpecs.TryGetValue(fileName, out var spec))
            return false;

        canonicalName = spec.CanonicalName;
        return true;
    }

    public static string ComputeSha256(ReadOnlySpan<byte> bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static AccessibilityShortcutsState Scan() => ScanDirectory(GetAccessibilityDirPath());

    internal static AccessibilityShortcutsState ScanDirectory(string dirPath)
    {
        var open = TryOpenVerifiedDirectory(dirPath, lockLeafNoDelete: false);
        using var dirHandle = open.Handle;

        if (open.Error is not null)
        {
            return new AccessibilityShortcutsState
            {
                Status = open.IsReparsePoint ? "ReparsePoint" : "Error",
                DirectoryExists = open.Exists,
                HasReparsePoint = open.IsReparsePoint,
                Compliant = false,
                Note = open.Error
            };
        }

        if (!open.Exists || dirHandle is null || open.CanonicalPath is null)
        {
            return new AccessibilityShortcutsState
            {
                Status = "AlreadyHidden",
                DirectoryExists = false,
                MissingCount = TargetFileNames.Count,
                Files = TargetFileNames.Select(n => new AccessibilityShortcutScanEntry
                {
                    FileName = n, Exists = false, Status = "Missing", Note = "Shortcut is absent."
                }).ToList(),
                Compliant = true,
                Note = "Current-user Start Menu Accessibility folder does not exist; nothing to hide."
            };
        }

        var systemDir = GetNormalizedSystemDirectory();
        var entries = new List<AccessibilityShortcutScanEntry>(TargetFileNames.Count);
        int ready = 0, alreadyHidden = 0, missing = 0, skippedCustom = 0;
        bool hasReparse = false;
        var unsafeNotes = new List<string>();

        foreach (var fileName in TargetFileNames)
        {
            using var t = InspectForApply(open.CanonicalPath, systemDir, fileName, writeAttributes: false);
            switch (t.Status)
            {
                case "Missing": missing++; break;
                case "SkippedCustom": skippedCustom++; break;
                case "AlreadyHidden": alreadyHidden++; break;
                case "ReadyToHide": ready++; break;
                default:
                    if (t.Status == "ReparsePoint") hasReparse = true;
                    unsafeNotes.Add(t.Note ?? $"Unsafe target '{fileName}' ({t.Status}).");
                    break;
            }

            entries.Add(new AccessibilityShortcutScanEntry
            {
                FileName = fileName,
                Exists = t.Status != "Missing",
                Status = t.Status,
                Attributes = t.HasAttributes ? t.Attributes : null,
                SizeBytes = t.SizeBytes,
                Sha256 = t.Sha256,
                Note = t.Note
            });
        }

        bool unsafeFound = unsafeNotes.Count > 0;
        return new AccessibilityShortcutsState
        {
            Status = unsafeFound ? (hasReparse ? "ReparsePoint" : "Error") : (ready == 0 ? "AlreadyHidden" : "ReadyToHide"),
            DirectoryExists = true,
            HasReparsePoint = hasReparse,
            ReadyToHideCount = ready,
            AlreadyHiddenCount = alreadyHidden,
            MissingCount = missing,
            SkippedCustomCount = skippedCustom,
            Files = entries,
            Compliant = !unsafeFound && ready == 0,
            Note = unsafeFound ? string.Join(" ", unsafeNotes) : BuildSummaryNote(ready, alreadyHidden, missing, skippedCustom)
        };
    }

    public static AppliedAccessibilityShortcutsRecord Apply(Action<AppliedAccessibilityShortcutsRecord>? beforeChange = null)
        => ApplyDirectory(GetAccessibilityDirPath(), beforeChange);

    internal static AppliedAccessibilityShortcutsRecord ApplyDirectory(string dirPath, Action<AppliedAccessibilityShortcutsRecord>? beforeChange = null)
    {
        var open = TryOpenVerifiedDirectory(dirPath, lockLeafNoDelete: true);
        using var dirHandle = open.Handle;

        if (open.Error is not null)
            throw new InvalidOperationException(open.Error);

        if (!open.Exists || dirHandle is null || open.CanonicalPath is null)
        {
            return new AppliedAccessibilityShortcutsRecord
            {
                Changed = false,
                Status = "AlreadyCompliant",
                Reason = "Current-user Start Menu Accessibility folder does not exist; nothing to hide.",
                MissingCount = TargetFileNames.Count,
                Files = TargetFileNames.Select(n => new AppliedAccessibilityShortcutEntry
                {
                    FileName = n, ExistedBefore = false, Modified = false, Status = "Missing"
                }).ToList()
            };
        }

        var systemDir = GetNormalizedSystemDirectory();
        var staged = new List<(SafeFileHandle Handle, AppliedAccessibilityShortcutEntry Entry, uint BeforeAttrs)>(TargetFileNames.Count);
        var entries = new List<AppliedAccessibilityShortcutEntry>(TargetFileNames.Count);
        int alreadyHidden = 0, missing = 0, skippedCustom = 0;

        try
        {
            // Preflight all 5 canonical shortcuts before setting Hidden on any of them.
            foreach (var fileName in TargetFileNames)
            {
                var t = InspectForApply(open.CanonicalPath, systemDir, fileName, writeAttributes: true);
                if (t.Status is not ("Missing" or "SkippedCustom" or "AlreadyHidden" or "ReadyToHide"))
                {
                    var err = t.Note ?? $"Refusing to modify '{fileName}' ({t.Status}).";
                    t.Dispose();
                    throw new InvalidOperationException(err);
                }

                if (t.Status == "ReadyToHide")
                {
                    var entry = new AppliedAccessibilityShortcutEntry
                    {
                        FileName = fileName,
                        ExistedBefore = true,
                        Modified = true,
                        Status = "Hidden",
                        SizeBytes = t.SizeBytes,
                        Sha256 = t.Sha256,
                        BeforeAttributes = t.Attributes
                    };
                    entries.Add(entry);
                    staged.Add((t.DetachHandle(), entry, t.Attributes));
                    continue;
                }

                t.Dispose();
                if (t.Status == "Missing") missing++;
                else if (t.Status == "AlreadyHidden") alreadyHidden++;
                else skippedCustom++;

                entries.Add(new AppliedAccessibilityShortcutEntry
                {
                    FileName = fileName,
                    ExistedBefore = t.Status != "Missing",
                    Modified = false,
                    Status = t.Status,
                    SizeBytes = t.SizeBytes,
                    Sha256 = t.Sha256,
                    BeforeAttributes = t.HasAttributes ? t.Attributes : null,
                    AfterAttributes = t.HasAttributes ? t.Attributes : null
                });
            }

            if (staged.Count == 0)
            {
                return new AppliedAccessibilityShortcutsRecord
                {
                    Changed = false,
                    Status = "AlreadyCompliant",
                    Reason = BuildSummaryNote(0, alreadyHidden, missing, skippedCustom),
                    AlreadyHiddenCount = alreadyHidden,
                    MissingCount = missing,
                    SkippedCustomCount = skippedCustom,
                    Files = entries
                };
            }

            var modifiedSoFar = new List<(SafeFileHandle Handle, uint BeforeAttrs)>(staged.Count);
            var includedPending = new HashSet<AppliedAccessibilityShortcutEntry>(ReferenceEqualityComparer.Instance);
            try
            {
                foreach (var (handle, entry, beforeAttrs) in staged)
                {
                    uint desired = (beforeAttrs & ModifiableAttributeMask) | FILE_ATTRIBUTE_HIDDEN;
                    includedPending.Add(entry);
                    if (beforeChange is not null)
                    {
                        var snapshotFiles = new List<AppliedAccessibilityShortcutEntry>(entries.Count);
                        foreach (var item in entries)
                        {
                            if (!item.Modified)
                            {
                                snapshotFiles.Add(CloneEntry(item));
                            }
                            else if (includedPending.Contains(item))
                            {
                                var clone = CloneEntry(item);
                                if (ReferenceEquals(item, entry))
                                {
                                    clone.Status = "PendingVerification";
                                    clone.AfterAttributes = desired;
                                }
                                snapshotFiles.Add(clone);
                            }
                        }

                        beforeChange(new AppliedAccessibilityShortcutsRecord
                        {
                            Changed = true,
                            Status = "PendingVerification",
                            HiddenCount = includedPending.Count,
                            AlreadyHiddenCount = alreadyHidden,
                            MissingCount = missing,
                            SkippedCustomCount = skippedCustom,
                            Files = snapshotFiles
                        });
                    }

                    if (!TrySetAttributes(handle, desired, out int setErr))
                        throw new Win32Exception(setErr, $"Failed to set Hidden attribute on '{entry.FileName}' (Win32 error {setErr}).");
                    if (!TryGetBasicInfo(handle, out var after, out int vErr))
                        throw new Win32Exception(vErr, $"Failed to verify attributes on '{entry.FileName}' (Win32 error {vErr}).");
                    if ((after.FileAttributes & FILE_ATTRIBUTE_HIDDEN) == 0)
                        throw new InvalidOperationException($"Verification failed: Hidden attribute was not set on '{entry.FileName}'.");

                    entry.AfterAttributes = after.FileAttributes;
                    modifiedSoFar.Add((handle, beforeAttrs));
                }
            }
            catch
            {
                foreach (var (handle, beforeAttrs) in modifiedSoFar)
                {
                    try { TrySetAttributes(handle, NormalizeForWrite(beforeAttrs), out _); } catch { }
                }
                throw;
            }
        }
        finally
        {
            foreach (var (handle, _, _) in staged) handle.Dispose();
        }

        return new AppliedAccessibilityShortcutsRecord
        {
            Changed = true,
            Status = "Applied",
            HiddenCount = staged.Count,
            AlreadyHiddenCount = alreadyHidden,
            MissingCount = missing,
            SkippedCustomCount = skippedCustom,
            Files = entries
        };
    }

    public static RollbackItemResult Rollback(AppliedItemRecord rec, bool dryRun, bool force = false)
        => RollbackDirectory(rec, GetAccessibilityDirPath(), dryRun, force);

    internal static RollbackItemResult RollbackDirectory(AppliedItemRecord rec, string dirPath, bool dryRun, bool force = false)
    {
        var snap = rec.AccessibilityShortcutsRecord;
        if (!rec.Changed)
            return MakeRollbackResult(rec, "SkippedUnchanged", snap?.Reason ?? rec.Reason ?? "Accessibility shortcuts were not modified during Apply.");
        if (snap is null || !snap.Changed || snap.Files is null || snap.Files.Count == 0)
            return MakeRollbackResult(rec, "Conflict", "Snapshot is missing recorded Accessibility shortcut metadata; refusing to modify even with --force.");

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<(AppliedAccessibilityShortcutEntry Entry, string CanonicalName)>(snap.Files.Count);
        int modifiedInSnap = 0;

        foreach (var entry in snap.Files)
        {
            if (!TryGetCanonicalTargetFileName(entry.FileName, out var canonicalName))
                return MakeRollbackResult(rec, "Conflict", $"Snapshot contains an unauthorized or invalid shortcut name '{entry.FileName}'; refusing to modify even with --force.");
            if (!seenNames.Add(canonicalName))
                return MakeRollbackResult(rec, "Conflict", $"Snapshot contains duplicate shortcut entry '{canonicalName}'; refusing to modify even with --force.");

            if (entry.Modified)
            {
                modifiedInSnap++;
                if (!entry.ExistedBefore || !IsValidHexSha256(entry.Sha256)
                    || !entry.BeforeAttributes.HasValue || !entry.AfterAttributes.HasValue)
                    return MakeRollbackResult(rec, "Conflict", $"Snapshot metadata for '{canonicalName}' is incomplete or invalid; refusing to modify even with --force.");

                uint beforeNorm = entry.BeforeAttributes.Value & ModifiableAttributeMask;
                uint afterNorm = entry.AfterAttributes.Value & ModifiableAttributeMask;
                if ((beforeNorm & FILE_ATTRIBUTE_HIDDEN) != 0 || (beforeNorm ^ afterNorm) != FILE_ATTRIBUTE_HIDDEN)
                    return MakeRollbackResult(rec, "Conflict", $"Snapshot for '{canonicalName}' does not describe adding only Hidden; refusing to modify even with --force.");
            }
            validated.Add((entry, canonicalName));
        }

        if (modifiedInSnap == 0)
            return MakeRollbackResult(rec, "Conflict", "Snapshot marked Accessibility shortcuts as changed, but contains no modified shortcuts; refusing to modify even with --force.");

        var open = TryOpenVerifiedDirectory(dirPath, lockLeafNoDelete: !dryRun);
        using var dirHandle = open.Handle;
        if (open.Error is not null)
            return MakeRollbackResult(rec, "Conflict", $"{open.Error} Refusing to modify even with --force.");
        if (!open.Exists || dirHandle is null || open.CanonicalPath is null)
            return MakeRollbackResult(rec, "Conflict", "Current-user Start Menu Accessibility directory no longer exists; refusing to recreate or modify even with --force.");

        var opResults = new List<RollbackOpResult>(validated.Count);
        var toRestore = new List<(SafeFileHandle Handle, string CanonicalName, uint TargetAttrs, uint AppliedAttrs, bool Forced, uint BeforeAttrs, RollbackOpResult OpResult)>(modifiedInSnap);
        bool hasHardConflict = false, hasOverridableConflict = false, anyForced = false;

        try
        {
            foreach (var (entry, canonicalName) in validated)
            {
                var displayPath = DisplayFilePath(canonicalName);
                if (!entry.Modified)
                {
                    opResults.Add(new RollbackOpResult { FullPath = displayPath, Status = "SkippedUnchanged", Message = "Shortcut was not modified during Apply." });
                    continue;
                }

                var raw = OpenVerifiedFile(open.CanonicalPath, canonicalName, writeAttributes: !dryRun);
                if (raw.Status != "Ok")
                {
                    bool exists = raw.Status != "Missing";
                    var msg = exists
                        ? $"{raw.Note ?? $"Unsafe target '{canonicalName}' ({raw.Status})."} Refusing to modify even with --force."
                        : "Shortcut file is missing (deleted or moved after Apply); refusing to recreate even with --force.";
                    raw.Dispose();
                    hasHardConflict = true;
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = displayPath, Status = "Conflict", ForceBlocked = true, ExpectedKind = "FileSha256", ExpectedValue = entry.Sha256,
                        ActualExists = exists, ActualKind = exists ? raw.Status : null, ActualValue = exists ? raw.Status : null, Message = msg
                    });
                    continue;
                }

                if (!string.Equals(raw.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    var actualSha = raw.Sha256;
                    raw.Dispose();
                    hasHardConflict = true;
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = displayPath, Status = "Conflict", ForceBlocked = true, ExpectedKind = "FileSha256", ExpectedValue = entry.Sha256,
                        ActualExists = true, ActualKind = "FileSha256", ActualValue = actualSha,
                        Message = "Shortcut file content changed externally after Apply (SHA-256 mismatch); refusing to modify even with --force."
                    });
                    continue;
                }

                uint beforeNorm = entry.BeforeAttributes!.Value & ModifiableAttributeMask;
                uint afterNorm = entry.AfterAttributes!.Value & ModifiableAttributeMask;
                uint liveNorm = raw.Attributes & ModifiableAttributeMask;

                if (liveNorm == beforeNorm)
                {
                    raw.Dispose();
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = displayPath, Status = "AlreadyRestored", ActualExists = true, ActualKind = "FileAttributes",
                        ActualValue = $"0x{raw.Attributes:X}", RestoredExisted = true, RestoredKind = "FileAttributes",
                        RestoredValue = $"0x{entry.BeforeAttributes.Value:X}", Message = "Shortcut attributes already match the pre-apply snapshot."
                    });
                    continue;
                }

                if (liveNorm != afterNorm && !force)
                {
                    raw.Dispose();
                    hasOverridableConflict = true;
                    opResults.Add(new RollbackOpResult
                    {
                        FullPath = displayPath, Status = "Conflict", ExpectedKind = "FileAttributes", ExpectedValue = $"0x{entry.AfterAttributes.Value:X}",
                        ActualExists = true, ActualKind = "FileAttributes", ActualValue = $"0x{raw.Attributes:X}",
                        Message = $"Shortcut attributes changed externally after Apply (expected 0x{entry.AfterAttributes.Value:X}, actual 0x{raw.Attributes:X}); refusing to overwrite without --force."
                    });
                    continue;
                }

                bool forced = liveNorm != afterNorm && force;
                if (forced) anyForced = true;

                // Defer final Restored/WillRestore status until group validation and verification succeed.
                var pendingOp = new RollbackOpResult
                {
                    FullPath = displayPath,
                    Status = "Pending",
                    ActualExists = true,
                    ActualKind = "FileAttributes",
                    ActualValue = $"0x{raw.Attributes:X}"
                };
                opResults.Add(pendingOp);

                if (dryRun)
                {
                    raw.Dispose();
                    toRestore.Add((new SafeFileHandle(IntPtr.Zero, ownsHandle: false), canonicalName, beforeNorm, afterNorm, forced, entry.BeforeAttributes.Value, pendingOp));
                }
                else
                {
                    toRestore.Add((raw.DetachHandle(), canonicalName, beforeNorm, afterNorm, forced, entry.BeforeAttributes.Value, pendingOp));
                }
            }

            if (hasHardConflict || hasOverridableConflict)
            {
                var blockedMsg = hasHardConflict
                    ? "Not restored because another Accessibility shortcut in this group has a blocking rollback conflict."
                    : "Not restored because another Accessibility shortcut in this group has an attribute rollback conflict (re-run with --force to override).";
                foreach (var (_, _, _, _, _, _, opResult) in toRestore)
                {
                    opResult.Status = "Blocked";
                    opResult.ConflictOverridden = false;
                    opResult.RestoredExisted = false;
                    opResult.RestoredKind = null;
                    opResult.RestoredValue = null;
                    opResult.Message = blockedMsg;
                }

                var note = hasHardConflict
                    ? "One or more Accessibility shortcuts are missing, edited, or replaced by an unsafe entry; refusing to modify even with --force."
                    : "One or more Accessibility shortcut attributes changed externally after Apply; refusing to overwrite without --force.";
                var conflict = MakeRollbackResult(rec, "Conflict", note, opResults);
                conflict.CanForce = !hasHardConflict;
                return conflict;
            }

            if (toRestore.Count == 0)
                return MakeRollbackResult(rec, "AlreadyRestored", "All modified Accessibility shortcuts already match the pre-apply snapshot.", opResults);

            if (dryRun)
            {
                foreach (var (_, _, _, _, forced, beforeAttrs, opResult) in toRestore)
                {
                    opResult.Status = forced ? "WillRestoreForced" : "WillRestore";
                    opResult.ConflictOverridden = forced;
                    opResult.RestoredExisted = true;
                    opResult.RestoredKind = "FileAttributes";
                    opResult.RestoredValue = $"0x{beforeAttrs:X}";
                }

                return MakeRollbackResult(rec, anyForced ? "WillRestoreForced" : "WillRestore", anyForced
                    ? $"Will force-clear Hidden on {toRestore.Count} Accessibility shortcut(s)."
                    : $"Will clear Hidden on {toRestore.Count} Accessibility shortcut(s).", opResults);
            }

            var restoredSoFar = new List<(SafeFileHandle Handle, uint AppliedAttrs)>(toRestore.Count);
            try
            {
                foreach (var (handle, canonicalName, targetAttrs, appliedAttrs, _, _, _) in toRestore)
                {
                    if (!TrySetAttributes(handle, NormalizeForWrite(targetAttrs), out int setErr))
                        throw new Win32Exception(setErr, $"Failed to restore attributes on '{canonicalName}' (Win32 error {setErr}).");
                    if (!TryGetBasicInfo(handle, out var verified, out int vErr))
                        throw new Win32Exception(vErr, $"Failed to verify restored attributes on '{canonicalName}' (Win32 error {vErr}).");
                    if (((verified.FileAttributes ^ targetAttrs) & ModifiableAttributeMask) != 0
                        || (verified.FileAttributes & FILE_ATTRIBUTE_HIDDEN) != 0)
                        throw new InvalidOperationException($"Rollback verification failed for '{canonicalName}' (expected 0x{targetAttrs:X}, actual 0x{verified.FileAttributes:X}).");

                    restoredSoFar.Add((handle, appliedAttrs));
                }

                foreach (var (_, _, _, _, forced, beforeAttrs, opResult) in toRestore)
                {
                    opResult.Status = forced ? "RestoredForced" : "Restored";
                    opResult.ConflictOverridden = forced;
                    opResult.RestoredExisted = true;
                    opResult.RestoredKind = "FileAttributes";
                    opResult.RestoredValue = $"0x{beforeAttrs:X}";
                }
            }
            catch
            {
                foreach (var (handle, appliedAttrs) in restoredSoFar)
                {
                    try { TrySetAttributes(handle, NormalizeForWrite(appliedAttrs), out _); } catch { }
                }
                throw;
            }
        }
        finally
        {
            foreach (var (handle, _, _, _, _, _, _) in toRestore) handle.Dispose();
        }

        return MakeRollbackResult(
            rec,
            anyForced ? "RestoredForced" : "Restored",
            $"Cleared Hidden on {toRestore.Count} Accessibility shortcut(s) (SHA-256 verified).",
            opResults);
    }

    private sealed class InspectedTarget(
        string status, SafeFileHandle? handle, bool hasAttributes, uint attributes,
        byte[]? bytes, long? sizeBytes, string? sha256, string? note) : IDisposable
    {
        private SafeFileHandle? _handle = handle;
        public string Status { get; } = status;
        public bool HasAttributes { get; } = hasAttributes;
        public uint Attributes { get; } = attributes;
        public byte[]? Bytes { get; } = bytes;
        public long? SizeBytes { get; } = sizeBytes;
        public string? Sha256 { get; } = sha256;
        public string? Note { get; } = note;

        public SafeFileHandle DetachHandle()
        {
            var h = _handle ?? throw new InvalidOperationException("No open file handle to detach.");
            _handle = null;
            return h;
        }

        public void Dispose() { _handle?.Dispose(); _handle = null; }
    }

    private readonly record struct OpenDirResult(bool Exists, bool IsReparsePoint, SafeFileHandle? Handle, string? CanonicalPath, string? Error);

    private static InspectedTarget InspectForApply(string canonicalDir, string systemDir, string fileName, bool writeAttributes)
    {
        var raw = OpenVerifiedFile(canonicalDir, fileName, writeAttributes);
        if (raw.Status == "Oversized")
        {
            raw.Dispose();
            return new InspectedTarget("SkippedCustom", null, false, 0, null, null, null, "User replacement skipped (file exceeds maximum .lnk size).");
        }
        if (raw.Status != "Ok")
            return raw;

        var expectedExe = TargetSpecs[fileName].System32Exe;
        if (!IsBuiltInSystem32Shortcut(raw.Bytes!, systemDir, expectedExe, out var customReason))
        {
            var attrs = raw.Attributes; var size = raw.SizeBytes; var sha = raw.Sha256;
            raw.Dispose();
            return new InspectedTarget("SkippedCustom", null, true, attrs, null, size, sha, customReason);
        }

        if ((raw.Attributes & FILE_ATTRIBUTE_HIDDEN) != 0)
        {
            var attrs = raw.Attributes; var size = raw.SizeBytes; var sha = raw.Sha256;
            raw.Dispose();
            return new InspectedTarget("AlreadyHidden", null, true, attrs, null, size, sha, "Built-in shortcut is already hidden.");
        }

        return new InspectedTarget(
            "ReadyToHide", raw.DetachHandle(), true, raw.Attributes, raw.Bytes, raw.SizeBytes, raw.Sha256,
            $"Built-in shortcut targeting System32\\{expectedExe}; ready to mark Hidden.");
    }

    private static OpenDirResult TryOpenVerifiedDirectory(string dirPath, bool lockLeafNoDelete)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return new OpenDirResult(false, false, null, null, "Start Menu Accessibility directory path is empty.");
        if (dirPath.StartsWith(@"\\", StringComparison.Ordinal))
            return new OpenDirResult(true, false, null, null, "Refusing UNC or device path for Start Menu Accessibility directory.");

        string fullPath;
        try { fullPath = Path.GetFullPath(dirPath).TrimEnd('\\'); }
        catch (Exception ex) { return new OpenDirResult(true, false, null, null, $"Invalid Start Menu Accessibility directory path: {ex.Message}"); }

        if (fullPath.Length < 4 || !char.IsAsciiLetter(fullPath[0]) || fullPath[1] != ':' || fullPath[2] != '\\')
            return new OpenDirResult(true, false, null, null, "Start Menu Accessibility directory must reside on a local drive.");

        var segments = fullPath[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return new OpenDirResult(true, false, null, null, "Start Menu Accessibility directory cannot be a drive root.");

        var root = OpenDirSegment(@"\\?\" + fullPath[..3], "drive root", FILE_SHARE_ALL);
        using (root.Handle)
        {
            if (root.Error is not null || !root.Exists || root.CanonicalPath is null)
                return new OpenDirResult(root.Exists, root.IsReparsePoint, null, null, root.Error);
        }

        string prevCanonical = root.CanonicalPath;
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            bool isLeaf = i == segments.Length - 1;
            var cur = OpenDirSegment(prevCanonical + "\\" + seg, $"directory segment '{seg}'", isLeaf && lockLeafNoDelete ? FILE_SHARE_NO_DELETE : FILE_SHARE_ALL);
            if (cur.Error is not null || !cur.Exists || cur.Handle is null || cur.CanonicalPath is null)
            {
                cur.Handle?.Dispose();
                return new OpenDirResult(cur.Exists, cur.IsReparsePoint, null, null, cur.Error);
            }

            int lastSlash = cur.CanonicalPath.LastIndexOf('\\');
            if (lastSlash <= 0
                || !string.Equals(cur.CanonicalPath[..lastSlash], prevCanonical, StringComparison.OrdinalIgnoreCase)
                || (isLeaf && !string.Equals(cur.CanonicalPath[(lastSlash + 1)..], seg, StringComparison.OrdinalIgnoreCase)))
            {
                cur.Handle.Dispose();
                return new OpenDirResult(true, true, null, null, $"Resolved path mismatch at directory segment '{seg}' (possible link or path race).");
            }

            if (isLeaf) return cur;
            cur.Handle.Dispose();
            prevCanonical = cur.CanonicalPath;
        }

        return new OpenDirResult(false, false, null, null, null);
    }

    private static OpenDirResult OpenDirSegment(string path, string label, uint shareMode)
    {
        var handle = CreateFileW(path, FILE_READ_ATTRIBUTES, shareMode, IntPtr.Zero, OPEN_EXISTING, OpenNoFollowFlags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            return err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                ? new OpenDirResult(false, false, null, null, null)
                : new OpenDirResult(true, false, null, null, $"Cannot inspect {label} (Win32 error {err}).");
        }

        if (!TryGetBasicInfo(handle, out var info, out int infoErr))
        {
            handle.Dispose();
            return new OpenDirResult(true, false, null, null, $"Cannot query attributes of {label} (Win32 error {infoErr}).");
        }
        if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            handle.Dispose();
            return new OpenDirResult(true, true, null, null, $"Refusing to traverse reparse point at {label}.");
        }
        if ((info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            handle.Dispose();
            return new OpenDirResult(true, false, null, null, $"Expected directory at {label}, found a non-directory entry.");
        }
        if (!TryGetFinalPathName(handle, out var canonical, out int fpErr))
        {
            handle.Dispose();
            return new OpenDirResult(true, false, null, null, $"Cannot verify canonical path at {label} (Win32 error {fpErr}).");
        }

        return new OpenDirResult(true, false, handle, canonical.TrimEnd('\\'), null);
    }

    private static InspectedTarget OpenVerifiedFile(string canonicalDir, string fileName, bool writeAttributes)
    {
        var expectedPath = canonicalDir + "\\" + fileName;
        uint access = FILE_READ_DATA | FILE_READ_ATTRIBUTES | (writeAttributes ? FILE_WRITE_ATTRIBUTES : 0u);
        var handle = CreateFileW(
            expectedPath, access, writeAttributes ? FILE_SHARE_READ : FILE_SHARE_ALL,
            IntPtr.Zero, OPEN_EXISTING, OpenNoFollowFlags | FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            return err is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                ? new InspectedTarget("Missing", null, false, 0, null, null, null, "Shortcut is absent.")
                : new InspectedTarget("Error", null, false, 0, null, null, null, $"Cannot open '{fileName}' (Win32 error {err}).");
        }

        try
        {
            if (!TryGetBasicInfo(handle, out var basic, out int bErr))
                return Fail(handle, "Error", $"Cannot query attributes of '{fileName}' (Win32 error {bErr}).");
            if ((basic.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return Fail(handle, "ReparsePoint", $"Refusing to traverse reparse point at '{fileName}'.");
            if ((basic.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
                return Fail(handle, "NotAFile", $"Expected file at '{fileName}', found a directory.");
            if (!TryGetFinalPathName(handle, out var finalPath, out int fpErr)
                || !string.Equals(finalPath, expectedPath, StringComparison.OrdinalIgnoreCase))
                return Fail(handle, "ReparsePoint", $"Resolved path mismatch for '{fileName}' (Win32 error {fpErr}).");
            if (!TryGetStandardInfo(handle, out var std, out int sErr))
                return Fail(handle, "Error", $"Cannot query file info for '{fileName}' (Win32 error {sErr}).");
            if (std.Directory != 0)
                return Fail(handle, "NotAFile", $"Expected file at '{fileName}', found a directory.");
            if (std.NumberOfLinks != 1)
                return Fail(handle, "HardLink", $"Refusing to modify '{fileName}': file has {std.NumberOfLinks} hard links.");
            if (std.DeletePending != 0)
                return Fail(handle, "Error", $"Refusing to modify '{fileName}': file is marked for deletion.");
            if (std.EndOfFile < 0 || std.EndOfFile > MaxShortcutFileBytes)
                return Fail(handle, "Oversized", $"Shortcut '{fileName}' exceeds maximum allowed size ({std.EndOfFile} > {MaxShortcutFileBytes} bytes).");

            var bytes = ReadExactBytesFromHandle(handle, (int)std.EndOfFile);
            return new InspectedTarget("Ok", handle, true, basic.FileAttributes, bytes, bytes.Length, ComputeSha256(bytes), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Fail(handle, "Error", $"Failed inspecting '{fileName}': {ex.Message}");
        }

        static InspectedTarget Fail(SafeFileHandle h, string status, string error)
        {
            h.Dispose();
            return new InspectedTarget(status, null, false, 0, null, null, null, error);
        }
    }

    internal static bool IsBuiltInSystem32Shortcut(byte[] bytes, string systemDirectory, string expectedExe, out string reason)
    {
        reason = "";
        if (!TryReadShellLinkTarget(bytes, out var resolvedPath, out var rawPath, out var arguments, out reason))
            return false;
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            reason = "User replacement skipped (shortcut specifies command-line arguments).";
            return false;
        }

        var expectedFull = Path.GetFullPath(Path.Combine(systemDirectory, expectedExe));
        if (string.IsNullOrWhiteSpace(resolvedPath) || !PathsEqual(resolvedPath, expectedFull))
        {
            reason = $"User replacement skipped (target does not match System32\\{expectedExe}).";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(rawPath) && !PathsEqual(Environment.ExpandEnvironmentVariables(rawPath), expectedFull))
        {
            reason = $"User replacement skipped (raw target does not match System32\\{expectedExe}).";
            return false;
        }
        return true;
    }

    internal static bool TryReadShellLinkTarget(
        byte[] bytes, out string resolvedPath, out string rawPath, out string arguments, out string reason)
    {
        resolvedPath = rawPath = arguments = reason = "";
        if (bytes.Length < 76
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4)) != 0x0000004Cu
            || new Guid(bytes.AsSpan(4, 16)) != ShellLinkClsid)
        {
            reason = "User replacement skipped (file is not a valid Windows .lnk shortcut).";
            return false;
        }
        if ((BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20, 4)) & LnkFlagHasDarwinId) != 0)
        {
            reason = "User replacement skipped (MSI advertised shortcut).";
            return false;
        }

        IntPtr memStreamPtr = IntPtr.Zero;
        object? shellLinkObj = null;
        try
        {
            memStreamPtr = SHCreateMemStream(bytes, (uint)bytes.Length);
            if (memStreamPtr == IntPtr.Zero)
            {
                reason = "Unable to allocate memory stream for .lnk inspection.";
                return false;
            }

            shellLinkObj = new ShellLinkComObject();
            ((IPersistStream)shellLinkObj).Load(memStreamPtr);

            var link = (IShellLinkW)shellLinkObj;
            var buf = new StringBuilder(1024);
            if (link.GetPath(buf, buf.Capacity, IntPtr.Zero, 0) != 0)
            {
                reason = "User replacement skipped (shortcut has no local file target).";
                return false;
            }
            resolvedPath = buf.ToString().Trim();

            buf.Clear();
            if (link.GetPath(buf, buf.Capacity, IntPtr.Zero, SLGP_RAWPATH) == 0)
                rawPath = buf.ToString().Trim();

            buf.Clear();
            if (link.GetArguments(buf, buf.Capacity) != 0)
            {
                reason = "User replacement skipped (unable to read shortcut arguments).";
                return false;
            }
            arguments = buf.ToString();
            return true;
        }
        catch (COMException)
        {
            reason = "User replacement skipped (corrupted or unsupported .lnk shortcut).";
            return false;
        }
        finally
        {
            if (shellLinkObj is not null) Marshal.ReleaseComObject(shellLinkObj);
            if (memStreamPtr != IntPtr.Zero) Marshal.Release(memStreamPtr);
        }
    }

    private static string GetNormalizedSystemDirectory() => Path.GetFullPath(Environment.SystemDirectory).TrimEnd('\\');

    private static bool PathsEqual(string candidate, string expectedFull)
    {
        try { return string.Equals(Path.GetFullPath(candidate.Trim().Trim('"')), expectedFull, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static string BuildSummaryNote(int ready, int alreadyHidden, int missing, int skippedCustom)
    {
        var parts = new List<string>(3);
        if (alreadyHidden > 0) parts.Add($"{alreadyHidden} already hidden");
        if (missing > 0) parts.Add($"{missing} absent");
        if (skippedCustom > 0) parts.Add($"{skippedCustom} custom skipped");

        if (ready > 0)
            return parts.Count == 0
                ? $"{ready} of {TargetFileNames.Count} built-in Accessibility shortcut(s) ready to mark Hidden."
                : $"{ready} of {TargetFileNames.Count} built-in Accessibility shortcut(s) ready to mark Hidden ({string.Join(", ", parts)}).";

        return parts.Count == 0
            ? "No built-in Accessibility shortcuts need hiding."
            : $"No built-in Accessibility shortcuts need hiding ({string.Join(", ", parts)}).";
    }

    private static AppliedAccessibilityShortcutEntry CloneEntry(AppliedAccessibilityShortcutEntry entry)
        => new()
        {
            FileName = entry.FileName,
            ExistedBefore = entry.ExistedBefore,
            Modified = entry.Modified,
            Status = entry.Status,
            SizeBytes = entry.SizeBytes,
            Sha256 = entry.Sha256,
            BeforeAttributes = entry.BeforeAttributes,
            AfterAttributes = entry.AfterAttributes
        };

    private static uint NormalizeForWrite(uint attrs)
        => (attrs & ModifiableAttributeMask) is var masked && masked == 0 ? FILE_ATTRIBUTE_NORMAL : masked;

    private static byte[] ReadExactBytesFromHandle(SafeFileHandle handle, int expectedLength)
    {
        var buffer = new byte[expectedLength];
        int totalRead = 0;
        while (totalRead < expectedLength)
        {
            int n = RandomAccess.Read(handle, buffer.AsSpan(totalRead), totalRead);
            if (n <= 0) throw new IOException($"Unexpected EOF while reading shortcut (expected {expectedLength} bytes, read {totalRead}).");
            totalRead += n;
        }
        Span<byte> extra = stackalloc byte[1];
        if (RandomAccess.Read(handle, extra, totalRead) != 0)
            throw new IOException($"Shortcut size changed while reading (expected {expectedLength} bytes).");
        return buffer;
    }

    private static bool IsValidHexSha256(string? sha256)
        => sha256 is { Length: 64 } && sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    private static RollbackItemResult MakeRollbackResult(AppliedItemRecord rec, string status, string note, List<RollbackOpResult>? ops = null)
        => new()
        {
            Id = rec.Id, Title = rec.Title, Category = rec.Category,
            Kind = ItemKind, RollbackMethod = RollbackMethodName, Status = status, Operations = ops, Note = note
        };

    private static bool TryGetBasicInfo(SafeFileHandle handle, out FILE_BASIC_INFO info, out int win32Error)
    {
        bool ok = GetFileInformationByHandleEx(handle, FileBasicInfo, out info, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>());
        win32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    private static bool TryGetStandardInfo(SafeFileHandle handle, out FILE_STANDARD_INFO info, out int win32Error)
    {
        bool ok = GetFileInformationByHandleEx(handle, FileStandardInfo, out info, (uint)Unsafe.SizeOf<FILE_STANDARD_INFO>());
        win32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    private static bool TrySetAttributes(SafeFileHandle handle, uint newAttributes, out int win32Error)
    {
        var update = new FILE_BASIC_INFO { FileAttributes = newAttributes == 0 ? FILE_ATTRIBUTE_NORMAL : newAttributes };
        bool ok = SetFileInformationByHandle(handle, FileBasicInfo, ref update, (uint)Unsafe.SizeOf<FILE_BASIC_INFO>());
        win32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    private static bool TryGetFinalPathName(SafeFileHandle handle, out string finalPath, out int win32Error)
    {
        uint required = GetFinalPathNameByHandleW(handle, null, 0, 0);
        if (required == 0) { finalPath = ""; win32Error = Marshal.GetLastWin32Error(); return false; }

        var buffer = new char[required + 1];
        uint written = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (written == 0 || written >= buffer.Length) { finalPath = ""; win32Error = Marshal.GetLastWin32Error(); return false; }

        finalPath = new string(buffer, 0, (int)written);
        win32Error = 0;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_BASIC_INFO { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO { public long AllocationSize, EndOfFile; public uint NumberOfLinks; public byte DeletePending, Directory; }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLinkComObject { }

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load(IntPtr pStm);
        void Save(IntPtr pStm, [MarshalAs(UnmanagedType.Bool)] bool fClearDirty);
        void GetSizeMax(out ulong pcbSize);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [DllImport("shlwapi.dll", PreserveSig = true)]
    private static extern IntPtr SHCreateMemStream(byte[] pInit, uint cbInit);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FILE_BASIC_INFO lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FILE_STANDARD_INFO lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, ref FILE_BASIC_INFO lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, [Out] char[]? lpszFilePath, uint cchFilePath, uint dwFlags);
}
