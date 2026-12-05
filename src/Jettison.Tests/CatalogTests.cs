using Jettison.Core;
using Xunit;

namespace Jettison.Tests;

public sealed class CatalogTests
{
    [Fact]
    public void EmbeddedCatalogAndProfiles_LoadCleanly()
    {
        var cat = CatalogLoader.LoadCatalog();
        var profs = CatalogLoader.LoadProfiles();
        var notices = CatalogLoader.LoadThirdPartyNotices();

        Assert.Equal(1, cat.SchemaVersion);
        Assert.Equal(41, cat.Items.Count);
        Assert.Equal(8, profs.Profiles.Count);
        Assert.Contains("Win11Debloat", notices);
        Assert.Contains("Sophia Script", notices);
        Assert.Contains("WinUtil", notices);
    }

    [Fact]
    public void EveryCatalogItem_HasValidSchemaAndMitProvenance()
    {
        var cat = CatalogLoader.LoadCatalog();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in cat.Items)
        {
            Assert.True(seenIds.Add(item.Id), $"Duplicate item id: {item.Id}");
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.Contains(item.Category, new[] { "ui", "privacy", "edge", "system", "appx", "appx-optional" });
            Assert.Contains(item.Kind, new[] { "registry", "appx" });
            Assert.False(string.IsNullOrWhiteSpace(item.Scope));
            Assert.False(string.IsNullOrWhiteSpace(item.RollbackMethod));
            Assert.NotNull(item.Source);
            Assert.Equal("MIT", item.Source!.License);
            Assert.False(string.IsNullOrWhiteSpace(item.Source.Repo));
            Assert.Equal(40, item.Source.Commit.Length);

            if (item.Category == "ui")
            {
                Assert.False(item.RequiresElevation, $"UI item {item.Id} must not require elevation");
                Assert.All(item.Operations!, op => Assert.Equal("HKCU", op.Hive));
            }

            if (item.Kind == "registry")
            {
                Assert.Equal("RestoreRegistrySnapshot", item.RollbackMethod);
                Assert.NotNull(item.Operations);
                Assert.NotEmpty(item.Operations!);
                foreach (var op in item.Operations!)
                {
                    Assert.Contains(op.Hive, new[] { "HKCU", "HKLM" });
                    Assert.False(string.IsNullOrWhiteSpace(op.SubKey));
                    Assert.False(string.IsNullOrWhiteSpace(op.ValueName));
                    _ = RegistryEngine.ParseKind(op.ValueKind);
                    _ = RegistryEngine.SerializeDesiredValue(op);
                }
            }
            else
            {
                Assert.Equal("ReinstallRequired", item.RollbackMethod);
                Assert.False(string.IsNullOrWhiteSpace(item.PackageName));
                Assert.False(string.IsNullOrWhiteSpace(item.StoreId));
                Assert.False(string.IsNullOrWhiteSpace(item.WinGetId));
            }
        }
    }

    [Theory]
    [InlineData("smoke", 3)]
    [InlineData("ui-safe", 10)]
    [InlineData("privacy-safe", 9)]
    [InlineData("edge-clean", 5)]
    [InlineData("apps-safe", 9)]
    [InlineData("apps-optional", 4)]
    [InlineData("recommended", 33)]
    [InlineData("lean", 41)]
    public void Profiles_ResolveToExpectedItemCounts(string profileId, int expectedCount)
    {
        var engine = new DebloatEngine();
        var resolved = engine.ResolveItems(profileId: profileId);
        Assert.Equal(expectedCount, resolved.Count);
        Assert.Equal(expectedCount, resolved.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void UnknownProfileOrItem_ThrowsArgumentException()
    {
        var engine = new DebloatEngine();
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(profileId: "does-not-exist"));
        Assert.Throws<ArgumentException>(() => engine.ResolveItems(itemIds: ["no.such.item"]));
    }
}
