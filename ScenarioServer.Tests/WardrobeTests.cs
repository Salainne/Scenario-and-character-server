using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class WardrobeTests
{
    internal const string Json = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"a","scenario":"island"}},
          "characters":{"a":{
            "systemPrompt":"Fast",
            "periods":[
              {"from":"22:00","to":"06:00","name":"Nat","prompts":["Læs.","Sov."],"outfits":["red","blue"]},
              {"from":"09:00","to":"18:00","name":"Dag","prompts":["Sy.","Mal."],"outfits":["red","blue"]}
            ],
            "default":{"prompts":["Pause."],"outfits":["hat"]},
            "wardrobe":{
              "r":{"name":"Rød","slot":"body","description":"en rød trøje"},
              "b":{"name":"Blå","slot":"body","description":"en blå trøje"},
              "h":{"name":"en hat","slot":"head"}
            },
            "outfits":{
              "red":{"name":"Rød","slots":{"body":"r","head":"h"}},
              "blue":{"name":"Blå","slots":{"body":"b"}},
              "hat":{"name":"Hat","slots":{"head":"h"}}
            }
          }},
          "scenarios":{
            "island":{"prompt":"På øen."},
            "boat":{"prompt":"Ombord.","outfits":{"a":["hat","red"]}},
            "beach":{"prompt":"På stranden.","outfits":{"a":["hat"]}}
          }
        }
        """;

    private static PromptResponse Resolve(string time, string? scene = null, int offset = 0, string json = Json)
    {
        var day = new DateOnly(2026, 12, 18).AddDays(offset);
        var result = Prompts.Resolve(new("demo", scene, time, LocalDate: day, RoutineOnly: scene is null), Catalog.Parse(json),
            DateTimeOffset.UnixEpoch, null);
        return Assert.IsType<Ok<PromptResponse>>(result).Value!;
    }

    [Theory]
    [InlineData("05:59", "Nat")]
    [InlineData("06:00", "Standard")]
    [InlineData("08:59", "Standard")]
    [InlineData("09:00", "Dag")]
    [InlineData("17:59", "Dag")]
    [InlineData("18:00", "Standard")]
    [InlineData("22:00", "Nat")]
    public void BoundariesAndGaps(string time, string name)
    {
        var result = Resolve(time);
        Assert.Equal(name, result.Period);
        Assert.Equal("Fast", result.SystemPrompt);
        if (name == "Standard")
            Assert.Equal("Pause.\nDu har en hat på.", result.Context);
        else
            Assert.DoesNotContain("Pause.", result.Context);
    }

    [Fact]
    public void ActivityAndOutfitAreStableDuringThePeriodButVaryAcrossDays()
    {
        var days = Enumerable.Range(0, 30).Select(i =>
        {
            var morning = Resolve("09:00", offset: i);
            Assert.Equal(morning, Resolve("17:59", offset: i));
            Assert.Equal(Resolve("22:01", offset: i), Resolve("05:59", offset: i + 1));
            Assert.NotEqual(morning.Context.Contains("Sy."), morning.Context.Contains("Mal."));
            return morning;
        }).ToArray();
        Assert.Contains(days, p => p.Context.Contains("Mal."));
        Assert.Contains(days, p => p.Context.Contains("Sy."));
        Assert.Equal(["blue", "red"], days.Select(p => Assert.IsType<string>(p.Outfit)).Distinct().Order().ToArray());
    }

    [Fact]
    public void ScenarioAndPeriodMustBothPermitAnOutfit()
    {
        var atSea = Resolve("11:30", "boat");
        Assert.Equal("red", atSea.Outfit);
        Assert.EndsWith("Du har en hat og en rød trøje på.", atSea.Context);
        Assert.DoesNotContain("blå", atSea.Context);
        var beach = Resolve("11:30", "beach");
        Assert.Null(beach.Outfit);
        Assert.DoesNotContain("Du har", beach.Context);
        Assert.Equal("På stranden.", beach.Context);
        Assert.Equal("Dag", beach.Period);
    }

    [Fact]
    public void ScenarioAloneCanChooseOrLeaveOutClothing()
    {
        var json = Json.Replace(""","outfits":["red","blue"]""", "");
        Assert.Equal("hat", Resolve("09:00", "beach", json: json).Outfit);
        Assert.Null(Resolve("09:00", json: json).Outfit);
    }

    [Theory]
    [InlineData("06:00", "22:00")]
    [InlineData("18:00", "09:00")]
    [InlineData("18:00", "24:00")]
    [InlineData("body", "unknown")]
    [InlineData("\"body\":\"r\"", "\"shoes\":\"r\"")]
    [InlineData("\"body\":\"b\"", "\"body\":\"missing\"")]
    [InlineData("\"hat\",\"red\"", "\"hat\",\"missing\"")]
    [InlineData("\"red\",\"blue\"", "\"red\",\"missing\"")]
    [InlineData("\"Pause.\"", "\"  \"")]
    public void InvalidRulesAreRejected(string original, string changed)
    {
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Json.Replace(original, changed)));
    }
}
