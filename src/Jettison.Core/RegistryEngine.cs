using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace Jettison.Core;

public static class RegistryEngine
{
    public static RegistryKey GetHiveRoot(string hiveName) => hiveName.ToUpperInvariant() switch
    {
        "HKCU" => Registry.CurrentUser,
        "HKLM" => Registry.LocalMachine,
        _ => throw new ArgumentException($"Unsupported registry hive: {hiveName}")
    };

    public static string SerializeDesiredValue(RegistryOperationSpec op)
    {
        var kind = ParseKind(op.ValueKind);
        return kind switch
        {
            RegistryValueKind.DWord => op.DesiredValue.GetInt64().ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => op.DesiredValue.GetInt64().ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => string.Join("\0", op.DesiredValue.EnumerateArray().Select(e => e.GetString() ?? "")),
            _ => op.DesiredValue.ValueKind == JsonValueKind.String
                ? (op.DesiredValue.GetString() ?? "")
                : op.DesiredValue.GetRawText()
        };
    }

    public static RegistryValueKind ParseKind(string kindName)
    {
        if (Enum.TryParse<RegistryValueKind>(kindName, ignoreCase: true, out var k))
            return k;
        throw new ArgumentException($"Unsupported RegistryValueKind: {kindName}");
    }

    public static string GetDeepestExistingAncestor(string hiveName, string subKey)
    {
        var root = GetHiveRoot(hiveName);
        var cur = subKey.Trim('\\');
        while (cur.Length > 0)
        {
            using var k = root.OpenSubKey(cur, writable: false);
            if (k is not null) return cur;
            int idx = cur.LastIndexOf('\\');
            if (idx < 0) break;
            cur = cur[..idx];
        }
        return string.Empty;
    }

    public static RegistryValueSnapshot ReadState(string hiveName, string subKey, string valueName)
    {
        var root = GetHiveRoot(hiveName);
        using var key = root.OpenSubKey(subKey, writable: false);
        if (key is null)
        {
            return new RegistryValueSnapshot
            {
                Hive = hiveName,
                SubKey = subKey,
                FullPath = $"{hiveName}:\\{subKey}",
                ValueName = valueName,
                KeyExists = false,
                ExistingAncestorSubKey = GetDeepestExistingAncestor(hiveName, subKey),
                ValueExists = false,
                Kind = "None",
                ValueSerialized = null
            };
        }

        var raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null)
        {
            return new RegistryValueSnapshot
            {
                Hive = hiveName,
                SubKey = subKey,
                FullPath = $"{hiveName}:\\{subKey}",
                ValueName = valueName,
                KeyExists = true,
                ExistingAncestorSubKey = subKey,
                ValueExists = false,
                Kind = "None",
                ValueSerialized = null
            };
        }

