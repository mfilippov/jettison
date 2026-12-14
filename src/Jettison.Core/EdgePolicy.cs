using System.Text.Json;
using System.Text.Unicode;

namespace Jettison.Core;

public static class EdgePolicy
{
    private const string TargetGuid = "{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}";

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    public static bool Listed(byte[] original, string region) =>
        TryParse(original, region, out ParseResult parsed) && parsed.RegionPresent;

    public static byte[] Prepare(byte[] original, string region)
    {
        if (!TryParse(original, region, out ParseResult parsed))
        {
            throw new InvalidOperationException("Invalid region or IntegratedServicesRegionPolicySet.json content.");
        }

        if (parsed.RegionPresent)
        {
            throw new InvalidOperationException($"Region '{region}' is already listed.");
        }

        int extraLength = (parsed.NeedsCommaPrefix ? 1 : 0) + parsed.SeparatorLength + 4;
        byte[] output = new byte[checked(original.Length + extraLength)];
        ReadOnlySpan<byte> src = original;
        Span<byte> dest = output;

        src[..parsed.InsertionOffset].CopyTo(dest);
        int pos = parsed.InsertionOffset;

        if (parsed.NeedsCommaPrefix)
        {
            dest[pos++] = (byte)',';
        }

        if (parsed.SeparatorLength > 0)
        {
            src.Slice(parsed.SeparatorStart, parsed.SeparatorLength).CopyTo(dest[pos..]);
            pos += parsed.SeparatorLength;
        }

        dest[pos++] = (byte)'"';
        dest[pos++] = (byte)region[0];
        dest[pos++] = (byte)region[1];
        dest[pos++] = (byte)'"';

        src[parsed.InsertionOffset..].CopyTo(dest[pos..]);
        return output;
    }

    private static bool IsValidRegion(string? region) =>
        region is { Length: 2 } &&
        char.IsAsciiLetterUpper(region[0]) &&
        char.IsAsciiLetterUpper(region[1]) &&
        region is not ("XX" or "ZZ");

