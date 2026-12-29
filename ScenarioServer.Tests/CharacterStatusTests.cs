using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public class CharacterStatusTests
{
    private const string Url = "/api/character/a";

    private static HttpClient Client(TestServer server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        return client;
    }

    private static async Task<PromptResponse> Start(HttpClient client, string chatId)
    {
        using var response = await client.PostAsJsonAsync("/api/prompt",
            new { model = "demo", scenario = "boat", localTime = "12:00", chatId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
    }

    [Fact]
    public async Task StatusIsReadOnlyAndWorksWithoutAModel()
    {
        using var server = new TestServer
        {
            InitialJson = WardrobeTests.Json.Replace("""{"demo":{"character":"a","scenario":"island"}}""", "{}"),
            Split = true
        };
        using var client = Client(server);
        using var response = await client.GetAsync(Url + "?scenario=boat&localDate=2026-12-18&localTime=12:00");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl!.NoStore);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("red", data.GetProperty("outfit").GetString());
        Assert.Equal("Rød", data.GetProperty("outfitName").GetString());
        var slots = data.GetProperty("slots");
        Assert.Equal(Character.Slots, slots.EnumerateObject().Select(x => x.Name));
        Assert.Equal("r", slots.GetProperty("body")[0].GetProperty("id").GetString());
        Assert.Equal("Rød", slots.GetProperty("body")[0].GetProperty("name").GetString());
        Assert.Empty(slots.GetProperty("shoes").EnumerateArray());
        Assert.False(data.TryGetProperty("systemPrompt", out _));
        var evening = (await client.GetFromJsonAsync<CharacterStatus>(Url + "?localTime=18:00"))!;
        Assert.Equal("hat", evening.Outfit);
        Assert.Empty(evening.Slots.Body);
        Assert.Null(evening.Scenario);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url + "?chatId=missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url + "?scenario=missing")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?localTime=25:00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url + "?chatId=test&localTime=12:00")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/character/missing")).StatusCode);
        Assert.Empty(server.Services.GetRequiredService<ActiveScenarios>().List());
        client.DefaultRequestHeaders.Remove("X-Api-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
    }

    [Fact]
    public async Task AStoredChatIncludesEmptySlotsAndNeverGivesThemToAnotherCharacter()
    {
        using var server = new TestServer { Split = true };
        using var client = Client(server);
        using var result = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", chatId = "fixed" });
        result.EnsureSuccessStatusCode();
        var file = Assert.Single(Directory.GetFiles(server.CatalogPath + ".state/chats", "*.json"));
        var json = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file));
        var slots = json.GetProperty("activeClothing").GetProperty("slots");
        Assert.Equal(Character.Slots, slots.EnumerateObject().Select(p => p.Name));
        Assert.All(slots.EnumerateObject(), p => Assert.Empty(p.Value.EnumerateArray()));
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/character/b?chatId=fixed")).StatusCode);
    }

    [Fact]
    public async Task SlotEditsAreValidatedAndOnlyAffectOneChat()
    {
        using var server = new TestServer { Split = true, InitialJson = WardrobeTests.Json };
        using var client = Client(server);
        var original = await Start(client, "one");
        var second = await Start(client, "two");
        Assert.Equal("Rød", original.OutfitName);
        Assert.Equal("h", original.Slots.Head.Single().Id);
        var active = (await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!.Single(a => a.ChatId == "one");
        Assert.Equal(original.Slots, active.ActiveClothing!.Slots);
        var url = "/api/admin/active/" + active.Id;
        var edit = new ActiveScenarios.Edit(active.Revision, active.Title, active.Scene.Prompt, "Hatten hænger i gangen.");
        foreach (var invalid in new[] { ("hat", "h"), ("head", "r"), ("head", "missing") })
        {
            using var rejected = await client.PostAsJsonAsync(url, edit with { Slots = new() { [invalid.Item1] = invalid.Item2 } });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using var saved = await client.PostAsJsonAsync(url, edit with { Slots = new() { ["head"] = null, ["body"] = "b" } });
        saved.EnsureSuccessStatusCode();
        var status = (await client.GetFromJsonAsync<CharacterStatus>(Url + "?chatId=one"))!;
        Assert.Equal("red", status.Outfit);
        Assert.Empty(status.Slots.Head);
        Assert.Equal("b", status.Slots.Body.Single().Id);
        var next = await Start(client, "one");
        Assert.Equal(status.Slots, next.Slots);
        Assert.DoesNotContain("en hat", next.Context);
        Assert.Contains("en blå trøje", next.Context);
        Assert.EndsWith(edit.Notes, next.Context);
        Assert.Equal(second, await Start(client, "two"));
        var reopened = new ActiveScenarios(server.Services.GetRequiredService<CatalogStore>());
        Assert.Equal(status.Slots, reopened.Find("one")!.ActiveClothing!.Slots);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(url, edit)).StatusCode);
    }
}
