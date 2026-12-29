using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScenarioServer;

public sealed record Garment(string Name, string Slot, string? Description = null, string[]? Categories = null);
public sealed record Outfit(string Name, Dictionary<string, OutfitLayer[]> Slots, string[]? Categories = null,
    string? Hairstyle = null);
public sealed record Hairstyle(string Name, string? Description = null);
public sealed record SelectedHairstyle(string Id, string Name, string? Description = null)
{
    internal string Describe() => $"[Frisure]\n{Description ?? Name}";
}
public sealed record RandomLayer(string[] Categories, bool IncludeUnset = false);
public sealed record ExtraLayer(string? Garment = null, string? Outfit = null);

// Fixed layers are simple wardrobe IDs in the file. Each random layer carries its own filter.
[JsonConverter(typeof(OutfitLayerConverter))]
public sealed record OutfitLayer(string? Item, RandomLayer? Random);

internal sealed class OutfitLayerConverter : JsonConverter<OutfitLayer>
{
    public override OutfitLayer Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => new(reader.GetString(), null),
            JsonTokenType.StartObject => new(null, JsonSerializer.Deserialize<RandomLayer>(ref reader, options)),
            _ => throw new JsonException("Ugyldigt tøjlag.")
        };

    public override void Write(Utf8JsonWriter writer, OutfitLayer value, JsonSerializerOptions options)
    {
        if (value.Item is not null) writer.WriteStringValue(value.Item);
        else JsonSerializer.Serialize(writer, value.Random, options);
    }
}

public sealed record RoutineActivity(string Text, bool Enabled = true, int Weight = 10);

