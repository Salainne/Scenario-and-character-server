using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class ComfyUiTests
{
    private const string Api = "/api/admin/comfyui";
    private const string Gallery = "/api/admin/gallery/";
    private const string Host = "https://example.invalid/art/";
    private const string Story = """
        {
          "timeZone":"UTC","characters":{"a":{"systemPrompt":"Agnes","periods":[]}},
          "models":{"agnes":{"character":"a"}},
          "scenarios":{"inn":{"prompt":"Kroen"},"owl":{"prompt":"Uglen"}}
        }
        """;
    private const string Graph = """
        {
          "7":{"class_type":"CLIPTextEncode","inputs":{"text":"leave negative unchanged"}},
          "6":{"class_type":"CLIPTextEncode","inputs":{"text":"oil painting, {{PROMPT}}"},"_meta":{"title":"Positive"}},
          "3":{"class_type":"KSampler","inputs":{"positive":["6",0],"negative":["7",0],"seed":18446744073709551614}},
          "4":{"class_type":"RandomNoise","inputs":{"noise_seed":18446744073709551614}},
          "8":{"class_type":"PreviewImage","inputs":{"images":["3",0]}},
          "9":{"class_type":"SaveImage","inputs":{"filename_prefix":"private-output","images":["3",0]}}
        }
        """;
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request);
    }

    private static HttpClient Client(TestServer server, Func<HttpRequestMessage, Task<HttpResponseMessage>>? send = null)
    {
        var client = server.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            foreach (var name in new[] { "OpenWebUI", "ComfyUI" })
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(
                    () => new Handler(send ?? (_ => throw new Exception("Unexpected external request"))));
        })).CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        return client;
    }

    private static HttpResponseMessage Ok(object response) => new() { Content = JsonContent.Create(response) };
    private static ComfyUi.Settings Settings => new(Host, Graph, "6", "text", "9", "writer");

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"nodes\":[{}],\"links\":[]}")]
    [InlineData("[1,2]")]
    [InlineData("{\"1\":{\"class_type\":\"Text\"}}")]
    [InlineData("invalid")]
    public void RejectsNonApiWorkflows(string workflow) =>
        Assert.Throws<InvalidDataException>(() => new ComfyWorkflow(workflow));

    [Fact]
    public void OnlySelectedFieldsChangeAndOriginalWorkflowRemainsAvailable()
    {
        var workflow = new ComfyWorkflow(Graph);
        Assert.Equal("6", workflow.Fields.PromptNode);
        Assert.Equal("9", workflow.Fields.OutputNode);
        var graph = workflow.Render(Settings, "blue \"coat\"\nnight");
        Assert.Equal("oil painting, blue \"coat\"\nnight", graph["6"]!["inputs"]!["text"]!.ToString());
        Assert.Equal("leave negative unchanged", graph["7"]!["inputs"]!["text"]!.ToString());
        Assert.Equal(graph["3"]!["inputs"]!["seed"]!.ToString(), graph["4"]!["inputs"]!["noise_seed"]!.ToString());
        Assert.NotEqual("18446744073709551614", graph["3"]!["inputs"]!["seed"]!.ToString());
        var next = workflow.Render(Settings with { SeedNode = "4" }, "sunshine");
        Assert.Equal("oil painting, sunshine", next["6"]!["inputs"]!["text"]!.ToString());
        Assert.Equal("18446744073709551614", next["3"]!["inputs"]!["seed"]!.ToString());
        var fixedSeed = workflow.Render(Settings with { RandomSeed = false }, "test");
        Assert.Equal("18446744073709551614", fixedSeed["4"]!["inputs"]!["noise_seed"]!.ToString());
    }

    [Fact]
    public async Task SettingsAreProtectedValidatedAndIndependentOfCatalog()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        var original = await client.GetStringAsync("/api/admin/catalog");
        (await client.PutAsJsonAsync(Api, Settings)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("private-output", File.ReadAllText(server.CatalogPath + ".state/comfyui.dat"));
        Assert.DoesNotContain("private-output", await client.GetStringAsync(Api));
        Assert.Equal(original, await client.GetStringAsync("/api/admin/catalog"));
        foreach (var invalid in new[]
        {
            Settings with { Url = "file:///etc" },
            Settings with { Url = "https://other.invalid", Workflow = null },
            Settings with { PromptNode = "3", PromptInput = "positive" },
            Settings with { OutputNode = "404" },
            Settings with { SeedNode = "6" }
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Api, invalid)).StatusCode);

        (await client.PutAsJsonAsync(Api, Settings with { Workflow = null, Model = "other" })).EnsureSuccessStatusCode();
        Assert.Contains("other", await client.GetStringAsync(Api));
        (await client.DeleteAsync(Api)).EnsureSuccessStatusCode();
        Assert.False((await client.GetFromJsonAsync<JsonObject>(Api))!["configured"]!.GetValue<bool>());
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Gallery + "owl")).StatusCode);
    }

    [Fact]
    public async Task EnglishDraftAndImageGenerationUseSeparateServersAndPollOnlyTheQueuedJob()
    {
        using var server = new TestServer { InitialJson = Story };
        int reads = 0, posts = 0;
        using var client = Client(server, async request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/webui/api/chat/completions")
            {
                Assert.Equal("secret", request.Headers.Authorization?.Parameter);
                var draft = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                Assert.False(draft.ContainsKey("chat_id"));
                Assert.Equal("1", draft["variables"]!["{{SCENEBOOK_WRITING}}"]!.ToString());
                Assert.Contains("English positive Stable Diffusion", draft["messages"]![0]!["content"]!.ToString());
                Assert.Contains("Fyrmester", draft["messages"]![1]!["content"]!.ToString());
                return Ok(new { choices = new[] { new { message = new { content = "A lighthouse keeper" } } } });
            }
            Assert.Null(request.Headers.Authorization);
            switch (uri.AbsolutePath)
            {
                case "/art/prompt":
                    posts++;
                    var graph = (await request.Content!.ReadFromJsonAsync<JsonObject>())!["prompt"]!;
                    Assert.Equal("oil painting, A lighthouse keeper", graph["6"]!["inputs"]!["text"]!.ToString());
                    Assert.DoesNotContain("Fyrmester", graph.ToJsonString());
                    return Ok(new { prompt_id = "job-1" });
                case "/art/history/job-1":
                    if (reads++ == 0) return Ok(new { another = new { } });
                    return Ok(JsonNode.Parse("""
                        {"job-1":{"status":{"completed":true},"outputs":{
                          "8":{"images":[{"filename":"preview.png","type":"temp"}]},
                          "9":{"images":[{"filename":"a & b.png","subfolder":"test 1","type":"output"}]}
                        }}}
                        """)!);
                case "/art/view":
                    Assert.Equal("?filename=a%20%26%20b.png&subfolder=test%201&type=output", uri.Query);
                    return new HttpResponseMessage { Content = new ByteArrayContent(Png) };
                default: throw new Exception("Unexpected URL");
            }
        });
        (await client.PutAsJsonAsync("/api/admin/open-webui", new { url = "https://example.invalid/webui", apiKey = "secret" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(Api, Settings)).EnsureSuccessStatusCode();
        var draft = await client.PostAsJsonAsync("/api/admin/open-webui/write",
            new { kind = "artwork", model = "writer", description = "Fyrmester" });
        var prompt = (await draft.Content.ReadFromJsonAsync<JsonObject>())!["description"]!.ToString();
        var start = await client.PostAsJsonAsync(Api + "/jobs", new { prompt });
        var status = Api + "/jobs/" + (await start.Content.ReadFromJsonAsync<JsonObject>())!["id"];
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(status)).StatusCode);
        Assert.Equal(Png, await client.GetByteArrayAsync(status));
        Assert.Equal(1, posts);
        Assert.Equal(2, reads);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))!);
        Assert.DoesNotContain(prompt, await client.GetStringAsync("/api/admin/debug"));
    }

    private const string Products = Sheets + "/products";
    private const string RenderProduct = Products + "/render";

    private static async Task ConnectImages(HttpClient client)
    {
        (await client.PutAsJsonAsync("/api/admin/open-webui", new { url = "https://example.invalid/webui", apiKey = "secret" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(Api, Settings)).EnsureSuccessStatusCode();
    }

    private static HttpResponseMessage ProductImage(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/art/prompt" => Ok(new { prompt_id = "photo" }),
        "/art/history/photo" => Ok(new { photo = JsonNode.Parse("""{"outputs":{"9":{"images":[{"filename":"product.png"}]}}}""") }),
        "/art/view" => new HttpResponseMessage { Content = new ByteArrayContent(Png) },
        _ => throw new Exception("Unexpected external request")
    };

    private static async Task<JsonObject> DrawProduct(HttpClient client, object request)
    {
        var result = await client.PostAsJsonAsync(RenderProduct, request);
        result.EnsureSuccessStatusCode();
        return (await result.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task ProductArtUsesToolsButNoPersonalContextAndSharesImagesWithTheSheet()
    {
        using var server = new TestServer { InitialJson = Wardrobe };
        var prompts = new List<JsonObject>();
        using var client = Client(server, async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/webui/api/models")
                return Ok(new { data = new[] { new { id = "writer", info = new { meta = new { toolIds = new[] { "paint" } } } } } });
            if (request.RequestUri.AbsolutePath != "/webui/api/chat/completions") return ProductImage(request);
            prompts.Add((await request.Content!.ReadFromJsonAsync<JsonObject>())!);
            return Ok(new { choices = new[] { new { message = new { content = "Studio product photo" } } } });
        });
        await ConnectImages(client);
        var before = await Sheet(client);
        Assert.Null(before["products"]!["outfit"]);
        Assert.Null(before["products"]!["garments"]!["body"]![1]);
        var garment = await DrawProduct(client, new { character = "a", kind = "wardrobe", id = "coat", model = "writer" });
        var coat = garment["items"]!.AsArray().Single(row => row!["id"]!.ToString() == "coat")!;
        Assert.Equal(HttpStatusCode.OK, await Finish(client, Sheets + "/jobs/" + coat["job"]));
        var outfit = await DrawProduct(client, new { character = "a", kind = "outfits", all = true, model = "writer" });
        Assert.Equal(HttpStatusCode.OK, await Finish(client, Sheets + "/jobs/" + outfit["items"]![0]!["job"]));
        Assert.Equal(2, prompts.Count);
        foreach (var prompt in prompts)
        {
            Assert.Equal("paint", prompt["tool_ids"]![0]!.ToString());
            Assert.Equal("legacy", prompt["params"]!["function_calling"]!.ToString());
            Assert.False(prompt.ContainsKey("chat_id"));
            var instructions = prompt["messages"]![0]!["content"]!.ToString();
            Assert.Contains("studio product photograph", instructions);
            Assert.Contains("Translate all garment, accessory and outfit names and descriptions into natural English", instructions);
            var source = prompt["messages"]![1]!["content"]!.ToString();
            Assert.Contains("gul frakke", source);
            Assert.DoesNotContain("Agnes", source);
            Assert.DoesNotContain("Fyrmester", source);
        }
        Assert.DoesNotContain("Skjorte", prompts[0].ToString());
        Assert.Contains("Skjorte", prompts[1].ToString());
        var after = await Sheet(client);
        Assert.Equal(before["look"]!.ToString(), after["look"]!.ToString());
        Assert.Null(after["products"]!["garments"]!["body"]![0]);
        var image = after["products"]!["garments"]!["body"]![1]!.ToString();
        Assert.Equal(Png, await client.GetByteArrayAsync(Sheets + "/images/" + image));
        Assert.Equal(Png, await client.GetByteArrayAsync(Sheets + "/images/" + after["products"]!["outfit"]));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))!);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Products + "?character=a&kind=wardrobe")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(RenderProduct, new { })).StatusCode);
    }

    [Fact]
    public async Task LargeProductBatchResumesFailuresSkipsExistingAndProtectsPreviousImages()
    {
        var initial = JsonNode.Parse(Wardrobe)!;
        var wardrobe = initial["characters"]!["a"]!["wardrobe"]!.AsObject();
        for (int i = 0; i < 16; i++) wardrobe.Add("hat" + i, JsonNode.Parse("""{"slot":"head","name":"Hat"}"""));
        using var server = new TestServer { InitialJson = initial.ToJsonString() };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int drafts = 0;
        using var client = Client(server, async request =>
        {
            if (request.RequestUri!.AbsolutePath != "/webui/api/chat/completions") return ProductImage(request);
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var number = Interlocked.Increment(ref drafts);
            if (number is 1 or 22) return new HttpResponseMessage(HttpStatusCode.BadRequest);
            return Ok(new { choices = new[] { new { message = new { content = "Test" } } } });
        });
        await ConnectImages(client);
        var all = new { character = "a", kind = "wardrobe", all = true, model = "plain" };
        var jobs = (await DrawProduct(client, all))["items"]!.AsArray();
        Assert.Equal(20, jobs.Count);
        var again = (await DrawProduct(client, all))["items"]!.AsArray();
        Assert.Equal(jobs.Select(row => row!["job"]!.ToString()), again.Select(row => row!["job"]!.ToString()));
        gate.SetResult();
        Assert.Equal(HttpStatusCode.BadGateway, await Finish(client, Sheets + "/jobs/" + jobs[0]!["job"]));
        Assert.Equal(HttpStatusCode.OK, await Finish(client, Sheets + "/jobs/" + jobs.Last()!["job"]));
        Assert.Equal(20, drafts);
        var retry = (await DrawProduct(client, all))["items"]!.AsArray();
        Assert.Equal(HttpStatusCode.OK, await Finish(client, Sheets + "/jobs/" + retry[0]!["job"]));
        Assert.Equal(21, drafts);
        var id = jobs[0]!["id"]!.ToString();
        var redraw = (await DrawProduct(client, new { all.character, all.kind, all.model, id, force = true }))["items"]![0]!;
        Assert.Equal(HttpStatusCode.BadGateway, await Finish(client, Sheets + "/jobs/" + redraw["job"]));
        var list = await client.GetFromJsonAsync<JsonObject>(Products + "?character=a&kind=wardrobe");
        Assert.Equal("failed", list!["items"]![0]!["stage"]!.ToString());
        Assert.Equal(Png, await client.GetByteArrayAsync(Sheets + "/images/" + list["items"]![0]!["image"]));
        Assert.Equal(22, drafts);
    }

    [Fact]
    public async Task RandomOutfitArtUsesEligibleGarmentsAndSkipsEmptyOutfits()
    {
        var initial = JsonNode.Parse(Wardrobe)!;
        initial["characters"]!["a"]!["outfits"] = JsonNode.Parse("""
            {"work":{"name":"Vagt","slots":{"shoes":[{"categories":["*"]}]}},
             "empty":{"name":"Tom","slots":{"head":[{"categories":["*"]}]}}}
            """);
        using var server = new TestServer { InitialJson = initial.ToJsonString() };
        string? reference = null;
        using var client = Client(server, async request =>
        {
            if (request.RequestUri!.AbsolutePath != "/webui/api/chat/completions") return ProductImage(request);
            reference = (await request.Content!.ReadFromJsonAsync<JsonObject>())!["messages"]![1]!["content"]!.ToString();
            return Ok(new { choices = new[] { new { message = new { content = "Shoes" } } } });
        });
        await ConnectImages(client);
        var character = "a";
        var kind = "outfits";
        var model = "plain";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RenderProduct, new { character, kind, model })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RenderProduct, new { character, kind, all = true, model = "other" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(RenderProduct, new { character, kind, model, id = "empty" })).StatusCode);
        var items = (await DrawProduct(client, new { character, kind, model, all = true }))["items"]!.AsArray();
        Assert.Null(items.Single(row => row!["id"]!.ToString() == "empty")!["job"]);
        var job = items.Single(row => row!["id"]!.ToString() == "work")!["job"];
        Assert.Equal(HttpStatusCode.OK, await Finish(client, Sheets + "/jobs/" + job));
        Assert.Contains("Sportssko", reference);
        Assert.DoesNotContain("Frakke", reference);
        var listing = await client.GetFromJsonAsync<JsonObject>(Products + "?character=a&kind=outfits");
        var key = listing!["items"]!.AsArray().Single(row => row!["id"]!.ToString() == "work")!["image"];
        Assert.Equal(key!.ToString(), (await Sheet(client))["products"]!["outfit"]!.ToString());
    }

    private const string Sheets = "/api/admin/character-sheet";
    private const string Wardrobe = """
        {
          "timeZone":"UTC","scenarios":{},
          "models":{"writer":{"character":"a","useModelTools":true,"enableWebSearch":true},"plain":{"character":"a"}},
          "characters":{"a":{
            "name":"Agnes","systemPrompt":"Fyrmester","appearance":"Blå øjne","periods":[],
            "default":{"prompt":"Aktivitet","outfits":["work"],"hairstyle":"braid"},
            "hairstyles":{"braid":{"name":"Fletning","description":"lang rød fletning"}},
            "wardrobe":{
              "shirt":{"slot":"body","name":"Skjorte"},
              "coat":{"slot":"body","name":"Frakke","description":"gul frakke"},
              "jeans":{"slot":"legs","name":"Jeans","description":"blå jeans"},
              "sneakers":{"slot":"shoes","name":"Sportssko","description":"hvide med sort sål"}
            },
            "outfits":{"work":{"name":"Vagt","slots":{"body":["shirt","coat"],"legs":["jeans"],"shoes":["sneakers"]}}}
          }}
        }
        """;

    private static async Task<JsonObject> Sheet(HttpClient client, string suffix = "") =>
        (await client.GetFromJsonAsync<JsonObject>(Sheets + "?character=a" + suffix))!;

    private static async Task<string> Queue(HttpClient client, string look, bool force = false)
    {
        using var result = await client.PostAsJsonAsync(Sheets + "/render", new { character = "a", look, model = "writer", force });
        result.EnsureSuccessStatusCode();
        return Sheets + "/jobs/" + (await result.Content.ReadFromJsonAsync<JsonObject>())!["id"];
    }

    private static async Task<HttpStatusCode> Finish(HttpClient client, string url)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var result = await client.GetAsync(url, timeout.Token);
            if (!result.IsSuccessStatusCode || (await result.Content.ReadFromJsonAsync<JsonObject>())!["stage"]!.ToString() == "ready")
                return result.StatusCode;
            await Task.Delay(20, timeout.Token);
        }
    }

    [Fact]
    public async Task SheetUsesModelToolsAndLayersSharesJobsAndKeepsImageOnFailedRedraw()
    {
        using var server = new TestServer { InitialJson = Wardrobe };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonObject? draft = null;
        int renders = 0;
        using var client = Client(server, async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/webui/api/models":
                    return Ok(new { data = new[] { new { id = "writer", info = new { meta = new
                    {
                        toolIds = new[] { "costume" }, skillIds = new[] { "sketch" },
                        defaultFilterIds = new[] { "style" }, defaultFeatureIds = new[] { "image_generation" }
                    } } } } });
                case "/webui/api/chat/completions":
                    draft = await request.Content!.ReadFromJsonAsync<JsonObject>();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return Ok(new { choices = new[] { new { message = new { content = "Lighthouse keeper wearing yellow" } } } });
                case "/art/prompt":
                    if (Interlocked.Increment(ref renders) == 2) return new HttpResponseMessage(HttpStatusCode.BadRequest);
                    Assert.Null(request.Headers.Authorization);
                    Assert.Contains("Lighthouse keeper wearing yellow", await request.Content!.ReadAsStringAsync());
                    return Ok(new { prompt_id = "job" });
                case "/art/history/job":
                    return Ok(new { job = JsonNode.Parse("""{"outputs":{"9":{"images":[{"filename":"art.png"}]}}}""") });
                case "/art/view": return new HttpResponseMessage { Content = new ByteArrayContent(Png) };
                default: throw new Exception("Unexpected external request");
            }
        });
        (await client.PutAsJsonAsync("/api/admin/open-webui", new { url = "https://example.invalid/webui", apiKey = "secret" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(Api, Settings)).EnsureSuccessStatusCode();
        var sheet = await Sheet(client);
        Assert.False(sheet["cached"]!.GetValue<bool>());
        Assert.Null(sheet["preferredModel"]);
        Assert.Equal(2, sheet["models"]!.AsArray().Count);
        var look = sheet["look"]!.ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Sheets + "/render",
            new { character = "a", look, model = "unknown" })).StatusCode);
        var job = await Queue(client, look);
        Assert.Equal(job, await Queue(client, look));
        release.SetResult();
        Assert.Equal(HttpStatusCode.OK, await Finish(client, job));
        Assert.NotNull(draft);
        Assert.False(draft.ContainsKey("chat_id") || draft.ContainsKey("parent_id"));
        Assert.Equal("1", draft["variables"]!["{{SCENEBOOK_WRITING}}"]!.ToString());
        Assert.Equal("legacy", draft["params"]!["function_calling"]!.ToString());
        Assert.False(draft["stream"]!.GetValue<bool>());
        Assert.Equal("costume", draft["tool_ids"]![0]!.ToString());
        Assert.Equal("sketch", draft["skill_ids"]![0]!.ToString());
        Assert.Equal("style", draft["filter_ids"]![0]!.ToString());
        Assert.True(draft["features"]!["web_search"]!.GetValue<bool>());
        Assert.Null(draft["features"]!["image_generation"]);
        Assert.Contains("Exactly 4 items are worn", draft["messages"]![0]!["content"]!.ToString());
        var source = draft["messages"]![1]!["content"]!.ToString();
        Assert.StartsWith("Current clothes: Skjorte, gul frakke, blå jeans, Sportssko (hvide med sort sål)\n", source);
        Assert.Contains("Current hair: lang rød fletning", source);
        Assert.Contains("Blå øjne", source);
        Assert.EndsWith("Fyrmester", source);
        Assert.DoesNotContain("clothingInnerToOuter", source);
        var image = Sheets + "/images/" + look;
        Assert.Equal(Png, await client.GetByteArrayAsync(image));
        Assert.True((await Sheet(client))["cached"]!.GetValue<bool>());
        using var cached = await client.PostAsJsonAsync(Sheets + "/render", new { character = "a", look });
        Assert.True((await cached.Content.ReadFromJsonAsync<JsonObject>())!["cached"]!.GetValue<bool>());
        Assert.Equal(1, renders);
        Assert.Equal(HttpStatusCode.BadGateway, await Finish(client, await Queue(client, look, force: true)));
        Assert.Equal(Png, await client.GetByteArrayAsync(image));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))!);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(image)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Sheets + "?character=a")).StatusCode);
    }

    [Theory]
    [InlineData(false, "none", "wears no clothing or accessories")]
    [InlineData(true, "Søstøvler (sorte, med gummisål)", "Exactly one item is worn")]
    public void SheetWardrobeIsExhaustiveEvenWhenTheBackstorySuggestsMore(bool boots, string expected, string rule)
    {
        var slots = new ClothingSlots { Shoes = boots ? [new("boots", "Søstøvler", "sorte, med gummisål")] : [] };
        var state = new CharacterStatus("a", "Agnes", null, null, null, null, null, null, slots);
        var request = CharacterSheets.DrawingRequest("writer", state, "Du er fyrmester og går normalt i uldtrøje og bukser.");
        var messages = request["messages"]!;
        var instructions = messages[0]!["content"]!.ToString();
        Assert.DoesNotContain("clothed figure", instructions);
        Assert.Contains("Never fill gaps", instructions);
        Assert.Contains(rule, instructions);
        if (boots) Assert.Contains("wearing only", instructions);
        Assert.StartsWith($"Current clothes: {expected}\nCharacter: Agnes\n", messages[1]!["content"]!.ToString());
    }

    [Fact]
    public void SheetRequestsFullTranslationOfMixedAndCapitalizedClothingNames()
    {
        var slots = new ClothingSlots
        {
            Legs = [new("pants", "Pyjamas bukser", "blå bomuld")],
            Shoes = [new("boots", "Gummistøvler", null)]
        };
        var state = new CharacterStatus("a", "Agnes", null, null, null, null, null, null, slots);
        var messages = CharacterSheets.DrawingRequest("writer", state, "Fyrmester")["messages"]!;
        var instructions = messages[0]!["content"]!.ToString();
        Assert.Contains("Translate all garment, accessory and outfit names and descriptions into natural English", instructions);
        Assert.Contains("mixed-language phrases in full", instructions);
        Assert.Contains("Pyjamas bukser (blå bomuld), Gummistøvler", messages[1]!["content"]!.ToString());
    }

    [Fact]
    public void SheetReferenceSkipsMissingDetailsAndPreservesRepeatedLayers()
    {
        var state = new CharacterStatus("a", "Agnes", null, null, null, null, null, null, new ClothingSlots());
        Assert.Equal("Current clothes: none\nCharacter: Agnes\nCharacter background:\nFyrmester",
            CharacterSheets.DrawingReference(state, "Fyrmester"));

        var shirt = new WornItem("tee", "T-shirt", null);
        var slots = new ClothingSlots { Body = [shirt, shirt], Shoes = [new("boots", "Støvler", "sorte\nlæderstøvler")] };
        Assert.StartsWith("Current clothes: T-shirt, T-shirt, sorte læderstøvler\n",
            CharacterSheets.DrawingReference(state with { Slots = slots }, "Fyrmester"));
    }

    [Fact]
    public async Task ChatSheetUsesWornLayersAndChatModelWithoutTouchingActivity()
    {
        using var server = new TestServer { InitialJson = Wardrobe };
        using var client = Client(server);
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var today = await Sheet(client);
        Assert.False(today["connected"]!.GetValue<bool>());
        Assert.Equal(8, today["status"]!["slots"]!.AsObject().Count);
        (await client.PostAsJsonAsync("/api/prompt", new { chatId = "test", model = "plain" })).EnsureSuccessStatusCode();
        var active = (await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))![0]!;
        using var edit = await client.PostAsJsonAsync("/api/admin/active/" + active["id"], new
        {
            revision = active["revision"], title = "På kajen", prompt = "Ny scene", notes = "",
            slots = new { body = new[] { "shirt" } }
        });
        edit.EnsureSuccessStatusCode();
        var before = await client.GetStringAsync("/api/admin/active");
        var saved = await Sheet(client, "&chatId=test");
        Assert.Equal("plain", saved["preferredModel"]!.ToString());
        Assert.Equal("På kajen", saved["chatTitle"]!.ToString());
        Assert.Single(saved["status"]!["slots"]!["body"]!.AsArray());
        Assert.NotEqual(today["look"]!.ToString(), saved["look"]!.ToString());
        Assert.Equal(today["look"]!.ToString(), (await Sheet(client))["look"]!.ToString());
        Assert.Equal(before, await client.GetStringAsync("/api/admin/active"));
        using var stale = await client.PostAsJsonAsync(Sheets + "/render", new
        {
            character = "a", chatId = "test", look = today["look"], model = "plain"
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Sheets + "?character=a&chatId=missing")).StatusCode);
    }

    [Theory]
    [InlineData("""{"status":{"status_str":"error","details":"private"}}""")]
    [InlineData("""{"outputs":{"8":{"images":[{"filename":"private.png"}]}}}""")]
    [InlineData("""{"outputs":{"9":{"images":[{"filename":"private.png","subfolder":"../secret"}]}}}""")]
    public async Task FailedJobsAndInvalidOutputsDoNotFetchOtherImages(string result)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, request => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/art/prompt" => Ok(new { prompt_id = "job" }),
            "/art/history/job" => Ok(new { job = JsonNode.Parse(result) }),
            _ => throw new Exception("Unexpected URL")
        }));
        (await client.PutAsJsonAsync(Api, Settings)).EnsureSuccessStatusCode();
        var start = await client.PostAsJsonAsync(Api + "/jobs", new { prompt = "Test" });
        var status = Api + "/jobs/" + (await start.Content.ReadFromJsonAsync<JsonObject>())!["id"];
        var response = await client.GetAsync(status);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain("private", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GalleryKeepsOriginalPixelsPerScenarioAndOnlyDeletesTheSelectedCopy()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        static ByteArrayContent Image(byte[] bytes, string mime = "image/png") =>
            new(bytes) { Headers = { ContentType = new(mime) } };
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(Gallery + "unknown", Image(Png))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(Gallery + "owl", Image(Png, "text/plain"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(Gallery + "owl", Image(new byte[64]))).StatusCode);
        (await client.PostAsync(Gallery + "owl", Image(Png))).EnsureSuccessStatusCode();
        (await client.PostAsync(Gallery + "owl", Image(Png))).EnsureSuccessStatusCode();
        var ids = await client.GetFromJsonAsync<string[]>(Gallery + "owl");
        var id = Assert.Single(ids!);
        var owl = Gallery + "owl/" + id;
        var inn = Gallery + "inn/" + id;
        Assert.Equal(Png, await client.GetByteArrayAsync(owl));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(inn)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(inn)).StatusCode);
        (await client.PostAsync(Gallery + "inn", Image(Png))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(owl)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<string[]>(Gallery + "owl"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(owl)).StatusCode);
        Assert.Equal(Png, await client.GetByteArrayAsync(inn));
    }
}
