using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ScenarioServer;

public sealed record ModelBinding(string Character, string? Scenario = null, string? Weather = null,
    bool UseModelTools = false, bool EnableWebSearch = false);

public sealed record WeatherLocation(decimal Latitude, decimal Longitude)
{
    internal void Validate()
    {
        if (Latitude is < -90 or > 90 || Longitude is < -180 or > 180)
            throw new InvalidDataException("Breddegrad skal være mellem -90 og 90 og længdegrad mellem -180 og 180.");
    }
}

public sealed record Scenario(string Prompt, Dictionary<string, string>? Weather = null,
    Dictionary<string, string[]>? Outfits = null, string? Name = null,
    Dictionary<string, Participation>? Participants = null,
    Dictionary<string, ClothingRule>? Clothing = null,
    Dictionary<string, ExtraLayer[]>? ExtraLayers = null,
    int Chance = 100, bool Enabled = true, string[]? Weekdays = null,
    Dictionary<string, string>? Hairstyles = null,
    string? Portrait = null, string? Banner = null, bool AutoUpdate = false, bool UseOpenWebUiFolder = false,
    SpecialDayRule? SpecialDays = null)
{
    public bool CanStart(Catalog catalog, string character, DateOnly date, TimeOnly time) =>
        Participants?.TryGetValue(character, out var window) == true && window.Contains(time) &&
        Available(catalog, character, date, time);

    // Fixed bindings may bypass participant hours, but never a disabled template or an excluded day.
    internal bool Available(Catalog catalog, string character, DateOnly date, TimeOnly time)
    {
        var window = Participants?.GetValueOrDefault(character);
        var overnight = window?.From is not null && window.Contains(time) && time < Period.ParseTime(window.From);
        return Enabled && Week.Includes(Weekdays, date, overnight) && SpecialDays?.Allows(catalog, date) != false;
    }
}

public sealed record Participation(string? From = null, string? To = null)
{
    public bool Contains(TimeOnly time) => From is null || time.IsBetween(Period.ParseTime(From), Period.ParseTime(To));

    public bool IsValid() => From is null && To is null ||
        From is not null && To is not null && Period.ParseTime(From) != Period.ParseTime(To);
}

