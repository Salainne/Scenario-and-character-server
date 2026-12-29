using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ScenarioServer.Tests;

public sealed class PromptVariableTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"a","scenario":"inn"}},
          "characters":{"a":{
            "systemPrompt":"Hej {{USER_NAME}}! {{USER_GENDER}} {{USER_BIRTH_DATE}} ({{USER_AGE}})",
            "periods":[{"from":"07:00","to":"09:00","name":"Morgen",
              "prompt":"Kaffe til {{USER_NAME}}.","outfits":["work"]}],
            "default":{"prompt":"Fri."},
            "wardrobe":{"hat":{"slot":"head","name":"en hat fra {{USER_LOCATION}}"}},
            "outfits":{"work":{"name":"Arbejde","slots":{"head":"hat"}}}
          }},
          "scenarios":{"inn":{"prompt":"{{CURRENT_WEEKDAY}} {{CURRENT_DATETIME}} i {{USER_LOCATION}}.",
            "weather":{"rain":"Regn over {{USER_LOCATION}}."}}}
        }
        """;

    [Fact]
    public async Task ActiveChatKeepsTemplatesButRendersFreshValuesInEveryPartOfThePrompt()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        async Task<PromptResponse> Ask(string time, object variables)
        {
            using var response = await client.PostAsJsonAsync("/api/prompt", new
            {
                model = "demo",
                chatId = "test-1",
                localTime = time,
                weather = "rain",
                variables
            });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var first = await Ask("08:00", new Dictionary<string, string>
        {
            ["{{USER_NAME}}"] = "Louise",
            ["{{USER_GENDER}}"] = "kvinde",
            ["{{USER_LOCATION}}"] = "Nyborg",
            ["{{USER_BIRTH_DATE}}"] = "1990-12-19",
            ["{{CURRENT_WEEKDAY}}"] = "fredag",
            ["{{CURRENT_DATETIME}}"] = "2026-12-18 21:04:05"
        });
        Assert.Equal("Hej Louise! kvinde 1990-12-19 (35)", first.SystemPrompt);
        Assert.Contains("fredag 2026-12-18 21:04:05 i Nyborg.", first.Context);
        Assert.DoesNotContain("Kaffe", first.Context);
        Assert.Contains("en hat fra Nyborg", first.Context);
        Assert.Contains("Regn over Nyborg.", first.Context);

        var chat = Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        Assert.Contains("{{USER_LOCATION}}", chat.Scene.Prompt);
        Assert.Null(chat.Opening!.Activity);
        var edit = new { chat.Revision, chat.Title, chat.Scene.Prompt, notes = "Tak, {{USER_NAME}}." };
        using var save = await client.PostAsJsonAsync("/api/admin/active/" + chat.Id, edit);
        save.EnsureSuccessStatusCode();
        var next = await Ask("18:00", new Dictionary<string, string>
        {
            ["USER_NAME"] = "Lou",
            ["USER_BIRTH_DATE"] = "1990-12-19",
            ["USER_LOCATION"] = "Odense",
            ["CURRENT_DATE"] = "2026-12-19",
            ["CURRENT_TIME"] = "07:08:09"
        });
        Assert.Equal("Hej Lou! Unknown 1990-12-19 (36)", next.SystemPrompt);
        Assert.Contains("Saturday 2026-12-19 07:08:09 i Odense.", next.Context);
        Assert.DoesNotContain("Kaffe", next.Context);
        Assert.Contains("en hat fra Odense", next.Context);
        Assert.EndsWith("Tak, Lou.", next.Context);
        var missing = await Ask("18:00", new { });
        Assert.Equal("Hej Unknown! Unknown Unknown (Unknown)", missing.SystemPrompt);
        Assert.DoesNotContain("Lou", missing.Context);

        var debug = await client.GetStringAsync("/api/admin/debug");
        var files = Directory.EnumerateFiles(server.DirectoryPath, "*.json", SearchOption.AllDirectories)
            .Select(File.ReadAllText);
        var stored = debug + string.Concat(files);
        foreach (var value in new[] { "Louise", "1990-12-19", "Nyborg", "Odense", "2026-12-18 21:04:05" })
            Assert.DoesNotContain(value, stored);
    }

    [Fact]
    public async Task PreviewUsesLocalTimeAndTreatsReplacementTextLiterally()
    {
        using var server = new TestServer();
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        var request = new
        {
            model = "demo",
            chatId = "preview",
            localDate = "2026-12-18",
            localTime = "07:15",
            variables = new Dictionary<string, object>
            {
                ["USER_NAME"] = "$1 {{USER_AGE}}",
                ["USER_AGE"] = 42,
                ["OTHER"] = "ignored"
            }
        };
        var catalog = JsonSerializer.Deserialize<JsonElement>(Story.Replace("{{USER_GENDER}}", "{{OTHER}}"));
        using var response = await client.PostAsJsonAsync("/api/admin/preview", new { catalog, request });
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
        Assert.Equal("Hej $1 {{USER_AGE}}! {{OTHER}} Unknown (42)", result.SystemPrompt);
        Assert.Contains("Friday 2026-12-18 07:15:00 i Unknown.", result.Context);
        Assert.Empty((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }

    [Fact]
    public void MissingClientTimeUsesTheCatalogZoneEvenAcrossMidnight()
    {
        var catalog = Catalog.Parse(TestServer.Json.Replace("Fast A",
            "{{CURRENT_DATE}} {{CURRENT_TIME}} {{CURRENT_TIMEZONE}} {{CURRENT_WEEKDAY}}"));
        var result = Prompts.Resolve(new("demo"), catalog, DateTimeOffset.Parse("2026-12-17T23:01:02Z"), null);
        Assert.Equal("2026-12-18 00:01:02 Europe/Copenhagen Friday",
            Assert.IsType<Ok<PromptResponse>>(result).Value!.SystemPrompt);
    }
}
