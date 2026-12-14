using Microsoft.Win32;

namespace Jettison.Core;

internal sealed record EdgeRegistration(RegistryView View, string KeyName)
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string TraditionalKey = "Microsoft Edge";
    private const RegistryValueOptions NoExpand = RegistryValueOptions.DoNotExpandEnvironmentNames;
    private static readonly RegistryView[] Views = [RegistryView.Registry32, RegistryView.Registry64];

    internal string Token => IsValidView(View) && IsValidKeyName(KeyName)
        ? $"{(View == RegistryView.Registry32 ? "32" : "64")}:{KeyName}"
        : throw new InvalidOperationException("Invalid Edge registration.");

    internal static EdgeRegistration? Find(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        EdgeRegistration? match = null;
        foreach (var view in Views)
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = root.OpenSubKey(UninstallPath, false);
            if (uninstall is null) continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                if (!IsValidKeyName(name)) continue;
                using var sub = uninstall.OpenSubKey(name, false);
                if (sub is null) continue;
                var candidate = new EdgeRegistration(view, name);
                if (!candidate.Matches(sub, version)) continue;
                if (match is not null) return null;
                match = candidate;
            }
        }
        return match;
    }

    internal RegistryKey? Open(bool writable)
    {
        if (!IsValidView(View) || !IsValidKeyName(KeyName))
            throw new InvalidOperationException("Invalid Edge registration.");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, View);
        using var uninstall = root.OpenSubKey(UninstallPath, false);
        return uninstall?.OpenSubKey(KeyName, writable);
    }

    internal bool Matches(RegistryKey key, string version) =>
        key is not null && !string.IsNullOrWhiteSpace(version) && IsValidView(View) && IsValidKeyName(KeyName) &&
        StringEquals(key, "DisplayName", TraditionalKey, StringComparison.Ordinal) &&
        StringEquals(key, "Publisher", "Microsoft Corporation", StringComparison.Ordinal) &&
        StringEquals(key, "DisplayVersion", version, StringComparison.Ordinal) &&
        (!IsBracedGuid(KeyName) ||
         (key.GetValue("WindowsInstaller", null, NoExpand) is 1 &&
          StringEquals(key, "UninstallString", $"MsiExec.exe /X{KeyName}", StringComparison.OrdinalIgnoreCase)));

    internal static EdgeRegistration Parse(string token)
    {
        if (token is not { Length: >= 4 } || token[2] != ':') throw new InvalidOperationException("Malformed Edge registration token.");
        var view = token[..2] switch { "32" => RegistryView.Registry32, "64" => RegistryView.Registry64, _ => throw new InvalidOperationException("Malformed Edge registration token.") };
        var keyName = token[3..];
        return IsValidKeyName(keyName) ? new EdgeRegistration(view, keyName) : throw new InvalidOperationException("Malformed Edge registration token.");
    }

    private static bool StringEquals(RegistryKey key, string name, string expected, StringComparison cmp) =>
        key.GetValue(name, null, NoExpand) is string actual && string.Equals(actual, expected, cmp);
    private static bool IsValidView(RegistryView view) => view is RegistryView.Registry32 or RegistryView.Registry64;
    private static bool IsValidKeyName(string? name) => string.Equals(name, TraditionalKey, StringComparison.OrdinalIgnoreCase) || IsBracedGuid(name);
    private static bool IsBracedGuid(string? name) => name is { Length: 38 } && name[0] == '{' && name[37] == '}' && Guid.TryParseExact(name, "B", out _);
}
