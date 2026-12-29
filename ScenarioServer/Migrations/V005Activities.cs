using System.Text.Json.Nodes;

namespace ScenarioServer;

internal sealed class V005Activities : IDataMigration
{
    public int Version => 5;

    public void Up(DocumentKind kind, JsonObject document)
    {
        if (kind == DocumentKind.Character) UpgradeCharacter(document);
        if (kind == DocumentKind.Catalog && document["characters"] is JsonObject characters)
            foreach (var actor in characters.Select(pair => pair.Value).OfType<JsonObject>())
                UpgradeCharacter(actor);
    }

    private static void UpgradeCharacter(JsonObject actor)
    {
        if (actor["periods"] is JsonArray periods)
            foreach (var period in periods.OfType<JsonObject>()) UpgradePeriod(period);
        if (actor["default"] is JsonObject fallback) UpgradePeriod(fallback);
    }

    private static void UpgradePeriod(JsonObject period)
    {
        if (period["prompts"] is not JsonArray entries) return;
        for (int i = 0; i < entries.Count; i++)
            if (entries[i] is JsonValue value && value.TryGetValue<string>(out var text))
                entries[i] = new JsonObject { ["text"] = text, ["enabled"] = true };
    }
}
