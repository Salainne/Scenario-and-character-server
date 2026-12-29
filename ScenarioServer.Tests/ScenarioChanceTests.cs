using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public class ScenarioChanceTests
{
    private static readonly DateOnly Friday = new(2026, 12, 18);
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"agnes":{"character":"a"},"birk":{"character":"b"},"fixed":{"character":"a","scenario":"concert"}},
          "characters":{
            "a":{"name":"Agnes","systemPrompt":"Du er Agnes.",
                 "periods":[{"from":"07:00","to":"18:00","name":"Dag","prompt":"Du arbejder i fyret med {{USER_NAME}}.","outfits":["wool"]}],
                 "default":{"name":"Fri","prompt":"Du læser i sengen.","outfits":["wool"]},
                 "wardrobe":{"knit":{"slot":"body","name":"en trøje"},"coat":{"slot":"body","name":"en overfrakke"}},
                 "outfits":{"wool":{"name":"Morgenuld","slots":{"body":["knit"]}}}},
            "b":{"name":"Birk","systemPrompt":"Du er Birk.","periods":[]}
          },
          "scenarios":{
            "inn":{"name":"Kroen","prompt":"Du er på kroen.","chance":100,
                   "participants":{"a":{"from":"18:00","to":"23:00"},"b":{}}},
            "concert":{"name":"Koncert","prompt":"Du står foran Bøgescenen.","chance":0,
                       "participants":{"a":{}},"extraLayers":{"a":[{"garment":"coat"}]}}
          }
        }
        """;

    private static HttpClient Client(TestServer server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        return client;
    }

    [Theory]
    [InlineData(0, 0, 100)]
    [InlineData(1, 0, 99)]
    [InlineData(20, 30, 50)]
    [InlineData(100, 0, 0)]
    [InlineData(30, 70, 0)]
    [InlineData(100, 100, 0)]
    [InlineData(75, 50, 0)]
    public void EveryTicketGoesToTheRightOpening(int inn, int concert, int daily)
    {
        var catalog = Catalog.Parse(Story);
        catalog.Scenarios["inn"] = catalog.Scenarios["inn"] with { Chance = inn };
        catalog.Scenarios["concert"] = catalog.Scenarios["concert"] with { Chance = concert };
        var choices = Prompts.StartChances(catalog, "a", Friday, new(18, 0));
        var total = inn + concert + daily;
        var winners = Enumerable.Range(0, total).Select(i => Prompts.DrawScenario(choices, count =>
        {
            Assert.Equal(total, count);
            return i;
        })).ToArray();
        Assert.Equal(inn, winners.Count(id => id == "inn"));
        Assert.Equal(concert, winners.Count(id => id == "concert"));
        Assert.Equal(daily, winners.Count(id => id == null));
        Assert.All(choices, choice => Assert.True(choice.Tickets > 0));
    }

    [Fact]
    public void FilterByParticipantAndLocalTimeBeforeAllocatingTickets()
    {
        var catalog = Catalog.Parse(Story.Replace("\"chance\":0", "\"chance\":1"));
        var daytime = new[] { new ScenarioChance("concert", 1), new ScenarioChance(null, 99) };
        var evening = new[] { new ScenarioChance("inn", 100), new ScenarioChance("concert", 1) };
        Assert.Equal(daytime, Prompts.StartChances(catalog, "a", Friday, new(17, 59)));
        Assert.Equal(evening, Prompts.StartChances(catalog, "a", Friday, new(18, 0)));
        Assert.Equal(evening, Prompts.StartChances(catalog, "a", Friday, new(22, 59)));
        Assert.Equal(daytime, Prompts.StartChances(catalog, "a", Friday, new(23, 0)));
        Assert.Equal(new ScenarioChance("inn", 100), Assert.Single(Prompts.StartChances(catalog, "b", Friday, new(9, 0))));

        var overnight = Catalog.Parse(Story.Replace("23:00", "02:00"));
        Assert.Equal("inn", Assert.Single(Prompts.StartChances(overnight, "a", Friday, new(0, 0))).Scenario);
        Assert.Null(Assert.Single(Prompts.StartChances(overnight, "a", Friday, new(2, 0))).Scenario);
    }

    [Fact]
    public async Task SavedRoutineIsAnEditableOpeningAndKeepsItsClothesAcrossShifts()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = Client(server);
        async Task<PromptResponse> Ask(string chatId, string localTime, string? sceneMode = null)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt", new
            {
                model = "agnes",
                chatId,
                localTime,
                sceneMode,
                variables = new Dictionary<string, string> { ["USER_NAME"] = "Louise" }
            });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var first = await Ask("day", "17:59", "changes");
        Assert.Null(first.Scenario);
        Assert.Equal("wool", first.Outfit);
        Assert.Equal(2, first.Context.Split("Du arbejder i fyret med Louise.").Length);
        Assert.Equal(first, await Ask("day", "18:00"));
        Assert.Empty((await Ask("day", "18:01", "changes")).Context);
        var chat = Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        Assert.Null(chat.ScenarioId);
        Assert.Equal("Dag. Du arbejder i fyret med {{USER_NAME}}.", chat.Scene.Prompt);
        Assert.Equal(first.Slots, chat.ActiveClothing!.Slots);
        var status = await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?chatId=day");
        Assert.Equal(chat.Scene.Prompt, status!.Activity);
        Assert.Null(status.Scenario);
        using var edit = await client.PostAsJsonAsync("/api/admin/active/" + chat.Id, new
        {
            chat.Title,
            chat.Revision,
            prompt = "Du er ved stranden.",
            notes = "Der ligger en flaske i sandet."
        });
        edit.EnsureSuccessStatusCode();
        var change = await Ask("day", "19:00", "changes");
        Assert.Equal("changes", change.SceneUpdate);
        Assert.Contains("stranden", change.Context);
        Assert.Contains("flaske", change.Context);
        Assert.DoesNotContain("fyret", (await Ask("day", "19:00")).Context);
        Assert.Empty((await Ask("day", "19:00", "changes")).Context);

        var evening = await Ask("evening", "18:00");
        Assert.Equal("inn", evening.Scenario);
        Assert.Contains("kroen", evening.Context);
        Assert.DoesNotContain("læser", evening.Context);
        Assert.Equal("wool", evening.Outfit);
        Assert.Equal(evening, await Ask("evening", "23:00"));
        var late = await Ask("late", "23:00");
        Assert.Null(late.Scenario);
        Assert.Contains("læser", late.Context);
    }

    [Fact]
    public async Task ZeroChanceAllowsManualAndFixedStartsWithExtraLayersAndNoRoutineActivity()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = Client(server);
        foreach (var model in new[] { "agnes", "fixed" })
        {
            using var response = await client.PostAsJsonAsync("/api/prompt", new
            {
                model,
                chatId = model,
                localTime = "21:00",
                scenario = model == "agnes" ? "concert" : null
            });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<PromptResponse>();
            Assert.Equal("concert", result!.Scenario);
            Assert.Contains("Bøgescenen", result.Context);
            Assert.DoesNotContain("læser", result.Context);
            Assert.Equal(["knit", "coat"], result.Slots.Body.Select(i => i.Id));
            var status = await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?chatId=" + model);
            Assert.Null(status!.Activity);
            Assert.Equal(result.Slots, status.Slots);
        }
    }

    [Fact]
    public async Task ACharacterCanStartWithoutAnyTemplatesOrPeriods()
    {
        const string empty = """
            {"timeZone":"Europe/Copenhagen","models":{"birk":{"character":"b"}},
             "characters":{"b":{"systemPrompt":"Birk","periods":[]}},"scenarios":{}}
            """;
        using var server = new TestServer { InitialJson = empty, Split = true };
        using var client = Client(server);
        using var response = await client.PostAsJsonAsync("/api/prompt", new { model = "birk", chatId = "none" });
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<PromptResponse>();
        Assert.Null(result!.Scenario);
        Assert.Equal("Birk", result.SystemPrompt);
        var chat = Assert.Single(server.Services.GetRequiredService<ActiveScenarios>().List());
        Assert.False(string.IsNullOrWhiteSpace(chat.Scene.Prompt));
        Assert.Contains(chat.Scene.Prompt, result.Context);
    }

    [Fact]
    public async Task PreviewShowsEligibleOddsAndCanForceTheRoutineWithoutCreatingAChat()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        async Task<PromptResponse> Preview(string localTime, bool routineOnly = false)
        {
            using var response = await client.PostAsJsonAsync("/api/admin/preview", new
            {
                catalog = JsonSerializer.Deserialize<JsonElement>(Story),
                request = new { model = "agnes", chatId = "preview", localTime, routineOnly }
            });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }
        var day = await Preview("17:59");
        Assert.Null(day.Scenario);
        Assert.Equal(new ScenarioChance(null, 100), Assert.Single(day.PreviewChances!));
        var evening = await Preview("18:00");
        Assert.Equal("inn", evening.Scenario);
        Assert.Equal(new ScenarioChance("inn", 100), Assert.Single(evening.PreviewChances!));
        Assert.Contains("læser", (await Preview("18:00", true)).Context);
        Assert.Empty(server.Services.GetRequiredService<ActiveScenarios>().List());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void InvalidChancesAreRejected(int value) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace("\"chance\":100", $"\"chance\":{value}")));
}
