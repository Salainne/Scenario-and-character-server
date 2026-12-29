using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ScenarioServer.Tests;

public sealed class ActivityTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 21, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Groups(decimal InactiveAfterHours, ActiveScenario[] Active, ActiveScenario[] Inactive);

    private readonly Clock _clock = new();
    private readonly TestServer _server = new()
    {
        InitialJson = """
            {
              "timeZone":"Europe/Copenhagen",
              "characters":{"a":{"systemPrompt":"Agnes","periods":[]},"b":{"systemPrompt":"Birk","periods":[]}},
              "models":{"agnes":{"character":"a","scenario":"owl"},"birk":{"character":"b"}},
              "scenarios":{"owl":{"prompt":"Et brev.","participants":{"a":{}}}}
            }
            """
    };
    private readonly HttpClient _client;
    private readonly ActiveScenarios _chats;
    private readonly CatalogStore _catalog;

    public ActivityTests()
    {
        var app = _server.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(_clock)));
        _client = app.CreateClient();
        _chats = app.Services.GetRequiredService<ActiveScenarios>();
        _catalog = app.Services.GetRequiredService<CatalogStore>();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        _client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        _client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    private async Task<PromptResponse> Ask(string chatId, string? turn = null)
    {
        using var response = await _client.PostAsJsonAsync("/api/prompt", new
        {
            model = "agnes", chatId, sceneMode = turn == null ? null : "changes", sceneTurnId = turn,
            localDate = "2010-01-01", localTime = "10:00"
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
    }

    private async Task<Groups> Overview() =>
        (await _client.GetFromJsonAsync<Groups>("/api/admin/active?grouped=true"))!;

    [Fact]
    public async Task IdleChatsMoveAtFiveHoursAndReturnWithoutChangingSceneOrEditRevision()
    {
        var first = await Ask("one", "first");
        var chat = Assert.Single((await Overview()).Active);
        Assert.Equal(_clock.Now, chat.CreatedAt);
        Assert.Equal(chat.CreatedAt, chat.LastActivityAt);
        _clock.Now = _clock.Now.AddHours(5).AddSeconds(-1);
        await Ask("two");
        Assert.Equal(2, (await Overview()).Active.Length);
        _clock.Now = _clock.Now.AddSeconds(1);
        var groups = await Overview();
        Assert.Equal(5, groups.InactiveAfterHours);
        Assert.Equal("two", Assert.Single(groups.Active).ChatId);
        Assert.Equal("one", Assert.Single(groups.Inactive).ChatId);

        var next = await Ask("one", "second");
        Assert.Equal("unchanged", next.SceneUpdate);
        Assert.Equal(first.SceneRevision, next.SceneRevision);
        var latest = await Overview();
        Assert.Empty(latest.Inactive);
        Assert.Equal(["one", "two"], latest.Active.Select(x => x.ChatId));
        Assert.Equal(_clock.Now, latest.Active[0].LastActivityAt);
        Assert.Equal(chat.CreatedAt, latest.Active[0].CreatedAt);
        Assert.Equal(chat.Revision, latest.Active[0].Revision);
        var flat = await _client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active");
        Assert.Equal(["one", "two"], flat!.Select(x => x.ChatId));
    }

    [Fact]
    public async Task OnlySuccessfulEditsAndRestoresRenewActivity()
    {
        await Ask("one");
        var item = Assert.Single((await Overview()).Active);
        var url = "/api/admin/active/" + item.Id;
        var edit = new { item.Revision, item.Title, item.Scene.Prompt, notes = "Brevet er åbnet." };
        _clock.Now = _clock.Now.AddHours(9);
        using var status = await _client.GetAsync("/api/character/a?chatId=one");
        status.EnsureSuccessStatusCode();
        using var failed = await _client.PostAsJsonAsync("/api/prompt", new { model = "birk", chatId = "one" });
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal(item.CreatedAt, Assert.Single((await Overview()).Inactive).LastActivityAt);
        using var save = await _client.PostAsJsonAsync(url, edit);
        save.EnsureSuccessStatusCode();
        var updated = Assert.Single((await Overview()).Active);
        Assert.Equal(_clock.Now, updated.LastActivityAt);
        _clock.Now = _clock.Now.AddHours(6);
        using var stale = await _client.PostAsJsonAsync(url, edit);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(updated.LastActivityAt, Assert.Single((await Overview()).Inactive).LastActivityAt);

        using var end = await _client.PostAsJsonAsync(url + "/archive", edit with { Revision = updated.Revision });
        end.EnsureSuccessStatusCode();
        var entry = Assert.Single((await _client.GetFromJsonAsync<ActiveScenarios.ArchiveSummary[]>("/api/admin/archive"))!);
        _clock.Now = _clock.Now.AddDays(1);
        using var restore = await _client.PostAsync($"/api/admin/archive/{entry.ArchiveId}/restore", null);
        restore.EnsureSuccessStatusCode();
        var current = Assert.Single((await Overview()).Active);
        Assert.Equal(_clock.Now, current.LastActivityAt);
        Assert.Equal(item.CreatedAt, current.CreatedAt);
        Assert.Equal(edit.notes, current.Notes);
    }

    private void Sweep() => _chats.ArchiveExpired(NullLogger.Instance);

    private async Task SetTimeouts(int active, int inactive)
    {
        using var read = await _client.GetAsync("/api/admin/catalog");
        var data = await read.Content.ReadFromJsonAsync<JsonObject>();
        data!["timeouts"] = new JsonObject
        {
            ["inactiveAfterMinutes"] = active,
            ["archiveAfterInactiveMinutes"] = inactive
        };
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/admin/catalog") { Content = JsonContent.Create(data) };
        request.Headers.IfMatch.Add(read.Headers.ETag!);
        using var saved = await _client.SendAsync(request);
        saved.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task DefaultDeadlineIsTenHoursAndPreservesTheLastRealActivity()
    {
        await Ask("one");
        var item = Assert.Single((await Overview()).Active);
        Assert.Equal(new ScenarioTimeouts(300, 300), item.Timeouts);
        Assert.Equal(_clock.Now.AddHours(5), item.InactiveAt);
        Assert.Equal(_clock.Now.AddHours(10), item.AutoArchiveAt);
        _clock.Now = _clock.Now.AddHours(10).AddTicks(-1);
        Sweep();
        Assert.Equal(item.ChatId, Assert.Single((await Overview()).Inactive).ChatId);
        _clock.Now = _clock.Now.AddTicks(1);
        Sweep();
        Sweep();
        Assert.Empty(_chats.List());
        var summary = Assert.Single(_chats.ListArchive());
        var archived = ActiveScenarios.Read(Path.Combine(_server.CatalogPath + ".state",
            "chats", "archive", summary.ArchiveId + ".json"), archived: true);
        Assert.Equal(item.LastActivityAt, archived.LastActivityAt);
        Assert.Equal(_clock.Now, archived.ArchivedAt);
        Assert.Null(archived.AutoArchiveAt);
        Assert.Equal(item.Scene.Prompt, archived.Scene.Prompt);

        await SetTimeouts(1, 1);
        _clock.Now = _clock.Now.AddDays(1);
        using var restore = await _client.PostAsync($"/api/admin/archive/{summary.ArchiveId}/restore", null);
        restore.EnsureSuccessStatusCode();
        Sweep();
        var restored = Assert.Single(_chats.List());
        Assert.Equal(item.Timeouts, restored.Timeouts);
        Assert.Equal(_clock.Now.AddHours(10), restored.AutoArchiveAt);
    }

    [Fact]
    public async Task EachStoryKeepsItsOwnDurationsAcrossEditsAndRestarts()
    {
        await SetTimeouts(2, 3);
        await Ask("short");
        await SetTimeouts(65, 20);
        await Ask("long");
        _clock.Now = _clock.Now.AddMinutes(2);
        var groups = await Overview();
        var item = Assert.Single(groups.Inactive);
        Assert.Equal("short", item.ChatId);
        Assert.Equal("long", Assert.Single(groups.Active).ChatId);
        Assert.Equal(item.CreatedAt.AddMinutes(85), groups.Active[0].AutoArchiveAt);
        await Ask("short");
        _clock.Now = _clock.Now.AddMinutes(3);
        Sweep();
        item = Assert.Single((await Overview()).Inactive);
        Assert.Equal(_clock.Now.AddMinutes(2), item.AutoArchiveAt);
        using var update = await _client.PostAsJsonAsync("/api/admin/active/" + item.Id,
            new { item.Revision, item.Title, item.Scene.Prompt, notes = "Ny udvikling" });
        update.EnsureSuccessStatusCode();
        var reopened = new ActiveScenarios(_catalog, _clock);
        var refreshed = reopened.Find("short")!;
        Assert.Equal(_clock.Now.AddMinutes(2), refreshed.InactiveAt);
        Assert.Equal(_clock.Now.AddMinutes(5), refreshed.AutoArchiveAt);
        _clock.Now = _clock.Now.AddMinutes(6);
        reopened.ArchiveExpired(NullLogger.Instance);
        Assert.Equal("short", Assert.Single(_chats.ListArchive()).ChatId);
        Assert.Equal("long", Assert.Single(_chats.List()).ChatId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnversionedTimersWaitForAPromptOrSuccessfulEdit(bool usePrompt)
    {
        await Ask("old");
        var item = Assert.Single(_chats.List());
        var path = Path.Combine(_server.CatalogPath + ".state", "chats", item.Id + ".json");
        var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(document.Remove("timeouts"));
        document.Remove("autoArchiveAt");
        document.Remove("inactiveAt");
        await File.WriteAllTextAsync(path, document.ToJsonString());
        await SetTimeouts(7, 9);
        _clock.Now = _clock.Now.AddDays(40);
        Sweep();
        using var status = await _client.GetAsync("/api/character/a?chatId=old");
        status.EnsureSuccessStatusCode();
        using var failed = await _client.PostAsJsonAsync("/api/prompt", new { model = "birk", chatId = "old" });
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        var legacy = Assert.Single((await Overview()).Inactive);
        Assert.Null(legacy.AutoArchiveAt);
        Assert.Null(legacy.Timeouts);
        Assert.Equal(item.CreatedAt.AddHours(5), legacy.InactiveAt);
        Assert.Equal(document.ToJsonString(), await File.ReadAllTextAsync(path));

        if (usePrompt) await Ask("old");
        else
        {
            using var edit = await _client.PostAsJsonAsync("/api/admin/active/" + item.Id,
                new { item.Revision, item.Title, item.Scene.Prompt, notes = "Besøg" });
            edit.EnsureSuccessStatusCode();
        }
        var renewed = ActiveScenarios.Read(path);
        Assert.Equal(new ScenarioTimeouts(7, 9), renewed.Timeouts);
        Assert.Equal(_clock.Now.AddMinutes(16), renewed.AutoArchiveAt);
        _clock.Now = _clock.Now.AddMinutes(16);
        Sweep();
        Assert.Equal("old", Assert.Single(_chats.ListArchive()).ChatId);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, -1)]
    [InlineData(525601, 1)]
    [InlineData(1, 525601)]
    public void InvalidDurationsAreRejected(int first, int second)
    {
        var data = JsonNode.Parse(TestServer.Json)!;
        data["timeouts"] = new JsonObject { ["inactiveAfterMinutes"] = first, ["archiveAfterInactiveMinutes"] = second };
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(data.ToJsonString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArchiveWaitsForAnInFlightFollowUpAndOnlyVerifiedTurnsRenewTheDeadline(bool success)
    {
        await SetTimeouts(1, 1);
        await Ask("one");
        var chat = Assert.Single(_chats.List());
        using var edit = await _client.PostAsJsonAsync("/api/admin/active/" + chat.Id,
            new { chat.Revision, chat.Title, chat.Scene.Prompt, chat.Notes, autoUpdate = true });
        edit.EnsureSuccessStatusCode();
        chat = Assert.Single(_chats.List());
        _clock.Now = _clock.Now.AddSeconds(119);
        Assert.True(_chats.BeginTurn(chat, "Det banker på.", "trigger", "reply"));
        await Ask("one", "trigger");
        _clock.Now = _clock.Now.AddSeconds(2);
        Sweep();
        Assert.Single(_chats.List());
        Assert.Equal(success ? "updated" : "unverified", _chats.FinishTurn(success, 15));
        Sweep();
        if (success)
        {
            Assert.Equal(_clock.Now.AddMinutes(2), Assert.Single(_chats.List()).AutoArchiveAt);
            Assert.Empty(_chats.ListArchive());
        }
        else
        {
            Assert.Empty(_chats.List());
            Assert.Single(_chats.ListArchive());
        }
    }

    [Fact]
    public async Task LegacyFileUsesCreationUntilNextPlainPromptAndIgnoresOlderRequestTimes()
    {
        await Ask("old");
        var item = Assert.Single((await Overview()).Active);
        var path = Path.Combine(_server.CatalogPath + ".state", "chats", item.Id + ".json");
        var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(document.Remove("lastActivityAt"));
        await File.WriteAllTextAsync(path, document.ToJsonString());
        _clock.Now = _clock.Now.AddHours(9);
        Assert.Equal(item.CreatedAt, Assert.Single((await Overview()).Inactive).LastActivityAt);
        await Ask("old");
        var renewed = _clock.Now;
        Assert.Equal(renewed, ActiveScenarios.Read(path).LastActivityAt);
        _clock.Now = _clock.Now.AddSeconds(-1);
        await Ask("old");
        Assert.Equal(renewed, Assert.Single((await Overview()).Active).LastActivityAt);
    }
}
