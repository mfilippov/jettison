using System.Text;
using System.Text.Json;
using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class EdgePolicyTests
{
    private const string TargetGuid = "{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}";
    private const string OtherGuidA = "{00000000-0000-0000-0000-000000000001}";
    private const string OtherGuidB = "{00000000-0000-0000-0000-000000000002}";

    private const string MinimalJson =
        """{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}}]}""";

    [Fact]
    public void Prepare_InsertsRegion_OnlyModifiesTargetEnabled_AndLeavesInputUntouched()
    {
        var original = Utf8(MinimalJson);
        var snapshot = original.ToArray();

        Assert.True(EdgePolicy.Listed(original, "IE"));
        Assert.True(EdgePolicy.Listed(original, "DE"));
        Assert.False(EdgePolicy.Listed(original, "US"));

        var updated = EdgePolicy.Prepare(original, "US");

        Assert.NotSame(original, updated);
        Assert.Equal(snapshot, original);
        Assert.True(EdgePolicy.Listed(updated, "IE"));
        Assert.True(EdgePolicy.Listed(updated, "DE"));
        Assert.True(EdgePolicy.Listed(updated, "US"));

        using var doc = ParseJson(updated);
        Assert.Single(doc.RootElement.EnumerateObject().ToArray());
        var policy = Assert.Single(doc.RootElement.GetProperty("policies").EnumerateArray().ToArray());
        Assert.Equal(TargetGuid, policy.GetProperty("guid").GetString());
        Assert.Equal("disabled", policy.GetProperty("defaultState").GetString());
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated));
    }

    [Theory]
    [InlineData("AM")]
    [InlineData("IN")]
    [InlineData("ZA")]
    [InlineData("US")]
    [InlineData("GB")]
    [InlineData("JP")]
    [InlineData("BR")]
    [InlineData("AU")]
    [InlineData("CA")]
    public void Prepare_MultipleDifferentCountries_Succeeds(string region)
    {
        var original = Utf8(MinimalJson);
        var updated = EdgePolicy.Prepare(original, region);

        Assert.True(EdgePolicy.Listed(updated, region));
        Assert.False(EdgePolicy.Listed(updated, "FR"));
        AssertRegionsEqual(["IE", "DE", region], ReadEnabled(updated));
    }

    [Fact]
    public void Prepare_ChainedCountries_AccumulatesInEnabled()
    {
        var current = Utf8(MinimalJson);
        foreach (var region in new[] { "US", "JP", "BR" })
        {
            current = EdgePolicy.Prepare(current, region);
            Assert.True(EdgePolicy.Listed(current, region));
        }

        AssertRegionsEqual(["IE", "DE", "US", "JP", "BR"], ReadEnabled(current));
    }

    [Fact]
    public void Bom_ListedAndPrepare_Succeed()
    {
        var original = Utf8WithBom(MinimalJson);
        var snapshot = original.ToArray();

        Assert.True(EdgePolicy.Listed(original, "IE"));
        Assert.False(EdgePolicy.Listed(original, "US"));

        var updated = EdgePolicy.Prepare(original, "US");

        Assert.Equal(snapshot, original);
        Assert.True(EdgePolicy.Listed(updated, "US"));
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated));
    }

    [Fact]
    public void Whitespace_ListedAndPrepare_Succeed()
    {
        const string json = """
              {
                "policies" : [
                  {
                    "guid" : "{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}" ,
                    "defaultState" : "disabled" ,
                    "conditions" : {
                      "region" : {
                        "enabled" : [
                          "IE" ,
                          "DE"
                        ]
                      }
                    }
                  }
                ]
              }
            """;

        var original = Utf8(json.Replace("\n", "\r\n"));
        var snapshot = original.ToArray();

        Assert.True(EdgePolicy.Listed(original, "DE"));
        Assert.False(EdgePolicy.Listed(original, "US"));

        var updated = EdgePolicy.Prepare(original, "US");

        Assert.Equal(snapshot, original);
        Assert.True(EdgePolicy.Listed(updated, "US"));
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated));
    }

    [Fact]
    public void ReorderedProperties_ListedAndPrepare_Succeed()
    {
        const string json =
            """{"policies":[{"conditions":{"region":{"enabled":["DE","IE"]}},"defaultState":"disabled","guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}"}]}""";

        var original = Utf8(json);

        Assert.True(EdgePolicy.Listed(original, "IE"));
        Assert.False(EdgePolicy.Listed(original, "US"));

        var updated = EdgePolicy.Prepare(original, "US");

        Assert.True(EdgePolicy.Listed(updated, "US"));
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated));
    }

    [Fact]
    public void UnrelatedPolicyWithSameRegionList_RemainsUntouched()
    {
        const string json =
            """{"policies":[{"guid":"{00000000-0000-0000-0000-000000000001}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}},{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}},{"guid":"{00000000-0000-0000-0000-000000000002}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE","US"]}}}]}""";

        var original = Utf8(json);
        var snapshot = original.ToArray();

        Assert.False(EdgePolicy.Listed(original, "US"));

        var updated = EdgePolicy.Prepare(original, "US");

        Assert.Equal(snapshot, original);
        Assert.True(EdgePolicy.Listed(updated, "US"));
        AssertRegionsEqual(["IE", "DE"], ReadEnabled(updated, OtherGuidA));
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated, TargetGuid));
        AssertRegionsEqual(["IE", "DE", "US"], ReadEnabled(updated, OtherGuidB));
    }

    [Theory]
    [InlineData("us")]
    [InlineData("Us")]
    [InlineData("uS")]
    [InlineData("ie")]
    [InlineData("XX")]
    [InlineData("ZZ")]
    [InlineData("")]
    [InlineData("U")]
    [InlineData("USA")]
    [InlineData("U1")]
    [InlineData("12")]
    [InlineData("US ")]
    [InlineData(" US")]
    public void InvalidOrLowercaseOrReservedRegion_Rejected(string region)
    {
        var original = Utf8(MinimalJson);
        var snapshot = original.ToArray();

        Assert.False(EdgePolicy.Listed(original, region));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, region));
        Assert.Equal(snapshot, original);
    }

    [Theory]
    [InlineData("IE")]
    [InlineData("DE")]
    public void AlreadyPresentRegion_PrepareThrows_InputUntouched(string region)
    {
        var original = Utf8(MinimalJson);
        var snapshot = original.ToArray();

        Assert.True(EdgePolicy.Listed(original, region));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, region));
        Assert.Equal(snapshot, original);
    }

    [Theory]
    [InlineData("""{"policies":[]}""")]
    [InlineData("""{"policies":[{"guid":"{00000000-0000-0000-0000-000000000001}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}},{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["FR"]}}}]}""")]
    public void MissingOrDuplicateTarget_Rejected(string json)
    {
        var original = Utf8(json);

        Assert.False(EdgePolicy.Listed(original, "IE"));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, "US"));
    }

    [Theory]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]},"other":{"enabled":["FR"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"],"disabled":["FR"]}}}]}""")]
    public void ExtraConditions_Rejected(string json)
    {
        var original = Utf8(json);

        Assert.False(EdgePolicy.Listed(original, "IE"));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, "US"));
    }

    [Theory]
    [InlineData("""{"policies":[],"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{00000000-0000-0000-0000-000000000001}","guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","DE"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE"]}},"conditions":{"region":{"enabled":["DE"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE"]},"region":{"enabled":["DE"]}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE"],"enabled":["DE"]}}}]}""")]
    public void DuplicateProperties_Rejected(string json)
    {
        var original = Utf8(json);

        Assert.False(EdgePolicy.Listed(original, "IE"));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, "US"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE","IE"]}}}]}""")]
    [InlineData("{invalid")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"policies":{}}""")]
    [InlineData("""{"policies":["IE"]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":[]}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":["IE","DE"]}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":"IE"}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{}}}]}""")]
    [InlineData("""{"policies":[{"guid":"{1bca278a-5d11-4acf-ad2f-f9ab6d7f93a6}","defaultState":"disabled","conditions":{"region":{"enabled":["IE",42]}}}]}""")]
    public void UnknownStructureOrMalformedJson_Rejected(string json)
    {
        var original = Utf8(json);

        Assert.False(EdgePolicy.Listed(original, "IE"));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(original, "US"));
    }

    [Fact]
    public void InvalidUtf8Bytes_Rejected()
    {
        byte[] invalid = [0xFF, 0xFE, 0x00];

        Assert.False(EdgePolicy.Listed(invalid, "IE"));
        Assert.Throws<InvalidOperationException>(() => EdgePolicy.Prepare(invalid, "US"));
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    private static byte[] Utf8WithBom(string s) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(s)];

    private static JsonDocument ParseJson(byte[] bytes)
    {
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return JsonDocument.Parse(bytes.AsMemory(offset));
    }

    private static string[] ReadEnabled(byte[] json, string guid = TargetGuid)
    {
        using var doc = ParseJson(json);
        var policy = doc.RootElement
            .GetProperty("policies")
            .EnumerateArray()
            .Single(p => p.GetProperty("guid").GetString() == guid);
        var conditions = policy.GetProperty("conditions");
        Assert.Single(conditions.EnumerateObject().ToArray());
        var region = conditions.GetProperty("region");
        Assert.Single(region.EnumerateObject().ToArray());
        return region.GetProperty("enabled")
            .EnumerateArray()
            .Select(static e => e.GetString()!)
            .ToArray();
    }

    private static void AssertRegionsEqual(string[] expected, string[] actual)
    {
        Assert.Equal(
            expected.OrderBy(static s => s, StringComparer.Ordinal),
            actual.OrderBy(static s => s, StringComparer.Ordinal));
    }
}
