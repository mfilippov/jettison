using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Jettison.Core;

internal static class EdgeTransaction
{
    private const string LegacyOriginalHash = "689CD45C25CD336102EFD6E5A2C864AA9E54BEA996D4E8EC0249302F525F6208";
    private const string LegacyPatchedHash = "35D56887E554DB676B10937AF1ECDBDE5CC7864E18BD09E5F3D4D35BBB1DBF09";
    private const int MaxJournalBytes = 64 + 1 + 64 + 1 + 64 + 1 + 41;

    private static readonly string SystemDir = Environment.SystemDirectory;
    private static readonly string PolicyPath = Path.Combine(SystemDir, "IntegratedServicesRegionPolicySet.json");
    private static readonly string BackupPath = PolicyPath + ".JettisonOriginal";
    private static readonly string PendingPath = PolicyPath + ".JettisonPending";
    private static readonly string TempPath = PolicyPath + ".JettisonTemp";
    private static readonly string LockPath = PolicyPath + ".JettisonLock";

    private readonly record struct PendingJournal(string EdgeVersion, string OriginalHash, string PatchedHash, EdgeRegistration Registration);

    internal static bool Pending => Path.Exists(PendingPath) || Path.Exists(BackupPath) || Path.Exists(TempPath);

    internal static void Start(byte[] original, string region, string edgeVersion)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        if (!IsValidVersion(edgeVersion)) throw new ArgumentException("Invalid Edge version.", nameof(edgeVersion));

        byte[] originalCopy = (byte[])original.Clone();
        string originalHash = ComputeHash(originalCopy);
        byte[] patched = EdgePolicy.Prepare(originalCopy, region);
        if (patched is null || patched.Length == 0) throw new InvalidOperationException("Patched policy is empty.");
        byte[] staged = (byte[])patched.Clone();
        string patchedHash = ComputeHash(staged);
        if (string.Equals(originalHash, patchedHash, StringComparison.Ordinal)) throw new InvalidOperationException("Policy hashes must differ.");

        using var _ = AcquireLock();
        EnsureSafeState();
        if (Pending) throw new InvalidOperationException("Edge transaction already pending.");
        if (!FileHashIs(PolicyPath, originalHash)) throw new InvalidOperationException("Original policy hash mismatch.");
        var registration = EdgeRegistration.Find(edgeVersion) ?? throw new InvalidOperationException("Edge registration changed.");
        ValidateUninstallKey(registration, edgeVersion, deleteNoRemove: false);

