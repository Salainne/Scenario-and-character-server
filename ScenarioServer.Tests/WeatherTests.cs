using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ScenarioServer.Tests;

public sealed class WeatherTests
{
    private sealed class StubClient : HttpMessageHandler, IHttpClientFactory
    {
        public string Body { get; set; } = """{"current":{"weather_code":63}}""";
        public Uri? LastRequest { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            LastRequest = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Body) });
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task FailedRefreshKeepsPreviousWeatherForAtMostAnHour()
    {
        var clock = new TestClock();
        using var clients = new StubClient();
        using var server = new TestServer();
        var config = new ConfigurationManager { ["Weather:Latitude"] = "0", ["Weather:Longitude"] = "0" };
        using var weather = new Weather(config, server.Services.GetRequiredService<CatalogStore>(), clients, clock,
            NullLogger<Weather>.Instance);
        var location = new WeatherLocation(0, 0);
        Assert.Null(weather.Current);
        Assert.True(await weather.RefreshAsync(location, CancellationToken.None));
        Assert.Equal("rain", weather.Current);

        clients.Body = "invalid json";
        clock.Now = clock.Now.AddMinutes(59);
        Assert.False(await weather.RefreshAsync(location, CancellationToken.None));
        Assert.Equal("rain", weather.Current);
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Null(weather.Current);
    }

    [Theory]
    [InlineData("""{"latitude":91,"longitude":0}""")]
    [InlineData("""{"latitude":0,"longitude":-180.1}""")]
    [InlineData("""{"latitude":0}""")]
    [InlineData("""{"longitude":0}""")]
    public void CoordinatesMustBeAPairWithinRange(string location)
    {
        var json = TestServer.Json.Insert(1, $"\"weatherLocation\":{location},");
        var error = Record.Exception(() => Catalog.Parse(json));
        Assert.True(error is InvalidDataException or JsonException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdminCanStartMoveAndClearLiveWeatherWithoutRestarting(bool withServerLocation)
    {
        using var clients = new StubClient();
        using var server = new TestServer();
        using var host = server.WithWebHostBuilder(builder =>
        {
            if (withServerLocation)
            {
                builder.UseSetting("Weather:Latitude", "0");
                builder.UseSetting("Weather:Longitude", "0");
            }
            builder.ConfigureServices(services => services.AddSingleton<IHttpClientFactory>(clients));
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Scenario-Admin", "1");
        client.DefaultRequestHeaders.Add("X-Admin-Key", "admin-test");
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        const string url = "/api/admin/catalog";
        async Task Save(WeatherLocation? location)
        {
            using var before = await client.GetAsync(url);
            var catalog = (await before.Content.ReadFromJsonAsync<JsonObject>())!;
            catalog["weatherLocation"] = JsonSerializer.SerializeToNode(location, JsonSerializerOptions.Web);
            catalog["fallbackWeather"] = "snow";
            client.DefaultRequestHeaders.IfMatch.Clear();
            client.DefaultRequestHeaders.IfMatch.Add(before.Headers.ETag!);
            using var response = await client.PutAsJsonAsync(url, catalog);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            var saved = await client.GetFromJsonAsync<JsonObject>(url);
            Assert.Equal(location, saved!["weatherLocation"]?.Deserialize<WeatherLocation>(JsonSerializerOptions.Web));
        }

        async Task ExpectStatus(string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var status = await client.GetFromJsonAsync<JsonElement>("/api/admin/weather", timeout.Token);
                Assert.Equal(withServerLocation, status.GetProperty("hasServerLocation").GetBoolean());
                if (status.GetProperty("status").GetString() == expected) return;
                await Task.Delay(10, timeout.Token);
            }
        }

        var initial = withServerLocation ? "live" : "disabled";
        await ExpectStatus(initial);
        if (!withServerLocation) Assert.Null(clients.LastRequest);
        await Save(new WeatherLocation(55.68m, 12.57m));
        await ExpectStatus("live");
        Assert.Contains("latitude=55.68&longitude=12.57", clients.LastRequest!.Query);
        using var wet = await client.PostAsJsonAsync("/api/prompt", new { model = "demo" });
        Assert.Equal("rain", (await wet.Content.ReadFromJsonAsync<PromptResponse>())!.Weather);

        clients.Body = "invalid";
        await Save(new WeatherLocation(-90, 180));
        using var moved = await client.PostAsJsonAsync("/api/prompt", new { model = "demo" });
        Assert.Equal("snow", (await moved.Content.ReadFromJsonAsync<PromptResponse>())!.Weather);
        await ExpectStatus("unavailable");
        Assert.Contains("latitude=-90&longitude=180", clients.LastRequest.Query);

        clients.Body = """{"current":{"weather_code":0}}""";
        await Save(null);
        await ExpectStatus(initial);
        if (withServerLocation) Assert.Contains("latitude=0&longitude=0", clients.LastRequest.Query);
    }
}
