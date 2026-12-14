using Microsoft.Win32;

namespace Jettison.Core;

public static class InboxSshGuard
{
    public const string SshAgentServiceSubKey = @"SYSTEM\CurrentControlSet\Services\ssh-agent";
    public const string ImagePathValueName = "ImagePath";

    private const string NonInboxAgentReason =
        "Non-inbox ssh-agent service detected; blocking inbox OpenSSH removal because it deletes the ssh-agent service registration.";

    private const string MissingImagePathReason =
        "Existing ssh-agent service is missing a valid ImagePath; blocking inbox OpenSSH removal to avoid deleting another agent registration.";

    private const string RegistryAccessErrorReason =
        "Cannot read HKLM ssh-agent service registration; blocking inbox OpenSSH removal to avoid deleting another agent registration.";

    public static string? GetBlockReason()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SshAgentServiceSubKey, writable: false);
            if (key is null)
                return Evaluate(serviceKeyExists: false, imagePath: null, systemDirectory: Environment.SystemDirectory);

            var imagePath = key.GetValue(ImagePathValueName, null, RegistryValueOptions.None) as string;
            return Evaluate(serviceKeyExists: true, imagePath: imagePath, systemDirectory: Environment.SystemDirectory);
        }
        catch (Exception)
        {
            return Evaluate(
                serviceKeyExists: false,
                imagePath: null,
                systemDirectory: Environment.SystemDirectory,
                registryAccessError: true);
        }
    }

    public static string? Evaluate(
        bool serviceKeyExists,
        string? imagePath,
        string? systemDirectory = null,
        bool registryAccessError = false)
    {
        if (registryAccessError)
            return RegistryAccessErrorReason;

        if (!serviceKeyExists)
            return null;

        if (string.IsNullOrWhiteSpace(imagePath))
            return MissingImagePathReason;

        var effectiveSystemDir = systemDirectory ?? Environment.SystemDirectory;
        if (string.IsNullOrWhiteSpace(effectiveSystemDir) || !Path.IsPathFullyQualified(effectiveSystemDir))
            return RegistryAccessErrorReason;

        string canonicalSystemDir;
        string expectedInboxPath;
        try
        {
            canonicalSystemDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(effectiveSystemDir));
            expectedInboxPath = Path.GetFullPath(Path.Combine(canonicalSystemDir, "OpenSSH", "ssh-agent.exe"));
        }
        catch (Exception)
        {
            return RegistryAccessErrorReason;
        }

        var candidate = imagePath.Trim();
        if (candidate.Length >= 2 && candidate[0] == '"' && candidate[^1] == '"')
            candidate = candidate[1..^1];

        if (candidate.Length == 0
            || char.IsWhiteSpace(candidate[0])
            || char.IsWhiteSpace(candidate[^1])
            || candidate[^1] == '.'
            || candidate.Contains('"')
            || candidate.IndexOf('\0') >= 0)
        {
            return NonInboxAgentReason;
        }

        var windowsDirectory = Path.GetDirectoryName(canonicalSystemDir);
        var expanded = ExpandSystemRootPrefix(candidate, windowsDirectory);

        if (!Path.IsPathFullyQualified(expanded))
            return NonInboxAgentReason;

        string canonicalCandidate;
        try
        {
            canonicalCandidate = Path.GetFullPath(expanded);
        }
        catch (Exception)
        {
            return NonInboxAgentReason;
        }

        return string.Equals(canonicalCandidate, expectedInboxPath, StringComparison.OrdinalIgnoreCase)
            ? null
            : NonInboxAgentReason;
    }

    private static string ExpandSystemRootPrefix(string candidate, string? windowsDirectory)
    {
        if (string.IsNullOrEmpty(windowsDirectory))
            return candidate;

        var trimmedWindowsDir = windowsDirectory.TrimEnd('\\', '/');

        const string envToken = "%SystemRoot%";
        if (candidate.StartsWith(envToken, StringComparison.OrdinalIgnoreCase)
            && candidate.Length > envToken.Length
            && (candidate[envToken.Length] == '\\' || candidate[envToken.Length] == '/'))
        {
            return trimmedWindowsDir + candidate[envToken.Length..];
        }

        const string ntPrefix = @"\SystemRoot";
        if (candidate.StartsWith(ntPrefix, StringComparison.OrdinalIgnoreCase)
            && candidate.Length > ntPrefix.Length
            && (candidate[ntPrefix.Length] == '\\' || candidate[ntPrefix.Length] == '/'))
        {
            return trimmedWindowsDir + candidate[ntPrefix.Length..];
        }

        return candidate;
    }
}
