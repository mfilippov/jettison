using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace Jettison.Core;

public static class StartMenuPinsEngine
{
    public const string MarkerHive = "HKCU";
    public const string MarkerSubKey = @"Software\Jettison";
    public const string MarkerValueName = "StartPinsCleared";
    public const string PolicyHive = "HKLM";
    public const string PolicySubKey = @"SOFTWARE\Policies\Microsoft\Windows\Explorer";
    public const string PolicyValueName = "ConfigureStartPins";
    public const string PolicyDesiredValue = "{\"pinnedList\":[]}";

    private const string StartPackageRel = @"Packages\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\LocalState\start2.bin";

    public static byte[] LoadBlankTemplateBytes()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("Jettison.Core.start2.bin")
            ?? throw new InvalidOperationException("Embedded resource 'Jettison.Core.start2.bin' not found.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static string GetCurrentUserStartBinPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, StartPackageRel);
    }

    public static string GetDefaultProfileStartBinPath()
    {
        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return Path.Combine(sysDrive, "Users", "Default", "AppData", "Local", StartPackageRel);
    }

    public static string ComputeSha256(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string? ComputeFileSha256(string path)
        => File.Exists(path) ? ComputeSha256(File.ReadAllBytes(path)) : null;

    public static StartPinsState Scan(
        string? userBinOverride = null,
        string? defaultBinOverride = null,
        bool skipRegistry = false)
    {
        var userPath = userBinOverride ?? GetCurrentUserStartBinPath();
        var defaultPath = defaultBinOverride ?? GetDefaultProfileStartBinPath();
        var marker = skipRegistry ? null : RegistryEngine.ReadState(MarkerHive, MarkerSubKey, MarkerValueName);
        var policy = skipRegistry ? null : RegistryEngine.ReadState(PolicyHive, PolicySubKey, PolicyValueName);

        bool userExists = File.Exists(userPath);
        long userSize = userExists ? new FileInfo(userPath).Length : 0;
        string? userSha = userExists ? ComputeFileSha256(userPath) : null;
        string blankSha = ComputeSha256(LoadBlankTemplateBytes());

        bool markerOk = marker is not null && marker.ValueExists && marker.Kind.Equals("DWord", StringComparison.OrdinalIgnoreCase) && marker.ValueSerialized == "1";
        bool policyOk = policy is not null && policy.ValueExists && policy.Kind.Equals("String", StringComparison.OrdinalIgnoreCase) && policy.ValueSerialized == PolicyDesiredValue;
        bool userMatchesBlank = userExists && string.Equals(userSha, blankSha, StringComparison.OrdinalIgnoreCase);

        return new StartPinsState
        {
            UserStartBinPath = userPath,
            UserStartBinExists = userExists,
            UserStartBinSize = userSize,
            UserStartBinSha256 = userSha,
            DefaultStartBinPath = defaultPath,
            DefaultStartBinExists = File.Exists(defaultPath),
            PolicyConfigured = policyOk,
            ClearedMarkerSet = markerOk,
            Compliant = skipRegistry ? userMatchesBlank : ((markerOk || userMatchesBlank) && policyOk)
        };
    }

    public static AppliedStartPinsRecord Apply(
        string runDir,
        bool isElevated,
        string? userBinOverride = null,
        string? defaultBinOverride = null,
        bool skipProcessRestart = false,
        bool skipRegistry = false)
    {
        if (!isElevated && userBinOverride is null)
            throw new UnauthorizedAccessException("Clearing Start Menu pins for current & new users requires Administrator elevation.");

        var before = Scan(userBinOverride, defaultBinOverride, skipRegistry);
        if (before.Compliant)
        {
            return new AppliedStartPinsRecord
            {
                UserStartBinPath = before.UserStartBinPath,
                DefaultStartBinPath = before.DefaultStartBinPath,
                Changed = false,
                Status = "AlreadyCompliant",
                UserBinExistedBefore = before.UserStartBinExists,
                OriginalUserBinSize = before.UserStartBinSize,
                OriginalUserBinSha256 = before.UserStartBinSha256,
                DefaultBinExistedBefore = before.DefaultStartBinExists
            };
        }

        var blankBytes = LoadBlankTemplateBytes();
        string? backupPath = null;
        if (before.UserStartBinExists)
        {
            Directory.CreateDirectory(runDir);
            backupPath = Path.Combine(runDir, "start2.bin.bak");
            File.Copy(before.UserStartBinPath, backupPath, overwrite: true);
        }

        var policySnap = skipRegistry ? new RegistryValueSnapshot() : RegistryEngine.ReadState(PolicyHive, PolicySubKey, PolicyValueName);
        var markerSnap = skipRegistry ? new RegistryValueSnapshot() : RegistryEngine.ReadState(MarkerHive, MarkerSubKey, MarkerValueName);

        if (!skipProcessRestart)
            StopStartMenuHost();

        // Replace current user's start2.bin
        var userDir = Path.GetDirectoryName(before.UserStartBinPath);
        if (!string.IsNullOrEmpty(userDir)) Directory.CreateDirectory(userDir);
        File.WriteAllBytes(before.UserStartBinPath, blankBytes);

        // Also seed Default profile for any new user accounts
        bool defaultWritten = false;
        try
        {
            var defDir = Path.GetDirectoryName(before.DefaultStartBinPath);
            if (!string.IsNullOrEmpty(defDir)) Directory.CreateDirectory(defDir);
            File.WriteAllBytes(before.DefaultStartBinPath, blankBytes);
            defaultWritten = true;
        }
        catch
        {
            // Non-fatal if Default profile path isn't writable in unit tests
        }

        if (!skipRegistry && userBinOverride is null)
        {
            RegistryEngine.WriteValue(PolicyHive, PolicySubKey, PolicyValueName, "String", PolicyDesiredValue);
            RegistryEngine.WriteValue(MarkerHive, MarkerSubKey, MarkerValueName, "DWord", "1");
        }

        return new AppliedStartPinsRecord
        {
            UserStartBinPath = before.UserStartBinPath,
            DefaultStartBinPath = before.DefaultStartBinPath,
            BackupFilePath = backupPath,
            Changed = true,
            Status = "Applied",
            UserBinExistedBefore = before.UserStartBinExists,
            OriginalUserBinSize = before.UserStartBinSize,
            OriginalUserBinSha256 = before.UserStartBinSha256,
            DefaultBinExistedBefore = before.DefaultStartBinExists,
            DefaultBinWritten = defaultWritten,
            PolicyKeyExistedBefore = policySnap.KeyExists,
            PolicyExistingAncestor = policySnap.ExistingAncestorSubKey,
            PolicyValueExistedBefore = policySnap.ValueExists,
            PolicyOriginalKind = policySnap.Kind,
            PolicyOriginalValue = policySnap.ValueSerialized,
            MarkerKeyExistedBefore = markerSnap.KeyExists,
            MarkerExistingAncestor = markerSnap.ExistingAncestorSubKey,
            MarkerValueExistedBefore = markerSnap.ValueExists,
            MarkerOriginalKind = markerSnap.Kind,
            MarkerOriginalValue = markerSnap.ValueSerialized
        };
    }

    public static RollbackItemResult Rollback(
        AppliedItemRecord rec,
        bool dryRun,
        bool skipRegistry = false,
        bool skipProcessRestart = false)
    {
        var sp = rec.StartPinsRecord;
        if (sp is null || !sp.Changed)
        {
            return new RollbackItemResult
            {
                Id = rec.Id,
                Title = rec.Title,
                Category = rec.Category,
                Kind = "start-pins",
                Status = "SkippedUnchanged",
                Note = "Start Menu pins were already cleared before Apply."
            };
        }

        if (dryRun)
        {
            bool backupOk = !sp.UserBinExistedBefore || (!string.IsNullOrEmpty(sp.BackupFilePath) && File.Exists(sp.BackupFilePath));
            return new RollbackItemResult
            {
                Id = rec.Id,
                Title = rec.Title,
                Category = rec.Category,
                Kind = "start-pins",
                Status = backupOk ? "WillRestore" : "Conflict",
                Note = backupOk
                    ? $"Will restore original start2.bin ({sp.OriginalUserBinSize} bytes) from backup and revert ConfigureStartPins policy."
                    : $"Backup file missing: {sp.BackupFilePath}"
            };
        }

        if (!skipProcessRestart)
            StopStartMenuHost();

        if (sp.UserBinExistedBefore)
        {
            if (string.IsNullOrEmpty(sp.BackupFilePath) || !File.Exists(sp.BackupFilePath))
                throw new FileNotFoundException($"Start Menu pins backup not found: {sp.BackupFilePath}");

            var userDir = Path.GetDirectoryName(sp.UserStartBinPath);
            if (!string.IsNullOrEmpty(userDir)) Directory.CreateDirectory(userDir);
            File.Copy(sp.BackupFilePath, sp.UserStartBinPath, overwrite: true);

            var restoredSha = ComputeFileSha256(sp.UserStartBinPath);
            if (!string.IsNullOrEmpty(sp.OriginalUserBinSha256) && !string.Equals(restoredSha, sp.OriginalUserBinSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Restored start2.bin SHA-256 mismatch (expected {sp.OriginalUserBinSha256}, got {restoredSha}).");
        }
        else if (File.Exists(sp.UserStartBinPath))
        {
            File.Delete(sp.UserStartBinPath);
        }

        if (sp.DefaultBinWritten && !sp.DefaultBinExistedBefore && File.Exists(sp.DefaultStartBinPath))
        {
            try { File.Delete(sp.DefaultStartBinPath); } catch { }
        }

        if (!skipRegistry)
        {
            if (sp.PolicyValueExistedBefore)
                RegistryEngine.WriteValue(PolicyHive, PolicySubKey, PolicyValueName, sp.PolicyOriginalKind, sp.PolicyOriginalValue);
            else
                RegistryEngine.RemoveValueAndPruneEmptyKeys(PolicyHive, PolicySubKey, PolicyValueName, !sp.PolicyKeyExistedBefore, sp.PolicyExistingAncestor);

            if (sp.MarkerValueExistedBefore)
                RegistryEngine.WriteValue(MarkerHive, MarkerSubKey, MarkerValueName, sp.MarkerOriginalKind, sp.MarkerOriginalValue);
            else
                RegistryEngine.RemoveValueAndPruneEmptyKeys(MarkerHive, MarkerSubKey, MarkerValueName, !sp.MarkerKeyExistedBefore, sp.MarkerExistingAncestor);
        }

        return new RollbackItemResult
        {
            Id = rec.Id,
            Title = rec.Title,
            Category = rec.Category,
            Kind = "start-pins",
            Status = "Restored",
            Note = $"Restored original start2.bin ({sp.OriginalUserBinSize} bytes, SHA-256 verified) and reverted ConfigureStartPins policy."
        };
    }

    private static void StopStartMenuHost()
    {
        foreach (var p in Process.GetProcessesByName("StartMenuExperienceHost"))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { }
        }
        Thread.Sleep(400);
    }
}
