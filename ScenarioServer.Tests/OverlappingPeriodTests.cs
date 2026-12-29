using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class OverlappingPeriodTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"a"}},
          "characters":{"a":{
            "name":"Agnes",
            "systemPrompt":"Du er Agnes.",
            "periods":[
              {"from":"12:00","to":"14:00","name":"Frokost","prompt":"Spis."},
              {"from":"09:00","to":"12:00","name":"Formiddag","prompts":["Reparer lanternen.","Splejs tovet."],"outfits":["coat","oil"]},
              {"from":"09:00","to":"12:00","name":"Formiddag","prompt":"Sy i stolen.","clothing":{"source":"garments","categories":["indoor"]}}
            ],
            "default":{"prompt":"Hvil."},
            "wardrobe":{
              "wool":{"slot":"body","name":"en frakke"},
              "rain":{"slot":"body","name":"en regnjakke"},
              "knit":{"slot":"body","name":"en trøje","categories":["indoor"]}
            },
            "outfits":{
              "coat":{"name":"Kystvagt","slots":{"body":"wool"}},
              "oil":{"name":"Olietøj","slots":{"body":"rain"}}
            }
          }},
          "scenarios":{"island":{"name":"Øen","prompt":"På øen."}}
        }
        """;

    private static readonly DateOnly Day = new(2026, 12, 18);

    private static PromptResponse Draw(Catalog catalog, string time, string? chatId = null, int days = 0)
    {
        var request = new PromptRequest("demo", LocalTime: time, LocalDate: Day.AddDays(days), ChatId: chatId);
        return Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(request, catalog, DateTimeOffset.UnixEpoch, null)).Value!;
    }

    [Fact]
    public void PeriodsHaveEqualChancesRegardlessOfActivityCountAndKeepTheirOwnClothingAndEditorIndex()
    {
        var catalog = Catalog.Parse(Story);
        var counts = new int[3];
        var outfits = new HashSet<string?>();
        // Fixed chat ids make the 25/25/50 distribution repeatable.
        string[] activities = ["Reparer lanternen.", "Splejs tovet.", "Sy i stolen."];
        for (int i = 0; i < 900; i++)
        {
            var result = Draw(catalog, "09:00", $"chat-{i}");
            var activity = Assert.Single(activities, text => result.Context.Contains(text));
            counts[Array.IndexOf(activities, activity)]++;
            Assert.Equal("Formiddag", result.Period);
            Assert.DoesNotContain("Hvil.", result.Context);
            outfits.Add(result.Outfit);
            if (activity == "Sy i stolen.")
            {
                Assert.Equal(2, result.PreviewPeriodIndex);
                Assert.Null(result.Outfit);
                Assert.Equal("knit", result.Slots.Body.Single().Id);
                Assert.Contains("en trøje", result.Context);
            }
            else
            {
                Assert.Equal(1, result.PreviewPeriodIndex);
                Assert.Contains(result.Outfit, new[] { "coat", "oil" });
                Assert.Equal(result.Outfit == "coat" ? "wool" : "rain", result.Slots.Body.Single().Id);
            }
        }
        Assert.InRange(counts[0], 175, 275);
        Assert.InRange(counts[1], 175, 275);
        Assert.InRange(counts[2], 390, 510);
        Assert.Equal(3, outfits.Count);
    }

    [Fact]
    public void IdenticalOpenStartsShareTheNextDistinctStartOrCoverTheDay()
    {
        var json = Story.Replace("\"to\":\"12:00\",", "");
        var catalog = Catalog.Parse(json);
        Assert.Equal("Standard", Draw(catalog, "08:59").Period);
        Assert.Equal(2, catalog.Characters["a"].Periods.Count(p => p.Contains(new(11, 59))));
        Assert.Equal("Frokost", Draw(catalog, "12:00").Period);
        Assert.Equal("Standard", Draw(catalog, "14:00").Period);
        var allDay = Catalog.Parse(json.Replace("""{"from":"12:00","to":"14:00","name":"Frokost","prompt":"Spis."},""", ""));
        Assert.All(allDay.Characters["a"].Periods, p =>
        {
            Assert.True(p.Contains(new(0, 0)));
            Assert.True(p.Contains(new(9, 0)));
            Assert.True(p.Contains(new(23, 59)));
        });
    }

    [Fact]
    public void PartialOvernightOverlapUsesOnlyCurrentPeriodsAndKeepsDailyChoiceAcrossMidnight()
    {
        var catalog = Catalog.Parse(WardrobeTests.Json.Replace("06:00", "10:00"));
        Assert.Equal("Nat", Draw(catalog, "08:59").Period);
        Assert.Equal("Dag", Draw(catalog, "10:00").Period);
        var draws = Enumerable.Range(0, 40).Select(i => Draw(catalog, "09:30", $"chat-{i}"));
        Assert.Equal(["Dag", "Nat"], draws.Select(d => Assert.IsType<string>(d.Period)).Distinct().Order().ToArray());
        var night = Catalog.Parse(Story.Replace("09:00", "22:00").Replace("\"to\":\"12:00\"", "\"to\":\"06:00\""));
        for (int day = 0; day < 12; day++)
            Assert.Equal(Draw(night, "23:59", days: day), Draw(night, "00:00", days: day + 1));
        Assert.Equal("Standard", Draw(night, "06:00").Period);
    }

    [Fact]
    public void ClothingOnlyPeriodsDrawWhenThereAreNoActivities()
    {
        var mixed = Story.Replace("\"prompt\":\"Sy i stolen.\",", "");
        var catalog = Catalog.Parse(mixed);
        var clothingOnly = Catalog.Parse(mixed.Replace("\"prompts\":[\"Reparer lanternen.\",\"Splejs tovet.\"],", ""));
        var choices = new HashSet<string?>();
        for (int i = 0; i < 40; i++)
        {
            Assert.Equal(1, Draw(catalog, "10:00", $"chat-{i}").PreviewPeriodIndex);
            var result = Draw(clothingOnly, "10:00", $"chat-{i}");
            Assert.DoesNotContain("Hvil.", result.Context);
            choices.Add(result.Slots.Body.Single().Id);
        }
        Assert.True(choices.SetEquals(["knit", "wool", "rain"]));
    }

    [Fact]
    public async Task ApiKeepsTheWinnerPerChatAndStatusAgreesWithThePrompt()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        async Task<PromptResponse> Ask(string? chatId, string time)
        {
            var request = new PromptRequest("demo", LocalTime: time, LocalDate: Day, ChatId: chatId);
            using var response = await client.PostAsJsonAsync("/api/prompt", request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var daily = await Ask(null, "09:00");
        Assert.Equal(daily, await Ask(null, "11:59"));
        const string status = "/api/character/a?";
        var current = await client.GetFromJsonAsync<CharacterStatus>(status + "localTime=10:30&localDate=2026-12-18");
        Assert.Equal(daily.Slots, current!.Slots);
        Assert.Contains(current.Activity!, daily.Context);

        var activities = new HashSet<string?>();
        for (int i = 0; i < 20; i++)
        {
            var id = $"overlap-{i}";
            var first = await Ask(id, "10:00");
            Assert.Null(first.PreviewPeriodIndex);
            Assert.Equal(first, await Ask(id, "15:00"));
            var saved = await client.GetFromJsonAsync<CharacterStatus>(status + "chatId=" + id);
            Assert.Equal(first.Slots, saved!.Slots);
            Assert.Contains(saved.Activity!, first.Context);
            activities.Add(saved.Activity);
        }
        Assert.Equal(3, activities.Count);
    }
}
