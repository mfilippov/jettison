using Microsoft.Win32;

namespace Jettison.Core;

public sealed class StartupAppEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Location { get; set; } = "";        // HKCU_Run, HKLM_Run, HKLM_Run32, User_Folder, Common_Folder
    public string LocationLabel { get; set; } = "";   // Current user (Run), All users (Run), etc.
    public string ApprovalHive { get; set; } = "HKCU";
    public string ApprovalSubKey { get; set; } = "";
    public bool RequiresElevation { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsSystemEntry { get; set; }
}

public static class StartupAppsEngine
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32SubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private static readonly HashSet<string> KnownSystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth",
        "WindowsDefender",
        "RtkAudUService",
        "Realtek HD Audio Universal Service"
    };

    public static List<StartupAppEntry> ListAll()
    {
        var entries = new List<StartupAppEntry>();

        ScanRunKey(Registry.CurrentUser, "HKCU", RunSubKey, ApprovedRunSubKey, "HKCU_Run", "Current user (Registry)", requiresElevation: false, entries);
        ScanRunKey(Registry.LocalMachine, "HKLM", RunSubKey, ApprovedRunSubKey, "HKLM_Run", "All users (Registry)", requiresElevation: true, entries);
        ScanRunKey(Registry.LocalMachine, "HKLM", Run32SubKey, ApprovedRun32SubKey, "HKLM_Run32", "All users 32-bit (Registry)", requiresElevation: true, entries);

        var userStartup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        ScanStartupFolder(userStartup, Registry.CurrentUser, "HKCU", ApprovedFolderSubKey, "User_Folder", "Current user (Startup folder)", requiresElevation: false, entries);

        var commonStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        ScanStartupFolder(commonStartup, Registry.LocalMachine, "HKLM", ApprovedFolderSubKey, "Common_Folder", "All users (Startup folder)", requiresElevation: true, entries);

        return entries
            .OrderByDescending(e => e.Enabled)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsApprovedEnabled(byte[]? approvedBytes)
    {
        if (approvedBytes is null || approvedBytes.Length < 4)
            return true;
        // Native Windows StartupApproved format: even first byte (0x02, 0x06) = Enabled; odd (0x03, 0x07) = Disabled.
        return (approvedBytes[0] & 0x01) == 0;
    }

    public static byte[] BuildApprovedBytes(bool enabled, DateTime? utcNow = null)
    {
        var bytes = new byte[12];
        if (enabled)
        {
            bytes[0] = 0x02;
            return bytes;
        }

        bytes[0] = 0x03;
        long ft = (utcNow ?? DateTime.UtcNow).ToFileTimeUtc();
        var ftBytes = BitConverter.GetBytes(ft);
        Array.Copy(ftBytes, 0, bytes, 4, 8);
        return bytes;
    }

    public static void SetEnabled(StartupAppEntry entry, bool enabled)
    {
        SetEnabled(entry.ApprovalHive, entry.ApprovalSubKey, entry.Name, enabled);
    }

    public static void SetEnabled(string approvalHive, string approvalSubKey, string valueName, bool enabled)
    {
        var root = RegistryEngine.GetHiveRoot(approvalHive);
        using var key = root.CreateSubKey(approvalSubKey, writable: true)
            ?? throw new InvalidOperationException($"Cannot open startup approval key {approvalHive}:\\{approvalSubKey}");
        key.SetValue(valueName, BuildApprovedBytes(enabled), RegistryValueKind.Binary);
    }

    private static void ScanRunKey(
        RegistryKey root,
        string hiveName,
        string runSubKey,
        string approvedSubKey,
        string locationCode,
        string locationLabel,
        bool requiresElevation,
        List<StartupAppEntry> entries)
    {
        try
        {
            using var runKey = root.OpenSubKey(runSubKey, writable: false);
            if (runKey is null) return;

            using var approvedKey = root.OpenSubKey(approvedSubKey, writable: false);
            foreach (var name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = runKey.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                var approvedRaw = approvedKey?.GetValue(name) as byte[];

                entries.Add(new StartupAppEntry
                {
                    Id = $"{locationCode}:{name}",
                    Name = name,
                    Command = cmd,
                    Location = locationCode,
                    LocationLabel = locationLabel,
                    ApprovalHive = hiveName,
                    ApprovalSubKey = approvedSubKey,
                    RequiresElevation = requiresElevation,
                    Enabled = IsApprovedEnabled(approvedRaw),
                    IsSystemEntry = KnownSystemNames.Contains(name)
                });
            }
        }
        catch
        {
            // Ignore unreadable hives in constrained environments.
        }
    }

    private static void ScanStartupFolder(
        string folderPath,
        RegistryKey root,
        string hiveName,
        string approvedSubKey,
        string locationCode,
        string locationLabel,
        bool requiresElevation,
        List<StartupAppEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

        try
        {
            using var approvedKey = root.OpenSubKey(approvedSubKey, writable: false);
            foreach (var file in Directory.EnumerateFiles(folderPath))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var approvedRaw = approvedKey?.GetValue(fileName) as byte[];

                entries.Add(new StartupAppEntry
                {
                    Id = $"{locationCode}:{fileName}",
                    Name = fileName,
                    Command = file,
                    Location = locationCode,
                    LocationLabel = locationLabel,
                    ApprovalHive = hiveName,
                    ApprovalSubKey = approvedSubKey,
                    RequiresElevation = requiresElevation,
                    Enabled = IsApprovedEnabled(approvedRaw),
                    IsSystemEntry = KnownSystemNames.Contains(fileName)
                });
            }
        }
        catch
        {
            // Ignore unreadable startup folders.
        }
    }
}