public sealed record Period(string? From = null, string? Name = null, string? Prompt = null,
    string? To = null, RoutineActivity[]? Prompts = null, string[]? Outfits = null, ClothingRule? Clothing = null,
    ExtraLayer[]? ExtraLayers = null, string[]? Weekdays = null, string? Hairstyle = null,
    Dictionary<string, string>? Weather = null, bool AutoStart = false, bool AutoUpdate = false,
    SpecialDayRule? SpecialDays = null, int Chance = 100)
{
    [JsonIgnore] public TimeOnly Start { get; } = ParseTime(From);
    [JsonIgnore] public TimeOnly End { get; internal set; }
    internal bool HasActivities => Prompt is not null || Prompts?.Any(a => a.Enabled) == true;

    internal bool HasDetails => Outfits is { Length: > 0 } || Clothing is not null ||
        ExtraLayers is { Length: > 0 } || Hairstyle is not null || Weather is { Count: > 0 } ||
        SpecialDays is not null && Prompt is null && Prompts is not { Length: > 0 };
    internal bool CanApply => HasDetails || HasActivities;

    internal bool AppliesOn(Catalog catalog, DateOnly date, bool overnight = false) =>
        CanApply && Week.Includes(Weekdays, date, overnight) && SpecialDays?.Allows(catalog, date) != false;

    public bool Contains(TimeOnly time) => Start == End || time.IsBetween(Start, End);

    public static bool TryParseTime(string value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    internal static TimeOnly ParseTime(string? value) =>
        value is null ? default : TryParseTime(value, out var time)
            ? time : throw new InvalidDataException($"Ugyldigt klokkeslæt '{value}'. Brug HH:mm.");
}

public sealed record Character(string SystemPrompt, Period[] Periods, Period? Default = null,
    Dictionary<string, Garment>? Wardrobe = null, Dictionary<string, Outfit>? Outfits = null,
    string? Name = null, string? Title = null, string? Portrait = null, string? Banner = null,
    string? Appearance = null, Dictionary<string, Hairstyle>? Hairstyles = null,
    bool AutoStart = false, string? AutomationPrompt = null, string? AutoStartModel = null)
{
    internal static readonly string[] Slots =
        ["head", "body", "legs", "hands", "ring1", "ring2", "underwear", "shoes"];

    internal void ValidateHairstyle(string? choice)
    {
        if (choice is not (null or "*") && Hairstyles?.ContainsKey(choice) != true)
            throw new InvalidDataException("Vælg en frisure, der hører til figuren.");
    }

    internal SelectedHairstyle? SelectHairstyle(string? choice, Func<int, int> draw)
    {
        ValidateHairstyle(choice);
        if (Hairstyles is not { Count: > 0 }) return null;
        var id = choice is null or "*" ? Hairstyles.Keys.Order(StringComparer.Ordinal).ElementAt(draw(Hairstyles.Count)) : choice;
        var style = Hairstyles[id];
        return new SelectedHairstyle(id, style.Name, style.Description);
    }

    internal Period[] MatchingPeriods(Catalog catalog, DateOnly date, TimeOnly time)
    {
        // Resolve open ends against eligible starts only. An excluded weekend rule
        // cannot end a weekday activity, even when the weekend rule has already ended.
        var starts = Periods.Where(p => p.AppliesOn(catalog, date, time < p.Start)).ToArray();
        var latest = starts.MinBy(p => time - p.Start)?.Start;
        return starts.Where(p => p.To is null ? p.Start == latest : p.Contains(time)).ToArray();
    }

    internal Period[] StartPeriods(Catalog catalog, DateOnly date, TimeOnly time)
    {
        var periods = MatchingPeriods(catalog, date, time);
        if (periods.Length == 0 && Default is { AutoStart: true, Chance: > 0 } rule && rule.AppliesOn(catalog, date))
            return [rule];
        return RoutineLottery.Candidates(periods.Where(p => p.AutoStart));
    }

    internal void Validate(string id, Catalog catalog)
    {
        if (AutoStartModel is not null && catalog.Models.GetValueOrDefault(AutoStartModel)?.Character != id)
            throw new InvalidDataException("Vælg en startmodel, der hører til figuren.");
        if (string.IsNullOrWhiteSpace(SystemPrompt))
            throw new InvalidDataException($"Figuren '{id}' mangler en systemprompt.");
        ImageStore.ValidateReferences(id, Portrait, Banner);

        foreach (var (key, style) in Hairstyles ?? [])
            if (string.IsNullOrWhiteSpace(key) || key.Trim() != key || key == "*" ||
                string.IsNullOrWhiteSpace(style?.Name) ||
                style.Description is not null && string.IsNullOrWhiteSpace(style.Description))
                throw new InvalidDataException("Kontrollér frisurens id, navn og beskrivelse.");

        foreach (var (key, item) in Wardrobe ?? [])
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(item?.Name) ||
                !Slots.Contains(item.Slot) || item.Description is not null && string.IsNullOrWhiteSpace(item.Description))
                throw new InvalidDataException($"Kontrollér navn, beskrivelse og plads for '{key}' hos '{id}'.");
            catalog.CheckCategories(item.Categories);
        }

        foreach (var (key, outfit) in Outfits ?? [])
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(outfit?.Name) ||
                !outfit.Slots.Values.Any(layers => layers is { Length: > 0 }))
                throw new InvalidDataException($"Tøjsættet '{key}' hos '{id}' skal have et navn og mindst én del.");
            catalog.CheckCategories(outfit.Categories);
            ValidateHairstyle(outfit.Hairstyle);
            foreach (var (slot, layers) in outfit.Slots)
            {
                if (!Slots.Contains(slot) || layers is null)
                    throw new InvalidDataException("Ukendt tøjplads.");
                foreach (var layer in layers)
                {
                    if (layer?.Random is { } random)
                    {
                        catalog.CheckCategories(random.Categories, filter: true);
                        if (random.IncludeUnset && random.Categories is ["*"])
                            throw new InvalidDataException("Tøj uden kategori kan kun tilvælges for tilfældige dele med valgte kategorier.");
                    }
                    else if (layer?.Item is not { } itemId || Wardrobe?.GetValueOrDefault(itemId)?.Slot != slot)
                        throw new InvalidDataException($"'{layer?.Item}' passer ikke på pladsen '{slot}' i sættet '{key}' hos '{id}'.");
                }
            }
        }

        if (Default is not null)
        {
            if (Default.From is not null || Default.To is not null)
                throw new InvalidDataException($"Standarden for '{id}' må ikke have klokkeslæt.");
            ValidateChoices(Default, $"standarden for '{id}'", catalog);
        }

        if (Periods.Any(p => p?.From is null || string.IsNullOrWhiteSpace(p.Name)))
            throw new InvalidDataException($"En periode hos '{id}' mangler starttid eller navn.");
        // Keep the catalog order for the editor. Equal starts share the next distinct start.
        var groups = Periods.GroupBy(p => p.Start).OrderBy(g => g.Key).ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            var next = groups[(i + 1) % groups.Length].Key;
            foreach (var period in groups[i])
            {
                ValidateChoices(period, $"'{period.Name}' hos '{id}'", catalog);
                period.End = period.To is null ? next : Period.ParseTime(period.To);
                if (period.To is not null && period.End == period.Start)
                    throw new InvalidDataException($"'{period.Name}' hos '{id}' har samme start- og sluttid.");
            }
        }
    }

    private void ValidateChoices(Period period, string location, Catalog catalog)
    {
        if (period.Chance is < 0 or > 100)
            throw new InvalidDataException($"Vælg en periodechance mellem 0 og 100 i {location}.");
        if (period.Prompts?.Any(a => a?.Weight is < 1 or > 100) == true)
            throw new InvalidDataException($"Vælg mellem 1 og 100 lodder pr. aktivitet i {location}.");
        Week.Validate(period.Weekdays);
        period.SpecialDays?.Validate(catalog);
        if (!Weather.ValidRules(period.Weather))
            throw new InvalidDataException($"Kontrollér vejrreglerne i {location}.");
        ValidateHairstyle(period.Hairstyle);
        period.Clothing?.Validate(catalog, period.Outfits);
        ValidateExtras(period.ExtraLayers);
        if (period.Prompt is not null && period.Prompts is not null ||
            period.Prompt is not null && string.IsNullOrWhiteSpace(period.Prompt) ||
            period.Prompts?.Any(a => a is null || string.IsNullOrWhiteSpace(a.Text)) == true ||
            period.Prompt is null && period.Prompts is not { Length: > 0 } && !period.HasDetails)
            throw new InvalidDataException($"Vælg en aktivitet, beklædning, frisure, vejrregel eller mærkedag i {location}. Brug enten prompt eller prompts.");
        if (period.Outfits is not null)
            ValidateOutfits(period.Outfits, location);
    }

    internal void ValidateOutfits(string[] choices, string location)
    {
        if (choices.Any(key => key is null || Outfits?.ContainsKey(key) != true) ||
            choices.Distinct().Count() != choices.Length)
            throw new InvalidDataException($"Ukendt eller gentaget tøjsæt i {location}.");
    }

    internal void ValidateExtras(ExtraLayer[]? extras)
    {
        foreach (var layer in extras ?? [])
        {
            if (layer is { Garment: { } garment, Outfit: null } && Wardrobe?.ContainsKey(garment) == true)
                continue;
            if (layer is { Outfit: { } outfit, Garment: null } && Outfits?.ContainsKey(outfit) == true)
                continue;
            throw new InvalidDataException("Vælg én eksisterende beklædningsdel eller ét tøjsæt fra figurens garderobe pr. ekstra lag.");
        }
    }
}
