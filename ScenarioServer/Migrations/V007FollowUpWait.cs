using System.Text.Json.Nodes;

namespace ScenarioServer;

internal sealed class V007FollowUpWait : IDataMigration
{
    public int Version => 7;

    public void Up(DocumentKind kind, JsonObject document)
    {
        // Only previously valid waits need conversion. Do not silently fix malformed input.
        if (kind == DocumentKind.Catalog && document["automation"] is JsonObject settings &&
            settings["waitMinutes"] is JsonValue value && value.TryGetValue<int>(out var wait) && wait is > 180 and <= 1440)
            settings["waitMinutes"] = 180;
    }
}
