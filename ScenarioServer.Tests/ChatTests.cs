using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class ChatTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "fallbackWeather":"rain",
          "models":{"Agnes":{"character":"a"},"Birk":{"character":"b"},"fixed":{"character":"a","scenario":"inn"}},
          "characters":{
            "a":{"systemPrompt":"Agnes","periods":[]},
            "b":{"systemPrompt":"Birk","periods":[]}
          },
          "scenarios":{
            "inn":{"prompt":"På kroen.","participants":{"a":{"from":"18:00","to":"02:00"},"b":{}},
                   "weather":{"rain":"Regn."}},
            "forest":{"prompt":"En ugle.","participants":{"a":{"from":"09:00","to":"18:00"}}},
            "private":{"prompt":"Kun manuel."}
          }
        }
        """;

    private static HttpClient Client(TestServer server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        return client;
    }

    private static async Task Publish(HttpClient client, string json)
    {
        using var before = await client.GetAsync("/api/admin/catalog");
        client.DefaultRequestHeaders.IfMatch.Clear();
        client.DefaultRequestHeaders.IfMatch.Add(before.Headers.ETag!);
        using var response = await client.PutAsJsonAsync("/api/admin/catalog", JsonSerializer.Deserialize<JsonElement>(json));
        response.EnsureSuccessStatusCode();
    }

    private static async Task<PromptResponse> Ask(HttpClient client, string? chatId, string time, string model = "Agnes",
        string? weather = null, DateOnly? localDate = null)
    {
        using var response = await client.PostAsJsonAsync("/api/prompt", new { model, chatId, localTime = time, weather, localDate });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
    }

    [Theory]
    [InlineData("Agnes", "18:00", "inn")]
    [InlineData("Agnes", "01:59", "inn")]
    [InlineData("Agnes", "09:00", "forest")]
    [InlineData("Birk", "11:00", "inn")]
    [InlineData("fixed", "12:00", "inn")]
    public void EligibilityIsLocalAndSupportsOvernightWindows(string model, string time, string expected)
    {
        var result = Prompts.Resolve(new(model, LocalTime: time), Catalog.Parse(Story), DateTimeOffset.UtcNow, null);
        Assert.Equal(expected, Assert.IsType<Ok<PromptResponse>>(result).Value!.Scenario);
    }

    [Fact]
    public async Task IndependentCopiesSurviveChangesAndCanBeEditedAndArchived()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, Story);
        var first = await Ask(client, "chat-1", "19:00");
        Assert.Equal("inn", first.Scenario);
        Assert.Equal("rain", first.Weather);
        Assert.Contains("Regn.", first.Context);
        await Ask(client, "chat-2", "20:00");
        await Publish(client, Story.Replace("På kroen.", "Ny begyndelse."));
        Assert.Equal(first, await Ask(client, "chat-1", "11:00"));
        var chat = (await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!.Single(x => x.ChatId == "chat-1");
        var change = new { title = "Mit brev", prompt = "Der er et brev.", notes = "Seglet er brudt.", chat.Revision };
        var url = "/api/admin/active/" + chat.Id;
        using var save = await client.PostAsJsonAsync(url, change);
        Assert.Equal(HttpStatusCode.NoContent, save.StatusCode);
        using var stale = await client.PostAsJsonAsync(url, change);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Seglet er brudt.", (await Ask(client, "chat-1", "05:00")).Context);
        Assert.Equal(first, await Ask(client, "chat-2", "19:00"));
        Assert.Contains("Ny begyndelse.", (await Ask(client, "chat-3", "19:00")).Context);

        // Re-open the file store without carrying over any in-memory state.
        var reopened = new ActiveScenarios(server.Services.GetRequiredService<CatalogStore>());
        var saved = reopened.GetOrCreate("chat-1", () => throw new Exception())!;
        Assert.Equal("Mit brev", saved.Title);
        using var archive = await client.PostAsJsonAsync(url + "/archive", change with { Revision = saved.Revision });
        Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
        Assert.Equal("forest", (await Ask(client, "chat-1", "11:00")).Scenario);
        using var staleAfterRestart = await client.PostAsJsonAsync(url, change);
        Assert.Equal(HttpStatusCode.Conflict, staleAfterRestart.StatusCode);
    }

    [Theory]
    [InlineData("portrait")]
    [InlineData("banner")]
    public void ScenarioImagesRequireLocalImageIds(string field)
    {
        var story = JsonNode.Parse(Story)!;
        story["scenarios"]!["inn"]![field] = "../private.png";
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(story.ToJsonString()));
    }

    [Fact]
    public async Task ScenarioImagesBelongToTheOpeningEvenAfterTheTemplateChanges()
    {
        using var server = new TestServer { Split = true, InitialJson = Story };
        using var client = Client(server);
        var story = JsonNode.Parse(Story)!;
        var inn = story["scenarios"]!["inn"]!;
        var portrait = new string('a', 64);
        var banner = new string('b', 64);
        inn["portrait"] = portrait;
        inn["banner"] = banner;
        await Publish(client, story.ToJsonString());
        var template = new CatalogFiles(server.CatalogPath).Data.Scenarios["inn"];
        Assert.Equal(portrait, template.Portrait);
        Assert.Equal(banner, template.Banner);

        var opening = await Ask(client, "original", "19:00");
        Assert.DoesNotContain(portrait, JsonSerializer.Serialize(opening));
        Assert.DoesNotContain(banner, JsonSerializer.Serialize(opening));
        await Publish(client, Story);
        await Ask(client, "new", "19:00");
        var active = (await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!;
        var original = active.Single(x => x.ChatId == "original");
        Assert.Equal(portrait, original.Scene.Portrait);
        Assert.Equal(banner, original.Scene.Banner);
        var later = active.Single(x => x.ChatId == "new");
        Assert.Null(later.Scene.Portrait);
        Assert.Null(later.Scene.Banner);

        using var archive = await client.PostAsJsonAsync($"/api/admin/active/{original.Id}/archive",
            new { original.Revision, original.Title, original.Scene.Prompt, original.Notes });
        archive.EnsureSuccessStatusCode();
        var summary = Assert.Single((await client.GetFromJsonAsync<ActiveScenarios.ArchiveSummary[]>("/api/admin/archive"))!);
        Assert.Equal(portrait, summary.Portrait);
    }

    [Fact]
    public async Task OpeningSurvivesShiftChangeNewDayAndWardrobeEdits()
    {
        using var server = new TestServer();
        using var client = Client(server);
        var catalog = WardrobeTests.Json.Replace("""{"prompt":"På øen."}""",
            """{"prompt":"På øen.","weather":{"rain":"Regn.","snow":"Sne."}}""");
        await Publish(client, catalog);
        var day = new DateOnly(2026, 12, 18);
        var first = await Ask(client, "old", "17:59", "demo", "rain", day);
        Assert.Equal("Dag", first.Period);
        Assert.DoesNotContain("Dag.", first.Context);
        Assert.Contains("trøje på.", first.Context);
        Assert.Contains("Regn.", first.Context);
        Assert.Equal(first, await Ask(client, "old", "18:00", "demo", "snow", day));

        await Publish(client, catalog.Replace("trøje", "frakke").Replace("Sy.", "Spis.").Replace("Mal.", "Gå."));
        var tomorrow = day.AddDays(1);
        Assert.Equal(first, await Ask(client, "old", "10:00", "demo", "snow", tomorrow));
        var fresh = await Ask(client, "new", "18:00", "demo", "snow", tomorrow);
        Assert.Equal("Standard", fresh.Period);
        Assert.Equal("hat", fresh.Outfit);
        Assert.DoesNotContain("Pause.", fresh.Context);
        Assert.Contains("Du har en hat på.\nSne.", fresh.Context);

        var chat = (await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!.Single(x => x.ChatId == "old");
        var edit = new { chat.Revision, chat.Title, chat.Scene.Prompt, notes = "Vi har skiftet pæren." };
        using var save = await client.PostAsJsonAsync("/api/admin/active/" + chat.Id, edit);
        save.EnsureSuccessStatusCode();
        var continued = await Ask(client, "old", "23:00", "demo");
        Assert.Equal(first.Context + "\n[Seneste udvikling]\n" + edit.notes, continued.Context);
    }

    [Fact]
    public async Task OtherParticipantsShareOnlyTheSceneAndItsWeather()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, Story.Replace("[]", """[],"default":{"prompt":"Bryg kaffe."}"""));
        var first = await Ask(client, "shared", "19:00");
        Assert.DoesNotContain("Bryg kaffe.", first.Context);
        var other = await Ask(client, "shared", "09:00", "Birk", "snow");
        Assert.Equal("Birk", other.SystemPrompt);
        Assert.Null(other.Period);
        Assert.Equal("rain", other.Weather);
        Assert.Contains("På kroen.\nRegn.", other.Context);
        Assert.DoesNotContain("Bryg kaffe.", other.Context);
        Assert.Equal(first, await Ask(client, "shared", "09:00"));
    }

    [Fact]
    public async Task OlderCopiesKeepTheirNotesWithoutInventingAnOpening()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, WardrobeTests.Json);
        var store = server.Services.GetRequiredService<ActiveScenarios>();
        var saved = store.GetOrCreate("legacy", () => new ActiveScenario("legacy", "demo", "a", "island",
            new Scenario("I fyrtårnet."), DateTimeOffset.UnixEpoch, "Tårnet", "Pæren er skiftet."))!;
        var continued = await Ask(client, "legacy", "18:00", "demo", "rain");
        Assert.Contains("I fyrtårnet.", continued.Context);
        Assert.EndsWith("[Seneste udvikling]\nPæren er skiftet.", continued.Context);
        Assert.DoesNotContain("Pause.", continued.Context);
        Assert.Null(continued.Period);
        Assert.Null(continued.Outfit);
        Assert.Null(continued.Weather);
        Assert.Equal(saved.Revision, Assert.Single(store.List()).Revision);
    }

    [Fact]
    public async Task AChatKeepsItsOwnSceneEvenIfTheTemplateDisappears()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, Story);
        var request = new { model = "Agnes", chatId = "chat", scenario = "forest", localTime = "11:00" };
        using var started = await client.PostAsJsonAsync("/api/prompt", request);
        started.EnsureSuccessStatusCode();
        await Publish(client, Story.Replace("\"forest\"", "\"new\"").Replace("En ugle.", "Et træ."));
        using var same = await client.PostAsJsonAsync("/api/prompt", request);
        Assert.Contains("En ugle.", (await same.Content.ReadFromJsonAsync<PromptResponse>())!.Context);
        using var other = await client.PostAsJsonAsync("/api/prompt", request with { chatId = "other" });
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using var stranger = await client.PostAsJsonAsync("/api/prompt", request with { model = "Birk" });
        Assert.Equal(HttpStatusCode.Conflict, stranger.StatusCode);
    }

    [Fact]
    public async Task NoWritesForPreviewMissingChatOrInvalidRequest()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, Story);
        var request = new { model = "Agnes", chatId = "ignored", localTime = "12:00" };
        using var preview = await client.PostAsJsonAsync("/api/admin/preview",
            new { catalog = JsonSerializer.Deserialize<JsonElement>(Story), request });
        preview.EnsureSuccessStatusCode();
        await Ask(client, null, "18:10");
        using var unavailable = await client.PostAsJsonAsync("/api/prompt",
            new { request.model, request.chatId, localTime = "02:00", scenario = "inn" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unavailable.StatusCode);
        using var invalid = await client.PostAsJsonAsync("/api/prompt", request with { localTime = "25:00" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }

    [Fact]
    public async Task ConcurrentFirstMessagesShareOneDraw()
    {
        using var server = new TestServer();
        using var client = Client(server);
        await Publish(client, Story.Replace("\"from\":\"09:00\",\"to\":\"18:00\"", ""));
        var answers = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Ask(client, "same", "23:00")));
        Assert.Single(answers.Distinct());
        Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }

    [Fact]
    public void UnknownParticipantsAndIncompleteWindowsFailValidation()
    {
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace("\"b\":{}", "\"unknown\":{}")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace(",\"to\":\"18:00\"", "")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace("\"02:00\"", "\"18:00\"")));
    }

    [Fact]
    public async Task ImagesRequireAdminAccessAndCannotBeUploadedAsMarkup()
    {
        using var server = new TestServer();
        using var client = Client(server);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("image/png");
        using var ok = await client.PostAsync("/api/admin/images", content);
        ok.EnsureSuccessStatusCode();
        var id = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var url = "/api/admin/images/" + id;
        Assert.Equal(bytes, await client.GetByteArrayAsync(url));
        using var invalid = await client.PostAsync("/api/admin/images", new StringContent("<svg/>"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var fake = new ByteArrayContent(new byte[200]);
        fake.Headers.ContentType = new("image/png");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/admin/images", fake)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
    }
}
