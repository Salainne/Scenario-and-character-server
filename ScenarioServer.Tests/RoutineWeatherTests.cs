using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class RoutineWeatherTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "fallbackWeather":"rain",
          "models":{"agnes":{"character":"a"},"fixed":{"character":"a","weather":"fog"}},
          "characters":{"a":{"systemPrompt":"Du er Agnes.",
            "periods":[
              {"name":"Vagt","from":"08:00","to":"16:00","prompt":"Tænd fyret.",
               "weather":{"rain":"Regn ved fyret.","fog":"Tåge over sundet.","clear":"Klar himmel."}},
              {"name":"Nat","from":"22:00","to":"03:00","weather":{"rain":"Regn mod ruden."}}
            ],
            "default":{"weather":{"rain":"Regn i gården.","snow":"Sne i haven."}}}},
          "scenarios":{"inn":{"prompt":"På kroen.","weather":{"rain":"Regn på kroens tag."}}}
        }
        """;

    private static PromptResponse Draw(string time, string? weather = null, string? scenario = null,
        string model = "agnes", string? live = null, Catalog? catalog = null, string? chat = null) =>
        Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(
            new(model, scenario, time, weather, ChatId: chat), catalog ?? Catalog.Parse(Story),
            DateTimeOffset.UnixEpoch, live, preview: true)).Value!;

    [Fact]
    public void RoutineUsesTheSameWeatherPriorityAsTemplatesAndOmitsUnmatchedText()
    {
        Assert.Equal("Vagt. Tænd fyret.\nRegn ved fyret.", Draw("10:00").Context);
        Assert.Equal("Vagt. Tænd fyret.\nKlar himmel.", Draw("10:00", live: "clear").Context);
        Assert.Equal("Vagt. Tænd fyret.\nTåge over sundet.", Draw("10:00", model: "fixed", live: "clear").Context);
        Assert.Equal("Vagt. Tænd fyret.", Draw("10:00", "snow", model: "fixed", live: "clear").Context);
        Assert.Equal("På kroen.\nRegn på kroens tag.", Draw("10:00", scenario: "inn").Context);
        Assert.Equal("På kroen.", Draw("10:00", "fog", "inn").Context);
        Assert.Equal("Vagt. Tænd fyret.", Draw("10:00", catalog: Catalog.Parse(Story) with { FallbackWeather = null }).Context);
    }

    [Fact]
    public void RulesCanStandAloneInAnOvernightPeriodOrDefault()
    {
        Assert.EndsWith("Regn mod ruden.", Draw("01:00").Context);
        Assert.EndsWith("Regn i gården.", Draw("03:00").Context);
        Assert.EndsWith("Sne i haven.", Draw("16:00", "snow").Context);
    }

    [Fact]
    public void OnlyTheWinningPeriodContributesWeatherAtOverlap()
    {
        var catalog = Catalog.Parse(Story.Replace("\"periods\":[", """
            "periods":[{"name":"Vagt","from":"08:00","to":"16:00","prompt":"Bliv inde.",
                         "weather":{"rain":"Regn på taget."}},
            """));
        var winners = new HashSet<int?>();
        for (var i = 0; i < 24; i++)
        {
            var result = Draw("11:00", catalog: catalog, chat: "chat-" + i);
            winners.Add(result.PreviewPeriodIndex);
            var inside = result.Context.Contains("Bliv inde.");
            Assert.Equal(inside, result.Context.Contains("Regn på taget."));
            Assert.Equal(!inside, result.Context.Contains("Regn ved fyret."));
        }
        Assert.Equal(2, winners.Count);
    }

    [Theory]
    [InlineData("\"rain\":\"Regn ved fyret.\"", "\"hail\":\"Hagl.\"")]
    [InlineData("\"rain\":\"Regn i gården.\"", "\"rain\":\"   \"")]
    [InlineData("\"rain\":\"Regn på kroens tag.\"", "\"rain\":null")]
    public void InvalidRulesAreRejected(string before, string after) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Story.Replace(before, after)));

    [Fact]
    public async Task StoredChatKeepsTheWeatherTemplateAndDoesNotResendIt()
    {
        using var server = new TestServer
        {
            Split = true,
            InitialJson = Story.Replace("Regn ved fyret.", "Giv {{USER_NAME}} en paraply.")
        };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        async Task<PromptResponse> Ask(string time, string weather, string mode)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt", new
            {
                model = "agnes", chatId = "wet", localTime = time, weather, sceneMode = mode,
                variables = new Dictionary<string, string> { ["USER_NAME"] = "Liv" }
            });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var first = await Ask("09:00", "rain", "changes");
        Assert.Contains("Giv Liv en paraply.", first.Context);
        var active = Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        Assert.Equal("Giv {{USER_NAME}} en paraply.", active.Scene.Weather!["rain"]);
        var next = await Ask("20:00", "snow", "changes");
        Assert.Equal(first.SceneRevision, next.SceneRevision);
        Assert.Empty(next.Context);
        Assert.Equal(first.Context, (await Ask("20:00", "snow", "always")).Context);
    }
}
