using System.Text.Json;

namespace ScenarioServer;

internal sealed class ScenarioLauncher(CatalogStore catalogs, ActiveScenarios chats, Weather weather,
    TimeProvider clock, OpenWebUiConnection connection)
{
    internal sealed record Selection(string? Scenario = null, bool RoutineOnly = false,
        string? Character = null, string? Model = null, DateOnly? LocalDate = null, string? LocalTime = null,
        int? PreviewDraw = null)
    {
        // Only the scheduler can supply this. A manual API request cannot select a period.
        internal Period? SelectedPeriod { get; init; }

        internal DateTime OpeningTime(Catalog catalog, DateTimeOffset now)
        {
            if (LocalDate is null && LocalTime is null && PreviewDraw is null)
                return TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
            if (LocalDate is not { } date || LocalTime is null || !Period.TryParseTime(LocalTime, out var time) ||
                PreviewDraw is < 0)
                throw new InvalidDataException("Vælg en gyldig dato og et klokkeslæt til prøven.");
            return date.ToDateTime(time);
        }
    }
    internal sealed record Outcome(string State, int? Status, string Model, string? Suggestion, string? ChatId, string? Url);
    private sealed record Choice(string Model, string Character, string Name);
    private readonly OpenWebUiFolders _folders = new();

    private static string? FolderName(string? scene, Catalog catalog)
    {
        if (scene is null) return "Scenebook";
        if (!catalog.Scenarios.TryGetValue(scene, out var template) || !template.UseOpenWebUiFolder) return null;
        return string.IsNullOrWhiteSpace(template.Name) ? scene : template.Name.Trim();
    }

    private static Choice[] Eligible(Selection selection, Catalog catalog, DateTime local)
    {
        if (selection.RoutineOnly == (selection.Scenario is not null))
            throw new InvalidDataException("Vælg enten døgnrytme eller et scenarie.");
        var date = DateOnly.FromDateTime(local);
        var time = TimeOnly.FromDateTime(local);
        Scenario? scene = null;
        if (selection.Scenario is not null && !catalog.Scenarios.TryGetValue(selection.Scenario, out scene))
            throw new InvalidDataException("Ukendt scenarie.");

        // Only a binding fixed to this exact scene can bypass the participant window.
        return catalog.Models.Where(pair =>
        {
            var binding = pair.Value;
            if (selection.Character is not null && binding.Character != selection.Character) return false;
            if (scene is null) return true;
            return binding.Scenario == selection.Scenario
                ? scene.Available(catalog, binding.Character, date, time)
                : scene.CanStart(catalog, binding.Character, date, time);
        }).Select(pair => new Choice(pair.Key, pair.Value.Character,
            catalog.Characters[pair.Value.Character].Name ?? pair.Value.Character)).ToArray();
    }

    internal async Task<IResult> OptionsAsync(Selection selection, CancellationToken token)
    {
        var catalog = catalogs.Current;
        var local = selection.OpeningTime(catalog, clock.GetUtcNow());
        var eligible = Eligible(selection, catalog, local);
        var folderName = FolderName(selection.Scenario, catalog);
        var settings = connection.Read();
        if (settings is null || eligible.Length == 0)
        {
            Participation? outsideWindow = null;
            if (eligible.Length == 0 && selection.Scenario is { } id && selection.Character is { } actor &&
                catalog.Scenarios[id].Participants?.GetValueOrDefault(actor) is { } window &&
                !window.Contains(TimeOnly.FromDateTime(local)))
                outsideWindow = window;
            return Results.Ok(new { choices = eligible, url = settings?.Url, folderName, outsideWindow });
        }

        using var http = connection.CreateClient(settings);
        var check = await OpenWebUiConnection.CheckModels(http, token);
        return Results.Ok(new
        {
            url = settings.Url, folderName,
            modelCheck = check.Models is not null ? "ok" : check.Restricted ? "restricted" : "failed",
            check.Status,
            choices = eligible.Where(c => check.Allows(c.Model)),
            unavailable = eligible.Where(c => check.Models is not null && !check.Allows(c.Model))
                .Select(c => new { c.Model, suggestion = check.Suggest(c.Model) })
        });
    }

    internal async Task<IResult> StartAsync(Selection selection, CancellationToken token, Catalog? automatic = null)
    {
        var catalog = catalogs.Current;
        var now = clock.GetUtcNow();
        var local = automatic is null ? selection.OpeningTime(catalog, now)
            : TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
        var choice = Eligible(selection, catalog, local).SingleOrDefault(c => c.Model == selection.Model);
        if (automatic is not null && !ReferenceEquals(automatic, catalog)) return Results.Conflict();
        if (choice is null || choice.Character != selection.Character)
            return Results.UnprocessableEntity("Modellen kan ikke starte dette scenarie nu. Kontrollér deltager, tidspunkt, ugedag og mærkedag.");
        var settings = connection.Read();
        if (settings is null) return Results.BadRequest("Tilslut Open WebUI under Indstillinger.");

        var model = choice.Model;
        var scene = selection.Scenario;
        var title = scene is null ? choice.Name : $"{choice.Name} · {catalog.Scenarios[scene].Name ?? scene}";
        var forecast = catalog.Models[model].Weather ?? weather.Current ?? catalog.FallbackWeather;
        using var http = connection.CreateClient(settings);
        string? chatId = null;
        var stage = "create";
        IResult Report(string state, int? status = null, string? suggestion = null) =>
            Results.Ok(new Outcome(state, status, model, suggestion, chatId,
                chatId is null ? null : $"{settings.Url}/c/{chatId}"));
        // The list may have changed since the dialog opened. Direct API callers skip the dialog.
        var check = await OpenWebUiConnection.CheckModels(http, token);
        if (!check.Allows(model))
            return check.Models is null ? Report("models", check.Status) : Report("model", suggestion: check.Suggest(model));
        ModelTools? tools = null;
        var binding = catalog.Models[model];
        if (binding.UseModelTools)
        {
            if (check.Find(model) is not { } remote) return Report("models", check.Status);
            tools = ModelTools.From(remote, settings.FilterId, binding.EnableWebSearch);
        }
        bool CanStillStart()
        {
            if (automatic is null) return true;
            now = clock.GetUtcNow();
            local = TimeZoneInfo.ConvertTime(now, catalog.Zone).DateTime;
            return ReferenceEquals(catalogs.Current, automatic) && connection.Read() == settings &&
                AutomationService.CanStart(automatic, selection, local, chats.List());
        }

        if (!CanStillStart()) return Results.Conflict();
        try
        {
            string? folderId = null;
            if (FolderName(scene, catalog) is { } folderName)
            {
                stage = "folder";
                folderId = await _folders.ResolveAsync(http, folderName, token);
                if (!CanStillStart()) return Results.Conflict();
            }

            stage = "create";
            var chat = new
            {
                title, models = new[] { model }, @params = new { }, messages = Array.Empty<object>(),
                history = new { messages = new { }, currentId = (string?)null },
                timestamp = now.ToUnixTimeMilliseconds()
            };
            // Open WebUI's ChatForm takes folder_id alongside chat, not inside it.
            var create = new Dictionary<string, object> { ["chat"] = chat };
            if (folderId is not null) create["folder_id"] = folderId;
            using var created = await http.PostAsJsonAsync("api/v1/chats/new", create, token);
            created.EnsureSuccessStatusCode();
            var root = await created.Content.ReadFromJsonAsync<JsonElement>(token);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || !Guid.TryParseExact(id.GetString(), "D", out _))
                return Report(stage);
            chatId = id.GetString()!;
            if (folderId is not null && (!root.TryGetProperty("folder_id", out var assigned) ||
                assigned.ValueKind != JsonValueKind.String || !assigned.ValueEquals(folderId)))
                return Report("placement");
            stage = "bind";
            var userId = Guid.NewGuid().ToString();
            var replyId = Guid.NewGuid().ToString();
            var preview = automatic is null && selection.LocalDate.HasValue;
            var opening = Prompts.BuildOpening(catalog, model, scene, DateOnly.FromDateTime(local),
                TimeOnly.FromDateTime(local), forecast, chatId, now, true, out _, autoStart: automatic is not null,
                selectedPeriod: selection.SelectedPeriod,
                drawId: preview && selection.PreviewDraw is int draw ? $"preview-{draw}" : null);
            if (preview)
                opening = opening with { Preview = new(local, SceneVersion.Fingerprint(userId), SceneVersion.Fingerprint(replyId)) };
            if (!ReferenceEquals(chats.GetOrCreate(chatId, () => opening), opening)) return Report(stage);

            // The normal inlet supplies the character and scene before any model tools run.
            stage = "complete";
            using var completed = await SendTurn(http, settings, model, chatId, null, [], userId, replyId, now, token, tools, folderId: folderId);
            if (completed.StatusCode == System.Net.HttpStatusCode.BadRequest &&
                await IsMissingModel(completed.Content, token))
                return Report("model", 400);
            completed.EnsureSuccessStatusCode();

            // A successful HTTP response alone doesn't prove the model or the filter ran.
            stage = "verify";
            var state = await VerifyTurn(http, chatId, replyId, userId, tools is not null, token);
            if (state == ReplyState.Approval) return Report("approval");
            if (state != ReplyState.Saved) return Report(stage);
            var delivered = chats.Find(chatId)?.Deliveries?.ContainsKey(model) == true;
            return Report(delivered ? "started" : "filter");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
            InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Do not echo remote bodies or retry a POST. Once a chat exists, return its link.
            return Report(stage, (int?)(ex as HttpRequestException)?.StatusCode);
        }
    }

    internal sealed record Message(string Role, string Content);

    internal static Task<HttpResponseMessage> SendTurn(HttpClient http, OpenWebUiConnection.Settings settings,
        string model, string chatId, string? parentId, Message[] history, string userId, string replyId,
        DateTimeOffset now, CancellationToken token, ModelTools? tools, string? approvalMode = null,
        string? folderId = null)
    {
        var turn = new Dictionary<string, object?>
        {
            ["model"] = model, ["chat_id"] = chatId, ["id"] = replyId, ["parent_id"] = parentId,
            ["stream"] = tools is not null,
            ["filter_ids"] = tools?.FilterIds ?? (string.IsNullOrEmpty(settings.FilterId) ? [] : new[] { settings.FilterId }),
            ["user_message"] = new
            {
                id = userId, parentId, childrenIds = new[] { replyId },
                role = "user", content = "", models = new[] { model }, timestamp = now.ToUnixTimeSeconds()
            },
            ["messages"] = history.Append(new Message("user", ""))
        };
        if (folderId is not null) turn["folder_id"] = folderId;
        if (tools is not null)
        {
            // Open WebUI 0.14.1 resolves native built-ins only for a session. A dedicated
            // session starts an asynchronous run. Never borrow a browser session or automation ID.
            turn["session_id"] = "scenebook:" + replyId;
            turn["tool_ids"] = tools.ToolIds;
            turn["skill_ids"] = tools.SkillIds;
            turn["features"] = tools.Features;
            if (approvalMode is "ask" or "auto")
                turn["params"] = new { tool_approval_mode = approvalMode };
        }
        return http.PostAsJsonAsync("api/chat/completions", turn, token);
    }

    private static async Task<bool> IsMissingModel(HttpContent content, CancellationToken token)
    {
        // Never forward an arbitrary upstream error. It can contain prompts or credentials.
        try
        {
            var body = await content.ReadFromJsonAsync<JsonElement>(token);
            return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("detail", out var detail) &&
                detail.ValueKind == JsonValueKind.String && detail.ValueEquals("Model not found");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal enum ReplyState { Running, Saved, Approval, Failed }

    // Only re-read the saved turn. A second completion could run the same tool twice.
    internal static async Task<ReplyState> VerifyTurn(HttpClient http, string chatId, string replyId,
        string userId, bool waitForRun, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var delay = 400;
        try
        {
            while (true)
            {
                var saved = await http.GetFromJsonAsync<JsonElement>($"api/v1/chats/{chatId}", limit.Token);
                var state = InspectReply(saved, replyId, userId);
                if (state != ReplyState.Running || !waitForRun) return state;
                await Task.Delay(delay, limit.Token);
                delay = Math.Min(3000, delay * 2);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return ReplyState.Failed;
        }
    }

    private static ReplyState InspectReply(JsonElement root, string replyId, string userId)
    {
        var reply = root;
        foreach (var key in new[] { "chat", "history", "messages", replyId })
            if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty(key, out reply)) return ReplyState.Failed;
        static string? Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        if (Field(reply, "role") != "assistant" || Field(reply, "parentId") != userId ||
            reply.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null ||
            !reply.TryGetProperty("done", out var done)) return ReplyState.Failed;

        var structured = reply.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array;
        if (done.ValueKind == JsonValueKind.False)
        {
            if (structured && output.EnumerateArray().Any(item =>
                    Field(item, "type") == "function_call" && Field(item, "status") == "pending"))
                return ReplyState.Approval;
            return ReplyState.Running;
        }
        if (done.ValueKind != JsonValueKind.True) return ReplyState.Failed;
        if (!string.IsNullOrWhiteSpace(Field(reply, "content"))) return ReplyState.Saved;

        // Open WebUI can store the reply as structured output. Reasoning alone is not a reply.
        return structured && output.EnumerateArray().Any(item => Field(item, "type") == "message" &&
                item.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array &&
                parts.EnumerateArray().Any(part => !string.IsNullOrWhiteSpace(Field(part, "text"))))
            ? ReplyState.Saved : ReplyState.Failed;
    }
}
