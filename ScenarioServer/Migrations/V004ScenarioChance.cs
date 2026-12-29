using System.Text.Json.Nodes;

namespace ScenarioServer;

internal sealed class V004ScenarioChance : IDataMigration
{
    public int Version => 4;

    public void Up(DocumentKind kind, JsonObject document)
    {
        // Only templates participate in new draws. Existing chats keep their original opening.
        if (kind == DocumentKind.Scenario)
            document.TryAdd("chance", 100);
        if (kind == DocumentKind.Catalog && document["scenarios"] is JsonObject scenes)
            foreach (var (_, scene) in scenes)
                if (scene is JsonObject template) template.TryAdd("chance", 100);
    }
}
