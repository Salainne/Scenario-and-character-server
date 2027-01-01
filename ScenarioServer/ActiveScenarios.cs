using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ScenarioServer;

// Store the rendered text as well as the IDs. The live wardrobe and period rules can change.
public sealed record SceneOpening(string? Period = null, string? Activity = null,
    string? Outfit = null, string? Clothing = null, string? Weather = null, SelectedHairstyle? Hairstyle = null);

// Only the opening turn (including retries) uses the simulated clock. Activity always uses real time.
internal sealed record PreviewTurn(DateTime Local, string UserTurn, string ReplyTurn)
{
    internal bool Matches(ActiveScenario chat, PromptRequest request)
    {
        if (request.Model != chat.Model || request.SceneMode is null) return false;
        if (string.IsNullOrWhiteSpace(request.SceneTurnId)) return chat.Deliveries is null;
        var turn = SceneVersion.Fingerprint(request.SceneTurnId);
        return turn == UserTurn || turn == ReplyTurn;
    }
}

public sealed record ActiveScenario(
    string ChatId, string Model, string Character, string? ScenarioId, Scenario Scene,
    DateTimeOffset CreatedAt, string Title, string Notes = "")
{
    public string Id => ActiveScenarios.Key(ChatId);
    // Older chats only recorded their creation time.
    public DateTimeOffset LastActivityAt { get; init; } = CreatedAt;
    // A missing snapshot identifies a pre-timeout chat. Reading it never starts an archive timer.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScenarioTimeouts? Timeouts { get; init; }
    public DateTimeOffset InactiveAt =>
        LastActivityAt.AddMinutes((Timeouts ?? ScenarioTimeouts.Default).InactiveAfterMinutes);
    public DateTimeOffset? AutoArchiveAt => Timeouts is null || ArchivedAt is not null
        ? null : InactiveAt.AddMinutes(Timeouts.ArchiveAfterInactiveMinutes);

    internal ActiveScenario Touch(DateTimeOffset now, ScenarioTimeouts defaults) =>
        now < LastActivityAt || now == LastActivityAt && Timeouts is not null
            ? this : this with { LastActivityAt = now, Timeouts = Timeouts ?? defaults };

    // Older copies have no recorded opening. Never invent one mid-story.
    public SceneOpening? Opening { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal PreviewTurn? Preview { get; init; }
    public bool AutoUpdate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? AutomationPausedUntil { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? LastCommandTurn { get; init; }
    public bool StartedAutomatically { get; init; }
    // Zero denotes the first wait. The final step is different from a manual opt-out.
    public int LastFollowUpWaitMinutes { get; init; }
    [JsonIgnore] internal bool FollowUpsStopped => LastFollowUpWaitMinutes == AutomationSettings.FinalWait;
    // Fingerprints only. Remember the user turn and the bounded series of automatic turns
    // so regenerating or replaying one of them does not count as a new reply.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string[]? FollowUpTurns { get; init; }
    // Only replace the previous automatic paragraph if the editor left it intact.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? AutomaticNote { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ArchivedAt { get; init; }
    public ClothingState? ActiveClothing { get; init; }
    public Dictionary<string, SelectedHairstyle> ActiveHairstyles { get; init; } = [];
    // A new story for an archived chat must reject edits from tabs showing the old story.
    public Guid Revision { get; init; } = Guid.NewGuid();
    // Delivery bookkeeping is independent of the revision used by the admin editor.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, SceneDelivery>? Deliveries { get; init; }
}

public sealed class ActiveScenarios(CatalogStore catalog, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    internal sealed record Edit(Guid Revision, string Title, string Prompt, string Notes,
        Dictionary<string, JsonNode?>? Slots = null, Dictionary<string, string>? Hairstyles = null, bool? AutoUpdate = null);
    private readonly string _directory = Path.Combine(catalog.StateDirectory, "chats");
    private readonly Lock _gate = new();
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static string Key(string chatId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(chatId)));

    internal static ActiveScenario Read(string path, DataUpgrade? upgrade = null, bool archived = false) =>
        Parse(path, File.ReadAllText(path), upgrade, archived);

    private static ActiveScenario Parse(string path, string content, DataUpgrade? upgrade, bool archived)
    {
        var document = DataSchema.Current.Read(path, content, DocumentKind.Chat, upgrade);
        var item = document.Deserialize<ActiveScenario>(Options);
        item?.Timeouts?.Validate();
        var name = Path.GetFileNameWithoutExtension(path);
        if (item is null || (archived ? !name.StartsWith(item.Id + "-", StringComparison.Ordinal) : name != item.Id) ||
            item.LastFollowUpWaitMinutes is < 0 or > AutomationSettings.FinalWait ||
            item.ActiveHairstyles.Any(pair => pair.Value is null || string.IsNullOrWhiteSpace(pair.Value.Id) ||
                string.IsNullOrWhiteSpace(pair.Value.Name)) ||
            item.ActiveClothing is { } clothing && Character.Slots.Any(slot => clothing.Slots.Get(slot).Any(layer =>
                layer is null || string.IsNullOrWhiteSpace(layer.Id) || string.IsNullOrWhiteSpace(layer.Name))))
            throw new InvalidDataException($"Ugyldig scenariekopi i '{path}'.");
        return item;
    }

    private static string Serialize(ActiveScenario item) =>
        DataSchema.Current.Write(JsonSerializer.SerializeToNode(item, Options)!.AsObject());

    private void Save(ActiveScenario item, bool replace)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, item.Id + ".json");
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, Serialize(item));
            File.Move(temp, path, overwrite: replace);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal ActiveScenario? GetOrCreate(string chatId, Func<ActiveScenario?> create,
        Func<ActiveScenario, ActiveScenario>? prepare = null)
    {
        lock (_gate)
        {
            var path = Path.Combine(_directory, Key(chatId) + ".json");
            var exists = File.Exists(path);
            var item = exists ? Read(path) : create();
            if (item is null) return null;
            var result = prepare?.Invoke(item) ?? item;
            if (!exists || !ReferenceEquals(item, result))
                Save(result, replace: exists);
            return result;
        }
    }

    // The worker has at most one turn in flight. Its proposed development is visible
    // only to that turn's filter. A failed completion never updates notes or deliveries.
    private sealed record Pending(ActiveScenario Original, ActiveScenario Draft, string UserId, string ReplyId)
    {
        internal ActiveScenario? Delivered { get; set; }
    }

    private Pending? _pending;

    private ActiveScenario? Unchanged(ActiveScenario expected)
    {
        var current = Find(expected.ChatId);
        return current?.Revision == expected.Revision && current.LastActivityAt == expected.LastActivityAt &&
            current.LastFollowUpWaitMinutes == expected.LastFollowUpWaitMinutes
            ? current : null;
    }

    internal bool BeginTurn(ActiveScenario expected, string development, string userId, string replyId)
    {
        lock (_gate)
        {
            if (_pending is not null || Unchanged(expected) is not { AutoUpdate: true } current) return false;
            var now = _clock.GetUtcNow();
            if (current.AutomationPausedUntil > now || current.AutoArchiveAt <= now) return false;
            var notes = current.Notes;
            if (current.AutomaticNote is { Length: > 0 } previous && notes.EndsWith(previous, StringComparison.Ordinal))
                notes = notes[..^previous.Length].TrimEnd();
            var draft = current with
            {
                Notes = notes.Length == 0 ? development : $"{notes}\n\n{development}",
                AutomaticNote = development,
                Revision = Guid.NewGuid()
            };
            if (draft.Notes == current.Notes) return false;
            _pending = new Pending(current, draft, userId, replyId);
            return true;
        }
    }

    internal ActiveScenario? ForPrompt(string chatId, PromptRequest request, Func<ActiveScenario?> create,
        Func<ActiveScenario, bool, ActiveScenario> prepare)
    {
        lock (_gate)
        {
            if (_pending is not { } pending || pending.Original.ChatId != chatId ||
                request.SceneTurnId != pending.UserId && request.SceneTurnId != pending.ReplyId)
                return GetOrCreate(chatId, create, chat => prepare(chat, false));

            if (pending.Original.Model != request.Model || request.SceneMode is null ||
                Unchanged(pending.Original) is null) return null;
            // Populate the per-request version and previous delivery even on a replay.
            return pending.Delivered = prepare(pending.Delivered ?? pending.Draft, true);
        }
    }

    internal string FinishTurn(bool verified, int waitMinutes)
    {
        lock (_gate)
        {
            var pending = _pending!;
            _pending = null;
            if (!verified) return "unverified";
            if (pending.Delivered is not { } delivered) return "filter";
            if (Unchanged(pending.Original) is null) return "changed";
            // Commit the step together with the verified note. Retries and failed calls do not advance it.
            Save(delivered.Touch(_clock.GetUtcNow(), catalog.Current.ScenarioDefaults) with
            {
                LastFollowUpWaitMinutes = waitMinutes,
                AutoUpdate = waitMinutes < AutomationSettings.FinalWait,
                FollowUpTurns = [.. delivered.FollowUpTurns ?? [], SceneVersion.Fingerprint(pending.UserId),
                    SceneVersion.Fingerprint(pending.ReplyId)]
            }, replace: true);
            return "updated";
        }
    }

    internal ActiveScenario[] List()
    {
        lock (_gate)
        {
            return !Directory.Exists(_directory) ? [] :
                Directory.EnumerateFiles(_directory, "*.json").Select(path => Read(path) with { Deliveries = null, FollowUpTurns = null })
                    .OrderByDescending(item => item.LastActivityAt)
                    .ThenByDescending(item => item.CreatedAt).ToArray();
        }
    }

    internal IResult Overview()
    {
        var items = List();
        var now = _clock.GetUtcNow();
        var defaults = catalog.Current.ScenarioDefaults;
        return Results.Ok(new
        {
            // Retain the former field for clients displaying the global default in hours.
            InactiveAfterHours = defaults.InactiveAfterMinutes / 60m,
            defaults.InactiveAfterMinutes,
            defaults.ArchiveAfterInactiveMinutes,
            Active = items.Where(item => item.InactiveAt > now),
            Inactive = items.Where(item => item.InactiveAt <= now)
        });
    }

    // Each file is read and transferred under the same lock as prompt delivery and edits.
    // Release it between files so a large archive run cannot monopolise the chat store.
    internal DateTimeOffset ArchiveExpired(ILogger logger, CancellationToken token = default)
    {
        var next = _clock.GetUtcNow().AddMinutes(1);
        if (!Directory.Exists(_directory)) return next;
        foreach (var path in Directory.GetFiles(_directory, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                lock (_gate)
                {
                    if (!File.Exists(path)) continue;
                    var content = File.ReadAllText(path);
                    var item = Parse(path, content, null, archived: false);
                    if (item.AutoArchiveAt is not { } deadline) continue;
                    var now = _clock.GetUtcNow();
                    if (deadline <= now)
                    {
                        // A verified turn renews activity. A failed one leaves the old deadline intact.
                        if (_pending?.Original.ChatId != item.ChatId)
                        {
                            Archive(path, content, item, Guid.NewGuid());
                            continue;
                        }
                        deadline = now.AddSeconds(5);
                    }
                    if (deadline < next) next = deadline;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException)
            {
                logger.LogWarning("Kunne ikke kontrollere en scenariefrist ({ErrorType}).", ex.GetType().Name);
            }
        }
        return next;
    }

    internal sealed record ArchiveSummary(string ArchiveId, string ChatId, string Model, string Character,
        string? ScenarioId, string Title, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt, string Excerpt,
        string? Portrait);

    private string ArchiveDirectory => Path.Combine(_directory, "archive");

    private static bool IsArchiveId(string id) =>
        id.Length == 97 && id[64] == '-' && id.Take(64).All(char.IsAsciiHexDigit) &&
        Guid.TryParseExact(id.AsSpan(65), "N", out _);

    internal ArchiveSummary[] ListArchive()
    {
        lock (_gate)
        {
            if (!Directory.Exists(ArchiveDirectory)) return [];
            var entries = new List<ArchiveSummary>();
            foreach (var path in Directory.EnumerateFiles(ArchiveDirectory, "*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!IsArchiveId(id)) continue;
                var item = Read(path, archived: true);
                var excerpt = string.IsNullOrWhiteSpace(item.Notes) ? item.Scene.Prompt : item.Notes;
                entries.Add(new(id, item.ChatId, item.Model, item.Character, item.ScenarioId,
                    item.Title, item.CreatedAt, item.ArchivedAt, excerpt.Length > 240 ? excerpt[..240] + "…" : excerpt,
                    item.Scene.Portrait));
            }
            return entries.OrderByDescending(x => x.ArchivedAt ?? x.CreatedAt)
                .ThenBy(x => x.ArchiveId, StringComparer.Ordinal).ToArray();
        }
    }

    private IResult WithArchive(string id, Func<string, string, ActiveScenario, IResult> action)
    {
        if (!IsArchiveId(id)) return Results.NotFound();
        lock (_gate)
        {
            var path = Path.Combine(ArchiveDirectory, id + ".json");
            if (!File.Exists(path)) return Results.NotFound("Scenariet findes ikke længere i arkivet.");
            var content = File.ReadAllText(path);
            return action(path, content, Parse(path, content, null, archived: true));
        }
    }

    internal IResult ViewArchive(string id) => WithArchive(id, (_, _, item) =>
        Results.Ok(new
        {
            Item = item with { Deliveries = null },
            HasActive = File.Exists(Path.Combine(_directory, item.Id + ".json"))
        }));

    internal IResult Restore(string id) => WithArchive(id, (path, content, item) =>
    {
        var active = Path.Combine(_directory, item.Id + ".json");
        if (File.Exists(active))
            return Results.Conflict("Chatten har allerede et aktivt scenarie. Afslut det først.");
        // Start a fresh revision and deliver the complete scene once to each participant.
        return Transfer(path, content, active, item.Touch(_clock.GetUtcNow(), catalog.Current.ScenarioDefaults) with
        {
            ArchivedAt = null,
            Revision = Guid.NewGuid(), Deliveries = null
        }, archived: false);
    });

    internal IResult DeleteArchived(string id) => WithArchive(id, (path, _, _) =>
    {
        File.Delete(path);
        return Results.NoContent();
    });

    // Install and verify the edited snapshot, rolling back both paths on failure.
    private static IResult Transfer(string path, string content, string destination, ActiveScenario item, bool archived)
    {
        FileBatch.Install(new() { [path] = content }, new() { [destination] = Serialize(item) },
            () => Read(destination, archived: archived));
        return Results.NoContent();
    }

    internal ActiveScenario? Find(string chatId) => GetOrCreate(chatId, () => null);

    internal IResult Command(ScenarioCommand request)
    {
        if (!request.Valid) return Results.BadRequest("Ugyldig kommando eller varighed.");
        lock (_gate)
        {
            var current = catalog.Current;
            var path = Path.Combine(_directory, Key(request.ChatId) + ".json");
            if (!File.Exists(path))
                return Results.NotFound("Chatten har intet aktivt scenarie.");
            var content = File.ReadAllText(path);
            var item = Parse(path, content, null, archived: false);
            if (item.Model != request.Model || current.Models.GetValueOrDefault(request.Model)?.Character != item.Character)
                return Results.Conflict("Brug modellen, der startede scenariet.");

            var now = _clock.GetUtcNow();
            if (request.Command == "/status")
                return Results.Ok(new { message = ScenarioCommand.Status(item, current, now) });

            var turn = string.IsNullOrWhiteSpace(request.TurnId) ? null : SceneVersion.Fingerprint(request.TurnId);
            if (turn is not null && item.LastCommandTurn == turn)
                return Results.Ok(new { message = "Kommandoen er allerede udført. " + ScenarioCommand.Automation(item, current, now) });

            if (request.Command == "/endscenario")
            {
                // A late retry of the same Open WebUI turn must not close a new story in this chat.
                var archiveId = turn is null ? Guid.NewGuid() : Guid.ParseExact(turn[..32], "N");
                if (File.Exists(ArchivePath(item.Id, archiveId)))
                    return Results.Ok(new { message = "Den tidligere historie er allerede arkiveret." });
                Archive(path, content, item with { LastActivityAt = now, LastCommandTurn = turn }, archiveId);
                return Results.Ok(new { message = "Scenariet er afsluttet og arkiveret. Næste almindelige besked starter et nyt." });
            }

            var pause = request.Command == "/pause";
            if (pause && !item.AutoUpdate)
                return Results.Conflict("Opfølgning er allerede slået fra. Brug /startautomation for at slå den til.");
            var enabled = request.Command != "/stopautomation";
            if (!pause && enabled == item.AutoUpdate && item.AutomationPausedUntil is null)
                return Results.Ok(new { message = ScenarioCommand.Automation(item, current, now) });

            var updated = item.Touch(now, current.ScenarioDefaults) with
            {
                AutoUpdate = enabled,
                AutomationPausedUntil = pause ? now.AddMinutes(request.Minutes!.Value) : null,
                LastFollowUpWaitMinutes = pause ? item.LastFollowUpWaitMinutes : 0,
                FollowUpTurns = pause ? item.FollowUpTurns : null,
                LastCommandTurn = turn,
                Revision = Guid.NewGuid()
            };
            Save(updated, replace: true);
            return Results.Ok(new { message = ScenarioCommand.Automation(updated, current, now) });
        }
    }

    private string ArchivePath(string id, Guid archiveId) =>
        Path.Combine(ArchiveDirectory, $"{id}-{archiveId:N}.json");

    private IResult Archive(string path, string content, ActiveScenario item, Guid archiveId)
    {
        var destination = ArchivePath(item.Id, archiveId);
        return Transfer(path, content, destination, item with
        {
            ArchivedAt = _clock.GetUtcNow(), Deliveries = null, FollowUpTurns = null
        }, archived: true);
    }

    internal IResult Update(string id, Edit edit, bool archive)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit))
            return Results.NotFound();

        lock (_gate)
        {
            var path = Path.Combine(_directory, id + ".json");
            if (!File.Exists(path))
                return Results.NotFound("Scenariet er allerede afsluttet.");

            var content = File.ReadAllText(path);
            var item = Parse(path, content, null, archived: false);
            if (item.Revision != edit.Revision)
                return Results.Conflict("Scenariet er ændret i en anden fane. Opdatér listen og prøv igen.");

            if (string.IsNullOrWhiteSpace(edit.Title) || string.IsNullOrWhiteSpace(edit.Prompt) || edit.Notes is null)
                return Results.BadRequest("Angiv titel og scenarietekst.");

            var clothing = item.ActiveClothing;
            if (edit.Slots is { Count: > 0 })
                clothing = (clothing ?? new ClothingState(null, new ClothingSlots()))
                    .Apply(edit.Slots, catalog.Current.Characters.GetValueOrDefault(item.Character));

            // Only explicit edits replace a snapshot. Retired hairstyles survive unrelated saves.
            foreach (var (actor, choice) in edit.Hairstyles ?? [])
            {
                if (choice is null || actor != item.Character && item.Scene.Participants?.ContainsKey(actor) != true)
                    return Results.BadRequest("Kontrollér figur og frisure i scenariet.");
                if (choice.Length == 0)
                    item.ActiveHairstyles.Remove(actor);
                else if (catalog.Current.Characters.GetValueOrDefault(actor)
                    ?.SelectHairstyle(choice, Random.Shared.Next) is { } selected)
                    item.ActiveHairstyles[actor] = selected;
                else
                    return Results.BadRequest("Vælg en frisure, der hører til figuren.");
            }

            var toggleChanged = edit.AutoUpdate is { } enabled && enabled != item.AutoUpdate;
            var updated = item.Touch(_clock.GetUtcNow(), catalog.Current.ScenarioDefaults) with
            {
                Title = edit.Title.Trim(),
                Scene = item.Scene with { Prompt = edit.Prompt.Trim() },
                Notes = edit.Notes.Trim(),
                AutomaticNote = edit.Notes.Trim() == item.Notes ? item.AutomaticNote : null,
                AutoUpdate = edit.AutoUpdate ?? item.AutoUpdate,
                AutomationPausedUntil = toggleChanged ? null : item.AutomationPausedUntil,
                LastFollowUpWaitMinutes = toggleChanged ? 0 : item.LastFollowUpWaitMinutes,
                FollowUpTurns = toggleChanged ? null : item.FollowUpTurns,
                ActiveClothing = clothing,
                Revision = Guid.NewGuid()
            };
            if (archive) return Archive(path, content, updated, Guid.NewGuid());
            Save(updated, replace: true);
            return Results.NoContent();
        }
    }
}
