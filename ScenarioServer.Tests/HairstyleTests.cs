using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace ScenarioServer.Tests;

public sealed class HairstyleTests : IDisposable
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"agnes":{"character":"a"},"birk":{"character":"b"}},
          "characters":{
            "a":{"systemPrompt":"Du er Agnes.","appearance":"Du har rødt hår, {{USER_NAME}}.",
                 "hairstyles":{"loose":{"name":"Løst hår"},"tail":{"name":"Hestehale","description":"Håret er bundet op."},
                               "braid":{"name":"Fletning"},"bun":{"name":"Knold"}},
                 "wardrobe":{"hat":{"name":"en hue","slot":"head"},"coat":{"name":"en frakke","slot":"body"}},
                 "outfits":{"work":{"name":"Arbejde","hairstyle":"tail","slots":{"head":["hat"]}},
                            "winter":{"name":"Vinter","hairstyle":"bun","slots":{"body":["coat"]}}},
                 "periods":[{"from":"07:00","to":"09:00","name":"Morgen","hairstyle":"loose"},
                            {"from":"09:00","to":"16:00","name":"Vagt","hairstyle":"braid","outfits":["work"]},
                            {"from":"16:00","to":"17:00","name":"Fyraften","hairstyle":"*","outfits":["work"]}],
                 "default":{"outfits":["work"],"extraLayers":[{"outfit":"winter"}]}},
            "b":{"systemPrompt":"Birk","periods":[],"hairstyles":{"short":{"name":"Kort hår"}}}
          },
          "scenarios":{"inn":{"name":"Kroen","prompt":"På kroen.","chance":0,"participants":{"a":{},"b":{}},
                              "hairstyles":{"a":"bun","b":"short"}}}
        }
        """;

    private readonly TestServer _server = new() { InitialJson = Story, Split = true };
    private readonly HttpClient _client;

    public HairstyleTests()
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

    private async Task<PromptResponse> Ask(string time, string? chatId = null, string? scenario = null,
        string model = "agnes", string? turn = null)
    {
        using var response = await _client.PostAsJsonAsync("/api/prompt", new
        {
            model, chatId, scenario, localTime = time, localDate = "2026-12-21",
            sceneMode = turn is null ? null : "changes", sceneTurnId = turn,
            variables = new Dictionary<string, string> { ["USER_NAME"] = "Liv" }
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
    }

    private async Task<HttpStatusCode> Edit(string actor, string choice)
    {
        var chat = Assert.Single((await _client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        using var result = await _client.PostAsJsonAsync("/api/admin/active/" + chat.Id, new
        {
            chat.Title, chat.Revision, chat.Scene.Prompt, chat.Notes,
            hairstyles = new Dictionary<string, string> { [actor] = choice }
        });
        return result.StatusCode;
    }

    [Fact]
    public async Task OneHairstyleFollowsScenarioPeriodAndBaseOutfitWithoutTakingTheHeadSlot()
    {
        var am = await Ask("08:00");
        Assert.Equal("loose", am.Hairstyle!.Id);
        Assert.Contains("Løst hår", am.Context);
        var day = await Ask("13:00");
        Assert.Equal("braid", day.Hairstyle!.Id);
        Assert.Equal("hat", Assert.Single(day.Slots.Head).Id);
        Assert.Equal("bun", (await Ask("13:00", scenario: "inn")).Hairstyle!.Id);
        var night = await Ask("19:00");
        Assert.Equal("tail", night.Hairstyle!.Id);
        Assert.Contains("Håret er bundet op.", night.Context);
        Assert.Equal("coat", Assert.Single(night.Slots.Body).Id);
        Assert.DoesNotContain("Knold", night.Context);
        Assert.Equal("Du er Agnes.\n\nDu har rødt hår, Liv.", night.SystemPrompt);
        var status = await _client.GetFromJsonAsync<CharacterStatus>("/api/character/a?localTime=19:00");
        Assert.Equal(night.Hairstyle, status!.Hairstyle);
        Assert.Equal("Du har rødt hår, {{USER_NAME}}.", status.Appearance);
    }

    [Fact]
    public async Task ANewChatCanChooseDifferentlyAndItsChoiceSurvivesTimeChanges()
    {
        var choices = new HashSet<string>();
        for (var i = 0; i < 12; i++)
        {
            var id = "chat-" + i;
            var pick = (await Ask("16:15", id)).Hairstyle!;
            choices.Add(pick.Id);
            Assert.Equal(pick, (await Ask("09:00", id)).Hairstyle);
            var status = await _client.GetFromJsonAsync<CharacterStatus>("/api/character/a?chatId=" + id);
            Assert.Equal(pick, status!.Hairstyle);
        }
        Assert.True(choices.Count > 1);
        Assert.Equal("short", (await Ask("04:00", model: "birk")).Hairstyle!.Id);
    }

    [Fact]
    public async Task AChangeGoesOnlyToTheAffectedParticipantAndCanBeCleared()
    {
        var first = await Ask("12:00", "shared", "inn", turn: "first");
        var other = await Ask("12:00", "shared", model: "birk", turn: "other");
        Assert.Equal("short", other.Hairstyle!.Id);
        Assert.DoesNotContain("Knold", other.Context);
        Assert.Equal(HttpStatusCode.BadRequest, await Edit("a", "short"));
        Assert.Equal(HttpStatusCode.BadRequest, await Edit("stranger", "tail"));
        Assert.Equal(HttpStatusCode.NoContent, await Edit("a", "tail"));
        var update = await Ask("12:00", "shared", turn: "second");
        Assert.NotEqual(first.SceneRevision, update.SceneRevision);
        Assert.Equal("changes", update.SceneUpdate);
        Assert.Equal("[Frisure]\nHåret er bundet op.", update.Context);
        Assert.Equal(update, await Ask("12:00", "shared", turn: "second"));
        Assert.Empty((await Ask("13:00", "shared", turn: "third")).Context);
        Assert.Empty((await Ask("13:00", "shared", model: "birk", turn: "next")).Context);
        Assert.Equal(HttpStatusCode.NoContent, await Edit("a", ""));
        var cleared = await Ask("13:00", "shared", turn: "fourth");
        Assert.Null(cleared.Hairstyle);
        Assert.Contains("[Frisure]", cleared.Context);
        Assert.DoesNotContain("Knold", (await Ask("14:00", "shared")).Context);
    }

    [Fact]
    public async Task DeletingAnUnreferencedStyleDoesNotChangeItsSavedCopy()
    {
        var first = await Ask("09:00", "saved", turn: "start");
        using var response = await _client.GetAsync("/api/admin/catalog");
        var draft = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var actor = draft["characters"]!["a"]!;
        actor["periods"]![1]!.AsObject().Remove("hairstyle");
        actor["hairstyles"]!.AsObject().Remove("braid");
        _client.DefaultRequestHeaders.IfMatch.Add(response.Headers.ETag!);
        using var save = await _client.PutAsJsonAsync("/api/admin/catalog", draft);
        save.EnsureSuccessStatusCode();
        var next = await Ask("19:00", "saved", turn: "later");
        Assert.Equal(first.Hairstyle, next.Hairstyle);
        Assert.Empty(next.Context);
        Assert.Equal("tail", (await Ask("09:00", "new")).Hairstyle!.Id);
    }

    [Theory]
    [InlineData("\"hairstyle\":\"tail\"")]
    [InlineData("\"hairstyle\":\"loose\"")]
    [InlineData("\"a\":\"bun\"")]
    public void UnknownReferencesFailCatalogValidation(string reference)
    {
        var invalid = Story.Replace(reference, reference.Split(':')[0] + ":\"short\"");
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(invalid));
    }
}
