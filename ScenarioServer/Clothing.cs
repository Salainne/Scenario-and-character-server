using System.Text.Json.Nodes;

namespace ScenarioServer;

public sealed record ClothingRule(string Source, string[] Categories, bool IncludeUnset = false)
{
    internal void Validate(Catalog catalog, string[]? explicitOutfits)
    {
        if (Source is not ("outfits" or "garments") || explicitOutfits is { Length: > 0 })
            throw new InvalidDataException("Vælg enten bestemte tøjsæt, tilfældige tøjsæt eller tilfældige dele.");
        catalog.CheckCategories(Categories, filter: true);
        if (IncludeUnset && (Source != "garments" || Categories is ["*"]))
            throw new InvalidDataException("Tøj uden kategori kan kun tilvælges for tilfældige dele med valgte kategorier.");
    }

    // Filter each candidate once so several matching categories never increase its odds.
    internal static bool Matches(string[] filter, string[]? tags, bool includeUnset = false) =>
        filter is ["*"] || (tags is { Length: > 0 } ? tags.Any(filter.Contains) : includeUnset);
}

public sealed record WornItem(string Id, string Name, string? Description, string[]? Categories = null)
{
    public string[] Categories { get; init; } = Categories ?? [];
    // Existing status clients can still read the first category.
    public string? Category => Categories.FirstOrDefault();

    public bool Equals(WornItem? other) => other is not null && Id == other.Id && Name == other.Name &&
        Description == other.Description && Categories.AsSpan().SequenceEqual(other.Categories);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Description, Category);
}

public sealed record ClothingSlots
{
    public WornItem[] Head { get; init; } = [];
    public WornItem[] Body { get; init; } = [];
    public WornItem[] Legs { get; init; } = [];
    public WornItem[] Hands { get; init; } = [];
    public WornItem[] Ring1 { get; init; } = [];
    public WornItem[] Ring2 { get; init; } = [];
    public WornItem[] Underwear { get; init; } = [];
    public WornItem[] Shoes { get; init; } = [];

    internal static ClothingSlots From(Func<string, WornItem[]> layers) => new()
    {
        Head = layers("head"),
        Body = layers("body"),
        Legs = layers("legs"),
        Hands = layers("hands"),
        Ring1 = layers("ring1"),
        Ring2 = layers("ring2"),
        Underwear = layers("underwear"),
        Shoes = layers("shoes")
    };

    internal WornItem[] Get(string slot) => slot switch
    {
        "head" => Head,
        "body" => Body,
        "legs" => Legs,
        "hands" => Hands,
        "ring1" => Ring1,
        "ring2" => Ring2,
        "underwear" => Underwear,
        "shoes" => Shoes,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    public bool Equals(ClothingSlots? other) => other is not null &&
        Character.Slots.All(slot => Get(slot).AsSpan().SequenceEqual(other.Get(slot)));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var slot in Character.Slots)
        {
            hash.Add(Get(slot).Length);
            foreach (var item in Get(slot)) hash.Add(item);
        }
        return hash.ToHashCode();
    }

    // Keep descriptions independent of subsequent edits or deletions in the live wardrobe.
    internal string? Describe()
    {
        var single = new List<string>();
        var lines = new List<string>();
        foreach (var slot in Character.Slots)
        {
            var layers = Get(slot);
            if (layers.Length == 0) continue;
            if (layers.Length == 1)
            {
                single.Add(layers[0].Description ?? layers[0].Name);
                continue;
            }
            lines.Add(DescribeSlot(slot));
        }
        if (single.Count > 0)
        {
            var text = single.Count == 1 ? single[0] : $"{string.Join(", ", single[..^1])} og {single[^1]}";
            lines.Insert(0, $"Du har {text} på.");
        }
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    internal string DescribeSlot(string slot)
    {
        var label = slot switch
        {
            "head" => "Hoved",
            "body" => "Overkrop",
            "legs" => "Ben",
            "hands" => "Hænder",
            "ring1" => "Ring 1",
            "ring2" => "Ring 2",
            "underwear" => "Undertøj",
            "shoes" => "Fødder",
            _ => slot
        };
        var layers = Get(slot);
        var order = layers.Length > 1 ? " (inderst til yderst)" : "";
        var items = layers.Length == 0 ? "tom" : string.Join(" → ", layers.Select(item => item.Description ?? item.Name));
        return $"{label}{order} · {items}";
    }
}

