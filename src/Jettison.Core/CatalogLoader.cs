using System.Reflection;
using System.Text.Json;

namespace Jettison.Core;

public static class CatalogLoader
{
    public static CatalogDocument LoadCatalog(string? externalPath = null)
    {
        string json = externalPath is not null && File.Exists(externalPath)
            ? File.ReadAllText(externalPath)
            : ReadEmbeddedText("Jettison.Core.catalog.json");

        return JsonSerializer.Deserialize(json, JettisonJsonContext.Default.CatalogDocument)
            ?? throw new InvalidOperationException("Failed to deserialize embedded catalog.json.");
    }

    public static ProfilesDocument LoadProfiles(string? externalPath = null)
    {
        string json = externalPath is not null && File.Exists(externalPath)
            ? File.ReadAllText(externalPath)
            : ReadEmbeddedText("Jettison.Core.profiles.json");

        return JsonSerializer.Deserialize(json, JettisonJsonContext.Default.ProfilesDocument)
            ?? throw new InvalidOperationException("Failed to deserialize embedded profiles.json.");
    }

    public static string LoadThirdPartyNotices()
        => ReadEmbeddedText("Jettison.Core.THIRD-PARTY-NOTICES.md");

    /// <summary>
    /// Resolves catalog items from optional selection filters.
    /// Omitted (null) filters do not restrict the result; explicitly provided empty collections are rejected.
    /// Combining different filters (profileId, categories, itemIds) intersects them.
    /// Repeated itemIds and categories are deduplicated case-insensitively in stable order,
    /// except that the legacy player feature must be disabled before removing its capability.
    /// </summary>
    public static List<CatalogItem> ResolveItems(
        IReadOnlyList<CatalogItem> allItems,
        IReadOnlyList<ProfileDefinition> profiles,
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null)
    {
        IEnumerable<CatalogItem> selected = allItems;
        bool hasPriorFilter = false;

        if (!string.IsNullOrWhiteSpace(profileId))
        {
            var prof = profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown profile '{profileId}'. Available: {string.Join(", ", profiles.Select(p => p.Id))}");

            var idsInProfile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (prof.Categories is { Count: > 0 })
            {
                foreach (var it in allItems)
                {
                    if (prof.Categories.Contains(it.Category, StringComparer.OrdinalIgnoreCase))
                        idsInProfile.Add(it.Id);
                }
            }
            if (prof.Items is { Count: > 0 })
            {
                foreach (var id in prof.Items)
                    idsInProfile.Add(id);
            }
            selected = allItems.Where(i => idsInProfile.Contains(i.Id));
            hasPriorFilter = true;
        }

        if (categories is not null)
        {
            if (categories.Count == 0)
                throw new ArgumentException("Category filter cannot be empty when explicitly specified.", nameof(categories));

            var catSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawCategory in categories)
            {
                if (string.IsNullOrWhiteSpace(rawCategory))
                    throw new ArgumentException("Category filter cannot contain empty values.", nameof(categories));
                catSet.Add(rawCategory.Trim());
            }

            selected = selected.Where(i => catSet.Contains(i.Category));
            hasPriorFilter = true;
        }

        if (itemIds is not null)
        {
            if (itemIds.Count == 0)
                throw new ArgumentException("Item ID selection cannot be empty when explicitly specified.", nameof(itemIds));

            var allMap = allItems.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            HashSet<string>? allowedIds = hasPriorFilter
                ? selected.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<CatalogItem>(itemIds.Count);
            foreach (var rawId in itemIds)
            {
                if (string.IsNullOrWhiteSpace(rawId))
                    throw new ArgumentException("Catalog item id cannot be empty.", nameof(itemIds));

                var id = rawId.Trim();
                if (!allMap.TryGetValue(id, out var found))
                    throw new ArgumentException($"Unknown catalog item id: '{id}'.");

                if (!seen.Add(found.Id))
                    continue;

                if (allowedIds is null || allowedIds.Contains(found.Id))
                    ordered.Add(found);
            }

            return OrderLegacyPlayer(ordered);
        }

        return OrderLegacyPlayer(selected.ToList());
    }

    private static List<CatalogItem> OrderLegacyPlayer(List<CatalogItem> items)
    {
        int capability = items.FindIndex(i => i.Id == "capabilities.remove-legacy-player");
        int feature = items.FindIndex(i => i.Id == "features.disable-windows-media-player-legacy");
        if (capability >= 0 && feature > capability)
        {
            var player = items[feature];
            items.RemoveAt(feature);
            items.Insert(capability, player);
        }
        return items;
    }

    private static string ReadEmbeddedText(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
