using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class RoutineLotteryTests
{
    private const string Story = """
        {
          "timeZone":"UTC","automation":{"enabled":true,"chance":10},
          "models":{"agnes":{"character":"a"}},"scenarios":{},
          "characters":{"a":{"systemPrompt":"Du er Agnes.","autoStart":true,
            "periods":[
              {"name":"Fisketur","from":"06:00","to":"10:00","chance":2,"autoStart":true,
               "prompt":"Du fisker.","autoUpdate":true},
              {"name":"Vagt","from":"06:00","to":"10:00","chance":10,"autoStart":true,
               "prompts":[{"text":"Reb.","weight":10},{"text":"Lanterne.","weight":30},
                          {"text":"Dæk.","weight":60},{"text":"Slukket.","weight":100,"enabled":false}]}
            ],
            "default":{"prompt":"Du holder fri.","autoStart":true,"chance":20}
          }}
        }
        """;
    private static readonly DateTime Morning = new(2026, 12, 21, 8, 30, 0, DateTimeKind.Utc);

    private static PromptResponse Preview(Catalog catalog, string? chatId = null) =>
        Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(
            new("agnes", ChatId: chatId, RoutineOnly: true), catalog, Morning, null, preview: true)).Value!;

    [Fact]
    public void AutomaticStartsCanMissAndCarryTheWinningPeriodThroughLaunch()
    {
        var catalog = Catalog.Parse(Story);
        var starts = Enumerable.Range(0, 100)
            .Select(ticket => AutomationService.ChooseStart(catalog, [], Morning, n => n == 1 ? 0 : ticket)).ToArray();
        Assert.Equal(2, starts.Count(start => start?.SelectedPeriod?.Name == "Fisketur"));
        Assert.Equal(10, starts.Count(start => start?.SelectedPeriod?.Name == "Vagt"));
        Assert.Equal(88, starts.Count(start => start is null));
        foreach (var selection in starts.OfType<ScenarioLauncher.Selection>())
        {
            Assert.True(AutomationService.CanStart(catalog, selection, Morning, []));
            Assert.False(AutomationService.CanStart(catalog, selection, Morning.AddHours(2), []));
            var opening = Prompts.BuildOpening(catalog, "agnes", null, DateOnly.FromDateTime(Morning),
                TimeOnly.FromDateTime(Morning), null, "example", Morning, true, out var period,
                autoStart: true, selectedPeriod: selection.SelectedPeriod);
            Assert.Same(selection.SelectedPeriod, period);
            Assert.Equal(period!.Name, opening.Opening!.Period);
            Assert.Equal(period.AutoUpdate, opening.AutoUpdate);
        }

        // Only a gap in the schedule lets the default start its own automatic chat.
        var gap = Morning.AddHours(2);
        Assert.NotNull(AutomationService.ChooseStart(catalog, [], gap, n => n == 1 ? 0 : 19));
        Assert.Null(AutomationService.ChooseStart(catalog, [], gap, n => n == 1 ? 0 : 20));
    }

    [Fact]
    public void ManualMissUsesTheDefaultEvenWhenItsOwnAutoStartChanceIsLow()
    {
        var catalog = Catalog.Parse(Story);
        var result = Preview(catalog);
        Assert.Equal([new PeriodChance(0, 2), new(1, 10), new(null, 88, true)], result.PreviewPeriodChances!);
        var draws = Enumerable.Range(0, 800).Select(n => Preview(catalog, $"chat-{n}").Period).ToArray();
        Assert.Contains("Fisketur", draws);
        Assert.Contains("Vagt", draws);
        Assert.Contains("Standard", draws);
        var actor = catalog.Characters["a"];
        catalog.Characters["a"] = actor with { Periods = [actor.Periods[0] with { Chance = 0 }] };
        Assert.Equal("Du holder fri.", Preview(catalog).Context);
        Assert.Null(AutomationService.ChooseStart(catalog, [], Morning, _ => 0));
        catalog.Characters["a"] = catalog.Characters["a"] with { Default = null };
        Assert.Null(Preview(catalog).Period);
        Assert.Contains("Lad samtalen", Preview(catalog).Context);
    }

    [Fact]
    public void PeriodsNormaliseAboveOneHundredAndActivityTicketsNeverMiss()
    {
        var periods = Catalog.Parse(Story).Characters["a"].Periods;
        var pool = periods.Select(p => p with { Chance = 100 }).ToArray();
        var draws = Enumerable.Range(0, 200).Select(i => RoutineLottery.DrawPeriod(pool, total =>
        {
            Assert.Equal(200, total);
            return i;
        })).ToArray();
        Assert.Equal(100, draws.Count(p => p == pool[0]));
        Assert.Equal(100, draws.Count(p => p == pool[1]));
        var duty = pool[1] with { Prompts = pool[1].Prompts!.Where(a => a.Text != "Dæk.").ToArray() };
        var activities = Enumerable.Range(0, 40).Select(i => RoutineLottery.DrawActivity(duty, total =>
        {
            Assert.Equal(40, total);
            return i;
        })).ToArray();
        Assert.Equal(10, activities.Count(text => text == "Reb."));
        Assert.Equal(30, activities.Count(text => text == "Lanterne."));
    }

    [Fact]
    public void SinglePeriodCanMissAndSinglePeriodActivitiesVaryPerChat()
    {
        var catalog = Catalog.Parse(Story);
        var actor = catalog.Characters["a"];
        catalog.Characters["a"] = actor with { Periods = [actor.Periods[0]] };
        Assert.Equal([new PeriodChance(0, 2), new(null, 98, true)], Preview(catalog).PreviewPeriodChances!);
        Assert.Null(AutomationService.ChooseStart(catalog, [], Morning, n => n == 1 ? 0 : 2));
        catalog.Characters["a"] = actor with { Periods = [actor.Periods[1] with { Chance = 100 }] };
        var variants = Enumerable.Range(0, 100).Select(n => Preview(catalog, $"new-{n}").Context).Distinct().ToArray();
        Assert.Equal(3, variants.Length);
        Assert.All(variants, value => Assert.DoesNotContain("Slukket.", value));
        Assert.Equal(Preview(catalog).Context, Preview(catalog).Context);
    }

    [Theory]
    [InlineData("\"chance\":2,", "\"chance\":-1,")]
    [InlineData("\"chance\":20", "\"chance\":101")]
    [InlineData("\"weight\":10}", "\"weight\":0}")]
    [InlineData("\"weight\":100", "\"weight\":101")]
    public void InvalidChancesAndWeightsAreRejected(string before, string after) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace(before, after)));
}