public sealed record ClothingState(string? OutfitName, ClothingSlots Slots, bool Modified = false)
{
    internal static (string? OutfitId, ClothingState State) Start(Character character, string characterId,
        Period? period, Scenario? scenario, Func<string[]?, string, string?> pick)
    {
        var allowed = scenario?.Outfits?.GetValueOrDefault(characterId);
        var rule = scenario?.Clothing?.GetValueOrDefault(characterId);
        string[]? outfits;
        // A scene can lock a dynamic routine. Keep the intersection for two explicit lists.
        if (allowed is { Length: > 0 })
            outfits = period?.Outfits is { Length: > 0 } choices ? choices.Intersect(allowed).ToArray() : allowed;
        else
        {
            rule ??= period?.Clothing;
            outfits = rule?.Source switch
            {
                "garments" => null,
                "outfits" => character.Outfits?.Where(pair => ClothingRule.Matches(rule.Categories, pair.Value.Categories))
                    .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(),
                _ => period?.Outfits
            };
        }
        var outfitId = pick(outfits, "outfit");
        var worn = new Dictionary<string, List<WornItem>>();
        void AddGarment(string id)
        {
            var item = character.Wardrobe![id];
            if (!worn.TryGetValue(item.Slot, out var items)) worn[item.Slot] = items = [];
            items.Add(new WornItem(id, item.Name, item.Description, item.Categories));
        }

        void AddLayers(string slot, OutfitLayer[] layers, string key)
        {
            for (int i = 0; i < layers.Length; i++)
            {
                var id = layers[i].Item;
                if (layers[i].Random is { } random)
                {
                    var choices = character.Wardrobe?.Where(pair => pair.Value.Slot == slot &&
                        ClothingRule.Matches(random.Categories, pair.Value.Categories, random.IncludeUnset))
                        .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
                    // Keep the original seed for a single layer. Additional layers draw independently.
                    id = pick(choices, i == 0 ? key : $"{key}:{i}");
                }
                if (id is not null) AddGarment(id);
            }
        }

        void AddOutfit(string id, string prefix)
        {
            foreach (var (slot, layers) in character.Outfits![id].Slots)
                AddLayers(slot, layers, $"{prefix}:{id}:{slot}");
        }

        void AddExtras(ExtraLayer[]? extras, string source)
        {
            if (extras is null) return;
            for (int i = 0; i < extras.Length; i++)
                if (extras[i].Garment is { } garment) AddGarment(garment);
                else AddOutfit(extras[i].Outfit!, $"{source}:{i}");
        }

        // The existing selection chooses the base. Extras do not change the base draw or replace earlier layers.
        if (outfitId is not null)
            AddOutfit(outfitId, "slot");
        else if (rule?.Source == "garments")
        {
            OutfitLayer[] direct = [new(null, new RandomLayer(rule.Categories, rule.IncludeUnset))];
            foreach (var slot in Character.Slots) AddLayers(slot, direct, $"slot::{slot}");
        }
        AddExtras(period?.ExtraLayers, "period");
        AddExtras(scenario?.ExtraLayers?.GetValueOrDefault(characterId), "scene");
        var slots = ClothingSlots.From(slot => worn.TryGetValue(slot, out var items) ? items.ToArray() : []);
        var name = outfitId is null ? null : character.Outfits![outfitId].Name;
        return (outfitId, new ClothingState(name, slots));
    }

    internal ClothingState Apply(Dictionary<string, JsonNode?> changes, Character? character)
    {
        if (changes.Keys.Any(key => !Character.Slots.Contains(key)))
            throw new InvalidDataException("Ukendt tøjplads.");
        var slots = ClothingSlots.From(slot =>
        {
            var current = Slots.Get(slot);
            if (!changes.TryGetValue(slot, out var value)) return current;
            if (value is null) return [];
            // Older editors send a single ID. An array replaces only this slot, in the given order.
            IEnumerable<JsonNode?> entries = value is JsonArray array ? array : [value];
            var saved = current.GroupBy(item => item.Id).ToDictionary(g => g.Key, g => new Queue<WornItem>(g));
            var updated = new List<WornItem>();
            foreach (var entry in entries)
            {
                if (entry is not JsonValue node || !node.TryGetValue<string>(out var id))
                    throw new InvalidDataException("Vælg tøj, der passer til pladsen.");
                if (saved.TryGetValue(id, out var queue) && queue.TryDequeue(out var existing))
                    updated.Add(existing);
                else if (character?.Wardrobe?.GetValueOrDefault(id) is { } item && item.Slot == slot)
                    updated.Add(new WornItem(id, item.Name, item.Description, item.Categories));
                else
                    throw new InvalidDataException("Vælg tøj, der passer til pladsen.");
            }
            return updated.ToArray();
        });
        return slots == Slots ? this : this with { Slots = slots, Modified = true };
    }
}
