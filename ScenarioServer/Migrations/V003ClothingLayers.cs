using System.Text.Json.Nodes;

namespace ScenarioServer;

internal sealed class V003ClothingLayers : IDataMigration
{
    public int Version => 3;

    public void Up(DocumentKind kind, JsonObject document)
    {
        if (kind == DocumentKind.Character) UpgradeCharacter(document);
        if (kind == DocumentKind.Catalog && document["characters"] is JsonObject characters)
            foreach (var actor in characters.Select(pair => pair.Value).OfType<JsonObject>())
                UpgradeCharacter(actor);

        // Keep the snapshots, including garments that no longer exist in the live wardrobe.
        if (kind == DocumentKind.Chat && document["activeClothing"]?["slots"] is JsonObject worn)
            foreach (var slot in Character.Slots)
            {
                if (worn[slot] is null) worn[slot] = new JsonArray();
                else if (worn[slot] is JsonObject item) worn[slot] = new JsonArray(item.DeepClone());
            }
    }

    private static void UpgradeCharacter(JsonObject actor)
    {
        if (actor["outfits"] is not JsonObject outfits) return;
        foreach (var outfit in outfits.Select(pair => pair.Value).OfType<JsonObject>())
        {
            if (outfit["slots"] is not JsonObject slots) continue;
            foreach (var (key, item) in slots.ToArray())
                if (item is JsonValue) slots[key] = new JsonArray(item.DeepClone());

            outfit.Remove("randomSlots", out var random);
            outfit.Remove("includeUnsetSlots", out var extras);
            if (random is not (null or JsonObject) || extras is not (null or JsonArray))
                throw new InvalidDataException("Ugyldige tilfældige tøjpladser.");

            var includeUnset = new HashSet<string>();
            foreach (var entry in extras?.AsArray() ?? [])
            {
                if (entry is not JsonValue value || !value.TryGetValue<string>(out var slot) ||
                    !includeUnset.Add(slot) || random?[slot] is not JsonArray categories ||
                    categories.Any(c => c?.ToString() == "*"))
                    throw new InvalidDataException("Tøj uden kategori kan kun tilvælges én gang pr. tilfældig plads med valgte kategorier.");
            }
            if (random is not JsonObject rules) continue;
            foreach (var (slot, categories) in rules)
            {
                if (slots.ContainsKey(slot) || categories is not JsonArray)
                    throw new InvalidDataException("Vælg enten en fast eller tilfældig del pr. gyldig plads.");
                var layer = new JsonObject { ["categories"] = categories.DeepClone() };
                if (includeUnset.Contains(slot)) layer["includeUnset"] = true;
                slots[slot] = new JsonArray(layer);
            }
        }
    }
}
