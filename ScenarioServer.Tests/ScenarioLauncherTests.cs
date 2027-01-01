using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class ScenarioLauncherTests
{
    private const string Api = "/api/admin/open-webui";
    private const string Host = "https://example.invalid/webui";
    private const string Secret = "sk-private-test-key";
    private const string Story = """
        {
          "timeZone":"UTC",
          "characters":{
            "a":{"name":"Agnes","systemPrompt":"Fast {{USER_NAME}}","periods":[],"default":{"prompt":"Syr."}},
            "b":{"name":"Birk","systemPrompt":"Birk","periods":[]}
          },
          "models":{
            "agnes":{"character":"a"},"agnes-2":{"character":"a","weather":"rain"},
            "fixed":{"character":"b","scenario":"owl"},"birk":{"character":"b","scenario":"inn"}
          },
          "scenarios":{
            "owl":{"name":"Uglen","chance":0,"prompt":"Et brev.","participants":{"a":{}},"weather":{"rain":"Regn."}},
            "closed":{"enabled":false,"prompt":"Lukket.","participants":{"a":{}}},
            "night":{"prompt":"Nat.","participants":{"a":{"from":"18:00","to":"07:00"}}},
            "weekend":{"prompt":"Fri.","weekdays":["sunday"],"participants":{"a":{}}},
            "inn":{"prompt":"På kroen.","participants":{"a":{}}}
          }
        }
        """;

    private sealed class Monday : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Remote(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request);
    }

    private static HttpClient Client(TestServer server, Func<HttpRequestMessage, Task<HttpResponseMessage>>? send = null)
    {
        var client = server.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            services.AddSingleton<TimeProvider>(new Monday());
            services.AddHttpClient("OpenWebUI").ConfigurePrimaryHttpMessageHandler(
                () => new Remote(send ?? (_ => throw new Exception("Unexpected external request"))));
        })).CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private static HttpResponseMessage Ok(object response) => new() { Content = JsonContent.Create(response) };

    private static async Task Connect(HttpClient client)
    {
        using var save = await client.PutAsJsonAsync(Api, new { url = Host + "/", apiKey = Secret, filterId = "scenebook" });
        save.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task KeyIsAdminOnlyProtectedAndCannotBeRedirectedByEditingTheUrl()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        await Connect(client);
        Assert.DoesNotContain(Secret, File.ReadAllText(server.CatalogPath + ".state/open-webui.dat"));
        Assert.DoesNotContain(Secret, await client.GetStringAsync(Api));
        Assert.DoesNotContain(Secret, await client.GetStringAsync("/api/admin/catalog"));
        Assert.DoesNotContain(Secret, await client.GetStringAsync("/api/admin/debug"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Api, new { url = "https://other.invalid" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Api, new { url = "file:///test", apiKey = Secret })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(Api, new { url = Host })).StatusCode);
        Assert.Equal(Host, (await client.GetFromJsonAsync<JsonObject>(Api))!["url"]!.GetValue<string>());
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Api + "/start", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync(Api)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Api)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<JsonObject>(Api))!["configured"]!.GetValue<bool>());
    }

    [Fact]
    public async Task WritingUsesAvailableModelsAndNeverCreatesAChatOrPublishesTheDraft()
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, async request =>
        {
            Assert.Equal("Bearer " + Secret, request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(Host + "/api/models", request.RequestUri!.AbsoluteUri);
                return Ok(new { data = new[] { new { id = "unbound:4", name = "Writer", extra = Secret } } });
            }
            Assert.Equal(Host + "/api/chat/completions", request.RequestUri!.AbsoluteUri);
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("unbound:4", body["model"]!.GetValue<string>());
            Assert.Equal("1", body["variables"]!["{{SCENEBOOK_WRITING}}"]!.GetValue<string>());
            Assert.False(body["stream"]!.GetValue<bool>());
            Assert.Equal("none", body["reasoning_effort"]!.GetValue<string>());
            Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
            Assert.False(body.ContainsKey("parent_id"));
            Assert.False(body.ContainsKey("chat_id"));
            Assert.False(body.ContainsKey("filter_ids"));
            Assert.False(body.ContainsKey("session_id"));
            Assert.False(body.ContainsKey("tool_ids"));
            Assert.False(body.ContainsKey("skill_ids"));
            Assert.False(body.ContainsKey("features"));
            Assert.Equal(2, body["messages"]!.AsArray().Count);
            var system = body["messages"]![0]!["content"]!.GetValue<string>();
            var user = body["messages"]![1]!["content"]!.GetValue<string>();
            Assert.DoesNotContain("Fast {{USER_NAME}}", user);
            calls++;
            if (calls == 1)
            {
                Assert.Contains("exactly 2", system);
                Assert.Contains("Danish", system);
                Assert.Contains("1 sentence per activity", system);
                Assert.Contains("Agnes · 08:00", user);
                Assert.Contains("Vintergøremål", user);
                return Reply("<think>Private</think>\n```json\n{\"activities\":[\"Du luger.\",\"Du syr.\"]}\n```");
            }
            Assert.Contains("6–9 sentences", system);
            Assert.Contains("Bogen ligger hos {{USER_NAME}}.", user);
            Assert.Contains("Fremhæv magien", user);
            Assert.DoesNotContain("Fremhæv magien", system);
            return Reply("Bogen lyser hos {{USER_NAME}}.");
        });
        await Connect(client);
        var models = (await client.GetFromJsonAsync<JsonObject>(Api + "/models"))!;
        Assert.Equal("unbound:4", Assert.Single(models["models"]!.AsArray())!["id"]!.GetValue<string>());
        Assert.DoesNotContain(Secret, models.ToJsonString());
        var before = await client.GetStringAsync("/api/admin/catalog");
        using var activities = await client.PostAsJsonAsync(Api + "/write", new
        {
            model = "unbound:4", kind = "activities", count = 2, instructions = "Vintergøremål",
            context = "Agnes · 08:00", length = "short", language = "da"
        });
        activities.EnsureSuccessStatusCode();
        var suggestions = (await activities.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(["Du luger.", "Du syr."], suggestions["activities"]!.AsArray().Select(x => x!.GetValue<string>()));
        using var scene = await client.PostAsJsonAsync(Api + "/write", new
        {
            model = "unbound:4", kind = "scenario", length = "long",
            description = "Bogen ligger hos {{USER_NAME}}.", instructions = "Fremhæv magien"
        });
        scene.EnsureSuccessStatusCode();
        Assert.Equal("Bogen lyser hos {{USER_NAME}}.",
            (await scene.Content.ReadFromJsonAsync<JsonObject>())!["description"]!.GetValue<string>());
        Assert.Equal(2, calls);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))!);
        Assert.Equal(before, await client.GetStringAsync("/api/admin/catalog"));
        Assert.DoesNotContain("Vinterg", await client.GetStringAsync("/api/admin/debug"));
    }

    [Theory]
    [InlineData("character", true, "Du er Agnes. Tal dansk.", null, "one new backstory paragraph")]
    [InlineData("character", false, "Du er Agnes. Tal dansk.", "Udbyg fortiden.", "complete fixed system prompt")]
    [InlineData("character", false, null, "En fyrpasser.", "complete fixed system prompt")]
    [InlineData("appearance", false, "Du har grønne øjne.", null, "permanent physical description")]
    [InlineData("appearance", false, null, "Enkel beskrivelse.", "permanent physical description")]
    public async Task CharacterWritingKeepsTheDraftSeparateFromSavedCharacterData(
        string kind, bool appendBackstory, string? description, string? instructions, string task)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, async request =>
        {
            Assert.Equal(Host + "/api/chat/completions", request.RequestUri!.AbsoluteUri);
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            Assert.False(body.ContainsKey("chat_id"));
            Assert.False(body.ContainsKey("parent_id"));
            Assert.Equal("1", body["variables"]!["{{SCENEBOOK_WRITING}}"]!.GetValue<string>());
            Assert.Equal("none", body["reasoning_effort"]!.GetValue<string>());
            Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
            var system = body["messages"]![0]!["content"]!.GetValue<string>();
            var user = body["messages"]![1]!["content"]!.GetValue<string>();
            Assert.Contains(task, system);
            Assert.Contains("Write in Danish", system);
            Assert.DoesNotContain("opening for a role-playing scene", system);
            Assert.Contains("Agnes · Fyrpasser", user);
            if (description is not null) Assert.Contains(description, user);
            if (instructions is not null) Assert.Contains(instructions, user);
            Assert.DoesNotContain("Fast {{USER_NAME}}", user);
            return Reply("Et nyt afsnit.");
        });
        await Connect(client);
        var before = await client.GetStringAsync("/api/admin/catalog");
        using var result = await client.PostAsJsonAsync(Api + "/write", new
        {
            model = "writer", kind, appendBackstory, description, instructions,
            context = "Agnes · Fyrpasser", language = "da"
        });
        result.EnsureSuccessStatusCode();
        Assert.Equal("Et nyt afsnit.", (await result.Content.ReadFromJsonAsync<JsonObject>())!["description"]!.GetValue<string>());
        Assert.Equal(before, await client.GetStringAsync("/api/admin/catalog"));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>("/api/admin/active"))!);
        Assert.DoesNotContain("Agnes · Fyrpasser", await client.GetStringAsync("/api/admin/debug"));
    }

    [Theory]
    [InlineData("character", true, null, "Tilføj et afsnit.")]
    [InlineData("appearance", true, "Grønne øjne.", null)]
    [InlineData("scenario", true, "På kroen.", null)]
    [InlineData("character", false, " ", " ")]
    [InlineData("appearance", false, null, null)]
    public async Task InvalidCharacterDraftsAreRejectedBeforeCallingTheModel(
        string kind, bool appendBackstory, string? description, string? instructions)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        await Connect(client);
        using var result = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind, appendBackstory, description, instructions });
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
    }

    private static HttpResponseMessage Reply(string content) =>
        Ok(new { choices = new[] { new { message = new { role = "assistant", content } } } });

    [Fact]
    public async Task WardrobeDraftUsesSelectedSlotWithoutRequiringANameOrSavingAnything()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, async request =>
        {
            Assert.Equal(Host + "/api/chat/completions", request.RequestUri!.AbsoluteUri);
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("1", body["variables"]!["{{SCENEBOOK_WRITING}}"]!.GetValue<string>());
            Assert.False(body.ContainsKey("chat_id"));
            var system = body["messages"]![0]!["content"]!.GetValue<string>();
            Assert.Contains("exactly 2", system);
            Assert.Contains("trousers", system);
            Assert.Contains("Write in Danish", system);
            Assert.Contains("Agnes · Ben · Indendørs, Fitness", body["messages"]![1]!["content"]!.GetValue<string>());
            return Reply("""
                ```json
                {"garments":[
                  {"name":" Blå bukser ","description":" blå træningsbukser ","slot":"head","categories":["ignored"]},
                  {"name":"Sorte tights","description":"sorte tights med høj talje"}
                ]}
                ```
                """);
        });
        await Connect(client);
        var before = await client.GetStringAsync("/api/admin/catalog");
        using var response = await client.PostAsJsonAsync(Api + "/write", new
        {
            model = "writer", kind = "garments", slot = "legs", count = 2,
            context = "Agnes · Ben · Indendørs, Fitness", language = "da"
        });
        response.EnsureSuccessStatusCode();
        var garments = (await response.Content.ReadFromJsonAsync<JsonObject>())!["garments"]!.AsArray();
        Assert.Equal(2, garments.Count);
        var first = garments[0]!.AsObject();
        Assert.Equal("Blå bukser", first["name"]!.GetValue<string>());
        Assert.Equal("blå træningsbukser", first["description"]!.GetValue<string>());
        Assert.Equal(2, first.Count);
        Assert.Equal(before, await client.GetStringAsync("/api/admin/catalog"));
    }

    [Fact]
    public async Task BlankHeadRequestAsksForHeadwearInBothMessagesAndRetriesMixedOutfitOnce()
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, async request =>
        {
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            var messages = body["messages"]!.AsArray();
            Assert.Contains("headwear", messages[0]!["content"]!.GetValue<string>());
            var task = messages[1]!["content"]!.GetValue<string>();
            Assert.Contains("exactly 5", task);
            Assert.Contains("headwear", task);
            Assert.Contains("hue", task);
            Assert.DoesNotContain("Directions", task);
            Assert.False(body.ContainsKey("chat_id"));
            Assert.Equal("1", body["variables"]!["{{SCENEBOOK_WRITING}}"]!.GetValue<string>());
            if (++calls == 1)
                return Reply("""
                    {"garments":[
                      {"name":"Hue","description":"en hue"},
                      {"name":"Skjorte","description":"en hvid skjorte"},
                      {"name":"Forklæde","description":"et forklæde"},
                      {"name":"Bukser","description":"et par bukser"},
                      {"name":"Støvler","description":"et par støvler"}
                    ]}
                    """);
            Assert.Contains("mixed clothing types", task);
            return Reply("""
                {"garments":[
                  {"name":"Sømandshue","description":"en blå hue"},
                  {"name":"Kasket","description":"en slidt kasket"},
                  {"name":"Filthat","description":"en brun filthat"},
                  {"name":"Diadem","description":"et perlebesat diadem"},
                  {"name":"Nordlys","description":"en lilla turban"}
                ]}
                """);
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot = "head", language = "da", context = "Agnes · Hoved" });
        response.EnsureSuccessStatusCode();
        Assert.Equal(2, calls);
        var items = (await response.Content.ReadFromJsonAsync<JsonObject>())!["garments"]!.AsArray();
        Assert.Equal(5, items.Count);
        Assert.Equal("Sømandshue", items[0]!["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("head", "Søstøvler", "mørke søstøvler")]
    [InlineData("head", "Nordlys", "a wool sweater")]
    [InlineData("body", "Uldbukser", "bukser")]
    [InlineData("legs", "Underbukser", "underbukser")]
    [InlineData("hands", "Sailor’s cap", "a navy cap")]
    [InlineData("ring2", "Handsker", "brune handsker")]
    [InlineData("shoes", "Silver ring", "a silver ring")]
    public async Task WrongGarmentTypeTwiceFailsWithoutReturningDrafts(string slot, string name, string description)
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, _ =>
        {
            calls++;
            return Task.FromResult(Reply(new JsonArray(new JsonObject
                { ["name"] = name, ["description"] = description }).ToJsonString()));
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot, count = 1 });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(2, calls);
        Assert.DoesNotContain(name, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("head", "Hat med ring", "headwear")]
    [InlineData("body", "Arbejdsskjorte", "upper-body clothing")]
    [InlineData("legs", "Jeans", "trousers")]
    [InlineData("hands", "Luffer", "gloves")]
    [InlineData("ring1", "Sølvring", "finger rings")]
    [InlineData("ring2", "Ruby ring", "finger rings")]
    [InlineData("underwear", "Underbukser", "underwear")]
    [InlineData("shoes", "Gummistøvler", "footwear")]
    public async Task EverySlotHasAnExplicitTaskEvenWithoutInstructions(string slot, string name, string type)
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, async request =>
        {
            calls++;
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            var task = body["messages"]![1]!["content"]!.GetValue<string>();
            Assert.Contains(type, task);
            Assert.Contains(slot, task);
            return Reply(new JsonArray(new JsonObject { ["name"] = name, ["description"] = name }).ToJsonString());
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot, count = 1 });
        response.EnsureSuccessStatusCode();
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("body", "Kjole", null, "dresses", "Striktrøje", "Sommerkjole")]
    [InlineData("body", "Lange festkjoler uden ærmer", null, "dresses", "Uldtrøje", "Aftenkjole")]
    [InlineData("body", "Kom med en kjole med plisseret nederdel", null, "dresses", "Skjorte", "Silkekjole")]
    [InlineData("body", "Summer dresses", null, "dresses", "Shirt", "Linen dress")]
    [InlineData("legs", "nederdel", null, "skirts", "Bukser", "Uldnederdel")]
    [InlineData("legs", "Lange nederdele i uld", null, "skirts", "Jeans", "Plisseret nederdel")]
    [InlineData("legs", "Long skirts", null, "skirts", "Pants", "Blue skirt")]
    [InlineData("body", null, "Kjoler, Outdoor", "dresses", "Frakke", "Skjortekjole")]
    [InlineData("legs", "Mørkeblå", "Indoor, Nederdele", "skirts", "Chinos", "Nederdel")]
    public async Task RequestedGarmentTypeOverridesGeneralSlotAndRetriesWrongType(
        string slot, string? instructions, string? garmentCategories, string type, string wrong, string correct)
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, async request =>
        {
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            foreach (var message in body["messages"]!.AsArray())
            {
                var text = message!["content"]!.GetValue<string>();
                Assert.Contains(type, text);
                Assert.DoesNotContain("trousers", text);
                Assert.DoesNotContain("sweater", text);
            }
            if (instructions != null)
                Assert.Contains(instructions, body["messages"]![1]!["content"]!.GetValue<string>());

            var name = ++calls == 1 ? wrong : correct;
            return Reply(new JsonArray(new JsonObject { ["name"] = name, ["description"] = name }).ToJsonString());
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot, instructions, garmentCategories, count = 1 });
        response.EnsureSuccessStatusCode();
        Assert.Equal(2, calls);
        var items = (await response.Content.ReadFromJsonAsync<JsonObject>())!["garments"]!.AsArray();
        Assert.Equal(correct, items[0]!["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("body", "kjoler", "Nordlys", "en kjole med broderet nederdel")]
    [InlineData("legs", "nederdele", "Havblik", "en blå nederdel")]
    [InlineData("body", "Kjole", "Sweater dress", "a wool sweater dress")]
    [InlineData("body", "dress shirt", "White dress shirt", "a white dress shirt")]
    [InlineData("body", "ingen kjoler", "Uldtrøje", "en varm trøje")]
    [InlineData("body", "kjoler og striktrøjer", "Uldtrøje", "en varm trøje")]
    [InlineData("head", null, "Turban med ring", "en turban med en sølvring")]
    [InlineData("legs", "Bukser og nederdele", "Jeans", "blå jeans")]
    [InlineData("body", null, "Kjole", "en kjole")]
    [InlineData("legs", null, "Skirt", "a pencil skirt")]
    public async Task GarmentReviewAcceptsRequestedTypesAndKeepsGeneralRequestsOpen(
        string slot, string? instructions, string name, string description)
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, _ =>
        {
            calls++;
            return Task.FromResult(Reply(new JsonArray(new JsonObject
                { ["name"] = name, ["description"] = description }).ToJsonString()));
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot, instructions, count = 1 });
        response.EnsureSuccessStatusCode();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SkirtRequestRejectsTrousersEvenIfTheNameLooksCorrect()
    {
        using var server = new TestServer { InitialJson = Story };
        var calls = 0;
        using var client = Client(server, _ =>
        {
            calls++;
            return Task.FromResult(Reply("""[{"name":"Nederdel","description":"et par brune bukser"}]"""));
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot = "legs", instructions = "Nederdel", count = 1 });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(2, calls);
        Assert.Contains("ønskede tøjtype", (await response.Content.ReadFromJsonAsync<JsonObject>())!["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("feet", 5)]
    [InlineData("ring", 5)]
    [InlineData(null, 5)]
    [InlineData("legs", 0)]
    [InlineData("legs", 11)]
    public async Task InvalidGarmentDraftsAreRejectedBeforeCallingTheModel(string? slot, int count)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot, count, instructions = "Uld" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"garments":[{"name":"Private","description":"rød hue"}]}""")]
    [InlineData("""[{"name":"Private","description":"rød hue"},{"name":" private ","description":"blå hue"}]""")]
    [InlineData("""[{"name":"Private","description":"rød hue"},{"name":"Hat"}]""")]
    [InlineData("""[{"name":"Private","description":"rød hue"},{"name":" ","description":"hat"}]""")]
    [InlineData("""[{"name":"Private","description":"rød hue"},42]""")]
    public async Task GarmentSuggestionsMustBeDistinctAndComplete(string content)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, _ => Task.FromResult(Reply(content)));
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/write",
            new { model = "writer", kind = "garments", slot = "head", count = 2 });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain("Private", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WritingValidatesRequestsLocallyAndRequiresAdminAndAConnection()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server);
        var draft = new { model = "test", kind = "activities", instructions = "Tasks", count = 5, length = "short" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Api + "/models")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Api + "/write", draft)).StatusCode);
        await Connect(client);
        foreach (var invalid in new[] { draft with { count = 0 }, draft with { count = 11 },
            draft with { instructions = " " }, draft with { model = "" }, draft with { length = "huge" },
            draft with { kind = "chat" }, draft with { kind = "scenario", instructions = "" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Api + "/write", invalid)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Api + "/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Api + "/write", draft)).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<think>Private")]
    [InlineData("[\"Du syr.\"]")]
    [InlineData("[\"Du syr.\",\"Du syr.\"]")]
    [InlineData("{\"activities\":[{},1]}")]
    [InlineData("{not JSON")]
    [InlineData(null)]
    public async Task WritingRejectsIncompleteDraftsAndNeverRelaysProviderErrors(string? content)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, _ => Task.FromResult(content is null
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(Secret) }
            : Reply(content)));
        await Connect(client);
        using var result = await client.PostAsJsonAsync(Api + "/write",
            new { model = "test", kind = "activities", instructions = "Vinter", count = 2 });
        Assert.Equal(HttpStatusCode.BadGateway, result.StatusCode);
        var message = await result.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, message);
        Assert.DoesNotContain("Private", message);
        Assert.DoesNotContain("Du syr", message);
    }

    [Fact]
    public async Task RestrictedModelListingAllowsExplicitIdAndNumberedList()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, request => Task.FromResult(request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Reply("1. Du syr.\n2. Du læser.")));
        await Connect(client);
        Assert.True((await client.GetFromJsonAsync<JsonObject>(Api + "/models"))!["restricted"]!.GetValue<bool>());
        using var result = await client.PostAsJsonAsync(Api + "/write",
            new { model = "test", kind = "activities", instructions = "Vinter", count = 2 });
        result.EnsureSuccessStatusCode();
        var items = (await result.Content.ReadFromJsonAsync<JsonObject>())!["activities"]!.AsArray();
        Assert.Equal(["Du syr.", "Du læser."], items.Select(x => x!.GetValue<string>()));
    }

    private const string NightVisit = """
        {
          "timeZone":"UTC",
          "characters":{"a":{"name":"Agnes","systemPrompt":"Hej {{USER_NAME}}","periods":[
            {"name":"Morgen","from":"09:00","to":"11:00","prompt":"Morgenmad","hairstyle":"*"}
          ],"hairstyles":{"bun":{"name":"Knold"},"braid":{"name":"Fletning"}}}},
          "models":{"agnes":{"character":"a"}},
          "scenarios":{"night":{"prompt":"{{CURRENT_DATETIME}}","chance":0,"weekdays":["monday"],
            "participants":{"a":{"from":"20:00","to":"11:00"}}}}
        }
        """;

    [Theory]
    [InlineData("2026-12-21", "19:59", false)]
    [InlineData("2026-12-21", "20:00", true)]
    [InlineData("2026-12-22", "10:40", true)]
    [InlineData("2026-12-22", "11:00", false)]
    [InlineData("2026-12-23", "10:40", false)]
    [InlineData(null, null, false)]
    public async Task OptionsAndStartUseTheSameOvernightWindow(string? localDate, string? localTime, bool eligible)
    {
        using var server = new TestServer { InitialJson = NightVisit };
        using var client = Client(server);
        var selection = new { scenario = "night", character = "a", model = "agnes", localDate, localTime };
        using var options = await client.PostAsJsonAsync(Api + "/options", selection);
        options.EnsureSuccessStatusCode();
        var choices = (await options.Content.ReadFromJsonAsync<JsonObject>())!["choices"]!.AsArray();
        Assert.Equal(eligible ? 1 : 0, choices.Count);
        if (!eligible)
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Api + "/start", selection)).StatusCode);
    }

    [Theory]
    [InlineData("2026-12-22", null, 0)]
    [InlineData(null, "10:40", 0)]
    [InlineData("2026-12-22", "27:00", 0)]
    [InlineData("2026-12-22", "10:40", -1)]
    public async Task InvalidPreviewTimeNeverFallsBackToNow(string? localDate, string? localTime, int previewDraw)
    {
        using var server = new TestServer { InitialJson = NightVisit };
        using var client = Client(server);
        var selection = new { scenario = "night", character = "a", model = "agnes", localDate, localTime, previewDraw };
        foreach (var endpoint in new[] { "/options", "/start" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Api + endpoint, selection)).StatusCode);
    }

    [Fact]
    public async Task PreviewOpensAtSelectedTimeButActivityAndSubsequentMessagesUseTheRealClock()
    {
        using var server = new TestServer { InitialJson = NightVisit };
        var chatId = Guid.NewGuid().ToString();
        string? user = null, reply = null;
        using var client = Client(server, async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/webui/api/models": return Ok(new { data = new[] { new { id = "agnes" } } });
                case "/webui/api/v1/chats/new": return Ok(new { id = chatId });
                case "/webui/api/chat/completions":
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    return Ok(new { });
                default:
                    Assert.Equal(Host + "/api/v1/chats/" + chatId, request.RequestUri.AbsoluteUri);
                    var messages = new Dictionary<string, object> { [reply!] = new
                        { role = "assistant", parentId = user, done = true, content = "Hej!" } };
                    return Ok(new { chat = new { history = new { messages } } });
            }
        });
        await Connect(client);
        var selection = new { scenario = "night", character = "a", model = "agnes",
            localDate = "2026-12-22", localTime = "10:40", previewDraw = 7 };
        using var sample = await client.PostAsJsonAsync("/api/admin/preview", new
        {
            catalog = JsonNode.Parse(NightVisit),
            request = new { selection.scenario, selection.model, selection.localDate, selection.localTime, chatId = "preview-7" }
        });
        sample.EnsureSuccessStatusCode();
        var expected = (await sample.Content.ReadFromJsonAsync<PromptResponse>())!;
        using var start = await client.PostAsJsonAsync(Api + "/start", selection);
        start.EnsureSuccessStatusCode();
        var active = Assert.Single((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
        Assert.Equal(new Monday().GetUtcNow(), active.CreatedAt);
        Assert.Equal(active.CreatedAt, active.LastActivityAt);
        Assert.Equal("Morgen", active.Opening!.Period);
        Assert.Equal(expected.Hairstyle, active.Opening.Hairstyle);
        Assert.Equal(chatId, active.ChatId);
        Assert.NotNull(user);
        foreach (var turn in new[] { user, reply, "next" })
        {
            using var prompt = await client.PostAsJsonAsync("/api/prompt", new
            {
                selection.model, chatId, sceneMode = "always", sceneTurnId = turn,
                variables = new Dictionary<string, string>
                {
                    ["{{CURRENT_DATETIME}}"] = "2026-12-21 12:00:00",
                    ["{{USER_NAME}}"] = "Martin"
                }
            });
            prompt.EnsureSuccessStatusCode();
            var response = (await prompt.Content.ReadFromJsonAsync<PromptResponse>())!;
            Assert.Equal("Hej Martin", response.SystemPrompt);
            Assert.Contains(turn == "next" ? "2026-12-21 12:00:00" : "2026-12-22 10:40:00", response.Context);
        }
    }

    [Fact]
    public async Task OptionsIncludeEveryMatchingBindingAndStartRechecksBeforeContactingWebUi()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, request =>
        {
            Assert.Equal(Host + "/api/models", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Ok(new { data = new[] { new { id = "agnes" }, new { id = "agnes-2" }, new { id = "fixed" } } }));
        });
        await Connect(client);
        using var options = await client.PostAsJsonAsync(Api + "/options", new { scenario = "owl" });
        var choices = (await options.Content.ReadFromJsonAsync<JsonObject>())!["choices"]!.AsArray();
        Assert.Equal(new[] { "agnes", "agnes-2", "fixed" }, choices.Select(x => x!["model"]!.GetValue<string>()));
        foreach (var scenario in new[] { "closed", "night", "weekend" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await client.PostAsJsonAsync(Api + "/start", new { scenario, model = "agnes", character = "a" })).StatusCode);
        foreach (var model in new[] { "birk", "agnes", "missing" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Api + "/start",
                new { scenario = "owl", model, character = "b" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Api + "/start", new { model = "agnes" })).StatusCode);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task ToolPreviewUsesOnlyTheExactModelsDefaultsAndRespectsDisabledCapabilities(
        bool enableWebSearch, bool available, bool expected)
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, request =>
        {
            Assert.Equal(Host + "/api/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            var meta = new
            {
                toolIds = new object?[] { "local", "server:mcp:calendar", "local", null, 2, " " },
                skillIds = new[] { "tides" }, defaultFilterIds = new[] { "mem0", "scenebook" },
                filterIds = new[] { "off" }, defaultFeatureIds = new[] { "web_search", "image_generation",
                    "video_generation", "code_interpreter", "unknown" },
                imageModelId = "images", capabilities = new { web_search = available },
                builtinTools = new { video_generation = false }, secret = Secret
            };
            return Task.FromResult(Ok(new { data = new object[]
            {
                new { id = "Agnes", info = new { meta = new { toolIds = new[] { "wrong" } } } },
                new { id = "agnes", info = new { meta, @params = new { system = Secret } } }
            }}));
        });
        await Connect(client);
        var picker = await client.GetStringAsync(Api + "/models");
        Assert.DoesNotContain("toolIds", picker);
        Assert.DoesNotContain(Secret, picker);
        var preview = new { model = "agnes", enableWebSearch };
        using var response = await client.PostAsJsonAsync(Api + "/model-tools", preview);
        response.EnsureSuccessStatusCode();
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.DoesNotContain(Secret, body.ToJsonString());
        Assert.Equal(["local", "server:mcp:calendar"], body["toolIds"]!.AsArray().Select(i => i!.ToString()));
        Assert.Equal("tides", Assert.Single(body["skillIds"]!.AsArray())!.ToString());
        Assert.Equal(["mem0", "scenebook"], body["filterIds"]!.AsArray().Select(i => i!.ToString()));
        var features = body["features"]!.AsObject();
        Assert.Equal(expected, features.ContainsKey("web_search"));
        Assert.Equal("images", features["image_generation"]!["model"]!.ToString());
        Assert.Equal(expected ? 2 : 1, features.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(Api + "/model-tools",
            preview with { model = "AGNES" })).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Admin-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Api + "/model-tools", preview)).StatusCode);
    }

    private static string WithTools => Story.Replace("\"agnes\":{\"character\":\"a\"}",
        "\"agnes\":{\"character\":\"a\",\"useModelTools\":true,\"enableWebSearch\":true}");

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public void WebSearchNeedsADefaultOrExplicitSelectionAndBuiltinTools(bool builtins, bool selected, bool expected)
    {
        var info = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            meta = new { capabilities = new { builtin_tools = builtins, web_search = true } }
        });
        var tools = ModelTools.From(new("agnes", null, info), null, selected);
        Assert.Equal(expected, tools.Features.ContainsKey("web_search"));
        Assert.Equal(builtins, tools.WebSearchAvailable);
    }

    [Fact]
    public async Task RestrictedModelListCannotSilentlyStartAChatWithoutRequestedTools()
    {
        using var server = new TestServer { InitialJson = WithTools };
        using var client = Client(server, request =>
        {
            Assert.Equal(Host + "/api/models", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        });
        await Connect(client);
        using var result = await client.PostAsJsonAsync(Api + "/start",
            new { scenario = "owl", model = "agnes", character = "a" });
        var body = (await result.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("models", body["state"]!.ToString());
        Assert.Null(body["chatId"]);
    }

    [Theory]
    [InlineData("started")]
    [InlineData("approval")]
    [InlineData("verify")]
    public async Task ManualToolTurnWaitsForItsOwnReplyAndNeverRepeatsThePost(string outcome)
    {
        using var server = new TestServer { InitialJson = WithTools };
        var chatId = Guid.NewGuid().ToString();
        string? user = null, reply = null;
        var posts = 0;
        var reads = 0;
        HttpClient? callback = null;
        using var client = Client(server, async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/webui/api/models":
                    return Ok(new { data = new[] { new { id = "agnes", info = new { meta = new
                    {
                        toolIds = new[] { "buoy" }, skillIds = new[] { "wind" },
                        defaultFilterIds = new[] { "mem0" }, defaultFeatureIds = new[] { "image_generation" }
                    } } } } });
                case "/webui/api/v1/chats/new":
                    return Ok(new { id = chatId });
                case "/webui/api/chat/completions":
                    Assert.Equal(1, ++posts);
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    Assert.True(body["stream"]!.GetValue<bool>());
                    Assert.Equal("scenebook:" + reply, body["session_id"]!.ToString());
                    Assert.False(body.ContainsKey("automation_id"));
                    Assert.False(body.ContainsKey("tools"));
                    Assert.Equal(["mem0", "scenebook"], body["filter_ids"]!.AsArray().Select(i => i!.ToString()));
                    Assert.Equal("wind", body["skill_ids"]![0]!.ToString());
                    Assert.Equal("buoy", body["tool_ids"]![0]!.ToString());
                    Assert.True(body["features"]!["web_search"]!.GetValue<bool>());
                    Assert.True(body["features"]!["image_generation"]!.GetValue<bool>());
                    using (var prompt = await callback!.PostAsJsonAsync("/api/prompt",
                        new { model = "agnes", chatId, sceneMode = "changes", sceneTurnId = user }))
                        prompt.EnsureSuccessStatusCode();
                    return Ok(new { status = true, run_ids = new[] { "run" }, chat_id = chatId });
                default:
                    Assert.Equal(Host + "/api/v1/chats/" + chatId, request.RequestUri.AbsoluteUri);
                    Assert.True(++reads <= 2);
                    var message = new
                    {
                        role = "assistant", parentId = user, done = reads == 2, content = "Hej",
                        error = outcome == "verify" ? "failed" : null,
                        output = new[] { new { type = "function_call", status = outcome == "approval" ? "pending" : "completed" } }
                    };
                    return Ok(new { chat = new { history = new { messages = new Dictionary<string, object> { [reply!] = message } } } });
            }
        });
        callback = client;
        await Connect(client);
        using var start = await client.PostAsJsonAsync(Api + "/start",
            new { scenario = "owl", model = "agnes", character = "a" });
        var data = (await start.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(outcome, data["state"]!.ToString());
        Assert.Equal(1, posts);
        Assert.Equal(outcome == "started" ? 2 : 1, reads);
        Assert.Equal(Host + "/c/" + chatId, data["url"]!.ToString());
    }

    private static string WithFolder => Story.Replace("\"name\":\"Uglen\"",
        "\"name\":\"Uglen\",\"useOpenWebUiFolder\":true");

    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(409)]
    public async Task PrivateFolderIsCreatedOnceOrReusedAfterAnotherClientCreatesIt(int createStatus)
    {
        using var server = new TestServer { InitialJson = WithFolder };
        var creates = 0;
        var lists = 0;
        var chats = 0;
        string? user = null, reply = null;
        HttpClient? callback = null;
        using var client = Client(server, async request =>
        {
            Assert.Equal("Bearer " + Secret, request.Headers.Authorization?.ToString());
            var body = request.Content is null ? null : await request.Content.ReadFromJsonAsync<JsonObject>();
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/webui/api/models":
                    return Ok(new { data = new[] { new { id = "agnes" } } });
                case "/webui/api/v1/folders/" when request.Method == HttpMethod.Get:
                    lists++;
                    var folders = new List<object>
                    {
                        new { id = "untitled", name = "" },
                        new { id = "sub", name = "Uglen", parent_id = "parent" },
                        new { id = "shared", name = "Uglen", owner_name = "Other", write_access = true },
                        new { id = "read-only", name = "Uglen", write_access = false }
                    };
                    if (creates > 0) folders.Add(new { id = "private", name = "UGLEN", write_access = true });
                    return Ok(folders);
                case "/webui/api/v1/folders/":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal(1, ++creates);
                    Assert.Equal("Uglen", body!["name"]!.ToString());
                    Assert.Null(body["parent_id"]);
                    return createStatus == 200 ? Ok(new { id = "private", name = "Uglen" })
                        : new HttpResponseMessage((HttpStatusCode)createStatus);
                case "/webui/api/v1/chats/new":
                    Assert.Equal("private", body!["folder_id"]!.ToString());
                    Assert.Null(body["chat"]!["folder_id"]);
                    Assert.Equal("Agnes · Uglen", body["chat"]!["title"]!.ToString());
                    chats++;
                    return Ok(new { id = Guid.NewGuid().ToString(), folder_id = "private" });
                case "/webui/api/chat/completions":
                    Assert.Equal("private", body!["folder_id"]!.ToString());
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    using (var prompt = await callback!.PostAsJsonAsync("/api/prompt",
                        new { model = "agnes", chatId = body["chat_id"]!.ToString(), sceneMode = "changes", sceneTurnId = user }))
                        prompt.EnsureSuccessStatusCode();
                    return Ok(new { });
                default:
                    Assert.StartsWith("/webui/api/v1/chats/", request.RequestUri.AbsolutePath);
                    return Ok(new { chat = new { history = new { messages = new Dictionary<string, object>
                    {
                        [reply!] = new { parentId = user, role = "assistant", done = true, content = "Hej!" }
                    } } } });
            }
        });
        callback = client;
        await Connect(client);
        var selection = new { scenario = "owl", model = "agnes", character = "a" };
        using var options = await client.PostAsJsonAsync(Api + "/options", selection);
        Assert.Equal("Uglen", (await options.Content.ReadFromJsonAsync<JsonObject>())!["folderName"]!.ToString());
        Assert.Equal((0, 0), (lists, creates));
        for (var start = 0; start < 2; start++)
        {
            using var result = await client.PostAsJsonAsync(Api + "/start", selection);
            Assert.Equal("started", (await result.Content.ReadFromJsonAsync<JsonObject>())!["state"]!.ToString());
        }
        Assert.Equal((1, 2), (creates, chats));
        Assert.Equal(createStatus == 200 ? 2 : 3, lists);
    }

    [Theory]
    [InlineData("forbidden", "folder")]
    [InlineData("ambiguous", "folder")]
    [InlineData("bad-create", "folder")]
    [InlineData("missing-id", "folder")]
    [InlineData("wrong-folder", "placement")]
    public async Task FolderErrorsNeverSendAnOpeningOrRetryInTheRoot(string failure, string expected)
    {
        using var server = new TestServer { InitialJson = WithFolder };
        var id = Guid.NewGuid().ToString();
        int creates = 0;
        using var client = Client(server, request =>
        {
            if (request.RequestUri!.AbsoluteUri == Host + "/api/models")
                return Task.FromResult(Ok(new { data = new[] { new { id = "agnes" } } }));
            if (request.RequestUri.AbsoluteUri == Host + "/api/v1/chats/new")
            {
                Assert.Equal("wrong-folder", failure);
                Assert.Equal(1, ++creates);
                return Task.FromResult(Ok(new { id, folder_id = "not-requested" }));
            }
            Assert.Equal(Host + "/api/v1/folders/", request.RequestUri.AbsoluteUri);
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(failure == "missing-id" ? Ok(new { name = "Uglen" }) :
                    new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(Secret) });
            return Task.FromResult(failure switch
            {
                "forbidden" => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(Secret) },
                "ambiguous" => Ok(new[] { new { name = "Uglen", id = "a" }, new { name = "uglen", id = "b" } }),
                "wrong-folder" => Ok(new[] { new { name = "Uglen", id = "private" } }),
                _ => Ok(Array.Empty<object>())
            });
        });
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/start",
            new { scenario = "owl", model = "agnes", character = "a" });
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.DoesNotContain(Secret, result.ToJsonString());
        Assert.Equal(expected, result["state"]!.ToString());
        Assert.Equal(expected == "placement" ? id : null, result["chatId"]?.ToString());
        Assert.Empty((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }

    [Fact]
    public async Task CaseAndDisplayNameMismatchesAreHintsOnlyAndNeverCreateAChat()
    {
        using var server = new TestServer { InitialJson = Story };
        using var client = Client(server, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Host + "/api/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer " + Secret, request.Headers.Authorization?.ToString());
            return Task.FromResult(Ok(new { data = new[]
            {
                new { id = "Agnes", name = "Agnes" }, new { id = "agnes-2", name = "Agnes 2" },
                new { id = "other", name = "fixed" }
            }}));
        });
        await Connect(client);
        using var options = await client.PostAsJsonAsync(Api + "/options", new { scenario = "owl" });
        var menu = (await options.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("agnes-2", Assert.Single(menu["choices"]!.AsArray())!["model"]!.GetValue<string>());
        Assert.Equal("Agnes", menu["unavailable"]![0]!["suggestion"]!.GetValue<string>());
        Assert.Equal("other", menu["unavailable"]![1]!["suggestion"]!.GetValue<string>());

        foreach (var model in new[] { "agnes", "fixed" })
        {
            using var start = await client.PostAsJsonAsync(Api + "/start",
                new { scenario = "owl", model, character = model == "fixed" ? "b" : "a" });
            var result = (await start.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("model", result["state"]!.GetValue<string>());
            Assert.Equal(model, result["model"]!.GetValue<string>());
            Assert.Null(result["chatId"]);
        }
        Assert.Empty((await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!);
    }

    [Theory]
    [InlineData(500, "models")]
    [InlineData(200, "model")]
    [InlineData(403, "model")]
    public async Task UnavailableModelListOrMissingBaseModelReportsTheCorrectStage(int status, string state)
    {
        using var server = new TestServer { InitialJson = Story };
        var id = Guid.NewGuid().ToString();
        int calls = 0;
        using var client = Client(server, request =>
        {
            var response = ++calls switch
            {
                1 => status == 200 ? Ok(new { data = new[] { new { id = "agnes" } } }) :
                    new HttpResponseMessage((HttpStatusCode)status),
                2 => Ok(new { id }),
                3 => new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = JsonContent.Create(new { detail = "Model not found", debug = Secret })
                },
                _ => throw new Exception("Unexpected retry")
            };
            return Task.FromResult(response);
        });
        await Connect(client);
        using var start = await client.PostAsJsonAsync(Api + "/start",
            new { scenario = "owl", model = "agnes", character = "a" });
        var result = (await start.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.DoesNotContain(Secret, result.ToJsonString());
        Assert.Equal(state, result["state"]!.GetValue<string>());
        Assert.Equal(status == 500 ? 1 : 3, calls);
        Assert.Equal(status == 500 ? 500 : 400, result["status"]!.GetValue<int>());
        Assert.Equal(status == 500 ? null : Host + "/c/" + id, result["url"]?.GetValue<string>());

        var debug = (await client.GetFromJsonAsync<JsonObject>("/api/admin/debug"))!;
        Assert.DoesNotContain(Secret, debug.ToJsonString());
        var entry = debug["calls"]![0]!["prompt"]!;
        Assert.Equal("agnes", entry["model"]!.GetValue<string>());
        Assert.Equal(state, entry["launchState"]!.GetValue<string>());
        Assert.Equal(status == 500 ? 500 : 400, entry["webUiStatus"]!.GetValue<int>());
        Assert.Equal(status == 500 ? null : id, entry["chatId"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("started", false)]
    [InlineData("started", true)]
    [InlineData("filter", false)]
    [InlineData("verify", false)]
    [InlineData("verify", true)]
    [InlineData("complete", false)]
    [InlineData("create", false)]
    public async Task StartBindsBeforeInletAndVerifiesSavedTurnWithoutRetrying(string expected, bool routine)
    {
        using var server = new TestServer { InitialJson = Story };
        const string model = "agnes-2";
        var chatId = Guid.NewGuid().ToString();
        string? scenario = routine ? null : "owl";
        string? replyId = null, userId = null;
        var calls = 0;
        HttpClient? callback = null;
        using var client = Client(server, async request =>
        {
            Assert.Equal("Bearer " + Secret, request.Headers.Authorization?.ToString());
            if (request.RequestUri!.AbsoluteUri == Host + "/api/models")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(0, calls);
                return Ok(new { data = new[] { new { id = model, info = new { meta = new
                {
                    toolIds = new[] { "inactive" }, defaultFeatureIds = new[] { "web_search" }
                } } } } });
            }
            if (request.RequestUri!.AbsoluteUri == Host + "/api/v1/folders/")
            {
                Assert.True(routine);
                Assert.Equal(HttpMethod.Get, request.Method);
                return Ok(new[] { new { id = "shared-routines", name = "Scenebook" } });
            }
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync());
            switch (++calls)
            {
                case 1:
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal(Host + "/api/v1/chats/new", request.RequestUri!.AbsoluteUri);
                    Assert.Equal(model, body!["chat"]!["models"]![0]!.GetValue<string>());
                    if (routine)
                    {
                        Assert.Equal("shared-routines", body["folder_id"]!.ToString());
                        return Ok(new { id = chatId, folder_id = "shared-routines" });
                    }
                    Assert.False(body.AsObject().ContainsKey("folder_id"));
                    return expected == "create" ? Ok(new { id = "../bad" }) : Ok(new { id = chatId });
                case 2:
                    Assert.Equal(Host + "/api/chat/completions", request.RequestUri!.AbsoluteUri);
                    Assert.Equal(chatId, body!["chat_id"]!.GetValue<string>());
                    Assert.Equal(model, body["model"]!.GetValue<string>());
                    Assert.Equal(routine ? "shared-routines" : null, body["folder_id"]?.ToString());
                    Assert.Equal("scenebook", body["filter_ids"]![0]!.GetValue<string>());
                    Assert.Equal("", body["user_message"]!["content"]!.GetValue<string>());
                    Assert.False(body["stream"]!.GetValue<bool>());
                    Assert.False(body.AsObject().ContainsKey("tool_ids"));
                    Assert.False(body.AsObject().ContainsKey("skill_ids"));
                    Assert.False(body.AsObject().ContainsKey("features"));
                    Assert.False(body.AsObject().ContainsKey("session_id"));
                    Assert.False(body.AsObject().ContainsKey("reasoning_effort"));
                    Assert.False(body.AsObject().ContainsKey("chat_template_kwargs"));
                    replyId = body["id"]!.GetValue<string>();
                    userId = body["user_message"]!["id"]!.GetValue<string>();
                    Assert.NotEqual(userId, replyId);
                    if (expected == "complete") return new HttpResponseMessage(HttpStatusCode.Forbidden);
                    if (expected != "filter")
                    {
                        using var prompt = await callback!.PostAsJsonAsync("/api/prompt", new
                        {
                            model, chatId, sceneMode = "changes", sceneTurnId = userId,
                            variables = new Dictionary<string, string> { ["{{USER_NAME}}"] = "Martin" }
                        });
                        var first = (await prompt.Content.ReadFromJsonAsync<PromptResponse>())!;
                        Assert.Equal("full", first.SceneUpdate);
                        Assert.Equal("Fast Martin", first.SystemPrompt);
                        Assert.Equal(scenario, first.Scenario);
                        Assert.Contains(routine ? "Syr." : "Et brev.", first.Context);
                        if (!routine) Assert.Contains("Regn.", first.Context);
                    }
                    return Ok(new { });
                default:
                    Assert.Equal(3, calls);
                    Assert.Equal(HttpMethod.Get, request.Method);
                    Assert.Equal(Host + "/api/v1/chats/" + chatId, request.RequestUri!.AbsoluteUri);
                    var output = new[] { new { type = expected == "verify" ? "reasoning" : "message",
                        content = new[] { new { type = "output_text", text = "Hej!" } } } };
                    var messages = new Dictionary<string, object> { [replyId!] = new
                    {
                        role = "assistant", parentId = userId, done = routine || expected != "verify",
                        content = routine ? "" : "Hej!", output
                    } };
                    return Ok(new { chat = new { history = new { messages } } });
            }
        });
        callback = client;
        await Connect(client);
        using var response = await client.PostAsJsonAsync(Api + "/start", new { model, character = "a", scenario, routineOnly = routine });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(expected, result["state"]!.GetValue<string>());
        Assert.Equal(expected == "create" ? 1 : expected == "complete" ? 2 : 3, calls);
        var chats = (await client.GetFromJsonAsync<ActiveScenario[]>("/api/admin/active"))!;
        if (expected == "create") Assert.Empty(chats);
        else
        {
            Assert.Equal(Host + "/c/" + chatId, result["url"]!.GetValue<string>());
            Assert.Equal(scenario, Assert.Single(chats).ScenarioId);
        }
    }
}