public sealed record Catalog(
    string TimeZone,
    Dictionary<string, ModelBinding> Models,
    Dictionary<string, Character> Characters,
    Dictionary<string, Scenario> Scenarios,
    string? FallbackWeather = null,
    WeatherLocation? WeatherLocation = null,
    Dictionary<string, string>? ClothingCategories = null, AutomationSettings? Automation = null,
    Dictionary<string, SpecialDay>? SpecialDays = null, ScenarioTimeouts? Timeouts = null,
    string? ReplyFormatting = null)
{
    internal ScenarioTimeouts ScenarioDefaults => Timeouts ?? ScenarioTimeouts.Default;
    internal IReadOnlyDictionary<string, SpecialDay> Calendar => SpecialDays ?? SpecialDay.Defaults;

    private static readonly Dictionary<string, string> DefaultCategories = new()
    {
        ["indoor"] = "Indoor",
        ["outdoor"] = "Outdoor",
        ["fitness"] = "Fitness"
    };

    internal void CheckCategories(string[]? ids, bool filter = false)
    {
        if (filter && ids is ["*"]) return;
        if (ids is not { Length: > 0 })
        {
            if (filter) throw new InvalidDataException("Vælg mindst én kategori eller Alle kategorier.");
            return;
        }
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => id is null or "*"))
            throw new InvalidDataException("Vælg forskellige tøjkategorier. Alle kategorier skal stå alene.");
        foreach (var id in ids)
            if (!(ClothingCategories ?? DefaultCategories).ContainsKey(id))
                throw new InvalidDataException($"Tøjkategorien '{id}' findes ikke eller er stadig i brug.");
    }

    [JsonIgnore]
    public TimeZoneInfo Zone { get; } = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    // Admin imports and previews can also contain the earlier clothing formats.
    internal static JsonObject Prepare(string json)
    {
        var root = DataSchema.ParseObject(json);
        new V002ClothingCategories().Up(DocumentKind.Catalog, root);
        new V003ClothingLayers().Up(DocumentKind.Catalog, root);
        new V004ScenarioChance().Up(DocumentKind.Catalog, root);
        return root;
    }

    public static Catalog Parse(string json) => Parse(Prepare(json));

    internal static Catalog Parse(JsonObject root)
    {
        // Also accept shorthand strings in a hand-edited current-version catalog.
        new V005Activities().Up(DocumentKind.Catalog, root);
        var catalog = root.Deserialize<Catalog>(Options)
            ?? throw new InvalidDataException("Tomt katalog.");

        if (catalog.FallbackWeather is not null && !Weather.IsKnown(catalog.FallbackWeather))
            throw new InvalidDataException("Ukendt reservevejr.");
        catalog.WeatherLocation?.Validate();
        catalog.Automation?.Validate();
        catalog.Timeouts?.Validate();
        foreach (var (id, day) in catalog.Calendar)
            SpecialDay.Validate(id, day);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in catalog.ClothingCategories ?? DefaultCategories)
            if (string.IsNullOrWhiteSpace(id) || id.Trim() != id || id == "*" ||
                id.Equals("unset", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(name) || name.Trim() != name || !names.Add(name) ||
                name.Equals("Unset", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tøjkategorier skal have entydige navne og gyldige id'er.");

        foreach (var (id, model) in catalog.Models)
        {
            if (string.IsNullOrWhiteSpace(id) || model is null ||
                !catalog.Characters.ContainsKey(model.Character) ||
                model.Scenario is not null && !catalog.Scenarios.ContainsKey(model.Scenario))
                throw new InvalidDataException($"Kontrollér figur og scenarie for modellen '{id}'.");
            if (model.Weather is not null && !Weather.IsKnown(model.Weather))
                throw new InvalidDataException($"Ukendt vejr for modellen '{id}'.");
        }

        foreach (var (id, character) in catalog.Characters)
        {
            if (string.IsNullOrWhiteSpace(id) || character is null)
                throw new InvalidDataException("En figur mangler id eller indhold.");
            character.Validate(id, catalog);
        }

        foreach (var (id, scenario) in catalog.Scenarios)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(scenario?.Prompt) ||
                !Weather.ValidRules(scenario.Weather))
                throw new InvalidDataException($"Kontrollér tekst og vejr for scenariet '{id}'.");
            if (scenario.Chance is < 0 or > 100)
                throw new InvalidDataException($"Angiv en chance mellem 0 og 100 for scenariet '{id}'.");
            ImageStore.ValidateReferences(id, scenario.Portrait, scenario.Banner);
            Week.Validate(scenario.Weekdays);
            scenario.SpecialDays?.Validate(catalog);
            foreach (var (characterId, window) in scenario.Participants ?? [])
                if (!catalog.Characters.ContainsKey(characterId) || window is null || !window.IsValid())
                    throw new InvalidDataException($"Kontrollér deltageren '{characterId}' i '{id}'. Angiv både fra og til eller lad begge være tomme.");
            foreach (var (characterId, hairstyle) in scenario.Hairstyles ?? [])
            {
                if (!catalog.Characters.TryGetValue(characterId, out var character) || hairstyle is null)
                    throw new InvalidDataException("Kontrollér figur og frisure i scenariet.");
                character.ValidateHairstyle(hairstyle);
            }
            foreach (var (characterId, choices) in scenario.Outfits ?? [])
            {
                if (!catalog.Characters.TryGetValue(characterId, out var character) || choices is null)
                    throw new InvalidDataException($"Ugyldig figur i tøjsæt for '{id}'.");
                character.ValidateOutfits(choices, $"scenariet '{id}' for '{characterId}'");
            }
            foreach (var (characterId, rule) in scenario.Clothing ?? [])
            {
                if (!catalog.Characters.ContainsKey(characterId) || rule is null)
                    throw new InvalidDataException($"Ugyldig figur i tøjsæt for '{id}'.");
                rule.Validate(catalog, scenario.Outfits?.GetValueOrDefault(characterId));
            }
            foreach (var (characterId, extras) in scenario.ExtraLayers ?? [])
            {
                if (!catalog.Characters.TryGetValue(characterId, out var character) || extras is null)
                    throw new InvalidDataException($"Ugyldig figur i tøjsæt for '{id}'.");
                character.ValidateExtras(extras);
            }
        }

        return catalog;
    }
}
