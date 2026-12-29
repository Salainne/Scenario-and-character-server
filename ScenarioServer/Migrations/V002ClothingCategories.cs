using System.Text.Json.Nodes;

namespace ScenarioServer;

// Visit only clothing fields. Names, IDs, prompt text and the current clothing of a chat stay intact.
internal sealed class V002ClothingCategories : IDataMigration
{
    public int Version => 2;

    public void Up(DocumentKind kind, JsonObject document)
    {
        switch (kind)
        {
            case DocumentKind.Catalog:
                // In a split catalog these are just arrays of IDs. The files have their own versions.
                foreach (var actor in Objects(document["characters"])) UpgradeCharacter(actor);
                foreach (var scene in Objects(document["scenarios"])) UpgradeScenario(scene);
                break;
            case DocumentKind.Character:
                UpgradeCharacter(document);
                break;
            case DocumentKind.Scenario:
                UpgradeScenario(document);
                break;
            case DocumentKind.Chat:
                if (document["scene"] is JsonObject copy) UpgradeScenario(copy);
                if (document["activeClothing"] is JsonObject clothing)
                    foreach (var item in Objects(clothing["slots"])) UpgradeCategory(item);
                break;
        }
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? map) =>
        map is JsonObject entries ? entries.Select(pair => pair.Value).OfType<JsonObject>() : [];

    private static void UpgradeCharacter(JsonObject actor)
    {
        foreach (var item in Objects(actor["wardrobe"])) UpgradeCategory(item);
        foreach (var outfit in Objects(actor["outfits"]))
        {
            UpgradeCategory(outfit);
            if (outfit["randomSlots"] is not JsonObject slots) continue;
            foreach (var (key, value) in slots.ToArray())
                if (value is JsonValue) slots[key] = new JsonArray(value.DeepClone());
        }
        if (actor["default"] is JsonObject fallback) UpgradeCategory(fallback["clothing"]);
        if (actor["periods"] is JsonArray periods)
            foreach (var period in periods.OfType<JsonObject>()) UpgradeCategory(period["clothing"]);
    }

    private static void UpgradeScenario(JsonObject scene)
    {
        foreach (var rule in Objects(scene["clothing"])) UpgradeCategory(rule);
    }

    private static void UpgradeCategory(JsonNode? node)
    {
        if (node is not JsonObject item || !item.Remove("category", out var category)) return;
        if (item.ContainsKey("categories"))
            throw new InvalidDataException("Brug kun ét af felterne category og categories.");
        if (category is not null) item["categories"] = new JsonArray(category);
    }
}
