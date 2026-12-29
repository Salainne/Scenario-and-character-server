using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScenarioServer;

// Only configured coordinates enable network access. Prompt requests never await this worker.
public sealed class Weather(IConfiguration config, CatalogStore catalog, IHttpClientFactory clients, TimeProvider clock,
    ILogger<Weather> logger) : BackgroundService
{
    private sealed record Observation(WeatherLocation Location, string? Kind, DateTimeOffset FetchedAt);
    private sealed record Forecast(Conditions? Current);
    private sealed record Conditions([property: JsonPropertyName("weather_code")] int? Code);

    private volatile Observation? _latest;
    private readonly WeatherLocation? _serverLocation = ServerLocation(config);
    private WeatherLocation? Location => catalog.Current.WeatherLocation ?? _serverLocation;
    public bool HasServerLocation => _serverLocation is not null;
    public string Status => Location is null ? "disabled" :
        _latest?.Location != Location ? "waiting" : Current is null ? "unavailable" : "live";
    public string? Current => _latest is { } observation && observation.Location == Location &&
        clock.GetUtcNow() - observation.FetchedAt < TimeSpan.FromHours(1) ? observation.Kind : null;

    private static WeatherLocation? ServerLocation(IConfiguration config)
    {
        var lat = config.GetValue<decimal?>("Weather:Latitude");
        var lon = config.GetValue<decimal?>("Weather:Longitude");
        if (lat is null && lon is null)
            return null;
        if (lat is null || lon is null)
            throw new InvalidOperationException("Angiv både en gyldig breddegrad og længdegrad.");
        var location = new WeatherLocation(lat.Value, lon.Value);
        location.Validate();
        return location;
    }

    public static bool IsKnown(string value) => value is "clear" or "cloudy" or "fog" or "rain" or "snow" or "thunder";

    internal static bool ValidRules(Dictionary<string, string>? rules) =>
        rules is null || rules.All(pair => IsKnown(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value));

    internal static string? FromCode(int? code) => code switch
    {
        0 or 1 => "clear",
        2 or 3 => "cloudy",
        45 or 48 => "fog",
        51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "rain",
        71 or 73 or 75 or 77 or 85 or 86 => "snow",
        95 or 96 or 97 or 99 => "thunder",
        _ => null
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // A location change interrupts both the current lookup and the wait between lookups.
            using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, catalog.LocationChanged);
            _latest = null;
            try
            {
                if (Location is not { } location)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cycle.Token);
                    continue;
                }
                while (!cycle.IsCancellationRequested)
                {
                    var success = await RefreshAsync(location, cycle.Token);
                    _latest ??= new Observation(location, null, clock.GetUtcNow());
                    await Task.Delay(TimeSpan.FromMinutes(success ? 15 : 1), clock, cycle.Token);
                }
            }
            catch (OperationCanceledException) when (cycle.IsCancellationRequested) { }
        }
    }

    internal async Task<bool> RefreshAsync(WeatherLocation location, CancellationToken token)
    {
        var url = FormattableString.Invariant(
            $"https://api.open-meteo.com/v1/forecast?latitude={location.Latitude}&longitude={location.Longitude}&current=weather_code");
        try
        {
            using var client = clients.CreateClient("OpenMeteo");
            var forecast = await client.GetFromJsonAsync<Forecast>(url, token);
            if (FromCode(forecast?.Current?.Code) is not { } kind)
            {
                logger.LogWarning("Open-Meteo gav ingen kendt vejrkode.");
                return false;
            }

            token.ThrowIfCancellationRequested();
            _latest = new Observation(location, kind, clock.GetUtcNow());
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            var reason = ex is HttpRequestException { StatusCode: { } status } ? status.ToString() : ex.GetType().Name;
            logger.LogWarning("Vejropdateringen fejlede ({Reason}). Prøver igen om et minut.", reason);
            return false;
        }
    }
}
