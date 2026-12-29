using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class TestServer : WebApplicationFactory<Program>
{
    public const string Json = """
        {
          "timeZone":"Europe/Copenhagen",
          "models":{
            "demo":{"character":"a","scenario":"harbour"},
            "demo:2":{"character":"b","scenario":"inn","weather":"snow"}
          },
          "characters":{
            "a":{"systemPrompt":"Fast A","periods":[
              {"from":"22:00","name":"Nat","prompt":"Lyt."},
              {"from":"07:00","name":"Morgen","prompt":"Bryg kaffe."},
              {"from":"09:00","name":"Formiddag","prompt":"Arbejd."},
              {"from":"12:00","name":"Eftermiddag","prompt":"Hvil."}
            ]},
            "b":{"systemPrompt":"Fast B","periods":[]}
          },
          "scenarios":{
            "harbour":{"prompt":"På havnen.","chance":100,"weather":{"rain":"Regn.","snow":"Sne."}},
            "inn":{"prompt":"På kroen.","chance":100,"weather":{"snow":"Snestorm."}}
          }
        }
        """;

    internal string DirectoryPath { get; } = Directory.CreateTempSubdirectory("scenebook-").FullName;
    internal string CatalogPath => Path.Combine(DirectoryPath, "catalog.json");
    internal string InitialJson { get; init; } = Json;
    internal bool Split { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        File.WriteAllText(CatalogPath, InitialJson);
        if (Split) CatalogFiles.Split(CatalogPath);
        builder.UseSetting("Scenario:CatalogPath", CatalogPath);
        builder.UseSetting("Scenario:ApiKey", "test-key");
        builder.UseSetting("Scenario:AdminKey", "admin-test");
        builder.UseSetting("Weather:Latitude", "");
        builder.UseSetting("Weather:Longitude", "");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(DirectoryPath))
            Directory.Delete(DirectoryPath, recursive: true);
    }
}

public sealed class PromptTests(TestServer server) : IClassFixture<TestServer>
{
    private HttpClient Client()
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private async Task<PromptResponse> Fetch(object request)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/prompt", request);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        return Assert.IsType<PromptResponse>(await response.Content.ReadFromJsonAsync<PromptResponse>());
    }

    [Theory]
    [InlineData("00:00", "Nat. Lyt.")]
    [InlineData("06:59", "Nat. Lyt.")]
    [InlineData("07:00", "Morgen. Bryg kaffe.")]
    [InlineData("08:59", "Morgen. Bryg kaffe.")]
    [InlineData("09:00", "Formiddag. Arbejd.")]
    [InlineData("13:41", "Eftermiddag. Hvil.")]
    [InlineData("22:00", "Nat. Lyt.")]
    public async Task OnlyCurrentPeriodAppears(string localTime, string expected)
    {
        var prompt = await Fetch(new { model = "demo", localTime, weather = "rain", routineOnly = true });
        Assert.Equal("Fast A", prompt.SystemPrompt);
        Assert.Equal(expected, prompt.Context);
        Assert.Null(prompt.Scenario);
        var scene = await Fetch(new { model = "demo", localTime, weather = "rain" });
        Assert.Equal("På havnen.\nRegn.", scene.Context);
        Assert.Equal(prompt.Period, scene.Period);
    }

    [Fact]
    public async Task OutputStableWithinPeriodAndScenarioOverrideOnlyAffectsThisRequest()
    {
        var first = await Fetch(new { model = "demo", localTime = "12:00" });
        var other = await Fetch(new { model = "demo", scenario = "inn", localTime = "02:00", weather = "snow" });
        var next = await Fetch(new { model = "demo", localTime = "21:59" });
        Assert.Equal(first, next);
        Assert.Equal(first.SystemPrompt, other.SystemPrompt);
        Assert.Equal("På kroen.\nSnestorm.", other.Context);
    }

    [Fact]
    public async Task ModelAloneCanSelectADifferentCharacterWithFixedWeather()
    {
        var prompt = await Fetch(new { model = "demo:2" });
        Assert.Equal(new PromptResponse("Fast B", "På kroen.\nSnestorm.", "b", "inn", null, "snow"), prompt);
        var dry = await Fetch(new { model = "demo:2", weather = "clear" });
        Assert.Equal("På kroen.", dry.Context);
    }

    [Theory]
    [InlineData("2026-01-15T05:30:00Z", "Nat")]
    [InlineData("2026-07-15T05:30:00Z", "Morgen")]
    public void ServerUsesDanishLocalTimeIncludingDaylightSaving(string utc, string period)
    {
        var result = Prompts.Resolve(new("demo"), Catalog.Parse(TestServer.Json), DateTimeOffset.Parse(utc), "rain");
        var prompt = Assert.IsType<Ok<PromptResponse>>(result).Value;
        Assert.Equal(period, prompt!.Period);
        Assert.EndsWith("Regn.", prompt.Context);
    }

    [Theory]
    [InlineData("", null, null, null, 400)]
    [InlineData("unknown", null, null, null, 404)]
    [InlineData("demo", "unknown", null, null, 404)]
    [InlineData("demo", null, "24:00", null, 400)]
    [InlineData("demo", null, null, "arbitrary text", 400)]
    public async Task InvalidRequestsFailPredictably(string model, string? scenario, string? localTime, string? weather, int code)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/api/prompt", new { model, scenario, localTime, weather });
        Assert.Equal((HttpStatusCode)code, response.StatusCode);
    }

    [Fact]
    public async Task ConfiguredKeyIsRequired()
    {
        using var client = server.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/prompt", new { model = "demo" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void CatalogChecksDuplicateKeysTimesAndReferences()
    {
        Assert.Throws<JsonException>(() => Catalog.Parse(TestServer.Json.Replace("\"models\":", "\"models\":{},\"models\":")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(TestServer.Json.Replace("07:00", "7:00")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(TestServer.Json.Replace("07:00", "25:00")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(TestServer.Json.Replace("\"character\":\"a\"", "\"character\":\"c\"")));
    }

    [Fact]
    public void BadEditsDoNotReplaceValidDataAndNextEditIsPickedUp()
    {
        var file = Path.Combine(server.DirectoryPath, "reload.json");
        try
        {
            var settings = new Microsoft.Extensions.Configuration.ConfigurationManager { ["Scenario:CatalogPath"] = file };
            File.WriteAllText(file, TestServer.Json);
            using var store = ActivatorUtilities.CreateInstance<CatalogStore>(server.Services, settings);
            var original = store.Current;
            File.WriteAllText(file, "{");
            store.Reload();
            Assert.Same(original, store.Current);
            File.WriteAllText(file, TestServer.Json.Replace("Fast A", "Ny A"));
            store.Reload();
            Assert.Equal("Ny A", store.Current.Characters["a"].SystemPrompt);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(0, "clear")]
    [InlineData(3, "cloudy")]
    [InlineData(48, "fog")]
    [InlineData(61, "rain")]
    [InlineData(86, "snow")]
    [InlineData(95, "thunder")]
    [InlineData(999, null)]
    public void WeatherCodesAreGrouped(int code, string? kind) => Assert.Equal(kind, Weather.FromCode(code));
}
