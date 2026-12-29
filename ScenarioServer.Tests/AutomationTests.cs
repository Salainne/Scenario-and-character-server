using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class AutomationTests
{
    private const string Story = """
        {
          "timeZone":"UTC",
          "automation":{"enabled":true,"waitMinutes":10},
          "characters":{
            "a":{"name":"Agnes","systemPrompt":"Du er fyrmester.","automationPrompt":"Tal om vinden.",
                 "autoStart":true,"periods":[
                   {"name":"Arbejde","from":"09:00","to":"21:00","prompt":"Arbejd."},
                   {"name":"Fri","from":"17:00","to":"21:00","autoStart":true,"autoUpdate":true,
                    "weekdays":["monday"],"prompt":"Hvil dig."}
                 ]},
            "b":{"systemPrompt":"Birk","periods":[],"default":{"prompt":"Sov.","autoStart":true}}
          },
          "models":{"agnes":{"character":"a"},"fixed":{"character":"a","scenario":"manual"},"birk":{"character":"b"}},
          "scenarios":{
            "inn":{"prompt":"På kroen.","chance":20,"autoUpdate":true,"weekdays":["monday"],
                   "participants":{"a":{"from":"18:00","to":"21:00"}}},
            "manual":{"prompt":"Manuelt.","chance":0,"autoUpdate":true,"participants":{"a":{}}},
            "ignored":{"prompt":"Kun bruger.","participants":{"a":{}}},
            "closed":{"prompt":"Lukket.","enabled":false,"autoUpdate":true,"participants":{"a":{}}}
          }
        }
        """;
    private static readonly DateTime Monday = new(2026, 12, 21, 18, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("chance", -1)]
    [InlineData("chance", 101)]
    [InlineData("intervalMinutes", 0)]
    [InlineData("waitMinutes", 0)]
    [InlineData("waitMinutes", 181)]
    [InlineData("waitMinutes", 1441)]
    public void InvalidSettingsAreRejected(string property, int value)
    {
        var story = JsonNode.Parse(Story)!;
        story["automation"]![property] = value;
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(story.ToJsonString()));
    }

    [Fact]
    public void StartHonoursBothOptInsTimeDayChanceFixedBindingAndOverlap()
    {
        var catalog = Catalog.Parse(Story);
        static ScenarioLauncher.Selection? Draw(Catalog c, DateTime at, int ticket) =>
            AutomationService.ChooseStart(c, [], at, n => n == 1 ? 0 : ticket);
        Assert.Null(Draw(catalog, Monday.AddHours(-2), 0));
        Assert.Null(Draw(catalog, Monday.AddDays(1), 0));
        Assert.Null(Draw(catalog, Monday.AddHours(3), 0));
        Assert.True(Draw(catalog, Monday.AddHours(-1), 0)!.RoutineOnly);
        Assert.Equal("inn", Draw(catalog, Monday, 19)!.Scenario);
        var routine = Draw(catalog, Monday, 20)!;
        Assert.True(routine.RoutineOnly);
        Assert.Equal("agnes", routine.Model);
        var date = DateOnly.FromDateTime(Monday);
        var time = TimeOnly.FromDateTime(Monday);
        var opening = Prompts.BuildOpening(catalog, "agnes", null, date, time, null, "one", Monday,
            true, out var period, autoStart: true);
        Assert.Equal("Fri", period!.Name);
        Assert.Equal("Fri. Hvil dig.", opening.Scene.Prompt);
        Assert.True(opening.AutoUpdate);
        Assert.True(opening.StartedAutomatically);
        Assert.Null(AutomationService.ChooseStart(catalog, [opening with { AutoUpdate = false }], Monday, _ => 0));
        Assert.NotNull(AutomationService.ChooseStart(catalog,
            [opening with { AutoUpdate = false, StartedAutomatically = false }], Monday, _ => 0));
        Assert.False(AutomationService.CanStart(catalog, routine, Monday, [opening]));
        Assert.Contains(Prompts.StartChances(catalog, "a", date, time), entry => entry.Scenario == "ignored");
        catalog.Characters["a"] = catalog.Characters["a"] with { AutoStartModel = "fixed" };
        Assert.Null(Draw(catalog, Monday, 0));
        catalog.Characters["a"] = catalog.Characters["a"] with { AutoStart = false, AutoStartModel = null };
        Assert.Null(Draw(catalog, Monday, 0));
    }

    [Fact]
    public void DefaultOnlyAppliesInGapsAndEligibleTemplatesShareExcessTickets()
    {
        var story = JsonNode.Parse(Story)!;
        story["characters"]!["a"]!["default"] = new JsonObject { ["prompt"] = "Hvile", ["autoStart"] = true };
        story["scenarios"]!["inn"]!["chance"] = 100;
        story["scenarios"]!["ignored"]!["autoUpdate"] = true;
        var catalog = Catalog.Parse(story.ToJsonString());
        Assert.Null(AutomationService.ChooseStart(catalog, [], Monday.AddHours(-3), _ => 0));
        Assert.NotNull(AutomationService.ChooseStart(catalog, [], Monday.AddHours(4), _ => 0));
        Assert.Equal("inn", AutomationService.ChooseStart(catalog, [], Monday, n => n == 200 ? 99 : 0)!.Scenario);
        Assert.Equal("ignored", AutomationService.ChooseStart(catalog, [], Monday, n => n - 1)!.Scenario);
    }

    [Fact]
    public void ReadOnlyTheCurrentBranchSkipReasoningAndCheckCompletionTime()
    {
        var item = new ActiveScenario("chat", "agnes", "a", null, new Scenario("start"), Monday, "Test");
        var root = JsonNode.Parse("""
            {"chat":{"history":{"currentId":"bot","messages":{
              "bot":{"role":"assistant","done":true,"parentId":"trigger","model":"agnes","output":[
                {"type":"reasoning","content":[{"text":"Private"}]},
                {"type":"message","content":[{"type":"output_text","text":"Hør vinden!"}]}]},
              "trigger":{"role":"user","content":"","parentId":"previous"},
              "previous":{"role":"assistant","content":"Stille."}
            }}}}
            """)!;
        var last = root["chat"]!["history"]!["messages"]!["bot"]!;
        DateTimeOffset cutoff = Monday;
        ChatTail? Read() => ChatTail.Read(JsonSerializer.SerializeToElement(root), item, cutoff);
        last["timestamp"] = cutoff.AddMinutes(-1).ToUnixTimeMilliseconds();
        var tail = Read()!;
        Assert.Equal(["Stille.", "", "Hør vinden!"], tail.History.Select(m => m.Content));
        last["meta"] = new JsonObject { ["response_ended_at"] = cutoff.ToUnixTimeSeconds() + 0.5 };
        Assert.Null(Read());
        last["meta"] = null;
        last["model"] = "birk";
        Assert.Null(Read());
        last["model"] = "agnes";
        last["done"] = false;
        Assert.Null(Read());
        last["done"] = true;
        root["archived"] = true;
        Assert.Null(Read());
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = Monday;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Remote : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, Task<HttpResponseMessage>> SendRequest { get; set; } =
            _ => throw new InvalidOperationException("Unexpected HTTP request");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            SendRequest(request);
    }

    private sealed class Harness : IDisposable
    {
        private readonly TestServer _server;
        internal readonly Clock Clock = new();
        internal readonly Remote Remote = new();
        internal readonly HttpClient Client;
        internal readonly ActiveScenarios Chats;
        private readonly AutomationService _worker;
        internal Harness(string story = Story)
        {
            _server = new TestServer { InitialJson = story };
            var app = _server.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                services.AddSingleton<TimeProvider>(Clock);
                services.AddHttpClient("OpenWebUI").ConfigurePrimaryHttpMessageHandler(() => Remote);
            }));
            Client = app.CreateClient();
            Client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
            Client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
            Client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
            Chats = app.Services.GetRequiredService<ActiveScenarios>();
            _worker = app.Services.GetRequiredService<AutomationService>();
            app.Services.GetRequiredService<OpenWebUiConnection>()
                .Save(new("https://example.invalid", "test-token", "scenebook"));
        }

        internal async Task<string?> Run(Func<int, int>? draw = null) =>
            (await _worker.RunOnceAsync(draw ?? (_ => 0), CancellationToken.None)).Result;

        internal async Task<ActiveScenario> Start(string scene = "inn")
        {
            var id = Guid.NewGuid().ToString();
            using var response = await Client.PostAsJsonAsync("/api/prompt",
                new { model = "agnes", chatId = id, sceneMode = "changes", scenario = scene, sceneTurnId = "initial" });
            response.EnsureSuccessStatusCode();
            return Chats.Find(id)!;
        }

        internal void Edit(ActiveScenario item, bool enabled, bool archive = false) =>
            Chats.Update(item.Id, new(item.Revision, item.Title, item.Scene.Prompt, "Manuel note.", AutoUpdate: enabled), archive);

        public void Dispose()
        {
            Client.Dispose();
            _server.Dispose();
        }
    }

    private static HttpResponseMessage Ok(object response) => new() { Content = JsonContent.Create(response) };

    private static HttpResponseMessage History(string current = "last") => Ok(new
    {
        chat = new
        {
            history = new
            {
                currentId = current,
                messages = new
                {
                    unseen = new { role = "assistant", content = "Anden gren" },
                    user = new { role = "user", content = "Hvor er du?" },
                    last = new { role = "assistant", model = "agnes", done = true, parentId = "user", content = "Her." }
                }
            }
        }
    });

    private static HttpResponseMessage Reply(string user, string reply) => Ok(new
    {
        chat = new { history = new { currentId = reply, messages = new Dictionary<string, object>
        {
            [reply] = new { role = "assistant", parentId = user, done = true, content = "Hov!" }
        } } }
    });

    private static HttpResponseMessage Plan(string note) => Ok(new { choices = new[] { new { message = new { content = note } } } });

    private static async Task SendPrompt(Harness h, string chatId, string? turnId)
    {
        using var response = await h.Client.PostAsJsonAsync("/api/prompt",
            new { model = "agnes", chatId, sceneMode = turnId is null ? null : "changes", sceneTurnId = turnId });
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task CommandsRequireTheCorrectKeyChatAndModelAndNeverCreateAStory()
    {
        using var h = new Harness();
        var item = await h.Start();
        var command = new ScenarioCommand(item.ChatId, item.Model, "/endscenario");
        async Task<HttpStatusCode> Send(ScenarioCommand body)
        {
            using var response = await h.Client.PostAsJsonAsync("/api/command", body);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.NotFound, await Send(command with { ChatId = "missing" }));
        Assert.Equal(HttpStatusCode.Conflict, await Send(command with { Model = "birk" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(command with { Minutes = 10 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(command with { Command = "/unknown" }));
        foreach (var duration in new int?[] { null, 0, -1, 525601 })
            Assert.Equal(HttpStatusCode.BadRequest, await Send(command with { Command = "/pause", Minutes = duration }));
        h.Client.DefaultRequestHeaders.Remove("X-Api-Key");
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(command));
        Assert.Equal(item.Revision, Assert.Single(h.Chats.List()).Revision);
        Assert.Empty(h.Chats.ListArchive());
    }

    private static async Task<string> Command(Harness h, ActiveScenario item, string command, int? minutes = null,
        string? turnId = null)
    {
        using var result = await h.Client.PostAsJsonAsync("/api/command",
            new ScenarioCommand(item.ChatId, item.Model, command, minutes, turnId));
        result.EnsureSuccessStatusCode();
        return (await result.Content.ReadFromJsonAsync<JsonObject>())!["message"]!.ToString();
    }

    [Fact]
    public async Task ExpiredChatCannotStartAFollowUpWhileWaitingForTheArchiveWorker()
    {
        using var h = new Harness();
        var item = await h.Start();
        Assert.True(item.AutoUpdate);
        h.Clock.Now = item.AutoArchiveAt!.Value;
        Assert.Equal("waiting", await h.Run());
        Assert.False(h.Chats.BeginTurn(item, "For sent.", "u", "a"));
        Assert.Equal(item.LastActivityAt, h.Chats.Find(item.ChatId)!.LastActivityAt);
    }

    [Fact]
    public async Task PauseSurvivesReadsUserRepliesAndRetriesAndBlocksAutomaticStartsUntilDue()
    {
        using var h = new Harness();
        var item = await h.Start();
        var initial = h.Clock.Now;
        Assert.Contains("20:30", await Command(h, item, "/pause", 120, "turn-pause"));
        var paused = h.Chats.Find(item.ChatId)!;
        Assert.True(paused.AutoUpdate);
        Assert.Equal(initial.AddHours(2), paused.AutomationPausedUntil);
        Assert.False(h.Chats.BeginTurn(item, "For sent.", "u", "a"));
        h.Clock.Now = initial.AddMinutes(15);
        await SendPrompt(h, item.ChatId, "new-user-turn");
        await Command(h, item, "/pause", 120, "turn-pause");
        Assert.Equal(initial.AddHours(2), h.Chats.Find(item.ChatId)!.AutomationPausedUntil);
        h.Clock.Now = initial.AddMinutes(119);
        Assert.Equal("waiting", await h.Run());
        Assert.Contains("20:30", await Command(h, item, "/status"));
        Assert.Equal(initial.AddMinutes(15), h.Chats.Find(item.ChatId)!.LastActivityAt);
        var triggers = SimulateWebUi(h);
        h.Clock.Now = initial.AddMinutes(120);
        Assert.Equal("updated", await h.Run());
        Assert.Single(triggers);
        Assert.DoesNotContain("pause", await Command(h, item, "/status"));
    }

    [Fact]
    public async Task StopStartAndEndAffectOnlyThisChatAndArchiveOnce()
    {
        using var h = new Harness();
        var item = await h.Start();
        var other = await h.Start();
        Assert.Contains("Agnes", await Command(h, item, "/status"));
        await Command(h, item, "/stopautomation");
        Assert.False(h.Chats.Find(item.ChatId)!.AutoUpdate);
        Assert.True(h.Chats.Find(other.ChatId)!.AutoUpdate);
        using var rejected = await h.Client.PostAsJsonAsync("/api/command",
            new ScenarioCommand(item.ChatId, item.Model, "/pause", 10));
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        await Command(h, item, "/startautomation");
        Assert.True(h.Chats.Find(item.ChatId)!.AutoUpdate);
        await Command(h, item, "/pause", 120);
        await Command(h, item, "/startautomation");
        Assert.Null(h.Chats.Find(item.ChatId)!.AutomationPausedUntil);
        Assert.Contains("arkiveret", await Command(h, item, "/endscenario", turnId: "end-turn"));
        using var replay = await h.Client.PostAsJsonAsync("/api/command",
            new ScenarioCommand(item.ChatId, item.Model, "/endscenario"));
        Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
        Assert.Equal(item.ChatId, Assert.Single(h.Chats.ListArchive()).ChatId);
        Assert.Equal(other.Revision, Assert.Single(h.Chats.List()).Revision);
        await SendPrompt(h, item.ChatId, "new-message");
        Assert.NotEqual(item.Revision, h.Chats.Find(item.ChatId)!.Revision);
        await Command(h, item, "/endscenario", turnId: "end-turn");
        Assert.NotNull(h.Chats.Find(item.ChatId));
        Assert.Single(h.Chats.ListArchive());
    }

    [Fact]
    public void ThePlannerSkipsNarratorTurnsButContinuesTheVisibleBranch()
    {
        var item = new ActiveScenario("chat", "agnes", "a", null, new Scenario("start"), Monday, "Test");
        var root = JsonNode.Parse("""
            {"chat":{"history":{"currentId":"tip","messages":{
              "tip":{"role":"assistant","parentId":"pause","model":"agnes","content":"","done":true,
                "statusHistory":[{"action":"scenebook_command","description":"Fortælleren · pause"}]},
              "pause":{"role":"user","parentId":"status","content":"/pause 2h"},
              "status":{"role":"assistant","parentId":"query","content":"","done":true},
              "query":{"role":"user","parentId":"bot","content":"/status"},
              "bot":{"role":"assistant","parentId":"ask","content":"Her.","done":true,"model":"agnes"},
              "ask":{"role":"user","content":"Hvor er du?"}
            }}}}
            """)!;
        ChatTail? Read() => ChatTail.Read(JsonSerializer.SerializeToElement(root), item, Monday);
        var tail = Read()!;
        Assert.Equal("tip", tail.ParentId);
        Assert.Equal(["Hvor er du?", "Her."], tail.History.Select(m => m.Content));
        root["chat"]!["history"]!["messages"]!["pause"]!["content"] = "Sig /pause 2h";
        Assert.Null(Read());
    }

    private static List<string> SimulateWebUi(Harness h)
    {
        var triggers = new List<string>();
        string? pending = null;
        var count = 0;
        h.Remote.SendRequest = async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/models": return Ok(new { data = new[] { new { id = "agnes" } } });
                case "/api/v1/chats/new": return Ok(new { id = Guid.NewGuid().ToString() });
                case "/api/chat/completions":
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    if (!body.ContainsKey("chat_id")) return Plan($"Vind {++count}.");
                    var user = body["user_message"]!["id"]!.ToString();
                    triggers.Add(user);
                    pending = body["id"]!.ToString();
                    await SendPrompt(h, body["chat_id"]!.ToString(), user);
                    return Ok(new { });
                default:
                    Assert.Equal(HttpMethod.Get, request.Method);
                    if (pending is null) return History();
                    var result = Reply(triggers[^1], pending);
                    pending = null;
                    return result;
            }
        };
        return triggers;
    }

    [Theory]
    [InlineData(1, "1,15,30,60,180")]
    [InlineData(15, "15,30,60,180")]
    [InlineData(20, "20,30,60,180")]
    [InlineData(30, "30,60,180")]
    [InlineData(60, "60,180")]
    [InlineData(90, "90,180")]
    [InlineData(180, "180")]
    public async Task FinalConfirmedFollowUpStopsTheSeriesAndReleasesTheCharacter(int first, string expected)
    {
        var story = JsonNode.Parse(Story)!;
        story["automation"]!["waitMinutes"] = first;
        // The second lottery takes place a week later, while this story is still open.
        story["timeouts"] = new JsonObject { ["archiveAfterInactiveMinutes"] = 8 * 24 * 60 };
        using var h = new Harness(story.ToJsonString());
        var turns = SimulateWebUi(h);
        Assert.Equal("started", await h.Run());
        var item = Assert.Single(h.Chats.List());
        Assert.True(item.StartedAutomatically);
        Assert.Equal(0, item.LastFollowUpWaitMinutes);

        var sent = 1;
        foreach (var wait in expected.Split(',').Select(int.Parse))
        {
            h.Clock.Now = h.Clock.Now.AddMinutes(wait).AddSeconds(-1);
            Assert.Equal("waiting", await h.Run());
            h.Clock.Now = h.Clock.Now.AddSeconds(1);
            Assert.Equal("skipped", await h.Run(_ => 99));
            Assert.Equal(sent, turns.Count);
            Assert.Equal("updated", await h.Run());
            Assert.Equal(++sent, turns.Count);

            // List reads the active chat back from the persisted JSON after each round.
            item = Assert.Single(h.Chats.List());
            Assert.Equal(wait, item.LastFollowUpWaitMinutes);
            Assert.Equal(wait < 180, item.AutoUpdate);
            Assert.Equal(h.Clock.Now, item.LastActivityAt);
        }
        Assert.True(item.FollowUpsStopped);
        Assert.Empty(h.Chats.ListArchive());
        await SendPrompt(h, item.ChatId, "I came back");
        Assert.False(h.Chats.Find(item.ChatId)!.AutoUpdate);

        // A later lottery can pick Agnes again without archiving the original story.
        h.Clock.Now = Monday.AddDays(7);
        Assert.Equal("started", await h.Run());
        Assert.Equal(sent + 1, turns.Count);
        Assert.Equal(2, h.Chats.List().Length);
        Assert.True(h.Chats.Find(item.ChatId)!.FollowUpsStopped);
        Assert.False(Assert.Single(h.Chats.List(), x => x.ChatId != item.ChatId).FollowUpsStopped);

        h.Edit(h.Chats.Find(item.ChatId)!, true);
        var resumed = h.Chats.Find(item.ChatId)!;
        Assert.True(resumed.AutoUpdate);
        Assert.Equal(0, resumed.LastFollowUpWaitMinutes);
    }

    [Fact]
    public async Task NewUserTurnRestartsFirstWaitButReplaysAdministrationAndPlainRequestsDoNot()
    {
        using var h = new Harness(Story.Replace("\"waitMinutes\":10", "\"waitMinutes\":15"));
        var item = await h.Start();
        var triggers = SimulateWebUi(h);
        h.Clock.Now = h.Clock.Now.AddMinutes(15);
        Assert.Equal("updated", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(30);
        Assert.Equal("updated", await h.Run());
        await SendPrompt(h, item.ChatId, triggers[0]);
        await SendPrompt(h, item.ChatId, "initial");
        await SendPrompt(h, item.ChatId, null);
        h.Edit(h.Chats.Find(item.ChatId)!, true);
        Assert.Equal(30, h.Chats.Find(item.ChatId)!.LastFollowUpWaitMinutes);
        h.Clock.Now = h.Clock.Now.AddMinutes(29);
        Assert.Equal("waiting", await h.Run());

        await SendPrompt(h, item.ChatId, "real-user-reply");
        Assert.Equal(0, h.Chats.Find(item.ChatId)!.LastFollowUpWaitMinutes);
        h.Clock.Now = h.Clock.Now.AddMinutes(14);
        Assert.Equal("waiting", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(1);
        Assert.Equal("updated", await h.Run());
        Assert.Equal(15, h.Chats.Find(item.ChatId)!.LastFollowUpWaitMinutes);
        h.Edit(h.Chats.Find(item.ChatId)!, false);
        await SendPrompt(h, item.ChatId, "new-message");
        Assert.False(h.Chats.Find(item.ChatId)!.AutoUpdate);
    }

    [Fact]
    public async Task DisabledAndMissedRoundsDoNotTouchOpenWebUi()
    {
        using var off = new Harness(Story.Replace("\"enabled\":true", "\"enabled\":false"));
        Assert.Equal("off", await off.Run(_ => throw new Exception("Unexpected draw")));
        using var on = new Harness();
        Assert.Equal("skipped", await on.Run(n => { Assert.Equal(100, n); return 33; }));
        Assert.Empty(on.Chats.List());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoStartAndFollowUpReadCurrentModelToolsButNeverEnableThemInThePlanner(bool separatePlanner)
    {
        var story = JsonNode.Parse(Story)!;
        story["models"]!["agnes"]!["useModelTools"] = true;
        if (separatePlanner) story["automation"]!["plannerModel"] = "planner";
        using var h = new Harness(story.ToJsonString());
        var id = Guid.NewGuid().ToString();
        int lookups = 0, turns = 0, plans = 0;
        string? user = null, reply = null;
        h.Remote.SendRequest = async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/models":
                    var tool = ++lookups == 1 ? "tides" : "wind";
                    return Ok(new { data = new object[]
                    {
                        new { id = "planner", info = new { meta = new { toolIds = new[] { "wrong" } } } },
                        new { id = "agnes", info = new { meta = new
                        {
                            toolIds = new[] { tool }, defaultFeatureIds = new[] { "web_search" },
                            skillIds = new[] { "sailing" }, defaultFilterIds = new[] { "mem0" }
                        } } }
                    } });
                case "/api/v1/chats/new":
                    return Ok(new { id });
                case "/api/chat/completions":
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    if (!body.ContainsKey("chat_id"))
                    {
                        plans++;
                        Assert.Equal(separatePlanner ? "planner" : "agnes", body["model"]!.ToString());
                        foreach (var field in new[] { "tool_ids", "skill_ids", "filter_ids", "features", "session_id" })
                            Assert.False(body.ContainsKey(field));
                        return Plan("Vinden vender.");
                    }
                    Assert.Equal("agnes", body["model"]!.ToString());
                    Assert.Equal(++turns == 1 ? "tides" : "wind", Assert.Single(body["tool_ids"]!.AsArray())!.ToString());
                    Assert.Equal(["mem0", "scenebook"], body["filter_ids"]!.AsArray().Select(i => i!.ToString()));
                    Assert.True(body["features"]!["web_search"]!.GetValue<bool>());
                    Assert.Equal("sailing", body["skill_ids"]![0]!.ToString());
                    Assert.True(body["stream"]!.GetValue<bool>());
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    Assert.Equal("scenebook:" + reply, body["session_id"]!.ToString());
                    if (turns == 2) Assert.Equal("ask", body["params"]!["tool_approval_mode"]!.ToString());
                    await SendPrompt(h, id, user);
                    return Ok(new { status = true });
                default:
                    Assert.Equal("/api/v1/chats/" + id, request.RequestUri.AbsolutePath);
                    if (reply is null)
                    {
                        var chat = (await History().Content.ReadFromJsonAsync<JsonObject>())!;
                        chat["chat"]!["params"] = new JsonObject { ["tool_approval_mode"] = "ask" };
                        return Ok(chat);
                    }
                    var result = Reply(user!, reply);
                    reply = null;
                    return result;
            }
        };
        Assert.Equal("started", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(10);
        Assert.Equal("updated", await h.Run());
        Assert.Equal((2, 2, 1), (lookups, turns, plans));
        Assert.Equal("Vinden vender.", h.Chats.Find(id)!.Notes);
    }

    [Fact]
    public async Task FollowUpWithAnUnavailableToolListSkipsPlanningAndLeavesTheStoryAlone()
    {
        var story = JsonNode.Parse(Story)!;
        story["models"]!["agnes"]!["useModelTools"] = true;
        using var h = new Harness(story.ToJsonString());
        var item = await h.Start();
        h.Clock.Now = h.Clock.Now.AddMinutes(11);
        h.Remote.SendRequest = request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(request.RequestUri!.AbsolutePath == "/api/models"
                ? new HttpResponseMessage(HttpStatusCode.Forbidden) : History());
        };
        Assert.Equal("models", await h.Run());
        var saved = Assert.Single(h.Chats.List());
        Assert.Equal(item.Revision, saved.Revision);
        Assert.Equal(item.LastActivityAt, saved.LastActivityAt);
        Assert.Equal(0, saved.LastFollowUpWaitMinutes);
    }

    [Theory]
    [InlineData(true, "Scenebook")]
    [InlineData(false, "Havnekroen")]
    public async Task AutomaticStartsChooseTheRoutineOrTemplateFolder(bool routine, string expectedName)
    {
        var story = JsonNode.Parse(Story)!;
        var inn = story["scenarios"]!["inn"]!;
        inn["name"] = "Havnekroen";
        inn["useOpenWebUiFolder"] = true;
        inn["chance"] = routine ? 0 : 100;
        using var h = new Harness(story.ToJsonString());
        var id = Guid.NewGuid().ToString();
        string? user = null, reply = null;
        var folders = 0;
        h.Remote.SendRequest = async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/models": return Ok(new { data = new[] { new { id = "agnes" } } });
                case "/api/v1/folders/":
                    if (request.Method == HttpMethod.Get) return Ok(Array.Empty<object>());
                    Assert.Equal(1, ++folders);
                    var folder = await request.Content!.ReadFromJsonAsync<JsonObject>();
                    Assert.Equal(expectedName, folder!["name"]!.ToString());
                    return Ok(new { id = "target", name = expectedName });
                case "/api/v1/chats/new":
                    var chat = await request.Content!.ReadFromJsonAsync<JsonObject>();
                    Assert.Equal("target", chat!["folder_id"]!.ToString());
                    return Ok(new { id, folder_id = "target" });
                case "/api/chat/completions":
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    Assert.Equal("target", body["folder_id"]!.ToString());
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    await SendPrompt(h, id, user);
                    return Ok(new { });
                default:
                    Assert.Equal("/api/v1/chats/" + id, request.RequestUri.AbsolutePath);
                    return Reply(user!, reply!);
            }
        };
        Assert.Equal("started", await h.Run());
        Assert.Equal(1, folders);
        var saved = Assert.Single(h.Chats.List());
        Assert.True(saved.StartedAutomatically);
        Assert.Equal(routine ? null : "inn", saved.ScenarioId);
    }

    [Fact]
    public async Task FolderLookupDoesNotLetAnAutomaticStartOutliveItsTimeWindow()
    {
        var story = JsonNode.Parse(Story)!;
        story["scenarios"]!["inn"]!["useOpenWebUiFolder"] = true;
        using var h = new Harness(story.ToJsonString());
        var lookups = 0;
        h.Remote.SendRequest = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/models")
                return Task.FromResult(Ok(new { data = new[] { new { id = "agnes" } } }));
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/v1/folders/", request.RequestUri.AbsolutePath);
            lookups++;
            h.Clock.Now = h.Clock.Now.AddHours(3);
            return Task.FromResult(Ok(new[] { new { name = "inn", id = "private" } }));
        };
        Assert.Equal("changed", await h.Run());
        Assert.Equal(1, lookups);
        Assert.Empty(h.Chats.List());
    }

    [Fact]
    public async Task MissedRoutineNeverContactsOpenWebUiOrFallsBackToAnotherStart()
    {
        var story = JsonNode.Parse(Story)!;
        story["automation"]!["chance"] = 10;
        story["scenarios"]!["inn"]!["chance"] = 0;
        var actor = story["characters"]!["a"]!;
        actor["periods"]![1]!["chance"] = 2;
        actor["default"] = new JsonObject { ["prompt"] = "Fri.", ["autoStart"] = true };
        using var h = new Harness(story.ToJsonString());
        // The global roll (9) passes, the routine roll (2) just misses. No remote handler is installed.
        var rolls = new Queue<int>([9, 0, 0, 2]);
        Assert.Equal("none", await h.Run(_ => rolls.Dequeue()));
        Assert.Empty(rolls);
        Assert.Empty(h.Chats.List());
        Assert.Equal("skipped", await h.Run(_ => 10));
    }

    [Fact]
    public async Task AutomaticStartUsesNormalOpeningAndStopsWhileChatWaits()
    {
        using var h = new Harness();
        var id = Guid.NewGuid().ToString();
        string? user = null, reply = null;
        h.Remote.SendRequest = async request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/models": return Ok(new { data = new[] { new { id = "agnes" } } });
                case "/api/v1/chats/new": return Ok(new { id });
                case "/api/chat/completions":
                    var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
                    Assert.Null(body["parent_id"]);
                    user = body["user_message"]!["id"]!.ToString();
                    reply = body["id"]!.ToString();
                    using (var response = await h.Client.PostAsJsonAsync("/api/prompt",
                        new { model = "agnes", chatId = id, sceneMode = "changes", sceneTurnId = user }))
                        response.EnsureSuccessStatusCode();
                    return Ok(new { });
                default:
                    Assert.Equal("/api/v1/chats/" + id, request.RequestUri.AbsolutePath);
                    return Reply(user!, reply!);
            }
        };
        Assert.Equal("started", await h.Run());
        var item = Assert.Single(h.Chats.List());
        Assert.Equal("inn", item.ScenarioId);
        Assert.True(item.AutoUpdate);
        Assert.Null(item.Opening!.Activity);
        Assert.Equal("waiting", await h.Run());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyOneEligibleChatGetsItsOwnTurnAndCanRepeatAfterWaiting(bool usePlanner)
    {
        using var h = new Harness(usePlanner ? Story.Replace("\"waitMinutes\"", "\"plannerModel\":\"planner\",\"waitMinutes\"") : Story);
        var other = await h.Start();
        var chosen = await h.Start();
        h.Edit(chosen, true);
        h.Edit(await h.Start(), false);
        h.Edit(await h.Start("ignored"), true);
        h.Edit(await h.Start(), true, archive: true);
        h.Clock.Now = h.Clock.Now.AddMinutes(9);
        Assert.Equal("waiting", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(1);

        var calls = 0;
        var count = 0;
        string? user = null, reply = null;
        h.Remote.SendRequest = async request =>
        {
            calls++;
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/chats/" + chosen.ChatId, request.RequestUri!.AbsolutePath);
                if (reply is null) return History();
                var result = Reply(user!, reply);
                reply = null;
                return result;
            }
            Assert.Equal("/api/chat/completions", request.RequestUri!.AbsolutePath);
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            var messages = body["messages"]!.AsArray();
            if (!body.ContainsKey("chat_id"))
            {
                Assert.Equal(usePlanner ? "planner" : "agnes", body["model"]!.ToString());
                Assert.False(body.ContainsKey("parent_id"));
                Assert.Equal("1", body["variables"]!["{{SCENEBOOK_WRITING}}"]!.ToString());
                Assert.Contains("Tal om vinden.", messages[0]!["content"]!.ToString());
                var material = JsonNode.Parse(messages[1]!["content"]!.ToString())!;
                Assert.Equal(2, material["messages"]!.AsArray().Count);
                Assert.Equal("Hvor er du?", material["messages"]![0]!["content"]!.ToString());
                Assert.DoesNotContain("Anden gren", material.ToString());
                return Plan($"Vind {++count}.");
            }

            Assert.Equal("agnes", body["model"]!.ToString());
            Assert.Equal("scenebook", body["filter_ids"]![0]!.ToString());
            Assert.Equal("last", body["parent_id"]!.ToString());
            Assert.Equal("last", body["user_message"]!["parentId"]!.ToString());
            Assert.Equal("", body["user_message"]!["content"]!.ToString());
            Assert.Equal("Her.", messages[1]!["content"]!.ToString());
            user = body["user_message"]!["id"]!.ToString();
            reply = body["id"]!.ToString();
            using var response = await h.Client.PostAsJsonAsync("/api/prompt", new
            {
                model = "agnes", chatId = chosen.ChatId, sceneMode = "changes", sceneTurnId = user
            });
            var prompt = (await response.Content.ReadFromJsonAsync<PromptResponse>())!;
            Assert.Equal("changes", prompt.SceneUpdate);
            Assert.Equal($"[Seneste udvikling]\nManuel note.\n\nVind {count}.", prompt.Context);
            Assert.DoesNotContain($"Vind {count}.", h.Chats.Find(chosen.ChatId)!.Notes);
            return Ok(new { });
        };
        var index = Array.FindIndex(h.Chats.List().Where(i => i.AutoUpdate && i.ScenarioId == "inn").ToArray(),
            i => i.ChatId == chosen.ChatId);
        Assert.Equal("updated", await h.Run(n => n == 2 ? index : 0));
        Assert.Equal(5, calls);
        Assert.Equal("Manuel note.\n\nVind 1.", h.Chats.Find(chosen.ChatId)!.Notes);
        Assert.Equal(other.Revision, h.Chats.Find(other.ChatId)!.Revision);
        h.Edit(other, false);
        Assert.Equal("waiting", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(14);
        Assert.Equal("waiting", await h.Run());
        h.Clock.Now = h.Clock.Now.AddMinutes(1);
        Assert.Equal("updated", await h.Run());
        Assert.Equal("Manuel note.\n\nVind 2.", h.Chats.Find(chosen.ChatId)!.Notes);
        Assert.Equal(h.Clock.Now, h.Chats.Find(chosen.ChatId)!.LastActivityAt);
    }

    [Fact]
    public async Task EachChatHasItsOwnWaitEvenWithTheSameCharacter()
    {
        using var h = new Harness(Story.Replace("\"waitMinutes\":10", "\"waitMinutes\":15"));
        SimulateWebUi(h);
        var first = await h.Start();
        h.Clock.Now = h.Clock.Now.AddMinutes(15);
        Assert.Equal("updated", await h.Run());
        var second = await h.Start();
        h.Clock.Now = h.Clock.Now.AddMinutes(15);
        Assert.Equal("updated", await h.Run(n =>
        {
            Assert.True(n is 1 or 100);
            return 0;
        }));
        Assert.Equal(15, h.Chats.Find(first.ChatId)!.LastFollowUpWaitMinutes);
        Assert.Equal(15, h.Chats.Find(second.ChatId)!.LastFollowUpWaitMinutes);
        await SendPrompt(h, second.ChatId, "reply");
        Assert.Equal(15, h.Chats.Find(first.ChatId)!.LastFollowUpWaitMinutes);
        Assert.Equal(0, h.Chats.Find(second.ChatId)!.LastFollowUpWaitMinutes);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(180)]
    public async Task RejectedCompletionDiscardsStagedNoteAndReleasesNextRound(int wait)
    {
        using var h = new Harness(Story.Replace("\"waitMinutes\":10", $"\"waitMinutes\":{wait}"));
        var item = await h.Start();
        h.Clock.Now = h.Clock.Now.AddMinutes(wait);
        var sends = 0;
        h.Remote.SendRequest = async request =>
        {
            if (request.Method == HttpMethod.Get) return History();
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            if (!body.ContainsKey("chat_id")) return Plan("Hører du bølgerne?");
            sends++;
            var turn = body["user_message"]!["id"]!.ToString();
            for (var i = 0; i < 2; i++)
            {
                using var res = await h.Client.PostAsJsonAsync("/api/prompt",
                    new { model = "agnes", chatId = item.ChatId, sceneMode = "changes", sceneTurnId = turn });
                var prompt = (await res.Content.ReadFromJsonAsync<PromptResponse>())!;
                Assert.Equal("[Seneste udvikling]\nHører du bølgerne?", prompt.Context);
            }
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };
        for (var round = 1; round <= 2; round++)
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => h.Run());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
            Assert.Equal(round, sends);
            var saved = h.Chats.Find(item.ChatId)!;
            Assert.Empty(saved.Notes);
            Assert.Equal(item.Revision, saved.Revision);
            Assert.True(saved.AutoUpdate);
            Assert.Equal(0, saved.LastFollowUpWaitMinutes);
            Assert.Equal(item.LastActivityAt, saved.LastActivityAt);
            h.Clock.Now = h.Clock.Now.AddMinutes(5);
        }
    }

    [Theory]
    [InlineData("user", "busy")]
    [InlineData("moved", "changed")]
    [InlineData("archive", "changed")]
    [InlineData("edit", "changed")]
    [InlineData("prompt", "changed")]
    [InlineData("failed", "unverified")]
    [InlineData("missingFilter", "filter")]
    [InlineData("empty", "empty")]
    public async Task NoStaleOrFailedDevelopmentSurvives(string cause, string outcome)
    {
        using var h = new Harness();
        var item = await h.Start();
        h.Clock.Now = h.Clock.Now.AddMinutes(12);
        var reads = 0;
        string? user = null, reply = null;
        h.Remote.SendRequest = async request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                if (cause == "missingFilter" && reads == 3) return Reply(user!, reply!);
                return History(cause == "user" || cause == "moved" && reads == 2 ? "user" : "last");
            }
            var body = (await request.Content!.ReadFromJsonAsync<JsonObject>())!;
            if (body.ContainsKey("chat_id"))
            {
                Assert.True(cause is "failed" or "missingFilter");
                user = body["user_message"]!["id"]!.ToString();
                reply = body["id"]!.ToString();
                if (cause == "failed")
                {
                    using var res = await h.Client.PostAsJsonAsync("/api/prompt",
                        new { model = "agnes", chatId = item.ChatId, sceneMode = "changes", sceneTurnId = reply });
                    res.EnsureSuccessStatusCode();
                }
                return Ok(new { });
            }
            if (cause is "edit" or "archive") h.Edit(item, false, cause == "archive");
            if (cause == "prompt")
            {
                using var res = await h.Client.PostAsJsonAsync("/api/prompt", new { model = "agnes", chatId = item.ChatId });
                res.EnsureSuccessStatusCode();
            }
            return Plan(cause == "empty" ? "" : "Må ikke gemmes");
        };
        Assert.Equal(outcome, await h.Run());
        if (cause == "archive")
        {
            Assert.Null(h.Chats.Find(item.ChatId));
            Assert.Single(h.Chats.ListArchive());
        }
        else
        {
            var current = h.Chats.Find(item.ChatId)!;
            Assert.Equal(cause == "edit" ? "Manuel note." : "", current.Notes);
            Assert.Equal(item.Deliveries!["agnes"].Current.Id, current.Deliveries!["agnes"].Current.Id);
        }
    }
}
