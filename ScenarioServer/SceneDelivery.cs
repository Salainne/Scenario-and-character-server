using System.Security.Cryptography;
using System.Text.Json;

namespace ScenarioServer;

// Fingerprint template data, never the clock or the user's substituted profile values.
internal sealed record SceneVersion(string Id, string Background, string Prompt, string Notes, Dictionary<string, string> Slots,
    string? Calendar = null)
{
    internal static string Fingerprint<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static SceneVersion Capture(ActiveScenario chat, string character, string? calendar = null)
    {
        var personal = chat.Character == character;
        var clothes = personal ? chat.ActiveClothing?.Slots : null;
        var background = Fingerprint(new
        {
            chat.ScenarioId,
            character,
            Activity = personal ? chat.Opening?.Activity : null,
            Weather = chat.Opening?.Weather is { } weather ? chat.Scene.Weather?.GetValueOrDefault(weather) : null
        });
        var prompt = Fingerprint(chat.Scene.Prompt);
        var notes = Fingerprint(chat.Notes);
        var slots = new Dictionary<string, string>();
        if (clothes is not null)
            foreach (var slot in Character.Slots)
                if (clothes.Get(slot) is { Length: > 0 } layers)
                    slots[slot] = Fingerprint(layers);
        // Hair is one independent change, not a layer in the head slot.
        if (chat.ActiveHairstyles.TryGetValue(character, out var hairstyle))
            slots["hair"] = Fingerprint(hairstyle);
        var id = Fingerprint(new { background, prompt, notes, slots });
        var calendarHash = calendar is null ? null : Fingerprint(calendar);
        if (calendarHash is not null) id = Fingerprint(new { id, calendarHash });
        return new SceneVersion(id, background, prompt, notes, slots, calendarHash);
    }

    internal string ChangesSince(SceneVersion previous, ActiveScenario chat, SelectedHairstyle? hairstyle,
        string? calendar = null)
    {
        if (previous.Id == Id) return "";
        var lines = new List<string>();
        if (previous.Prompt != Prompt)
            lines.Add($"[Opdateret scene]\n{chat.Scene.Prompt}");
        var clothes = chat.ActiveClothing?.Slots ?? new ClothingSlots();
        var changes = Character.Slots
            .Where(slot => previous.Slots.GetValueOrDefault(slot) != Slots.GetValueOrDefault(slot))
            .Select(clothes.DescribeSlot).ToArray();
        if (changes.Length > 0)
            lines.Add("[Ændringer i påklædning]\n" + string.Join('\n', changes));
        if (previous.Slots.GetValueOrDefault("hair") != Slots.GetValueOrDefault("hair"))
            lines.Add(hairstyle?.Describe() ?? "[Frisure]\nDen tidligere frisure er ikke længere angivet.");
        if (previous.Calendar != Calendar)
            lines.Add(calendar ?? "[Mærkedage]\nDer er ikke længere nogen aktuelle mærkedage.");
        if (previous.Notes != Notes)
            lines.Add("[Seneste udvikling]\n" + (chat.Notes.Length == 0
                ? "Den tidligere scenenote er fjernet. Fortsæt ud fra samtalen." : chat.Notes));
        return string.Join('\n', lines);
    }
}

internal sealed record SceneDelivery(SceneVersion Current, string? Turn, SceneVersion? Before)
{
    // Called under the chat store lock. Replaying the same user turn must also replay its update.
    internal static ActiveScenario Prepare(ActiveScenario chat, string model, string? turnId,
        SceneVersion current, out SceneVersion? previous)
    {
        var last = chat.Deliveries?.GetValueOrDefault(model);
        var turn = string.IsNullOrWhiteSpace(turnId) ? null : SceneVersion.Fingerprint(turnId);
        previous = turn is not null && last?.Turn == turn ? last.Before : last?.Current;
        // A model can be reassigned to a different participant in the same chat.
        if (previous?.Background != current.Background) previous = null;
        if (last?.Current.Id == current.Id) return chat;
        var deliveries = chat.Deliveries ?? [];
        deliveries[model] = new SceneDelivery(current, turn, turn is null ? null : previous);
        return chat with { Deliveries = deliveries };
    }
}
