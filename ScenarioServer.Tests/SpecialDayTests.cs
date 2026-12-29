using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class SpecialDayTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"free":{"character":"a"},"fixed":{"character":"a","scenario":"party"}},
          "characters":{"a":{"systemPrompt":"Du er Agnes.","autoStart":true,
            "periods":[{"name":"Køkkenet","from":"09:00","to":"18:00","prompt":"Bag en kage til [mærkedagsnavn].",
              "specialDays":{"only":true,"ids":["birthday"]},"autoStart":true}],
            "default":{"prompt":"Læs et søkort.","specialDays":{}}}},
          "scenarios":{
            "party":{"prompt":"Fejr {{SPECIAL_DAY_NAME}}. [mærkedagstekst]","autoUpdate":true,
              "specialDays":{"only":true,"ids":["birthday"]},"participants":{"a":{"from":"10:00","to":"16:00"}}},
            "plain":{"prompt":"På kroen."}
          },
          "specialDays":{
            "birthday":{"name":"Kaptajnens fødselsdag","date":"2000-12-24","text":"Hils på {{USER_NAME}}."},
            "visit":{"name":"Julebesøg","date":"2026-12-24","annual":false},
            "hidden":{"name":"Hemmelig fest","date":"2026-12-24","enabled":false}
          }
        }
        """;

    private static readonly DateOnly Eve = new(2026, 12, 24);

    private static PromptResponse Draw(int offset, string model = "free", string? scenario = null,
        string time = "11:00", bool routine = false, Catalog? catalog = null) =>
        Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(
            new(model, scenario, time, LocalDate: Eve.AddDays(offset), RoutineOnly: routine,
                Variables: new() { ["USER_NAME"] = System.Text.Json.JsonSerializer.SerializeToElement("Birk") }),
            catalog ?? Catalog.Parse(Story), DateTimeOffset.UnixEpoch, null, preview: true)).Value!;

    [Fact]
    public void DefaultsCoverDanishHolidaysAndBridgeTheNewYear()
    {
        var catalog = Catalog.Parse(Story) with { SpecialDays = null };
        var days = catalog.Calendar;
        Assert.Equal(10, days.Values.Count(day => day.Holiday));
        Assert.Equal(new DateOnly(2027, 3, 25), days["skaertorsdag"].InYear(2027));
        Assert.Equal(new DateOnly(2027, 3, 28), days["paaskedag"].InYear(2027));
        Assert.Equal(new DateOnly(2027, 5, 6), days["kristi-himmelfart"].InYear(2027));
        Assert.Equal(new DateOnly(2027, 5, 16), days["pinsedag"].InYear(2027));
        Assert.Equal(new DateOnly(2028, 4, 16), days["paaskedag"].InYear(2028));
        Assert.False(days["juleaften"].Holiday);
        var text = new SpecialDayRule().Background(catalog, new DateOnly(2027, 1, 1));
        Assert.Contains("I går (31-12-2026) – Nytårsaften", text);
        Assert.Contains("I dag (01-01-2027) – Nytårsdag", text);
        Assert.DoesNotContain("Juledag", text);
        var leap = new SpecialDay("Skuddag", new(2024, 2, 29));
        Assert.Null(leap.InYear(2027));
        Assert.Equal(new DateOnly(2028, 2, 29), leap.InYear(2028));
    }

    [Fact]
    public void NearbyDatesAreOptionalAndRespectDisabledAndOneOffDays()
    {
        Assert.Equal("Læs et søkort.", Draw(-4).Context);
        Assert.Equal("Læs et søkort.", Draw(4).Context);
        var text = Draw(-3).Context;
        Assert.Contains("Om 3 dage (24-12-2026) – Kaptajnens fødselsdag – Hils på Birk.", text);
        Assert.Contains("Julebesøg", text);
        Assert.DoesNotContain("Hemmelig fest", text);
        Assert.Contains("For 3 dage siden", Draw(3).Context);
        Assert.DoesNotContain("Julebesøg", Draw(364).Context);
        Assert.Contains("Kaptajnens fødselsdag", Draw(364).Context);
        Assert.Equal("På kroen.", Draw(1, scenario: "plain").Context);
        var plain = Catalog.Parse(Story.Replace(""","specialDays":{}""", ""));
        Assert.Equal("Læs et søkort.", Draw(1, catalog: plain).Context);
    }

    [Fact]
    public void SpecialTemplatesAndPeriodsOwnTheirOpeningAndUseOnlyTheirSelectedDays()
    {
        var scene = Draw(0);
        Assert.Equal("party", scene.Scenario);
        Assert.Equal("Fejr Kaptajnens fødselsdag. Hils på Birk.", scene.Context);
        var routine = Draw(0, routine: true);
        Assert.Contains("Køkkenet. Bag en kage til Kaptajnens fødselsdag.", routine.Context);
        Assert.Contains("Hils på Birk.", routine.Context);
        Assert.DoesNotContain("Julebesøg", routine.Context);
        Assert.Null(Draw(1).Scenario);
        Assert.Null(Draw(1, "fixed").Scenario);
        Assert.Equal("party", Draw(0, "fixed", time: "19:00").Scenario);
        Assert.Null(Draw(0, time: "16:00").Scenario);
        var plain = Catalog.Parse(Story.Replace("Fejr {{SPECIAL_DAY_NAME}}. [mærkedagstekst]", "Giv en gave."));
        Assert.Contains("Kaptajnens fødselsdag", Draw(0, catalog: plain).Context);
        var noBirthday = Catalog.Parse(Story.Replace("2000-12-24", "2000-12-25"));
        Assert.Null(Draw(0, catalog: noBirthday).Scenario);
        Assert.Equal("Standard", Draw(0, catalog: noBirthday).Period);
        Assert.IsType<UnprocessableEntity<string>>(Prompts.Resolve(
            new("free", Scenario: "party", LocalDate: Eve.AddDays(1)), plain, DateTimeOffset.UnixEpoch, null));
    }

    [Fact]
    public void AutomationRequiresAMatchingPeriodAndEligibleTemplateOnTheLocalDay()
    {
        var catalog = Catalog.Parse(Story);
        var local = Eve.ToDateTime(new(11, 0));
        Assert.Null(AutomationService.ChooseStart(catalog, [], local.AddDays(-1), _ => 0));
        Assert.Null(AutomationService.ChooseStart(catalog, [], local.AddHours(7), _ => 0));
        Assert.Equal("party", AutomationService.ChooseStart(catalog, [], local, _ => 0)!.Scenario);
        Assert.True(AutomationService.ChooseStart(catalog, [], local.AddHours(5), _ => 0)!.RoutineOnly);
        var weekdays = Catalog.Parse(Story.Replace("\"autoUpdate\":true", "\"autoUpdate\":true,\"weekdays\":[\"friday\"]"));
        Assert.True(AutomationService.ChooseStart(weekdays, [], local, _ => 0)!.RoutineOnly);
        var utc = new DateTimeOffset(2026, 12, 23, 23, 15, 0, TimeSpan.Zero);
        Assert.Equal("party", Assert.IsType<Ok<PromptResponse>>(
            Prompts.Resolve(new("fixed"), catalog, utc, null)).Value!.Scenario);
    }

    [Fact]
    public void CalendarCanStandAloneAndDisabledActivitiesStayOutOfTheDraw()
    {
        const string activity = "\"prompt\":\"Bag en kage til [mærkedagsnavn].\",";
        var standalone = Catalog.Parse(Story.Replace(activity, ""));
        Assert.Contains("Kaptajnens fødselsdag", Draw(0, routine: true, catalog: standalone).Context);
        Assert.Equal("Standard", Draw(1, routine: true, catalog: standalone).Period);
        var disabled = Catalog.Parse(Story.Replace(activity,
            "\"prompts\":[{\"text\":\"Bag en kage.\",\"enabled\":false}],"));
        Assert.Equal("Standard", Draw(0, routine: true, catalog: disabled).Period);
        Assert.Null(AutomationService.ChooseStart(disabled, [], Eve.ToDateTime(new(11, 0)), _ => 0));
    }

    [Fact]
    public void TemplatesCanUseBackgroundWithoutInheritingTheRoutine()
    {
        var catalog = Catalog.Parse(Story.Replace("\"plain\":{\"prompt\":\"På kroen.\"}",
            "\"plain\":{\"prompt\":\"På kroen.\",\"specialDays\":{\"ids\":[\"visit\"]}}"));
        var result = Draw(0, scenario: "plain", catalog: catalog);
        Assert.Contains("På kroen.", result.Context);
        Assert.Contains("Julebesøg", result.Context);
        Assert.DoesNotContain("Kaptajnens", result.Context);
        Assert.DoesNotContain("Køkkenet", result.Context);
        Assert.DoesNotContain("Mærkedage", Draw(365, scenario: "plain", catalog: catalog).Context);
    }

    [Fact]
    public async Task MidnightSendsJustTheChangedCalendarAndDoesNotReopenTheStory()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        async Task<PromptResponse> Turn(string chatId, int offset, string sceneTurnId)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt",
                new { model = "free", chatId, localTime = "11:00", localDate = Eve.AddDays(offset),
                    sceneMode = "changes", sceneTurnId });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }
        var first = await Turn("normal", -1, "1");
        Assert.Contains("Læs et søkort.", first.Context);
        Assert.Contains("I morgen", first.Context);
        Assert.Equal("unchanged", (await Turn("normal", -1, "2")).SceneUpdate);
        var today = await Turn("normal", 0, "3");
        Assert.NotEqual(first.SceneRevision, today.SceneRevision);
        Assert.Equal("changes", today.SceneUpdate);
        Assert.Null(today.Scenario);
        Assert.StartsWith("[Mærkedage", today.Context);
        Assert.Contains("I dag", today.Context);
        Assert.DoesNotContain("søkort", today.Context);
        Assert.DoesNotContain("Køkkenet", today.Context);
        Assert.DoesNotContain("Scenens udgangspunkt", today.Context);
        Assert.Equal(today.Context, (await Turn("normal", 0, "3")).Context);
        Assert.Empty((await Turn("normal", 0, "4")).Context);

        var special = await Turn("special", 0, "1");
        Assert.Contains("Fejr Kaptajnens fødselsdag", special.Context);
        var tomorrow = await Turn("special", 1, "2");
        Assert.Equal("party", tomorrow.Scenario);
        Assert.Equal(special.SceneRevision, tomorrow.SceneRevision);
        Assert.Equal("unchanged", tomorrow.SceneUpdate);
        var gone = await Turn("normal", 4, "5");
        Assert.Contains("ikke længere", gone.Context);
        Assert.Empty((await Turn("normal", 5, "6")).Context);

        var calendar = await client.GetFromJsonAsync<JsonObject>("/api/admin/calendar?year=2027");
        Assert.Equal("2027-12-24", calendar!["dates"]!["birthday"]!.GetValue<string>());
        Assert.Null(calendar["dates"]!["visit"]);
        using var invalid = await client.GetAsync("/api/admin/calendar?year=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Theory]
    [InlineData("\"ids\":[\"birthday\"]", "\"ids\":[\"missing\"]")]
    [InlineData("\"ids\":[\"birthday\"]", "\"ids\":[]")]
    [InlineData("\"ids\":[\"birthday\"]", "\"ids\":[\"birthday\",\"birthday\"]")]
    [InlineData("\"date\":\"2000-12-24\"", "\"easterOffset\":3,\"date\":\"2000-12-24\"")]
    [InlineData("\"date\":\"2000-12-24\"", "\"easterOffset\":70")]
    [InlineData("\"date\":\"2000-12-24\"", "\"annual\":true")]
    [InlineData("\"date\":\"2000-12-24\"", "\"easterOffset\":3,\"annual\":false")]
    public void InvalidDatesAndDanglingRulesAreRejected(string before, string after) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace(before, after)));
}