    private static bool TryParse(byte[]? original, string? region, out ParseResult result)
    {
        result = default;

        if (original is null || original.Length == 0 || !IsValidRegion(region))
        {
            return false;
        }

        int bomLength = original.Length >= 3 &&
                        original[0] == 0xEF &&
                        original[1] == 0xBB &&
                        original[2] == 0xBF
            ? 3
            : 0;

        ReadOnlySpan<byte> json = original.AsSpan(bomLength);
        if (json.IsEmpty || !Utf8.IsValid(json))
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(json, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            bool seenPolicies = false;
            ParseResult target = default;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return false;
                }

                string propName = reader.GetString()!;
                if (!reader.Read())
                {
                    return false;
                }

                if (propName.Equals("policies", StringComparison.OrdinalIgnoreCase))
                {
                    if (!propName.Equals("policies", StringComparison.Ordinal) || seenPolicies)
                    {
                        return false;
                    }

                    seenPolicies = true;
                    if (!TryParsePoliciesArray(ref reader, bomLength, region!, out target))
                    {
                        return false;
                    }
                }
                else
                {
                    reader.Skip();
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject || !seenPolicies || reader.Read())
            {
                return false;
            }

            result = target;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParsePoliciesArray(
        ref Utf8JsonReader reader,
        int bomLength,
        string region,
        out ParseResult target)
    {
        target = default;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }

        int matchCount = 0;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return matchCount == 1;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            Utf8JsonReader policyStart = reader;
            if (!TryCheckPolicyGuid(ref reader, out bool isTarget))
            {
                return false;
            }

            if (isTarget)
            {
                matchCount++;
                if (matchCount > 1 || !TryParseTargetPolicy(ref policyStart, bomLength, region, out target))
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static bool TryCheckPolicyGuid(ref Utf8JsonReader reader, out bool isTarget)
    {
        isTarget = false;
        bool seenGuid = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string propName = reader.GetString()!;
            if (!reader.Read())
            {
                return false;
            }

            if (propName.Equals("guid", StringComparison.OrdinalIgnoreCase))
            {
                if (!propName.Equals("guid", StringComparison.Ordinal) ||
                    seenGuid ||
                    reader.TokenType != JsonTokenType.String)
                {
                    return false;
                }

                seenGuid = true;
                isTarget = reader.GetString()!.Equals(TargetGuid, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                reader.Skip();
            }
        }

        return false;
    }

    private static bool TryParseTargetPolicy(
        ref Utf8JsonReader reader,
        int bomLength,
        string region,
        out ParseResult target)
    {
        target = default;
        bool seenDefaultState = false;
        bool seenConditions = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return seenDefaultState && seenConditions;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string propName = reader.GetString()!;
            if (!reader.Read())
            {
                return false;
            }

            if (propName.Equals("defaultState", StringComparison.OrdinalIgnoreCase))
            {
                if (!propName.Equals("defaultState", StringComparison.Ordinal) ||
                    seenDefaultState ||
                    reader.TokenType != JsonTokenType.String ||
                    !reader.ValueTextEquals("disabled"u8))
                {
                    return false;
                }

                seenDefaultState = true;
            }
            else if (propName.Equals("conditions", StringComparison.OrdinalIgnoreCase))
            {
                if (!propName.Equals("conditions", StringComparison.Ordinal) || seenConditions)
                {
                    return false;
                }

                seenConditions = true;
                if (!TryParseConditions(ref reader, bomLength, region, out target))
                {
                    return false;
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return false;
    }

    private static bool TryParseConditions(
        ref Utf8JsonReader reader,
        int bomLength,
        string region,
        out ParseResult target)
    {
        target = default;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        bool seenRegion = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return seenRegion;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string propName = reader.GetString()!;
            if (!propName.Equals("region", StringComparison.Ordinal) || seenRegion)
            {
                return false;
            }

            seenRegion = true;
            if (!reader.Read() || !TryParseRegionCondition(ref reader, bomLength, region, out target))
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryParseRegionCondition(
        ref Utf8JsonReader reader,
        int bomLength,
        string region,
        out ParseResult target)
    {
        target = default;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        bool seenEnabled = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return seenEnabled;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string propName = reader.GetString()!;
            if (!propName.Equals("enabled", StringComparison.Ordinal) || seenEnabled)
            {
                return false;
            }

            seenEnabled = true;
            if (!reader.Read() || !TryParseEnabledArray(ref reader, bomLength, region, out target))
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryParseEnabledArray(
        ref Utf8JsonReader reader,
        int bomLength,
        string region,
        out ParseResult target)
    {
        target = default;
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }

        int arrayContentStart = (int)reader.BytesConsumed;
        var regions = new HashSet<string>(StringComparer.Ordinal);
        int elementCount = 0;
        int prevElementEnd = 0;
        int lastElementStart = 0;
        int lastElementEnd = 0;
        bool present = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                int arrayEnd = (int)reader.TokenStartIndex;
                target = elementCount switch
                {
                    0 => new ParseResult(present, bomLength + arrayEnd, 0, 0, false),
                    1 => new ParseResult(
                        present,
                        bomLength + lastElementEnd,
                        bomLength + arrayContentStart,
                        lastElementStart - arrayContentStart,
                        true),
                    _ => new ParseResult(
                        present,
                        bomLength + lastElementEnd,
                        bomLength + prevElementEnd,
                        lastElementStart - prevElementEnd,
                        false)
                };
                return true;
            }

            if (reader.TokenType != JsonTokenType.String)
            {
                return false;
            }

            string code = reader.GetString()!;
            if (!IsValidRegion(code) || !regions.Add(code)) return false;
            if (code == region)
            {
                present = true;
            }

            prevElementEnd = lastElementEnd;
            lastElementStart = (int)reader.TokenStartIndex;
            lastElementEnd = (int)reader.BytesConsumed;
            elementCount++;
        }

        return false;
    }

    private readonly record struct ParseResult(
        bool RegionPresent,
        int InsertionOffset,
        int SeparatorStart,
        int SeparatorLength,
        bool NeedsCommaPrefix);
}
