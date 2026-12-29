using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class ExtraLayerTests
{
    private const string Story = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"agnes","scenario":"forest"}},
          "characters":{
            "agnes":{
              "name":"Agnes","systemPrompt":"Du er Agnes.",
              "periods":[
                {"from":"12:00","to":"13:00","name":"Skovtur","prompt":"Du går i skoven.",
                 "clothing":{"source":"outfits","categories":["indoor"]},
                 "extraLayers":[{"garment":"coat"},{"outfit":"rain"}]}
              ],
              "default":{"outfits":["wool"],"extraLayers":[{"garment":"boots"}]},
              "wardrobe":{
                "tee":{"slot":"body","name":"en T-shirt","categories":["indoor"]},
                "wool":{"slot":"body","name":"en trøje"},
                "coat":{"slot":"body","name":"en overfrakke"},
                "cape":{"slot":"body","name":"et regnslag","categories":["outdoor"]},
                "hat":{"slot":"head","name":"en regnhat"},
                "boots":{"slot":"shoes","name":"et par støvler"}
              },
              "outfits":{
                "wool":{"name":"Morgenuld","categories":["indoor"],"slots":{"body":["tee","wool"]}},
                "rain":{"name":"Regntøj","slots":{"body":[{"categories":["outdoor"]}],"head":["hat"]}}
              }
            },
            "birk":{"name":"Birk","systemPrompt":"Du er Birk.","periods":[]}
          },
          "scenarios":{
            "forest":{"name":"Skoven","prompt":"På stien.","participants":{"agnes":{},"birk":{}},
              "extraLayers":{"agnes":[{"garment":"boots"},{"garment":"coat"}]}},
            "home":{"name":"Hjemme","prompt":"I stuen."}
          }
        }
        """;

    private static PromptResponse Draw(Catalog catalog, string time = "12:30", string scene = "forest") =>
        Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(new("demo", scene, time), catalog, DateTimeOffset.UnixEpoch, null)).Value!;

    [Fact]
    public void BaseThenPeriodThenSceneAppendToEachSlotAndLeaveTheBaseIntact()
    {
        var catalog = Catalog.Parse(Story);
        var result = Draw(catalog);
        Assert.Equal("wool", result.Outfit);
        Assert.Equal("Morgenuld", result.OutfitName);
        Assert.Equal(["tee", "wool", "coat", "cape", "coat"], result.Slots.Body.Select(x => x.Id));
        Assert.Equal("hat", Assert.Single(result.Slots.Head).Id);
        Assert.Equal("boots", Assert.Single(result.Slots.Shoes).Id);
        Assert.Contains("en T-shirt → en trøje → en overfrakke → et regnslag → en overfrakke", result.Context);
        Assert.Equal(result, Draw(catalog));
        var atHome = Draw(catalog, "13:00", "home");
        Assert.Equal(["tee", "wool"], atHome.Slots.Body.Select(x => x.Id));
        Assert.Empty(atHome.Slots.Head);
        Assert.Equal("boots", Assert.Single(atHome.Slots.Shoes).Id);
    }

    [Fact]
    public void ScenarioCanChangeTheBaseWithoutRemovingExtrasAndMissingBaseStillAllowsExtras()
    {
        var draft = Catalog.Prepare(Story);
        var scene = draft["scenarios"]!["forest"]!;
        scene["clothing"] = JsonNode.Parse("""{"agnes":{"source":"garments","categories":["indoor"]}}""");
        var result = Draw(Catalog.Parse(draft));
        Assert.Null(result.Outfit);
        Assert.Equal(["tee", "coat", "cape", "coat"], result.Slots.Body.Select(x => x.Id));
        scene["clothing"] = JsonNode.Parse("""{"agnes":{"source":"outfits","categories":["fitness"]}}""");
        Assert.Equal(["coat", "cape", "coat"], Draw(Catalog.Parse(draft)).Slots.Body.Select(x => x.Id));
        draft["characters"]!["agnes"]!["default"] = JsonNode.Parse("""{"extraLayers":[{"outfit":"rain"}]}""");
        var extrasOnly = Draw(Catalog.Parse(draft), "13:00", "home");
        Assert.Null(extrasOnly.Outfit);
        Assert.Equal("cape", Assert.Single(extrasOnly.Slots.Body).Id);
    }

    [Theory]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("[{\"garment\":\"coat\",\"outfit\":\"rain\"}]")]
    [InlineData("[{\"garment\":\"missing\"}]")]
    [InlineData("[{\"outfit\":\"missing\"}]")]
    public void InvalidLayersAreRejectedBeforeSaving(string json)
    {
        var draft = Catalog.Prepare(Story);
        draft["characters"]!["agnes"]!["periods"]![0]!["extraLayers"] = JsonNode.Parse(json);
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(draft));
        draft = Catalog.Prepare(Story);
        draft["scenarios"]!["forest"]!["extraLayers"]!["agnes"] = JsonNode.Parse(json);
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(draft));
    }

    [Fact]
    public void ExtrasMustBelongToTheParticipant()
    {
        var draft = Catalog.Prepare(Story);
        draft["scenarios"]!["forest"]!["extraLayers"]!["birk"] = JsonNode.Parse("""[{"garment":"coat"}]""");
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(draft));
    }

    [Fact]
    public async Task RemovingExtrasFromTheCatalogAffectsOnlyNewChats()
    {
        using var server = new TestServer { InitialJson = Story, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        async Task<PromptResponse> Ask(string chatId)
        {
            using var result = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", chatId, localTime = "12:30" });
            result.EnsureSuccessStatusCode();
            return (await result.Content.ReadFromJsonAsync<PromptResponse>())!;
        }
        var first = await Ask("original");
        var store = server.Services.GetRequiredService<CatalogStore>();
        var snapshot = store.Snapshot();
        var root = Catalog.Prepare(snapshot.Json);
        root["characters"]!["agnes"]!["periods"]![0]!.AsObject().Remove("extraLayers");
        root["scenarios"]!["forest"]!.AsObject().Remove("extraLayers");
        Assert.NotNull(store.Save(root.ToJsonString(), snapshot.ETag));
        Assert.Equal(first, await Ask("original"));
        var next = await Ask("new");
        Assert.Equal(["tee", "wool"], next.Slots.Body.Select(i => i.Id));
        Assert.Empty(next.Slots.Head);
        Assert.Empty(next.Slots.Shoes);
        var status = (await client.GetFromJsonAsync<CharacterStatus>("/api/character/agnes?chatId=original"))!;
        Assert.Equal(first.Slots, status.Slots);
    }
}
