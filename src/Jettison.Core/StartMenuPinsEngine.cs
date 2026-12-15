using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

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
        bool skipRegistry = false,
        Action<AppliedStartPinsRecord>? beforeChange = null)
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
        Directory.CreateDirectory(runDir);
        var snapshotPath = Path.Combine(runDir, "snapshot.json");
        if (File.Exists(snapshotPath) && !IsActiveIncompleteJournalWithoutStartPins(runDir, snapshotPath, beforeChange is not null))
            throw new InvalidOperationException("Choose a new run ID to preserve the existing Start backup.");
        string? defaultBackup = null;
        string? defaultSha = null;
        if (before.DefaultStartBinExists)
        {
            defaultBackup = Path.Combine(runDir, "default-start2.bin.bak");
            File.Copy(before.DefaultStartBinPath, defaultBackup);
            defaultSha = ComputeFileSha256(defaultBackup);
        }
        string? backupPath = null;
        if (before.UserStartBinExists)
        {
            backupPath = Path.Combine(runDir, "start2.bin.bak");
            File.Copy(before.UserStartBinPath, backupPath);
            if (ComputeFileSha256(backupPath) != before.UserStartBinSha256)
                throw new IOException("Start layout changed during backup. Retry with a new run ID.");
        }

        var policySnap = skipRegistry ? new RegistryValueSnapshot() : RegistryEngine.ReadState(PolicyHive, PolicySubKey, PolicyValueName);
        var markerSnap = skipRegistry ? new RegistryValueSnapshot() : RegistryEngine.ReadState(MarkerHive, MarkerSubKey, MarkerValueName);

        AppliedStartPinsRecord CreateRecord(string status) => new()
        {
            UserStartBinPath = before.UserStartBinPath,
            DefaultStartBinPath = before.DefaultStartBinPath,
            BackupFilePath = backupPath,
            Changed = true,
            Status = status,
            UserBinExistedBefore = before.UserStartBinExists,
            OriginalUserBinSize = before.UserStartBinSize,
            OriginalUserBinSha256 = before.UserStartBinSha256,
            DefaultBinExistedBefore = before.DefaultStartBinExists,
            DefaultBinWritten = true,
            DefaultBackupFilePath = defaultBackup,
            OriginalDefaultBinSha256 = defaultSha,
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

        // Stage both files before touching either live layout. Default may be read-only.
        var userDir = Path.GetDirectoryName(before.UserStartBinPath);
        if (!string.IsNullOrEmpty(userDir)) Directory.CreateDirectory(userDir);
        var defDir = Path.GetDirectoryName(before.DefaultStartBinPath);
        if (!string.IsNullOrEmpty(defDir)) Directory.CreateDirectory(defDir);
        var userTemp = before.UserStartBinPath + "." + Guid.NewGuid().ToString("N");
        var defaultTemp = before.DefaultStartBinPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(userTemp, blankBytes);
            File.WriteAllBytes(defaultTemp, blankBytes);
            if (!skipProcessRestart) StopStartMenuHost();
            if (ComputeFileSha256(before.DefaultStartBinPath) != defaultSha ||
                ComputeFileSha256(before.UserStartBinPath) != before.UserStartBinSha256)
                throw new IOException("Start layout changed during Apply. Retry with a new run ID.");
            beforeChange?.Invoke(CreateRecord("PendingVerification"));
            File.Move(defaultTemp, before.DefaultStartBinPath, overwrite: before.DefaultStartBinExists);
            try
            {
                File.Move(userTemp, before.UserStartBinPath, overwrite: before.UserStartBinExists);
            }
            catch
            {
                if (defaultBackup != null) File.Copy(defaultBackup, before.DefaultStartBinPath, overwrite: true);
                else File.Delete(before.DefaultStartBinPath);
                throw;
            }
        }
        finally
        {
            File.Delete(userTemp);
            File.Delete(defaultTemp);
        }

        if (!skipRegistry && userBinOverride is null)
        {
            RegistryEngine.WriteValue(PolicyHive, PolicySubKey, PolicyValueName, "String", PolicyDesiredValue);
            RegistryEngine.WriteValue(MarkerHive, MarkerSubKey, MarkerValueName, "DWord", "1");
        }

        return CreateRecord("Applied");
    }

    public static RollbackItemResult Rollback(
        AppliedItemRecord rec,
        bool dryRun,
        bool skipRegistry = false,
        bool skipProcessRestart = false,
        bool force = false)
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

        static bool ValidBackup(string? path, string? sha) =>
            !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(sha) &&
            string.Equals(ComputeFileSha256(path), sha, StringComparison.OrdinalIgnoreCase);

        string? conflict = null;
        if (sp.UserBinExistedBefore && !ValidBackup(sp.BackupFilePath, sp.OriginalUserBinSha256))
            conflict = "Missing or damaged user start2.bin backup.";
        else if (sp.DefaultBinWritten && sp.DefaultBinExistedBefore &&
                 !ValidBackup(sp.DefaultBackupFilePath, sp.OriginalDefaultBinSha256))
            conflict = "Missing or damaged Default profile backup. Older snapshots may lack this file.";
        else if (!force)
        {
            var live = Scan(sp.UserStartBinPath, sp.DefaultStartBinPath, skipRegistry);
            var blank = ComputeSha256(LoadBlankTemplateBytes());
            if (!skipRegistry && (!live.PolicyConfigured || !live.ClearedMarkerSet))
                conflict = "ConfigureStartPins or StartPinsCleared changed after Apply.";
            else if (sp.DefaultBinWritten && ComputeFileSha256(sp.DefaultStartBinPath) != blank)
                conflict = "Default profile layout changed after Apply.";
            else if (live.UserStartBinSha256 != blank &&
                     (skipRegistry || !live.UserStartBinExists || !CurrentLayoutIsEmpty(sp.UserStartBinPath)))
                conflict = "Start layout changed after Apply or could not be verified.";
        }

        if (dryRun || conflict != null)
        {
            return new RollbackItemResult
            {
                Id = rec.Id,
                Title = rec.Title,
                Category = rec.Category,
                Kind = "start-pins",
                Status = conflict == null ? "WillRestore" : "Conflict",
                Note = conflict ?? "Will restore Start layouts and revert ConfigureStartPins policy."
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

        if (sp.DefaultBinWritten && sp.DefaultBinExistedBefore)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(sp.DefaultStartBinPath)!);
            File.Copy(sp.DefaultBackupFilePath!, sp.DefaultStartBinPath, overwrite: true);
            if (!ValidBackup(sp.DefaultStartBinPath, sp.OriginalDefaultBinSha256))
                throw new IOException("Restored Default start2.bin SHA-256 mismatch.");
        }
        else if (sp.DefaultBinWritten)
            File.Delete(sp.DefaultStartBinPath);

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

    // Windows rewrites the blank template at sign-in. Check the actual pins after normalization.
    private static bool CurrentLayoutIsEmpty(string path)
    {
        if (!string.Equals(path, GetCurrentUserStartBinPath(), StringComparison.OrdinalIgnoreCase))
            return false;
        const string script = """
            $ErrorActionPreference = 'Stop'
            $file = Join-Path $env:TEMP ("pins-" + [guid]::NewGuid() + ".json")
            try {
                Export-StartLayout -Path $file
                $layout = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($layout.pinnedList -is [array] -and $layout.pinnedList.Count -eq 0) { 'empty' }
            } finally { Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue }
            """;
        var result = ScheduledTaskEngine.RunPowerShell(script, 30_000, "Start layout export");
        return result.ExitCode == 0 && result.StdOut.Trim() == "empty";
    }

    private static bool IsActiveIncompleteJournalWithoutStartPins(string runDir, string snapshotPath, bool hasCallback)
    {
        if (!hasCallback)
            return false;
        if (File.Exists(Path.Combine(runDir, "start2.bin.bak")) || File.Exists(Path.Combine(runDir, "default-start2.bin.bak")))
            return false;
        try
        {
            var snap = JsonSerializer.Deserialize(File.ReadAllText(snapshotPath), JettisonJsonContext.Default.ApplyReport);
            return snap is not null
                   && string.Equals(snap.SnapshotAction, "Incomplete", StringComparison.Ordinal)
                   && !snap.Items.Any(i => string.Equals(i.Kind, "start-pins", StringComparison.OrdinalIgnoreCase)
                                           && (i.Changed || i.StartPinsRecord is not null));
        }
        catch
        {
            return false;
        }
    }

    private static void StopStartMenuHost()
    {
        foreach (var p in Process.GetProcessesByName("StartMenuExperienceHost"))
        {
            try { if (p.SessionId == Process.GetCurrentProcess().SessionId) { p.Kill(); p.WaitForExit(3000); } } catch { }
        }
        Thread.Sleep(400);
    }
}
