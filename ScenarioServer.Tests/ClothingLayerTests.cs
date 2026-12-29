using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class ClothingLayerTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"agnes","scenario":"island"}},
          "characters":{"agnes":{
            "name":"Agnes","systemPrompt":"Du er Agnes.","periods":[],
            "default":{"outfits":["winter"]},
            "wardrobe":{
              "tee":{"name":"en T-shirt","slot":"body"},
              "knit":{"name":"en striktrøje","slot":"body","categories":["indoor"]},
              "coat":{"name":"en vinterjakke","slot":"body","categories":["outdoor"]},
              "hat":{"name":"en hue","slot":"head"}
            },
            "outfits":{"winter":{"name":"Vinter","slots":{
              "body":["tee",{"categories":["indoor"]},"coat"],"head":["hat"]
            }}}
          }},
          "scenarios":{"island":{"name":"Øen","prompt":"På øen."}}
        }
        """;

    private static JsonObject WithBody(string body)
    {
        var data = Catalog.Prepare(Story);
        data["characters"]!["agnes"]!["outfits"]!["winter"]!["slots"]!["body"] = JsonNode.Parse(body);
        return data;
    }

    private static PromptResponse Draw(Catalog catalog) => Assert.IsType<Ok<PromptResponse>>(
        Prompts.Resolve(new("demo"), catalog, DateTimeOffset.UnixEpoch, null)).Value!;

    [Fact]
    public void EveryLayerUsesItsOwnRuleAndAnEmptyMatchSkipsOnlyThatLayer()
    {
        var catalog = Catalog.Parse(WithBody("""
            ["tee",{"categories":["fitness"]},{"categories":["indoor"]},
             {"categories":["fitness"],"includeUnset":true},{"categories":["outdoor"]}]
            """));
        var result = Draw(catalog);
        Assert.Equal(["tee", "knit", "tee", "coat"], result.Slots.Body.Select(item => item.Id));
        Assert.Contains("Overkrop (inderst til yderst) · en T-shirt → en striktrøje → en T-shirt → en vinterjakke", result.Context);
        Assert.Equal(result, Draw(catalog));
        var rules = catalog.Characters["agnes"].Outfits!["winter"].Slots["body"];
        Assert.Equal("tee", rules[0].Item);
        Assert.True(rules[3].Random!.IncludeUnset);
        Assert.Empty(result.Slots.Shoes);
    }

    [Fact]
    public void RepeatedLayersAreNotDeduplicatedOrCapped()
    {
        var catalog = Catalog.Parse(WithBody(JsonSerializer.Serialize(Enumerable.Repeat("tee", 100))));
        var result = Draw(catalog);
        Assert.Equal(100, result.Slots.Body.Length);
        Assert.All(result.Slots.Body, layer => Assert.Equal("tee", layer.Id));
    }

    [Theory]
    [InlineData("[\"tee\",\"missing\"]")]
    [InlineData("[\"hat\"]")]
    [InlineData("[null]")]
    [InlineData("[{\"categories\":[\"missing\"]}]")]
    [InlineData("[{\"categories\":[\"*\"],\"includeUnset\":true}]")]
    public void InvalidLayersFailValidation(string body) =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(WithBody(body)));

    [Fact]
    public async Task RemovingOuterLayerKeepsSnapshotsAndEditsSurviveReload()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        async Task<PromptResponse> Ask(string chatId)
        {
            using var result = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", chatId });
            result.EnsureSuccessStatusCode();
            return (await result.Content.ReadFromJsonAsync<PromptResponse>())!;
        }

        var first = await Ask("one");
        var other = await Ask("two");
        Assert.Equal(["tee", "knit", "coat"], first.Slots.Body.Select(i => i.Id));
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        var catalog = WithBody("""["coat"]""");
        var wardrobe = catalog["characters"]!["agnes"]!["wardrobe"]!.AsObject();
        wardrobe.Remove("tee");
        wardrobe["knit"]!["name"] = "En helt ny trøje";
        Assert.NotNull(store.Save(catalog.ToJsonString(), original.ETag));

        var chats = new ActiveScenarios(store);
        async Task<HttpStatusCode> Edit(params string[] body)
        {
            var chat = chats.Find("one")!;
            var change = new { chat.Revision, chat.Title, chat.Scene.Prompt, chat.Notes, slots = new { body } };
            using var res = await client.PostAsJsonAsync("/api/admin/active/" + chat.Id, change);
            return res.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await Edit("tee", "hat"));
        Assert.Equal(HttpStatusCode.BadRequest, await Edit("tee", "tee"));
        Assert.Equal(first, await Ask("one"));
        Assert.Equal(HttpStatusCode.NoContent, await Edit("tee", "knit"));
        var inside = await Ask("one");
        Assert.Equal(first.Slots.Body[..2], inside.Slots.Body);
        Assert.Equal(first.Slots.Head, inside.Slots.Head);
        Assert.DoesNotContain("vinterjakke", inside.Context);
        Assert.Contains("en T-shirt → en striktrøje", inside.Context);
        Assert.Equal(other, await Ask("two"));
        var status = await client.GetFromJsonAsync<CharacterStatus>("/api/character/agnes?chatId=one");
        Assert.Equal(inside.Slots, status!.Slots);
        Assert.Equal(HttpStatusCode.NoContent, await Edit("knit", "tee", "coat", "coat"));
        var reloaded = new ActiveScenarios(store).Find("one")!.ActiveClothing!;
        Assert.Equal(["knit", "tee", "coat", "coat"], reloaded.Slots.Body.Select(i => i.Id));
        Assert.Equal(HttpStatusCode.NoContent, await Edit());
        Assert.Empty((await Ask("one")).Slots.Body);
    }
}