        try
        {
            WritePendingJournal(edgeVersion, originalHash, patchedHash, registration);
            WriteStagingFile(staged);
            if (!FileHashIs(TempPath, patchedHash)) throw new IOException("Staging hash verification failed.");
            if (!FileHashIs(PolicyPath, originalHash)) throw new InvalidOperationException("Original policy changed.");
            EdgeFileMove.Rename(false);
            if (Path.Exists(PolicyPath) || !FileHashIs(BackupPath, originalHash)) throw new IOException("Backup verification failed.");
            EnsureNotReparse(TempPath);
            File.Move(TempPath, PolicyPath, overwrite: false);
            if (!FileHashIs(PolicyPath, patchedHash)) throw new IOException("Patched policy verification failed.");
            ValidateUninstallKey(registration, edgeVersion, deleteNoRemove: true);
        }
        catch (Exception ex)
        {
            try { RecoverCore(); }
            catch (Exception recEx) { throw new AggregateException("EdgeTransaction start and recovery failed.", ex, recEx); }
            throw;
        }
    }

    internal static void Recover()
    {
        if (!Pending) return;
        using var _ = AcquireLock();
        RecoverCore();
    }

    private static void RecoverCore()
    {
        if (!Pending) return;
        EnsureSafeState();
        if (!Path.Exists(PendingPath)) throw new InvalidOperationException("Pending journal missing while transaction artifacts exist.");

        PendingJournal? pending = ReadPendingJournal();
        if (pending is null)
        {
            if (Path.Exists(BackupPath) || Path.Exists(TempPath) || !Path.Exists(PolicyPath))
                throw new InvalidOperationException("Empty journal conflict with modified state.");
            File.Delete(PendingPath);
            if (Path.Exists(PendingPath)) throw new IOException("Failed to delete empty journal.");
            return;
        }

        PendingJournal journal = pending.Value;
        if (Path.Exists(BackupPath))
        {
            if (!FileHashIs(BackupPath, journal.OriginalHash)) throw new InvalidOperationException("Backup file hash conflict.");
            if (Path.Exists(PolicyPath))
            {
                if (!FileHashIs(PolicyPath, journal.PatchedHash)) throw new InvalidOperationException("Policy file contains unknown or third-party content.");
                File.Delete(PolicyPath);
                if (Path.Exists(PolicyPath)) throw new IOException("Failed to delete patched policy.");
            }
            EdgeFileMove.Rename(true);
        }

        if (Path.Exists(BackupPath) || !FileHashIs(PolicyPath, journal.OriginalHash))
            throw new InvalidOperationException("Original policy verification failed.");

        RestoreNoRemoveIfNeeded(journal.Registration, journal.EdgeVersion);

        if (Path.Exists(TempPath))
        {
            using (var fs = new FileStream(TempPath, FileMode.Open, FileAccess.Read, FileShare.None))
                if (fs.Length != 0 && !HashMatches(SHA256.HashData(fs), journal.PatchedHash))
                    throw new InvalidOperationException("Staging file contains unknown content.");
            File.Delete(TempPath);
            if (Path.Exists(TempPath)) throw new IOException("Failed to delete staging file.");
        }

        File.Delete(PendingPath);
        if (Path.Exists(PendingPath)) throw new IOException("Failed to delete pending journal.");
    }

    private static FileStream AcquireLock()
    {
        if ((File.GetAttributes(SystemDir) & FileAttributes.ReparsePoint) != 0) throw new IOException("System directory is a reparse point.");
        EnsureNotReparse(LockPath);
        var stream = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        try { EnsureNotReparse(LockPath); return stream; } catch { stream.Dispose(); throw; }
    }

    private static void WritePendingJournal(string edgeVersion, string originalHash, string patchedHash, EdgeRegistration registration)
    {
        byte[] data = Encoding.ASCII.GetBytes($"{edgeVersion}\n{originalHash}\n{patchedHash}\n{registration.Token}");
        using var fs = new FileStream(PendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        try { fs.Write(data); fs.Flush(flushToDisk: true); }
        catch { try { fs.SetLength(0); fs.Flush(true); } catch { } throw; }
    }

    private static PendingJournal? ReadPendingJournal()
    {
        using var fs = new FileStream(PendingPath, FileMode.Open, FileAccess.Read, FileShare.None);
        if (fs.Length == 0) return null;
        if (fs.Length > MaxJournalBytes) throw new InvalidOperationException("Pending journal size invalid.");

        byte[] buf = new byte[(int)fs.Length];
        fs.ReadExactly(buf);
        if (Array.Exists(buf, static b => b > 0x7F)) throw new InvalidOperationException("Pending journal contains non-ASCII bytes.");

        string[] lines = Encoding.ASCII.GetString(buf).Split('\n');
        if (lines.Length == 1)
        {
            if (!IsValidVersion(lines[0])) throw new InvalidOperationException("Pending journal version invalid.");
            return new PendingJournal(lines[0], LegacyOriginalHash, LegacyPatchedHash, EdgeRegistration.Parse("32:Microsoft Edge"));
        }

        if (lines.Length == 4 &&
            IsValidVersion(lines[0]) &&
            IsValidSha256Hex(lines[1]) &&
            IsValidSha256Hex(lines[2]) &&
            !string.Equals(lines[1], lines[2], StringComparison.Ordinal))
        {
            return new PendingJournal(lines[0], lines[1], lines[2], EdgeRegistration.Parse(lines[3]));
        }

        throw new InvalidOperationException("Pending journal format invalid.");
    }

    private static void WriteStagingFile(byte[] staged)
    {
        using var fs = new FileStream(TempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        try { fs.Write(staged); fs.Flush(flushToDisk: true); }
        catch { try { fs.SetLength(0); fs.Flush(true); } catch { } throw; }
    }

    private static void ValidateUninstallKey(EdgeRegistration registration, string edgeVersion, bool deleteNoRemove)
    {
        using RegistryKey? key = registration.Open(writable: deleteNoRemove);
        if (key is null || !registration.Matches(key, edgeVersion)) throw new InvalidOperationException("Edge DisplayVersion mismatch.");
        if (!IsNoRemoveOne(key)) throw new InvalidOperationException("Edge NoRemove DWORD=1 missing.");
        if (!deleteNoRemove) return;
        key.DeleteValue("NoRemove", throwOnMissingValue: true);
        if (GetRaw(key, "NoRemove") is not null) throw new IOException("Failed to delete NoRemove.");
    }

    private static void RestoreNoRemoveIfNeeded(EdgeRegistration registration, string edgeVersion)
    {
        using RegistryKey? ro = registration.Open(writable: false);
        if (ro is null || !registration.Matches(ro, edgeVersion) || IsNoRemoveAlreadyRestored(ro)) return;

        using RegistryKey? rw = registration.Open(writable: true);
        if (rw is null || !registration.Matches(rw, edgeVersion) || IsNoRemoveAlreadyRestored(rw)) return;
        rw.SetValue("NoRemove", 1, RegistryValueKind.DWord);
        if (!IsNoRemoveOne(rw)) throw new IOException("Failed to restore NoRemove.");
    }

    private static bool IsNoRemoveAlreadyRestored(RegistryKey key)
    {
        object? raw = GetRaw(key, "NoRemove");
        if (raw is null) return false;
        if (raw is int nr && nr == 1 && key.GetValueKind("NoRemove") == RegistryValueKind.DWord) return true;
        throw new InvalidOperationException("Edge NoRemove was externally modified.");
    }

    private static void EnsureSafeState()
    {
        if ((File.GetAttributes(SystemDir) & FileAttributes.ReparsePoint) != 0) throw new IOException("System directory is a reparse point.");
        EnsureNotReparse(PolicyPath);
        EnsureNotReparse(BackupPath);
        EnsureNotReparse(PendingPath);
        EnsureNotReparse(TempPath);
    }

    private static void EnsureNotReparse(string path)
    {
        if (Path.Exists(path) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException($"Invalid attributes: {Path.GetFileName(path)}");
    }

    private static bool FileHashIs(string path, string expectedHex)
    {
        if (!Path.Exists(path)) return false;
        EnsureNotReparse(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return HashMatches(SHA256.HashData(fs), expectedHex);
    }

    private static object? GetRaw(RegistryKey key, string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    private static bool IsNoRemoveOne(RegistryKey key) =>
        GetRaw(key, "NoRemove") is int nr && nr == 1 && key.GetValueKind("NoRemove") == RegistryValueKind.DWord;

    private static string ComputeHash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static bool HashMatches(byte[] hash, string expectedHex) =>
        string.Equals(Convert.ToHexString(hash), expectedHex, StringComparison.Ordinal);

    private static bool IsValidSha256Hex(string value) =>
        value.Length == 64 && value.All(static c => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'));

    private static bool IsValidVersion(string? version) =>
        !string.IsNullOrEmpty(version) && version.Length <= 64 && version.All(static c => (c >= '0' && c <= '9') || c == '.') && Version.TryParse(version, out Version? v) && v.Revision >= 0;
}
