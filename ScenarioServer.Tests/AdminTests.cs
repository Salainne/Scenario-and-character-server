using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScenarioServer.Tests;

public sealed class AdminTests
{
    private const string Url = "/api/admin/catalog";

    private static HttpClient Client(TestServer server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        return client;
    }

    [Fact]
    public async Task ModelKeyDoesNotGrantEditingAccess()
    {
        using var server = new TestServer();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(Url, new { })).StatusCode);
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
    }

    [Fact]
    public async Task SavingValidatesReferencesPersistsAndDetectsConcurrentEdits()
    {
        using var server = new TestServer();
        using var client = Client(server);
        using var original = await client.GetAsync(Url);
        var before = await original.Content.ReadAsStringAsync();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(TestServer.Json), JsonNode.Parse(before)));
        client.DefaultRequestHeaders.IfMatch.Add(original.Headers.ETag!);
        var invalid = JsonSerializer.Deserialize<JsonElement>(WardrobeTests.Json.Replace("body", "wrong"));
        using var rejected = await client.PutAsJsonAsync(Url, invalid);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(before, await client.GetStringAsync(Url));

        var catalog = JsonSerializer.Deserialize<JsonElement>(WardrobeTests.Json);
        using var saved = await client.PutAsJsonAsync(Url, catalog);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.NotEqual(original.Headers.ETag, saved.Headers.ETag);
        using var stale = await client.PutAsJsonAsync(Url, JsonSerializer.Deserialize<JsonElement>(TestServer.Json));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("en rød trøje", await client.GetStringAsync(Url));

        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        using var response = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", localTime = "06:30" });
        Assert.Equal("hat", (await response.Content.ReadFromJsonAsync<PromptResponse>())!.Outfit);
    }

    [Fact]
    public async Task ReplyFormattingIsSharedAndUpdatesTheSystemPromptWithoutReplayingTheScene()
    {
        using var server = new TestServer { Split = true };
        using var client = Client(server);
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        async Task<PromptResponse> Prompt(string model, string turn)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt", new
            {
                model, chatId = model, sceneMode = "changes", sceneTurnId = turn,
                variables = new Dictionary<string, string> { ["{{USER_NAME}}"] = "Kim" }
            });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var first = await Prompt("demo", "before");
        Assert.Equal("Fast A", first.SystemPrompt);
        using var read = await client.GetAsync(Url);
        var catalog = (await read.Content.ReadFromJsonAsync<JsonObject>())!;
        catalog["replyFormatting"] = "Svar {{USER_NAME}}.\n*Skriv handlinger i kursiv.*";
        client.DefaultRequestHeaders.IfMatch.Add(read.Headers.ETag!);
        using var saved = await client.PutAsJsonAsync(Url, catalog);
        saved.EnsureSuccessStatusCode();
        Assert.Equal(catalog["replyFormatting"]!.GetValue<string>(),
            JsonNode.Parse(await File.ReadAllTextAsync(server.CatalogPath))!["replyFormatting"]!.GetValue<string>());

        const string suffix = "\n\nSvar Kim.\n*Skriv handlinger i kursiv.*";
        var next = await Prompt("demo", "after");
        Assert.Equal("Fast A" + suffix, next.SystemPrompt);
        Assert.Equal("unchanged", next.SceneUpdate);
        Assert.Equal(first.SceneRevision, next.SceneRevision);
        Assert.Empty(next.Context);
        var other = await Prompt("demo:2", "first");
        Assert.Equal("Fast B" + suffix, other.SystemPrompt);
        Assert.DoesNotContain("Svar Kim", other.Context);
    }

    [Theory]
    [InlineData("  \n  ", "Fast A\n\nRødt hår.")]
    [InlineData("Skriv i kursiv.", "Fast A\n\nRødt hår.\n\nSkriv i kursiv.")]
    public async Task PreviewAppendsOptionalReplyFormattingAfterAppearance(string formatting, string expected)
    {
        using var server = new TestServer();
        using var client = Client(server);
        var catalog = JsonNode.Parse(TestServer.Json)!;
        catalog["characters"]!["a"]!["appearance"] = "Rødt hår.";
        catalog["replyFormatting"] = formatting;
        using var response = await client.PostAsJsonAsync("/api/admin/preview", new { catalog, request = new { model = "demo" } });
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        Assert.Equal(expected, result.SystemPrompt);
        Assert.DoesNotContain("Skriv i kursiv", result.Context);
    }

    [Fact]
    public async Task PreviewUsesTheSameRulesWithoutPublishingItsCatalog()
    {
        using var server = new TestServer();
        using var client = Client(server);
        var before = await client.GetStringAsync(Url);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(TestServer.Json), JsonNode.Parse(before)));
        var preview = new
        {
            catalog = JsonSerializer.Deserialize<JsonElement>(WardrobeTests.Json),
            request = new { model = "demo", localDate = "2026-07-07", localTime = "15:30", scenario = "boat" }
        };
        using var response = await client.PostAsJsonAsync("/api/admin/preview", preview);
        Assert.Equal("red", (await response.Content.ReadFromJsonAsync<PromptResponse>())!.Outfit);
        Assert.Equal(before, await client.GetStringAsync(Url));
    }
}
