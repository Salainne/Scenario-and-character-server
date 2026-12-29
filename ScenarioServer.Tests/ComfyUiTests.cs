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
