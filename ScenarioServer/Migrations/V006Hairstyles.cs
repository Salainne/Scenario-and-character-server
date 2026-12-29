using System.Text.Json.Nodes;

namespace ScenarioServer;

internal sealed class V006Hairstyles : IDataMigration
{
    public int Version => 6;

    public void Up(DocumentKind kind, JsonObject document)
    {
        // Never draw a hairstyle retroactively or move text out of a user's system prompt.
        if (kind == DocumentKind.Chat)
            document.TryAdd("activeHairstyles", new JsonObject());
    }
}
