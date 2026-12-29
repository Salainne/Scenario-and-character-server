using System.Text.Json;

namespace ScenarioServer;

// The model list contains arbitrary provider metadata. Select only the settings used for a chat turn.
// Open WebUI resolves actual implementations and checks the API account's permissions.
internal sealed record ModelTools(string[] ToolIds, string[] SkillIds, string[] FilterIds,
    Dictionary<string, object> Features, bool WebSearchAvailable)
{
    internal static ModelTools From(OpenWebUiConnection.RemoteModel model, string? scenarioFilter, bool enableWebSearch)
    {
        static JsonElement Get(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value) ? value : default;
        static string? Id(JsonElement element) =>
            element.ValueKind == JsonValueKind.String && element.GetString() is { } id &&
            !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) ? id : null;

        var meta = Get(model.Info, "meta");
        string[] Ids(string key) => Get(meta, key) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Select(Id).OfType<string>().Distinct(StringComparer.Ordinal).ToArray() : [];

        var filters = Ids("defaultFilterIds");
        if (!string.IsNullOrEmpty(scenarioFilter) && !filters.Contains(scenarioFilter))
            filters = [.. filters, scenarioFilter];

        // Capabilities describe availability, not defaults. Leave browser-only execution (Pyodide)
        // and personal preferences out, as these requests have no connected browser.
        var defaults = Ids("defaultFeatureIds");
        var capabilities = Get(meta, "capabilities");
        bool Available(string feature) =>
            Get(capabilities, "builtin_tools").ValueKind != JsonValueKind.False &&
            Get(capabilities, feature).ValueKind != JsonValueKind.False &&
            Get(Get(meta, "builtinTools"), feature).ValueKind != JsonValueKind.False;
        var features = new Dictionary<string, object>();
        if (Available("web_search") && (enableWebSearch || defaults.Contains("web_search")))
            features["web_search"] = true;
        foreach (var kind in new[] { "image", "video" })
        {
            var feature = kind + "_generation";
            if (Available(feature) && defaults.Contains(feature))
                features[feature] = Id(Get(meta, kind + "ModelId")) is { } id ? new { model = id } : true;
        }
        return new(Ids("toolIds"), Ids("skillIds"), filters, features, Available("web_search"));
    }
}