        var kind = key.GetValueKind(valueName);
        var (ser, intVal) = SerializeLiveValue(raw, kind);
        return new RegistryValueSnapshot
        {
            Hive = hiveName,
            SubKey = subKey,
            FullPath = $"{hiveName}:\\{subKey}",
            ValueName = valueName,
            KeyExists = true,
            ExistingAncestorSubKey = subKey,
            ValueExists = true,
            Kind = kind.ToString(),
            ValueSerialized = ser,
            IntValue = intVal
        };
    }

    public static bool ValuesEqual(bool existsA, string kindA, string? valA, bool existsB, string kindB, string? valB)
    {
        if (existsA != existsB) return false;
        if (!existsA) return true;
        if (!string.Equals(kindA, kindB, StringComparison.OrdinalIgnoreCase)) return false;

        if (kindA.Equals("DWord", StringComparison.OrdinalIgnoreCase) || kindA.Equals("QWord", StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(valA, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a) &&
                long.TryParse(valB, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                return a == b;
        }
        return string.Equals(valA, valB, StringComparison.Ordinal);
    }

    public static void WriteValue(string hiveName, string subKey, string valueName, string kindName, string? serializedValue)
    {
        var root = GetHiveRoot(hiveName);
        var kind = ParseKind(kindName);
        object typed = DeserializeValue(serializedValue, kind);

        try
        {
            // CreateSubKey opens an existing key without disturbing subkeys/values, or creates missing hierarchy atomically.
            using var key = root.CreateSubKey(subKey, writable: true)
                ?? throw new InvalidOperationException($"Failed to open/create registry key {hiveName}:\\{subKey}");
            key.SetValue(valueName, typed, kind);
        }
        catch (Exception ex) when ((ex is UnauthorizedAccessException or SecurityException)
            && TryConfigureProtectedServiceStart(hiveName, subKey, valueName, kind, serializedValue))
        {
            // Service key is ACL-protected against direct RegSetValueEx (e.g. DPS),
            // so we updated Start cleanly via Windows Service Control Manager (sc.exe config).
        }
    }

    private static bool TryConfigureProtectedServiceStart(
        string hiveName,
        string subKey,
        string valueName,
        RegistryValueKind kind,
        string? serializedValue)
    {
        const string prefix = @"SYSTEM\CurrentControlSet\Services\";
        if (!hiveName.Equals("HKLM", StringComparison.OrdinalIgnoreCase)) return false;
        if (!valueName.Equals("Start", StringComparison.OrdinalIgnoreCase)) return false;
        if (kind != RegistryValueKind.DWord) return false;
        if (!subKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var serviceName = subKey[prefix.Length..].Trim('\\');
        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Contains('\\')) return false;

        if (!int.TryParse(serializedValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int startVal))
            return false;

        string? startMode = startVal switch
        {
            0 => "boot",
            1 => "system",
            2 => "auto",
            3 => "demand",
            4 => "disabled",
            _ => null
        };
        if (startMode is null) return false;

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
            Arguments = $"config \"{serviceName}\" start= {startMode}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return false;
        proc.WaitForExit(15_000);
        return proc.ExitCode == 0;
    }

    public static List<string> RemoveValueAndPruneEmptyKeys(
        string hiveName,
        string subKey,
        string valueName,
        bool pruneCreatedKeys,
        string? stopAtAncestor)
    {
        var root = GetHiveRoot(hiveName);
        using (var key = root.OpenSubKey(subKey, writable: true))
        {
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        }

        var deletedKeys = new List<string>();
        if (!pruneCreatedKeys) return deletedKeys;

        var stopNorm = (stopAtAncestor ?? string.Empty).Trim('\\');
        var cur = subKey.Trim('\\');
        while (cur.Length > 0 && !cur.Equals(stopNorm, StringComparison.OrdinalIgnoreCase))
        {
            bool isEmpty;
            using (var k = root.OpenSubKey(cur, writable: false))
            {
                if (k is null) break;
                isEmpty = k.SubKeyCount == 0 && k.ValueCount == 0;
            }
            if (!isEmpty) break;
            try
            {
                root.DeleteSubKey(cur, throwOnMissingSubKey: false);
                deletedKeys.Add($"{hiveName}:\\{cur}");
            }
            catch
            {
                break;
            }
            int idx = cur.LastIndexOf('\\');
            if (idx < 0) break;
            cur = cur[..idx];
        }
        return deletedKeys;
    }

    private static (string Serialized, long? IntValue) SerializeLiveValue(object raw, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => (Convert.ToInt64(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture), Convert.ToInt64(raw, CultureInfo.InvariantCulture)),
        RegistryValueKind.QWord => (Convert.ToInt64(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture), Convert.ToInt64(raw, CultureInfo.InvariantCulture)),
        RegistryValueKind.Binary => (Convert.ToBase64String((byte[])raw), null),
        RegistryValueKind.MultiString => (string.Join("\0", (string[])raw), null),
        _ => (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "", null)
    };

    private static object DeserializeValue(string? serialized, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => unchecked((int)long.Parse(serialized ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture)),
        RegistryValueKind.QWord => long.Parse(serialized ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture),
        RegistryValueKind.Binary => Convert.FromBase64String(serialized ?? ""),
        RegistryValueKind.MultiString => string.IsNullOrEmpty(serialized) ? Array.Empty<string>() : serialized.Split('\0'),
        _ => serialized ?? ""
    };
}
