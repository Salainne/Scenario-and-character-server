using System.Text.Json.Nodes;

namespace ScenarioServer;

// V0 was the unversioned format. Preserve both catalog layouts and every saved opening.
internal sealed class V001InitialSchema : IDataMigration
{
    public int Version => 1;

    public void Up(DocumentKind kind, JsonObject document)
    {
        // Persist a stable concurrency token for copies predating the chat editor.
        if (kind == DocumentKind.Chat && !document.ContainsKey("revision"))
            document["revision"] = Guid.NewGuid();
    }
}
