using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class WeekdayTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"auto":{"character":"a"},"fixed":{"character":"a","scenario":"inn"}},
          "characters":{"a":{
            "systemPrompt":"Agnes",
            "periods":[
              {"from":"09:00","to":"17:00","name":"Vagt","weekdays":["monday","tuesday","wednesday","thursday","friday"],
               "prompts":[{"text":"Vent på båden.","enabled":false},"Tænd fyret."],"outfits":["work"]},
              {"from":"09:00","to":"17:00","name":"Weekend","weekdays":["saturday","sunday"],"prompt":"Hold fri."},
              {"from":"22:00","to":"03:00","name":"Nat","weekdays":["friday"],"prompt":"Læs."}
            ],
            "default":{"weekdays":["friday","saturday"],"prompts":[{"text":"Slået fra.","enabled":false},{"text":"Pause."}]},
            "wardrobe":{"coat":{"slot":"body","name":"en frakke"}},
            "outfits":{"work":{"name":"Vagt","slots":{"body":["coat"]}}}
          }},
          "scenarios":{
            "inn":{"prompt":"På kroen.","weekdays":["friday","saturday"],"participants":{"a":{"from":"18:00","to":"02:00"}}},
            "off":{"prompt":"Slukket.","enabled":false,"participants":{"a":{}}}
          }
        }
        """;

    private static readonly DateOnly Friday = new(2026, 12, 18);

    private static PromptResponse Draw(Catalog catalog, int day, string time, string model = "auto", bool routine = false) =>
        Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(
            new(model, LocalTime: time, LocalDate: Friday.AddDays(day), RoutineOnly: routine),
            catalog, DateTimeOffset.UnixEpoch, null, preview: true)).Value!;

    [Theory]
    [InlineData(-1, "19:00", false)]
    [InlineData(0, "01:59", false)]
    [InlineData(0, "17:59", false)]
    [InlineData(0, "18:00", true)]
    [InlineData(1, "01:59", true)]
    [InlineData(1, "02:00", false)]
    [InlineData(1, "18:00", true)]
    [InlineData(2, "01:59", true)]
    [InlineData(2, "02:00", false)]
    [InlineData(2, "19:00", false)]
    public void ScenarioUsesTheWeekdayOfTheOpeningWindow(int day, string time, bool atInn)
    {
        var result = Draw(Catalog.Parse(Story), day, time);
        Assert.Equal(atInn ? "inn" : null, result.Scenario);
        Assert.Equal(new ScenarioChance(result.Scenario, 100), Assert.Single(result.PreviewChances!));
        Assert.DoesNotContain("Slukket", result.Context);
    }

    [Fact]
    public void OverlappingPeriodsDefaultAndClothingUseTheSameLocalDay()
    {
        var catalog = Catalog.Parse(Story);
        var work = Draw(catalog, 0, "09:00");
        Assert.Equal(0, work.PreviewPeriodIndex);
        Assert.Equal("Vagt. Tænd fyret.\nDu har en frakke på.", work.Context);
        var weekend = Draw(catalog, 1, "09:00");
        Assert.Equal(1, weekend.PreviewPeriodIndex);
        Assert.Equal("Weekend. Hold fri.", weekend.Context);
        Assert.Empty(weekend.Slots.Body);
        Assert.Equal("Nat. Læs.", Draw(catalog, 1, "02:59").Context);
        Assert.Equal("Pause.", Draw(catalog, 1, "03:00").Context);
        Assert.Equal("Pause.", Draw(catalog, 0, "02:59").Context);
        Assert.Null(Draw(catalog, 2, "02:59").Period);
        var utc = new DateTimeOffset(2026, 12, 17, 23, 15, 0, TimeSpan.Zero);
        var midnight = Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(new("auto"), catalog, utc, null)).Value!;
        Assert.Equal("Pause.", midnight.Context);
    }

    [Fact]
    public void IneligibleStartsDoNotCutShortAnOpenPeriodOrLeakDisabledActivities()
    {
        var json = JsonNode.Parse(Story)!;
        var periods = json["characters"]!["a"]!["periods"]!.AsArray();
        periods[0]!.AsObject().Remove("to");
        periods[1]!["from"] = "10:00";
        periods.Add(JsonNode.Parse("""
            {"from":"11:00","name":"Båden","prompts":[{"text":"Vent på båden.","enabled":false}]}
            """));
        var catalog = Catalog.Parse(json.ToJsonString());
        Assert.Contains("Tænd fyret.", Draw(catalog, 0, "12:00").Context);
        Assert.Contains("Hold fri.", Draw(catalog, 1, "12:00").Context);
        periods[0]!["prompts"]!.AsArray().RemoveAt(1);
        var clothes = Draw(Catalog.Parse(json.ToJsonString()), 0, "12:00");
        Assert.Equal("work", clothes.Outfit);
        Assert.DoesNotContain("båden", clothes.Context);
        periods[0]!.AsObject().Remove("outfits");
        Assert.Equal("Pause.", Draw(Catalog.Parse(json.ToJsonString()), 0, "12:00").Context);
    }

    [Fact]
    public void DisabledEntriesAreRemovedBeforeOverlappingActivityDraws()
    {
        var story = Story.Replace("\"saturday\",\"sunday\"", "\"friday\",\"saturday\",\"sunday\"");
        var catalog = Catalog.Parse(story);
        var winners = new HashSet<string?>();
        for (int i = 0; i < 50; i++)
        {
            var request = new PromptRequest("auto", LocalTime: "11:00", LocalDate: Friday, ChatId: $"test-{i}");
            var result = Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(request, catalog, DateTimeOffset.UnixEpoch, null)).Value!;
            Assert.DoesNotContain("båden", result.Context);
            Assert.Equal(result.Period == "Vagt" ? "work" : null, result.Outfit);
            winners.Add(result.Period);
        }
        Assert.True(winners.SetEquals(["Vagt", "Weekend"]));
    }

    [Fact]
    public async Task TurningOffATemplatePreservesTheChatAndBlocksNewStartsUntilReenabled()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        async Task<PromptResponse> Start(string chatId, string model = "auto", int day = 0)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt",
                new { model, chatId, localTime = "19:30", localDate = Friday.AddDays(day), sceneMode = "changes" });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }
        async Task Toggle(bool enabled)
        {
            using var read = await client.GetAsync("/api/admin/catalog");
            var catalog = JsonNode.Parse(await read.Content.ReadAsStringAsync())!;
            catalog["scenarios"]!["inn"]!["enabled"] = enabled;
            client.DefaultRequestHeaders.IfMatch.Clear();
            client.DefaultRequestHeaders.IfMatch.Add(read.Headers.ETag!);
            using var result = await client.PutAsJsonAsync("/api/admin/catalog", catalog);
            result.EnsureSuccessStatusCode();
            client.DefaultRequestHeaders.IfMatch.Clear();
        }

        var first = await Start("existing");
        Assert.Equal("inn", first.Scenario);
        await Toggle(false);
        var same = await Start("existing", day: 2);
        Assert.Equal("inn", same.Scenario);
        Assert.Equal("unchanged", same.SceneUpdate);
        Assert.Equal(first.SceneRevision, same.SceneRevision);
        Assert.Null((await Start("new")).Scenario);
        Assert.Null((await Start("fixed", "fixed")).Scenario);
        using var rejected = await client.PostAsJsonAsync("/api/prompt", new
        {
            model = "auto",
            scenario = "inn",
            chatId = "manual",
            localTime = "19:30",
            localDate = Friday
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        using var status = await client.GetAsync("/api/character/a?scenario=inn&localTime=19:30&localDate=2026-12-18");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status.StatusCode);
        await Toggle(true);
        Assert.Equal("inn", (await Start("manual")).Scenario);
        Assert.Null((await Start("sunday", "fixed", 2)).Scenario);
        Assert.Null((await Start("new")).Scenario);
        var active = await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active");
        Assert.Equal(5, active!.Length);
    }

    [Fact]
    public void OldStringsDefaultToEnabledAndExplicitFlagsSurviveMigration()
    {
        var file = DataSchema.Current.Read("test", """
            {"schema_version":4,"periods":[{"prompts":["A",{"text":"B","enabled":false},"A"]}],
             "default":{"prompts":["C"]}}
            """, DocumentKind.Character);
        var entries = file["periods"]![0]!["prompts"]!;
        Assert.True(entries[0]!["enabled"]!.GetValue<bool>());
        Assert.False(entries[1]!["enabled"]!.GetValue<bool>());
        Assert.Equal("A", entries[2]!["text"]!.GetValue<string>());
        Assert.Equal("C", file["default"]!["prompts"]![0]!["text"]!.GetValue<string>());
        var saved = DataSchema.Current.Write(file);
        Assert.True(JsonNode.DeepEquals(file, DataSchema.Current.Read("test", saved, DocumentKind.Character)));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[\"friday\",\"friday\"]")]
    [InlineData("[\"freeday\"]")]
    public void InvalidWeekdayListsAreRejected(string days)
    {
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace("[\"friday\",\"saturday\"]", days)));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace("[\"friday\"]", days)));
    }
}
