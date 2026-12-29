using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ScenarioServer.Tests;

public sealed class RequestLogTests
{
    private const string Url = "/api/admin/debug";
    private sealed record Snapshot(Guid Version, int Capacity, RequestLog.Call[] Calls);

    private static HttpClient Admin(TestServer server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        return client;
    }

    [Fact]
    public async Task LogsPromptIdsAndOutcomeWithoutRecordingSensitiveContents()
    {
        using var server = new TestServer();
        using var client = Admin(server);
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var request = new { model = "demo", chatId = "abc-123", messages = new[] { "privat besked" } };
        using var success = await client.PostAsJsonAsync("/api/prompt?token=private", request);
        success.EnsureSuccessStatusCode();
        using var unknown = await client.PostAsJsonAsync("/api/prompt", request with { model = "DeMo:ny" });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var missing = await client.PostAsJsonAsync("/api/prompt", new { model = "demo" });
        missing.EnsureSuccessStatusCode();
        using var response = await client.GetAsync(Url);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadAsStringAsync();
        foreach (var secret in new[] { "token", "private", "test-key", "admin-test", "privat besked", "Fast A", "havnen" })
            Assert.DoesNotContain(secret, json);
        var calls = JsonSerializer.Deserialize<Snapshot>(json, JsonSerializerOptions.Web)!.Calls;
        Assert.Equal(3, calls.Length);
        Assert.Null(calls[0].Prompt!.ChatId);
        Assert.Equal(404, calls[1].Status);
        Assert.Equal(new RequestLog.PromptInfo("DeMo:ny", "abc-123", null, null, "Ukendt model."), calls[1].Prompt);
        var first = calls[2];
        Assert.Equal("POST", first.Method);
        Assert.Equal("/api/prompt", first.Path);
        Assert.Equal(200, first.Status);
        Assert.True(first.DurationMs >= 0);
        Assert.Equal(new RequestLog.PromptInfo("demo", "abc-123", "a", "harbour", null), first.Prompt);
    }

    [Fact]
    public async Task CommandsShowModelAndChatButNoTurnIdOrNarratorText()
    {
        using var server = new TestServer();
        using var client = Admin(server);
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var chat = new { model = "demo", chatId = "saved" };
        using var start = await client.PostAsJsonAsync("/api/prompt", chat);
        start.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("X-Scenario-Filter-Version", "0.8.0");
        using var status = await client.PostAsJsonAsync("/api/command",
            new { chat.model, chat.chatId, command = "/status", turnId = "private-turn" });
        status.EnsureSuccessStatusCode();
        var message = (await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString();
        var json = await client.GetStringAsync(Url);
        Assert.DoesNotContain("private-turn", json);
        Assert.DoesNotContain("/status", json);
        Assert.DoesNotContain(message!, json);
        var call = JsonSerializer.Deserialize<Snapshot>(json, JsonSerializerOptions.Web)!.Calls[0];
        Assert.Equal("/api/command", call.Path);
        Assert.Equal(new RequestLog.PromptInfo("demo", "saved", null, null, null, FilterVersion: "0.8.0"), call.Prompt);
    }

    [Fact]
    public async Task FilterDiagnosticsDistinguishTemporaryAndSavedChatsWithoutStoringArbitraryHeaders()
    {
        using var server = new TestServer();
        using var client = Admin(server);
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        async Task Send(string version, string source, string? chatId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/prompt")
            {
                Content = JsonContent.Create(new { model = "demo", chatId })
            };
            request.Headers.Add("X-Scenario-Filter-Version", version);
            request.Headers.Add("X-Scenario-Chat-Source", source);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
        }

        await Send("0.3.0", "temporary", null);
        await Send("0.3.0", "missing", null);
        await Send("0.3.0", "direct", "saved");
        await Send("private-version", "private-info", null);
        var log = (await client.GetFromJsonAsync<Snapshot>(Url))!;
        Assert.Null(log.Calls[0].Prompt!.FilterVersion);
        Assert.Null(log.Calls[0].Prompt!.ChatSource);
        Assert.Equal("0.3.0", log.Calls[1].Prompt!.FilterVersion);
        Assert.Equal("direct", log.Calls[1].Prompt!.ChatSource);
        Assert.Equal("saved", log.Calls[1].Prompt!.ChatId);
        Assert.Equal("missing", log.Calls[2].Prompt!.ChatSource);
        Assert.Equal("temporary", log.Calls[3].Prompt!.ChatSource);
        Assert.Equal("saved", Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!).ChatId);
    }

    [Fact]
    public async Task IncludesFailuresAndNonPromptTrafficButNotDebugRequests()
    {
        using var server = new TestServer();
        using var client = Admin(server);
        using var noKey = await client.PostAsJsonAsync("/api/prompt", new { model = "x", chatId = "thread" });
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
        using var bad = await client.PostAsync("/api/prompt", new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        await client.GetAsync("/health");
        await client.GetAsync("/wrong-url");
        await client.GetAsync("/api/admin/catalog");
        await client.GetAsync("/api/admin/images/private-file-key");
        var log = (await client.GetFromJsonAsync<Snapshot>(Url))!;
        Assert.Equal(6, log.Calls.Length);
        Assert.Equal("/api/admin/images/{id}", log.Calls[0].Path);
        Assert.Equal("/api/admin/catalog", log.Calls[1].Path);
        Assert.Equal("/wrong-url", log.Calls[2].Path);
        Assert.Equal("/health", log.Calls[3].Path);
        Assert.Equal(400, log.Calls[4].Status);
        Assert.Equal(401, log.Calls[5].Status);
        Assert.Equal("thread", log.Calls[5].Prompt?.ChatId);
        using var unchanged = await client.GetAsync($"{Url}?version={log.Version}");
        Assert.Equal(HttpStatusCode.NoContent, unchanged.StatusCode);
        using var clear = await client.PostAsJsonAsync(Url + "/clear", new { });
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);
        var empty = (await client.GetFromJsonAsync<Snapshot>($"{Url}?version={log.Version}"))!;
        Assert.Empty(empty.Calls);
        Assert.NotEqual(log.Version, empty.Version);
    }

    [Fact]
    public async Task ModelKeyAloneCannotReadOrClearTheLog()
    {
        using var server = new TestServer();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        await client.GetAsync("/health");
        using var read = await client.GetAsync(Url);
        using var clear = await client.PostAsJsonAsync(Url + "/clear", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, clear.StatusCode);
        using var admin = Admin(server);
        Assert.Single((await admin.GetFromJsonAsync<Snapshot>(Url))!.Calls);
    }

    [Fact]
    public async Task OnlyTheMostRecentCallsAreKept()
    {
        using var server = new TestServer();
        using var client = Admin(server);
        await client.GetAsync("/expired");
        await Task.WhenAll(Enumerable.Range(0, RequestLog.Capacity).Select(_ => client.GetAsync("/health")));
        var log = (await client.GetFromJsonAsync<Snapshot>(Url))!;
        Assert.Equal(RequestLog.Capacity, log.Capacity);
        Assert.Equal(log.Capacity, log.Calls.Length);
        Assert.All(log.Calls, call => Assert.Equal("/health", call.Path));
    }
}
