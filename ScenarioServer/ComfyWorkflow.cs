using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScenarioServer;

// Work on the original API JSON on the server. Parsing it in JavaScript and writing it
// back would lose precision on 64-bit seeds and change unrelated workflow parameters.
internal sealed class ComfyWorkflow
{
    internal sealed record Node(string Id, string Type, string Title, string[] Fields, bool HasSeed);
    internal sealed record Layout(Node[] Nodes, string? PromptNode, string? PromptInput, string? OutputNode);
    private readonly JsonObject _graph;
    internal Layout Fields { get; }

    internal ComfyWorkflow(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || Encoding.UTF8.GetByteCount(source) > 2 * 1024 * 1024)
            throw new InvalidDataException("Vælg en ComfyUI-fil i API-format på højst 2 MB.");
        const string invalid = "Ugyldigt workflow. Eksportér workflowet i API-format fra ComfyUI.";
        JsonObject root;
        try { root = DataSchema.ParseObject(source.TrimStart('\uFEFF')); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            throw new InvalidDataException(invalid);
        }
        _graph = root["prompt"] is JsonObject wrapped && wrapped["class_type"] is null ? wrapped : root;
        if (_graph.Count == 0 || _graph["nodes"] is JsonArray) throw new InvalidDataException(invalid);
        var nodes = new List<Node>();
        var positives = new HashSet<string>();
        var negatives = new HashSet<string>();
        foreach (var (id, value) in _graph)
        {
            if (id.Length is 0 or > 200 || id.Any(char.IsControl) || value is not JsonObject node ||
                Text(node["class_type"]) is not { Length: > 0 } type || node["inputs"] is not JsonObject inputs)
                throw new InvalidDataException(invalid);
            foreach (var key in new[] { "positive", "negative" })
                if (inputs[key] is JsonArray { Count: > 0 } link && link[0] is JsonValue target)
                    (key == "positive" ? positives : negatives).Add(target.ToString());

            var title = node["_meta"] is JsonObject metadata ? Text(metadata["title"]) : null;
            nodes.Add(new(id, type, title ?? type,
                inputs.Where(p => Text(p.Value) is not null).Select(p => p.Key).ToArray(),
                Seed(inputs["seed"]) || Seed(inputs["noise_seed"])));
        }
        var prompt = nodes.Where(n => !negatives.Contains(n.Id) &&
                !n.Title.Contains("negative", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => positives.Contains(n.Id))
            .ThenByDescending(n => n.Title.Contains("positive", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(n => n.Fields.Contains("text") || n.Fields.Contains("prompt"));
        var outputs = nodes.Where(n => n.Type == "SaveImage").ToArray();
        Fields = new(nodes.ToArray(), prompt?.Id, prompt is null || prompt.Fields.Contains("text") ? "text" : "prompt",
            outputs.Length == 1 ? outputs[0].Id : null);
    }

    private static string? Text(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static bool Seed(JsonNode? value) => value?.GetValueKind() == JsonValueKind.Number;

    internal void Validate(ComfyUi.Settings settings)
    {
        var node = Fields.Nodes.FirstOrDefault(n => n.Id == settings.PromptNode);
        if (node is null || !node.Fields.Contains(settings.PromptInput))
            throw new InvalidDataException("Vælg et node-id og et tekstfelt med en fast tekstværdi til den positive prompt.");
        if (settings.OutputNode is { Length: > 0 } output && !_graph.ContainsKey(output))
            throw new InvalidDataException("Billednodens id findes ikke i workflowet.");
        if (settings.SeedNode is { Length: > 0 } seed && !Fields.Nodes.Any(n => n.Id == seed && n.HasSeed))
            throw new InvalidDataException("Vælg en node med et numerisk seed eller noise_seed.");
    }

    internal JsonObject Render(ComfyUi.Settings settings, string prompt)
    {
        Validate(settings);
        var graph = _graph.DeepClone().AsObject();
        var input = graph[settings.PromptNode]!["inputs"]!;
        var original = Text(input[settings.PromptInput])!;
        input[settings.PromptInput] = original.Contains("{{PROMPT}}", StringComparison.Ordinal)
            ? original.Replace("{{PROMPT}}", prompt, StringComparison.Ordinal) : prompt;
        if (settings.RandomSeed)
        {
            // Keep identical seeds linked when a workflow uses multiple samplers.
            var seeds = new Dictionary<string, long>();
            foreach (var node in Fields.Nodes.Where(n => n.HasSeed &&
                (string.IsNullOrEmpty(settings.SeedNode) || n.Id == settings.SeedNode)))
            {
                var values = graph[node.Id]!["inputs"]!;
                foreach (var key in new[] { "seed", "noise_seed" })
                {
                    if (!Seed(values[key])) continue;
                    var old = values[key]!.ToString();
                    if (!seeds.TryGetValue(old, out var next))
                        seeds[old] = next = Random.Shared.NextInt64(1L << 48);
                    values[key] = next;
                }
            }
        }
        return graph;
    }
}
