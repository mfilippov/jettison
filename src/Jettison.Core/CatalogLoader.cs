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

    public static List<CatalogItem> ResolveItems(
        IReadOnlyList<CatalogItem> allItems,
        IReadOnlyList<ProfileDefinition> profiles,
        string? profileId = null,
        IReadOnlyCollection<string>? categories = null,
        IReadOnlyCollection<string>? itemIds = null)
    {
        IEnumerable<CatalogItem> selected = allItems;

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
        }

        if (categories is { Count: > 0 })
        {
            var catSet = new HashSet<string>(categories, StringComparer.OrdinalIgnoreCase);
            selected = selected.Where(i => catSet.Contains(i.Category));
        }

        if (itemIds is { Count: > 0 })
        {
            var map = allItems.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<CatalogItem>(itemIds.Count);
            foreach (var id in itemIds)
            {
                if (!map.TryGetValue(id, out var found))
                    throw new ArgumentException($"Unknown catalog item id: '{id}'.");
                ordered.Add(found);
            }
            return ordered;
        }

        return selected.ToList();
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
