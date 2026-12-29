using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class SceneDeliveryTests : IDisposable
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"agnes":{"character":"a","scenario":"owl"},"birk":{"character":"b","scenario":"owl"}},
          "characters":{
            "a":{"systemPrompt":"Agnes taler med {{USER_NAME}}.","periods":[],
                 "default":{"prompt":"Lyt efter uglen.","extraLayers":[{"garment":"wool"}]},
                 "wardrobe":{"silver":{"slot":"ring1","name":"en sølvring"},
                             "wool":{"slot":"body","name":"en trøje"},
                             "coat":{"slot":"body","name":"en frakke"}}},
            "b":{"systemPrompt":"Birk","periods":[]}
          },
          "scenarios":{"owl":{"prompt":"Et brev til {{USER_NAME}}. {{CURRENT_TIME}}","participants":{"a":{},"b":{}}}}
        }
        """;

    private readonly TestServer _server = new() { InitialJson = Story, Split = true };
    private readonly HttpClient _client;

    public SceneDeliveryTests()
    {
        _client = _server.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        _client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        _client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    private async Task<PromptResponse> Ask(string? turn = null, string? mode = "changes", string? chatId = "chat",
        string model = "agnes", string user = "Louise", string time = "12:00")
    {
        using var response = await _client.PostAsJsonAsync("/api/prompt", new
        {
            model,
            chatId,
            sceneMode = mode,
            sceneTurnId = turn,
            variables = new Dictionary<string, string> { ["USER_NAME"] = user, ["CURRENT_TIME"] = time }
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
    }

    private async Task<ActiveScenarios.ArchiveSummary[]> Archive() =>
        (await _client.GetFromJsonAsync<ActiveScenarios.ArchiveSummary[]>("/api/admin/archive"))!;

    private async Task End(ActiveScenario chat, string title)
    {
        using var end = await _client.PostAsJsonAsync($"/api/admin/active/{chat.Id}/archive", new
        {
            chat.Revision, title, prompt = "Et nyt brev.", notes = "Brevet er åbnet.",
            slots = new { ring1 = "silver" }
        });
        Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
    }

    [Fact]
    public async Task ArchiveIncludesLastEditsAndRestoresSnapshotWithFreshDelivery()
    {
        await Ask();
        await Ask(model: "birk");
        var chat = await Chat();
        var url = $"/api/admin/active/{chat.Id}";
        using var invalid = await _client.PostAsJsonAsync(url + "/archive",
            new { chat.Revision, title = " ", prompt = "Tekst", notes = "" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty(await Archive());
        Assert.Equal(chat.Revision, (await Chat()).Revision);
        await End(chat, "Brevets segl");
        Assert.Empty((await _client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        var entry = Assert.Single(await Archive());
        Assert.NotNull(entry.ArchivedAt);
        Assert.Equal(chat.CreatedAt, entry.CreatedAt);
        Assert.Equal("Brevets segl", entry.Title);
        Assert.Equal("Brevet er åbnet.", entry.Excerpt);
        var route = "/api/admin/archive/" + entry.ArchiveId;
        var view = await _client.GetFromJsonAsync<System.Text.Json.JsonElement>(route);
        Assert.False(view.GetProperty("hasActive").GetBoolean());
        Assert.False(view.GetProperty("item").TryGetProperty("deliveries", out _));
        Assert.Equal("Et nyt brev.", view.GetProperty("item").GetProperty("scene").GetProperty("prompt").GetString());
        var reopened = new ActiveScenarios(_server.Services.GetRequiredService<CatalogStore>());
        Assert.Equal(entry, Assert.Single(reopened.ListArchive()));

        using var restore = await _client.PostAsync(route + "/restore", null);
        Assert.Equal(HttpStatusCode.NoContent, restore.StatusCode);
        Assert.Empty(await Archive());
        var saved = await Chat();
        Assert.Equal(chat.ChatId, saved.ChatId);
        Assert.Equal(chat.Opening, saved.Opening);
        Assert.Equal("silver", Assert.Single(saved.ActiveClothing!.Slots.Ring1).Id);
        Assert.NotEqual(chat.Revision, saved.Revision);
        Assert.Null(saved.ArchivedAt);
        using var stale = await _client.PostAsJsonAsync(url,
            new { chat.Revision, chat.Title, chat.Scene.Prompt, chat.Notes });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var prompt = await Ask();
        Assert.Equal("full", prompt.SceneUpdate);
        Assert.Contains("Brevet er åbnet.", prompt.Context);
        Assert.Contains("sølvring", prompt.Context);
        Assert.Empty((await Ask()).Context);
        Assert.Equal("full", (await Ask(model: "birk")).SceneUpdate);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(route)).StatusCode);
        Assert.Equal(saved.Revision, (await Chat()).Revision);
    }

    [Fact]
    public async Task ArchiveDoesNotOverwriteChatsAndDeletesOnlyTheChosenCopy()
    {
        await Ask();
        await End(await Chat(), "Første");
        var first = Assert.Single(await Archive());
        var url = "/api/admin/archive/" + first.ArchiveId;
        await Ask();
        var next = await Chat();
        using var blocked = await _client.PostAsync(url + "/restore", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(next.Revision, (await Chat()).Revision);
        Assert.Single(await Archive());
        await End(next, "Andet");
        var entries = await Archive();
        Assert.Equal(2, entries.Length);
        Assert.NotEqual(entries[0].ArchiveId, entries[1].ArchiveId);
        using var unauthorized = _server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthorized.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/admin/archive/" + next.Id)).StatusCode);
        using var deleted = await _client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync(url + "/restore", null)).StatusCode);
        Assert.Equal("Andet", Assert.Single(await Archive()).Title);
        Assert.Single(Directory.GetFiles(Path.Combine(_server.CatalogPath + ".state", "chats", "archive")));
    }

    [Fact]
    public async Task LegacyArchiveCanBeReactivatedOnlyOnce()
    {
        await Ask();
        var chat = await Chat();
        var root = Path.Combine(_server.CatalogPath + ".state", "chats");
        var folder = Directory.CreateDirectory(Path.Combine(root, "archive"));
        File.Move(Path.Combine(root, chat.Id + ".json"), Path.Combine(folder.FullName, $"{chat.Id}-{Guid.NewGuid():N}.json"));
        var entry = Assert.Single(await Archive());
        Assert.Null(entry.ArchivedAt);
        var url = "/api/admin/archive/" + entry.ArchiveId + "/restore";
        var requests = await Task.WhenAll(_client.PostAsync(url, null), _client.PostAsync(url, null));
        Assert.Single(requests, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(requests, r => r.StatusCode == HttpStatusCode.NotFound);
        Assert.Equal(chat.ChatId, (await Chat()).ChatId);
        Assert.Equal("full", (await Ask()).SceneUpdate);
    }

    private async Task<ActiveScenario> Chat() =>
        Assert.Single((await _client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);

    private async Task Edit(object? slots = null, string? notes = null, string? prompt = null, string? title = null)
    {
        var chat = await Chat();
        using var result = await _client.PostAsJsonAsync("/api/admin/active/" + chat.Id, new
        {
            chat.Revision,
            title = title ?? chat.Title,
            prompt = prompt ?? chat.Scene.Prompt,
            notes = notes ?? chat.Notes,
            slots
        });
        result.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task OnlyChangedPartsReachTheNextTurnAndRetry()
    {
        var first = await Ask("first");
        Assert.Equal("full", first.SceneUpdate);
        Assert.NotNull(first.SceneRevision);
        Assert.Contains("Et brev til Louise. 12:00", first.Context);
        Assert.Contains("en trøje", first.Context);
        Assert.Equal(first, await Ask("first"));
        var next = await Ask("second", user: "Anne", time: "12:30");
        Assert.Equal(first.SceneRevision, next.SceneRevision);
        Assert.Equal("unchanged", next.SceneUpdate);
        Assert.Empty(next.Context);
        Assert.Equal("Agnes taler med Anne.", next.SystemPrompt);
        var log = await _client.GetStringAsync("/api/admin/debug");
        Assert.Contains("\"sceneUpdate\":\"unchanged\"", log);
        Assert.DoesNotContain(first.SceneRevision, log);
        Assert.DoesNotContain("Louise", log);

        await Edit(new { ring1 = new[] { "silver" } });
        var view = await Ask(mode: null);
        Assert.Contains("en sølvring", view.Context);
        var ring = await Ask("third");
        Assert.NotEqual(first.SceneRevision, ring.SceneRevision);
        Assert.Equal(view.SceneRevision, ring.SceneRevision);
        Assert.Equal("changes", ring.SceneUpdate);
        Assert.Equal("[Ændringer i påklædning]\nRing 1 · en sølvring", ring.Context);
        Assert.Equal(ring, await Ask("third"));
        Assert.Empty((await Ask("fourth")).Context);

        await Edit(notes: "{{USER_NAME}} åbner brevet.");
        var note = await Ask("fifth");
        Assert.Equal("[Seneste udvikling]\nLouise åbner brevet.", note.Context);
        Assert.Equal("silver", Assert.Single(note.Slots.Ring1).Id);
        await Edit(new { body = new[] { "wool", "coat" } });
        Assert.Equal("[Ændringer i påklædning]\nOverkrop (inderst til yderst) · en trøje → en frakke",
            (await Ask("sixth")).Context);
        await Edit(new { ring1 = Array.Empty<string>() });
        Assert.Equal("[Ændringer i påklædning]\nRing 1 · tom", (await Ask("seventh")).Context);
        await Edit(notes: "", prompt: "Uglen er fløjet.");
        var update = await Ask("eighth");
        Assert.StartsWith("[Opdateret scene]\nUglen er fløjet.\n[Seneste udvikling]", update.Context);
        Assert.Contains("fjernet", update.Context);
        await Edit(title: "Nyt navn");
        Assert.Empty((await Ask("ninth")).Context);
    }

    [Fact]
    public async Task DeliverySurvivesReopeningAndStaysSeparateFromEditorAndOtherModels()
    {
        var before = await Ask(mode: null);
        var chat = await Chat();
        Assert.Equal(before, await Ask("turn-one"));
        Assert.Equal(chat.Revision, (await Chat()).Revision);
        var store = _server.Services.GetRequiredService<CatalogStore>();
        var reopened = new ActiveScenarios(store);
        var result = Prompts.Resolve(new("agnes", ChatId: "chat", SceneMode: "changes", SceneTurnId: "two"),
            store.Current, DateTimeOffset.UtcNow, null, reopened);
        Assert.Empty(Assert.IsType<Ok<PromptResponse>>(result).Value!.Context);
        var data = await File.ReadAllTextAsync(Path.Combine(store.StateDirectory, "chats", chat.Id + ".json"));
        Assert.DoesNotContain("Louise", data);
        Assert.DoesNotContain("turn-one", data);
        Assert.DoesNotContain("deliveries", await _client.GetStringAsync("/api/admin/active"));

        var other = await Ask(model: "birk");
        Assert.Equal("full", other.SceneUpdate);
        Assert.DoesNotContain("en trøje", other.Context);
        await Edit(new { ring1 = "silver" });
        Assert.Empty((await Ask(model: "birk")).Context);
        Assert.Contains("sølvring", (await Ask()).Context);
        await Edit(notes: "Seglet er brudt.");
        Assert.Contains("Seglet", (await Ask(model: "birk")).Context);
        Assert.Contains("Seglet", (await Ask()).Context);
        var latest = await Chat();
        using var archive = await _client.PostAsJsonAsync("/api/admin/active/" + latest.Id + "/archive",
            new { latest.Revision, latest.Title, latest.Scene.Prompt, latest.Notes });
        archive.EnsureSuccessStatusCode();
        Assert.Equal("full", (await Ask()).SceneUpdate);
    }

    [Fact]
    public async Task OnlyOneConcurrentCallStartsTheSceneAndFullContextIsAlwaysAvailable()
    {
        var requests = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Ask()));
        Assert.Single(requests, p => p.SceneUpdate == "full");
        Assert.Equal(7, requests.Count(p => p.Context.Length == 0));
        Assert.Equal("full", (await Ask(chatId: "new")).SceneUpdate);
        for (var i = 0; i < 2; i++)
        {
            Assert.Contains("[Scenens udgangspunkt]", (await Ask(mode: "always")).Context);
            Assert.Contains("Et brev", (await Ask(chatId: null)).Context);
        }
        Assert.Empty((await Ask()).Context);
    }

    [Fact]
    public async Task InvalidDeliveryOptionsDoNotCreateAChat()
    {
        foreach (var request in new[] { new PromptRequest("agnes", ChatId: "c", SceneMode: "unknown"),
            new PromptRequest("agnes", ChatId: "c", SceneMode: "changes", SceneTurnId: new string('x', 201)) })
        {
            using var response = await _client.PostAsJsonAsync("/api/prompt", request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Empty((await _client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }
}
