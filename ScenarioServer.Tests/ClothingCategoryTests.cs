using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public class ClothingCategoryTests
{
    internal const string Rules = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{"demo":{"character":"a","scenario":"home"}},
          "clothingCategories":{"outdoor":"Outdoor","indoor":"Indoor","party":"Fest"},
          "characters":{"a":{
            "systemPrompt":"Agnes",
            "periods":[{"from":"09:00","to":"18:00","name":"Dag","clothing":{"source":"outfits","category":"outdoor"}}],
            "default":{"clothing":{"source":"garments","category":"indoor"}},
            "wardrobe":{
              "cap":{"name":"Kasket","slot":"head","category":"outdoor"},
              "hat":{"name":"Hat","slot":"head"},
              "indoor":{"name":"Kyse","slot":"head","category":"indoor"},
              "coat":{"name":"Frakke","slot":"body","category":"outdoor"},
              "gown":{"name":"Kjole","slot":"body","category":"party"},
              "ring":{"name":"Ring","slot":"ring1"},
              "socks":{"name":"Sokker","slot":"shoes","category":"indoor"}
            },
            "outfits":{
              "work":{"name":"Vagt","category":"outdoor","slots":{"body":"coat"},
                      "randomSlots":{"head":"outdoor","shoes":"outdoor","ring1":"*"},"includeUnsetSlots":["head"]},
              "dance":{"name":"Bal","category":"party","slots":{"body":"gown"}},
              "casual":{"name":"Hjemme","slots":{},"randomSlots":{"head":"*"}}
            }
          }},
          "scenarios":{
            "home":{"prompt":"Hjemme."},
            "ball":{"prompt":"På slottet.","clothing":{"a":{"source":"outfits","category":"party"}}},
            "sea":{"prompt":"Ved havet.","clothing":{"a":{"source":"garments","category":"outdoor"}}},
            "fixed":{"prompt":"Morgen.","outfits":{"a":["casual"]}}
          }
        }
        """;

    private static PromptResponse Draw(Catalog catalog, string scene, int offset = 0, string time = "11:00")
    {
        var date = new DateOnly(2026, 12, 18).AddDays(offset);
        return Assert.IsType<Ok<PromptResponse>>(Prompts.Resolve(new("demo", scene, time, LocalDate: date),
            catalog, DateTimeOffset.UnixEpoch, null)).Value!;
    }

    [Fact]
    public void MatchingSeveralCategoriesGivesOneEntryPerGarmentOrOutfit()
    {
        var root = Catalog.Prepare(Rules);
        var actor = root["characters"]!["a"]!;
        actor["outfits"]!["work"]!["categories"] = new JsonArray("indoor", "outdoor");
        actor["outfits"]!["casual"]!["categories"] = new JsonArray("indoor");
        actor["outfits"]!["work"]!["slots"]!["head"]![0]!["categories"] = new JsonArray("outdoor", "indoor");
        actor["wardrobe"]!["cap"]!["categories"] = new JsonArray("outdoor", "indoor");
        actor["periods"]![0]!["clothing"]!["categories"] = new JsonArray("outdoor", "indoor");
        root["scenarios"]!["sea"]!["clothing"]!["a"]!["categories"] = new JsonArray("indoor", "outdoor");
        var catalog = Catalog.Parse(root);
        var character = catalog.Characters["a"];
        var draws = new Dictionary<string, string[]>();
        string? Pick(string[]? options, string key)
        {
            draws.Add(key, options ?? []);
            return key == "outfit" && options?.Contains("work") == true ? "work" : options?.FirstOrDefault();
        }
        ClothingState.Start(character, "a", character.Periods[0], catalog.Scenarios["home"], Pick);
        Assert.Equal(["casual", "work"], draws["outfit"]);
        Assert.Equal(["cap", "hat", "indoor"], draws["slot:work:head"]);
        draws.Clear();
        ClothingState.Start(character, "a", character.Periods[0], catalog.Scenarios["sea"], Pick);
        Assert.Equal(["cap", "indoor"], draws["slot::head"]);
        Assert.Equal(["coat"], draws["slot::body"]);
        Assert.Equal(["socks"], draws["slot::shoes"]);
        Assert.Empty(draws["slot::ring1"]);
    }

    [Fact]
    public async Task OnePairOfSweatpantsFitsThreeRoutinesAndPreservesTheChatSnapshot()
    {
        var root = Catalog.Prepare(Rules);
        root["clothingCategories"]!["fitness"] = "Fitness";
        var actor = root["characters"]!["a"]!;
        actor["wardrobe"]!["blue"] = JsonNode.Parse("""
            {"name":"Blå sweatpants","slot":"legs","categories":["fitness","indoor","outdoor"]}
            """);
        foreach (var category in new[] { "fitness", "indoor", "outdoor" })
        {
            actor["default"]!["clothing"]!["categories"] = new JsonArray(category);
            Assert.Equal("blue", Draw(Catalog.Parse(root), "home", time: "20:00").Slots.Legs.Single().Id);
        }
        using var server = new TestServer { InitialJson = root.ToJsonString(), Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        using var res = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", scenario = "sea", chatId = "sweats" });
        res.EnsureSuccessStatusCode();
        var result = (await res.Content.ReadFromJsonAsync<PromptResponse>())!;
        var pants = Assert.Single(result.Slots.Legs);
        Assert.Equal("fitness", pants.Category);
        Assert.Equal(["fitness", "indoor", "outdoor"], pants.Categories);
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        actor["wardrobe"]!["blue"]!["categories"] = new JsonArray("fitness");
        Assert.NotNull(store.Save(root.ToJsonString(), original.ETag));
        var saved = await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?chatId=sweats");
        Assert.Equal(pants, Assert.Single(saved!.Slots.Legs));
        Assert.Empty((await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?scenario=sea"))!.Slots.Legs);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[null]")]
    [InlineData("[\"*\",\"indoor\"]")]
    [InlineData("[\"outdoor\",\"outdoor\"]")]
    [InlineData("[\"outdoor\",\"missing\"]")]
    public void FiltersRejectInvalidSelections(string invalid)
    {
        var root = Catalog.Prepare(Rules);
        root["characters"]!["a"]!["default"]!["clothing"]!["categories"] = JsonNode.Parse(invalid);
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(root));
    }

    [Fact]
    public void AssignmentsProtectSecondaryCategoriesAndRejectAmbiguousInput()
    {
        var root = Catalog.Prepare(Rules);
        var cap = root["characters"]!["a"]!["wardrobe"]!["cap"]!;
        cap["categories"] = new JsonArray("outdoor", "fitness");
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(root));
        cap["categories"] = new JsonArray("*");
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(root));
        cap["categories"] = new JsonArray("indoor");
        cap["category"] = "outdoor";
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(root.ToJsonString()));
    }

    [Fact]
    public void TaggedOutfitsMixFixedRandomAndUnassignedItemsWithoutRerolling()
    {
        var catalog = Catalog.Parse(Rules);
        var heads = new HashSet<string>();
        for (var i = 0; i < 48; i++)
        {
            var draw = Draw(catalog, "home", i);
            Assert.Equal(draw, Draw(catalog, "home", i, "17:59"));
            Assert.Equal("work", draw.Outfit);
            Assert.Equal("Vagt", draw.OutfitName);
            Assert.Equal("coat", draw.Slots.Body.Single().Id);
            Assert.Equal("ring", draw.Slots.Ring1.Single().Id);
            Assert.Empty(draw.Slots.Shoes);
            heads.Add(draw.Slots.Head.Single().Id);
        }
        Assert.True(heads.SetEquals(["hat", "cap"]));
    }

    [Fact]
    public void ScenarioOverridesDynamicRoutineAndSupportsBothSourcesAndLockedOutfits()
    {
        var catalog = Catalog.Parse(Rules);
        var ball = Draw(catalog, "ball");
        Assert.Equal("dance", ball.Outfit);
        Assert.Equal("gown", ball.Slots.Body.Single().Id);
        Assert.Empty(ball.Slots.Head);
        var sea = Draw(catalog, "sea");
        Assert.Null(sea.Outfit);
        Assert.Null(sea.OutfitName);
        Assert.Equal("coat", sea.Slots.Body.Single().Id);
        Assert.Contains("Frakke", sea.Context);
        Assert.Empty(sea.Slots.Shoes);
        Assert.Empty(sea.Slots.Ring1);
        var atNight = Draw(catalog, "home", time: "20:00");
        Assert.Equal("socks", atNight.Slots.Shoes.Single().Id);
        Assert.Empty(atNight.Slots.Body);
        var fixedDraws = Enumerable.Range(0, 48).Select(i => Draw(catalog, "fixed", i)).ToList();
        Assert.All(fixedDraws, p => Assert.Equal("casual", p.Outfit));
        Assert.Equal(3, fixedDraws.Select(p => p.Slots.Head.Single().Id).Distinct().Count());
    }

    [Fact]
    public void SwimwearLeavesHeadEmptyUnlessUnsetGarmentsAreRequestedForThisRule()
    {
        var root = JsonNode.Parse(Rules)!;
        root["clothingCategories"]!["swim"] = "Badetøj";
        var actor = root["characters"]!["a"]!;
        actor["wardrobe"]!["hat"]!["name"] = "Arbejdshjelm";
        actor["wardrobe"]!["swimsuit"] = JsonNode.Parse("""{"name":"Badedragt","slot":"body","category":"swim"}""");
        var routine = actor["default"]!["clothing"]!;
        var scene = root["scenarios"]!["sea"]!["clothing"]!["a"]!;
        routine["category"] = "swim";
        scene["category"] = "swim";
        var catalog = Catalog.Parse(root.ToJsonString());
        var beach = Draw(catalog, "sea");
        Assert.Equal("swimsuit", beach.Slots.Body.Single().Id);
        Assert.Empty(beach.Slots.Head);
        Assert.DoesNotContain("Arbejdshjelm", beach.Context);
        Assert.Empty(Draw(catalog, "home", time: "20:00").Slots.Head);

        routine["includeUnset"] = true;
        catalog = Catalog.Parse(root.ToJsonString());
        Assert.Equal("hat", Draw(catalog, "home", time: "20:00").Slots.Head.Single().Id);
        Assert.Empty(Draw(catalog, "sea", time: "20:00").Slots.Head);
        scene["includeUnset"] = true;
        var optedIn = Draw(Catalog.Parse(root.ToJsonString()), "sea");
        Assert.Equal("hat", optedIn.Slots.Head.Single().Id);
        Assert.Equal("swimsuit", optedIn.Slots.Body.Single().Id);
        Assert.Empty(optedIn.Slots.Shoes);
    }

    [Fact]
    public void NamedOutfitOptsInOneSlotAtATimeAndAnyCategoryStillIncludesUnset()
    {
        var root = JsonNode.Parse(Rules)!;
        var outfit = root["characters"]!["a"]!["outfits"]!["work"]!;
        outfit["randomSlots"]!["head"] = "party";
        outfit["randomSlots"]!["ring1"] = "party";
        outfit.AsObject().Remove("includeUnsetSlots");
        var strict = Draw(Catalog.Parse(root.ToJsonString()), "home");
        Assert.Empty(strict.Slots.Head);
        Assert.Empty(strict.Slots.Ring1);
        outfit["includeUnsetSlots"] = new JsonArray("ring1");
        var mixed = Draw(Catalog.Parse(root.ToJsonString()), "home");
        Assert.Empty(mixed.Slots.Head);
        Assert.Equal("ring", mixed.Slots.Ring1.Single().Id);
        Assert.Equal("coat", mixed.Slots.Body.Single().Id);
        root["scenarios"]!["sea"]!["clothing"]!["a"]!["category"] = "*";
        Assert.Equal("ring", Draw(Catalog.Parse(root.ToJsonString()), "sea").Slots.Ring1.Single().Id);
    }

    [Fact]
    public void ASceneCanPickGarmentsOrOutfitsDespiteAnExplicitRoutine()
    {
        var draft = JsonNode.Parse(Rules)!;
        var day = draft["characters"]!["a"]!["periods"]![0]!.AsObject();
        day.Remove("clothing");
        day["outfits"] = new JsonArray("casual");
        var catalog = Catalog.Parse(draft.ToJsonString());
        Assert.Equal("casual", Draw(catalog, "home").Outfit);
        Assert.Equal("dance", Draw(catalog, "ball").Outfit);
        Assert.Equal("coat", Draw(catalog, "sea").Slots.Body.Single().Id);
    }

    [Fact]
    public void ExistingCatalogsCanUseBuiltInCategoriesAndAnyOutfit()
    {
        var draft = JsonNode.Parse(WardrobeTests.Json)!;
        var actor = draft["characters"]!["a"]!;
        actor["outfits"]!["red"]!["category"] = "fitness";
        actor["default"]!.AsObject().Remove("outfits");
        actor["default"]!["clothing"] = JsonNode.Parse("""{"source":"outfits","category":"fitness"}""");
        var catalog = Catalog.Parse(draft.ToJsonString());
        Assert.Equal("red", Draw(catalog, "island", time: "07:30").Outfit);
        actor["default"]!["clothing"]!["category"] = "*";
        catalog = Catalog.Parse(draft.ToJsonString());
        var ids = Enumerable.Range(0, 48).Select(i => Draw(catalog, "island", i, "07:30").Outfit).ToHashSet();
        Assert.True(ids.SetEquals(["red", "blue", "hat"]));
    }

    [Fact]
    public void EmptyCategoryNeverFallsBackToUnrelatedOutfitsAndNewMatchesJoinAutomatically()
    {
        var draft = JsonNode.Parse(Rules)!;
        var outfits = draft["characters"]!["a"]!["outfits"]!.AsObject();
        outfits.Remove("work");
        var empty = Draw(Catalog.Parse(draft.ToJsonString()), "home");
        Assert.Null(empty.Outfit);
        Assert.Equal(new ClothingSlots(), empty.Slots);
        outfits["new"] = JsonNode.Parse("""{"name":"Ny","category":"outdoor","slots":{"head":"cap"}}""");
        Assert.Equal("new", Draw(Catalog.Parse(draft.ToJsonString()), "home").Outfit);
    }

    [Fact]
    public async Task SavedChatsKeepActualClothingWhenGarmentsOrCategoryNamesChange()
    {
        using var server = new TestServer { InitialJson = Rules, Split = true };
        using var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        async Task<PromptResponse> Ask(string chatId)
        {
            using var res = await client.PostAsJsonAsync("/api/prompt", new { model = "demo", scenario = "sea", chatId });
            res.EnsureSuccessStatusCode();
            return (await res.Content.ReadFromJsonAsync<PromptResponse>())!;
        }
        var first = await Ask("first");
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        var draft = JsonNode.Parse(original.Json)!;
        draft["clothingCategories"]!["outdoor"] = "Udendørs";
        draft["scenarios"]!["sea"]!["clothing"]!["a"]!["includeUnset"] = true;
        draft["characters"]!["a"]!["wardrobe"]!["boots"] =
            JsonNode.Parse("""{"slot":"shoes","name":"Støvler","category":"outdoor"}""");
        Assert.NotNull(store.Save(draft.ToJsonString(), original.ETag));
        Assert.Empty(first.Slots.Shoes);
        Assert.Equal(first, await Ask("first"));
        var status = await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?chatId=first");
        Assert.Equal(first.Slots, status!.Slots);
        var next = await Ask("next");
        Assert.Equal("boots", next.Slots.Shoes.Single().Id);
        Assert.Empty(first.Slots.Ring1);
        Assert.Equal("ring", next.Slots.Ring1.Single().Id);
        Assert.Equal("boots", (await client.GetFromJsonAsync<CharacterStatus>("/api/character/a?scenario=sea"))!.Slots.Shoes.Single().Id);
    }

    [Theory]
    [InlineData("category", "outdoor", "Indoor")]
    [InlineData("item", "gown", "missing")]
    [InlineData("invalid", "body", "outdoor")]
    [InlineData("invalid", "tail", "*")]
    [InlineData("invalid", "head", "missing")]
    [InlineData("unset", "head", "body")]
    [InlineData("unset", "head", "ring1")]
    [InlineData("unset", "head", "head")]
    [InlineData("option", "ball", "includeUnset")]
    [InlineData("source", "source", "other")]
    [InlineData("scene", "category", "missing")]
    [InlineData("locked", "dance", "work")]
    public void InvalidRulesAreRejected(string kind, string key, string value)
    {
        var root = JsonNode.Parse(Rules)!;
        var actor = root["characters"]!["a"]!;
        switch (kind)
        {
            case "category": root["clothingCategories"]![key] = value; break;
            case "item": actor["wardrobe"]![key]!["category"] = value; break;
            case "invalid": actor["outfits"]!["work"]!["randomSlots"]![key] = value; break;
            case "unset": actor["outfits"]!["work"]!["includeUnsetSlots"] = new JsonArray(key, value); break;
            case "option": root["scenarios"]![key]!["clothing"]!["a"]![value] = true; break;
            case "source": actor["default"]!["clothing"]![key] = value; break;
            case "scene": root["scenarios"]!["ball"]!["clothing"]!["a"]![key] = value; break;
            case "locked": actor["periods"]![0]!["outfits"] = new JsonArray(key, value); break;
        }
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(root.ToJsonString()));
    }
}
