using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScenarioServer;

public sealed record PromptRequest(string Model, string? Scenario = null, string? LocalTime = null,
    string? Weather = null, DateOnly? LocalDate = null, string? ChatId = null,
    Dictionary<string, JsonElement>? Variables = null, string? SceneMode = null, string? SceneTurnId = null,
    bool RoutineOnly = false);

public sealed record PromptResponse(
    string SystemPrompt, string Context, string Character, string? Scenario, string? Period, string? Weather,
    string? Outfit = null, string? OutfitName = null)
{
    public ClothingSlots Slots { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SelectedHairstyle? Hairstyle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SceneRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SceneUpdate { get; init; }
    // The editor needs the exact rule, even when two periods share a name and times.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PreviewPeriodIndex { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScenarioChance[]? PreviewChances { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PeriodChance[]? PreviewPeriodChances { get; init; }
}

public sealed record ScenarioChance(string? Scenario, int Tickets);

public sealed record CharacterStatus(string Character, string Name, string? Scenario, string? Period,
    string? Activity, string? Weather, string? Outfit, string? OutfitName, ClothingSlots Slots,
    string? Appearance = null, SelectedHairstyle? Hairstyle = null);

public static class Prompts
{
    // Below 100 tickets the daily routine gets the remainder. Above 100 the same
    // tickets automatically produce proportional odds, without rounding individual shares.
    internal static ScenarioChance[] StartChances(Catalog catalog, string character, DateOnly date, TimeOnly time,
        bool autoStart = false)
    {
        var eligible = catalog.Scenarios
            .Where(pair => pair.Value.CanStart(catalog, character, date, time) && pair.Value.Chance > 0 &&
                (!autoStart || pair.Value.AutoUpdate))
            .Select(pair => new ScenarioChance(pair.Key, pair.Value.Chance)).ToList();
        var remainder = 100 - eligible.Sum(choice => choice.Tickets);
        if (remainder > 0) eligible.Add(new ScenarioChance(null, remainder));
        return eligible.ToArray();
    }

    internal static string? DrawScenario(ScenarioChance[] choices, Func<int, int> draw)
    {
        var ticket = draw(choices.Sum(choice => choice.Tickets));
        foreach (var choice in choices)
        {
            if (ticket < choice.Tickets) return choice.Scenario;
            ticket -= choice.Tickets;
        }
        throw new ArgumentOutOfRangeException(nameof(draw));
    }

    internal static int StableDraw(int count, object seed) =>
        (int)(BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(seed))) % count);

    public static IResult Status(string id, string? scenario, string? chatId, string? localTime, DateOnly? localDate,
        Catalog catalog, DateTimeOffset now, string? liveWeather, ActiveScenarios chats) =>
        ResolveStatus(id, scenario, chatId, localTime, localDate, catalog, now, liveWeather, chats, out _);

    internal static IResult ResolveStatus(string id, string? scenario, string? chatId, string? localTime, DateOnly? localDate,
        Catalog catalog, DateTimeOffset now, string? liveWeather, ActiveScenarios chats, out ActiveScenario? active)
    {
        active = null;
        if (!catalog.Characters.TryGetValue(id, out var character))
            return Results.NotFound("Ukendt figur.");

        SceneOpening? opening;
        ClothingState? clothing;
        SelectedHairstyle? hairstyle;
        if (chatId is not null)
        {
            chatId = chatId.Trim();
            if (chatId.Length is 0 or > 200 || chatId.Any(char.IsControl))
                return Results.BadRequest("Ugyldigt chat-id.");
            if (scenario is not null || localDate is not null || localTime is not null)
                return Results.BadRequest("Brug chatId alene for at læse en gemt chat.");
            active = chats.Find(chatId);
            if (active is null) return Results.NotFound("Ukendt chat.");
            if (active.Character != id) return Results.Conflict("Chatten har ingen tøjstatus for denne figur.");
            scenario = active.ScenarioId;
            opening = active.Opening;
            clothing = active.ActiveClothing;
            hairstyle = active.ActiveHairstyles.GetValueOrDefault(id);
        }
        else
        {
            if (scenario is not null && !catalog.Scenarios.ContainsKey(scenario))
                return Results.NotFound("Ukendt scenarie.");
            var local = TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
            var time = TimeOnly.FromDateTime(local);
            if (localTime is not null && !Period.TryParseTime(localTime, out time))
                return Results.BadRequest("Angiv localTime som HH:mm.");
            var date = localDate ?? DateOnly.FromDateTime(local);
            if (scenario is not null && !catalog.Scenarios[scenario].Available(catalog, id, date, time))
                return Results.UnprocessableEntity("Scenariet er slået fra eller gælder ikke denne dato.");
            (opening, clothing, _) = ChooseOpening(catalog, id, scenario, date, time, liveWeather ?? catalog.FallbackWeather);
            hairstyle = opening.Hairstyle;
        }
        return Results.Ok(new CharacterStatus(id, character.Name ?? id, scenario, opening?.Period, opening?.Activity,
            opening?.Weather, opening?.Outfit, clothing?.OutfitName, clothing?.Slots ?? new(),
            character.Appearance, hairstyle));
    }

    public static IResult Resolve(PromptRequest request, Catalog catalog, DateTimeOffset now, string? liveWeather,
        ActiveScenarios? chats = null, bool preview = false)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
            return Results.BadRequest("Angiv model.");
        if (!catalog.Models.TryGetValue(request.Model, out var binding))
            return Results.NotFound("Ukendt model.");

        var weather = request.Weather ?? binding.Weather ?? liveWeather ?? catalog.FallbackWeather;
        if (weather is not null && !Weather.IsKnown(weather))
            return Results.BadRequest("Ukendt vejr.");

        var local = TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
        var date = request.LocalDate ?? DateOnly.FromDateTime(local);
        var localTime = TimeOnly.FromDateTime(local);
        if (request.LocalTime is not null && !Period.TryParseTime(request.LocalTime, out localTime))
            return Results.BadRequest("Angiv localTime som HH:mm.");

        var chatId = request.ChatId?.Trim();
        if (chatId is { Length: > 200 } || chatId?.Any(char.IsControl) == true)
            return Results.BadRequest("Ugyldigt chat-id.");
        var persist = chats is not null && !string.IsNullOrEmpty(chatId);
        if (request.SceneMode is not (null or "changes" or "always") || request.SceneTurnId is { Length: > 200 })
            return Results.BadRequest("Ugyldigt scenevalg eller besked-id.");
        if (request.RoutineOnly && request.Scenario is not null)
            return Results.BadRequest("Vælg enten døgnrytme eller et scenarie.");
        int? previewPeriodIndex = null;
        ScenarioChance[]? previewChances = null;
        ActiveScenario? Start()
        {
            int Draw(int count) => persist || chats is null
                ? Random.Shared.Next(count)
                : StableDraw(count, new { binding.Character, date, kind = "scenario" });
            var id = request.RoutineOnly ? null : request.Scenario ?? binding.Scenario;
            var automatic = id is null && !request.RoutineOnly;
            if (preview || automatic)
            {
                var choices = StartChances(catalog, binding.Character, date, localTime);
                if (preview) previewChances = choices;
                if (automatic) id = DrawScenario(choices, Draw);
            }
            if (id is not null)
            {
                if (!catalog.Scenarios.TryGetValue(id, out var scene))
                    return null;
                if (request.Scenario is not null)
                {
                    // Explicit starts bypass the percentage but still require an enabled template.
                    if (!scene.Available(catalog, binding.Character, date, localTime) ||
                        persist && binding.Scenario is null && !scene.CanStart(catalog, binding.Character, date, localTime))
                        return null;
                }
                else if (!automatic && !scene.Available(catalog, binding.Character, date, localTime))
                {
                    // An unavailable fixed binding falls back to this character's routine.
                    id = null;
                }
            }
            var active = BuildOpening(catalog, request.Model, id, date, localTime, weather, chatId, now, persist, out var period);
            if (chats is null && period?.From is not null)
                previewPeriodIndex = Array.FindIndex(catalog.Characters[binding.Character].Periods, p => ReferenceEquals(p, period));
            return active;
        }

        SceneVersion? version = null, previous = null;
        string? calendar = null;
        var usePreviewClock = false;
        bool Participates(ActiveScenario chat) => chat.Character == binding.Character ||
            chat.Scene.Participants?.ContainsKey(binding.Character) == true;
        ActiveScenario Prepare(ActiveScenario chat, bool automaticTurn)
        {
            if (!Participates(chat)) return chat;
            // Keep the latest request time, even when concurrent turns arrive out of order.
            // Activity alone changes neither the editor revision nor the scene sent to the model.
            chat = chat.Touch(now, catalog.ScenarioDefaults);
            if (!automaticTurn && chat.AutoUpdate && now >= chat.LastActivityAt && request.SceneMode is not null &&
                !string.IsNullOrWhiteSpace(request.SceneTurnId))
            {
                var turn = SceneVersion.Fingerprint(request.SceneTurnId);
                if (chat.FollowUpTurns?.Contains(turn) != true)
                    chat = chat with { FollowUpTurns = [turn], LastFollowUpWaitMinutes = 0 };
            }
            if (chat.Preview is { } previewTurn && previewTurn.Matches(chat, request))
            {
                usePreviewClock = true;
                date = DateOnly.FromDateTime(previewTurn.Local);
                localTime = TimeOnly.FromDateTime(previewTurn.Local);
            }
            calendar = chat.Scene.SpecialDays?.Background(catalog, date);
            version = SceneVersion.Capture(chat, binding.Character, calendar);
            // Normal API calls, status and admin previews never consume a filter update.
            if (request.SceneMode is null) return chat;
            return SceneDelivery.Prepare(chat, request.Model, request.SceneTurnId, version, out previous);
        }
        var active = persist ? chats!.ForPrompt(chatId!, request, Start, Prepare) : Start();
        if (active is null && request.Scenario is not null && !catalog.Scenarios.ContainsKey(request.Scenario))
            return Results.NotFound("Ukendt scenarie.");
        if (active is null)
            return Results.UnprocessableEntity("Figuren kan ikke starte det valgte scenarie på dette tidspunkt.");
        if (!Participates(active))
            return Results.Conflict("Figuren deltager ikke i denne chats scenarie.");

        // The scene and its weather are shared, but another participant must not inherit the opener's role.
        var personal = active.Character == binding.Character ? active.Opening : null;
        var clothing = active.Character == binding.Character ? active.ActiveClothing : null;
        var openingWeather = active.Opening?.Weather;

        // Expand only the outgoing text. A saved opening must keep its original templates.
        var character = catalog.Characters[binding.Character];
        var system = character.SystemPrompt;
        if (!string.IsNullOrWhiteSpace(character.Appearance))
            system += "\n\n" + character.Appearance;
        if (!string.IsNullOrWhiteSpace(catalog.ReplyFormatting))
            system += "\n\n" + catalog.ReplyFormatting.Trim();
        var hairstyle = active.ActiveHairstyles.GetValueOrDefault(binding.Character);
        if (!persist) calendar = active.Scene.SpecialDays?.Background(catalog, date);
        var incremental = request.SceneMode == "changes" && previous is not null;
        var sceneText = incremental
            ? version!.ChangesSince(previous!, active, hairstyle, calendar)
            : FullContext(active, personal, clothing, hairstyle, calendar);
        if (system.Contains("{{") || sceneText.Contains("{{"))
        {
            var variables = new PromptVariables(request.Variables, date, localTime, catalog.Zone.Id, usePreviewClock);
            system = variables.Expand(system);
            sceneText = variables.Expand(sceneText);
        }

        return Results.Ok(new PromptResponse(system, sceneText,
            binding.Character, active.ScenarioId, personal?.Period, openingWeather, personal?.Outfit,
            clothing?.OutfitName)
        {
            Slots = clothing?.Slots ?? new(),
            Hairstyle = hairstyle,
            PreviewPeriodIndex = previewPeriodIndex,
            PreviewChances = previewChances,
            PreviewPeriodChances = preview ? RoutineLottery.Preview(character, catalog, date, localTime) : null,
            SceneRevision = version?.Id,
            SceneUpdate = version is null ? null : !incremental ? "full" : sceneText.Length == 0 ? "unchanged" : "changes"
        });
    }

    // Shared by chat inlets and explicit starts. Building an opening does not consume its first delivery.
    internal static ActiveScenario BuildOpening(Catalog catalog, string model, string? id, DateOnly date,
        TimeOnly localTime, string? weather, string? chatId, DateTimeOffset now, bool persist, out Period? period,
        bool autoStart = false, Period? selectedPeriod = null, string? drawId = null)
    {
        var binding = catalog.Models[model];
        var scene = id is null ? null : catalog.Scenarios[id];
        var (opening, clothing, matched) = ChooseOpening(catalog, binding.Character, id, date, localTime,
            weather, drawId ?? chatId, autoStart, selectedPeriod);
        period = matched;
        // A routine becomes an editable chat opening even if no template or activity exists.
        if (scene is null)
            scene = new Scenario(opening.Activity ?? "Lad samtalen afgøre, hvad du foretager dig.",
                Weather: period?.Weather, SpecialDays: period?.SpecialDays);
        else if (scene.SpecialDays is { Only: true } rule)
            scene = scene with { Prompt = rule.Opening(catalog, date, scene.Prompt) };
        var title = scene.Name ?? id ?? opening.Period ?? catalog.Characters[binding.Character].Name ?? binding.Character;
        var active = new ActiveScenario(chatId ?? "", model, binding.Character, id, scene, now, title)
        {
            Opening = opening,
            Timeouts = catalog.ScenarioDefaults,
            AutoUpdate = id is null ? matched?.AutoUpdate == true : scene.AutoUpdate,
            StartedAutomatically = autoStart,
            ActiveClothing = clothing
        };
        if (opening.Hairstyle is { } initial) active.ActiveHairstyles[binding.Character] = initial;
        // Other participants can join later. Use their own routine at the original start time.
        if (persist && scene.Participants is not null)
            foreach (var actor in scene.Participants.Keys)
            {
                if (actor == binding.Character || catalog.Characters[actor].Hairstyles is not { Count: > 0 }) continue;
                var (other, _, _) = ChooseOpening(catalog, actor, id, date, localTime, weather, chatId);
                if (other.Hairstyle is { } style) active.ActiveHairstyles[actor] = style;
            }
        return active;
    }

    internal static string FullContext(ActiveScenario active, SceneOpening? personal, ClothingState? clothing,
        SelectedHairstyle? hairstyle, string? calendar = null)
    {
        var context = new List<string>();
        if (active.ChatId.Length > 0)
            context.Add("[Scenens udgangspunkt]");
        context.Add(active.Scene.Prompt);
        // Only older template chats have a separate opening activity. For a routine
        // it is already the scene prompt and must never reappear after an edit.
        if (active.ScenarioId is not null && personal?.Activity is not null)
            context.Add(personal.Activity);
        if (personal?.Clothing is not null && clothing?.Modified != true)
            context.Add(personal.Clothing);
        if (hairstyle is not null)
            context.Add(hairstyle.Describe());
        if (active.Opening?.Weather is { } weather && active.Scene.Weather?.TryGetValue(weather, out var detail) == true)
            context.Add(detail);
        if (active.ChatId.Length > 0)
            context.Add("\nFølg samtalens udvikling, også når den ændrer udgangspunktet. Gentag ikke åbningen.");
        if (clothing?.Modified == true)
            context.Add($"[Aktuel påklædning]\n{clothing.Slots.Describe() ?? "Ingen registrerede beklædningsdele."}");
        if (calendar is not null) context.Add(calendar);
        if (active.Notes.Length > 0)
            context.Add($"[Seneste udvikling]\n{active.Notes}");
        return string.Join('\n', context);
    }

    private static (SceneOpening, ClothingState, Period?) ChooseOpening(Catalog catalog, string characterId,
        string? scenarioId, DateOnly date, TimeOnly localTime, string? weather, string? chatId = null,
        bool autoStart = false, Period? selectedPeriod = null)
    {
        var character = catalog.Characters[characterId];
        var matches = autoStart ? character.StartPeriods(catalog, date, localTime)
            : RoutineLottery.Candidates(character.MatchingPeriods(catalog, date, localTime));
        if (autoStart && matches.Length == 0)
            throw new InvalidDataException("Ingen periode tillader automatisk start.");
        // Anchor the draw to the latest active start, including yesterday's overnight shift.
        var fallback = character.Default is { } rule && rule.AppliesOn(catalog, date) ? rule : null;
        var anchor = matches.MinBy(p => localTime - p.Start) ?? fallback;
        var day = date.DayNumber - (anchor is not null && localTime < anchor.Start ? 1 : 0);

        int Draw(int count, string kind)
        {
            if (count == 1) return 0;
            if (!string.IsNullOrEmpty(chatId) && (matches.Length > 1 || kind is "period" or "activity"))
                kind += ":" + chatId;
            return StableDraw(count, new { Character = characterId, scenarioId, day, anchor?.From, kind });
        }

        string? Pick(string[]? choices, string kind) =>
            choices is { Length: > 0 } ? choices[Draw(choices.Length, kind)] : null;

        // Automation has already drawn the period before contacting Open WebUI.
        var period = selectedPeriod ?? RoutineLottery.DrawPeriod(matches, count => Draw(count, "period"));
        if (period is null && autoStart && scenarioId is null)
            throw new InvalidDataException("Ingen periode vandt den automatiske start.");
        period ??= fallback;
        var scene = scenarioId is null ? null : catalog.Scenarios[scenarioId];
        var activity = scene is null && period is not null
            ? RoutineLottery.DrawActivity(period, count => Draw(count, "activity")) : null;
        var (outfitId, clothing) = ClothingState.Start(character, characterId, period, scene, Pick);
        var choice = scene?.Hairstyles?.GetValueOrDefault(characterId) ?? period?.Hairstyle ??
            (outfitId is null ? null : character.Outfits![outfitId].Hairstyle);
        var hairstyle = character.SelectHairstyle(choice, count =>
            StableDraw(count, new { characterId, scenarioId, day, anchor?.From, chatId, kind = "hair" }));
        if (activity is not null && !string.IsNullOrWhiteSpace(period?.Name))
            activity = $"{period.Name}. {activity}";
        if (scene is null && period?.SpecialDays is { Only: true } occasion)
            activity = occasion.Opening(catalog, date, activity ?? "Lad mærkedagen præge samtalen.");
        var name = period is null ? null : period.Name ?? "Standard";
        return (new SceneOpening(name, activity, outfitId, clothing.Slots.Describe(), weather, hairstyle), clothing, period);
    }
}
