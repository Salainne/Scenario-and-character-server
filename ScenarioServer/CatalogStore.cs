using System.Text.Json;

namespace ScenarioServer;

public sealed class CatalogStore : BackgroundService
{
    private readonly string _path;
    private readonly ILogger<CatalogStore> _logger;
    private readonly Lock _gate = new();
    private volatile CatalogFiles _files;
    private CancellationTokenSource _locationChanged = new();

    public Catalog Current => _files.Data;
    internal string StateDirectory => _path + ".state";

    internal CancellationToken LocationChanged
    {
        get { lock (_gate) return _locationChanged.Token; }
    }

    // Both admin saves and file reloads go through here while holding _gate.
    private void SetCurrent(CatalogFiles next)
    {
        var previous = Current;
        _files = next;
        if (previous.WeatherLocation == next.Data.WeatherLocation)
            return;

        using var changed = _locationChanged;
        _locationChanged = new();
        changed.Cancel();
    }

    public CatalogStore(IHostEnvironment environment, IConfiguration configuration, ILogger<CatalogStore> logger)
    {
        _logger = logger;
        _path = Path.GetFullPath(configuration["Scenario:CatalogPath"] ?? "Data/catalog.json",
            environment.ContentRootPath);
        _files = DataUpgrade.Run(_path, checkOnly: false, message => _logger.LogInformation("{Migration}", message));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            Reload();
    }

    internal void Reload()
    {
        lock (_gate)
            ReadChanges();
    }

    private void ReadChanges()
    {
        try
        {
            if (_files.Unchanged())
                return;

            // Keep serving the last good snapshot, even during a partially written edit.
            SetCurrent(new CatalogFiles(_path));
            _logger.LogInformation("Kataloget er genindlæst.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            _logger.LogWarning("Kataloget kunne ikke indlæses. Den seneste gyldige version bruges. {Error}", ex.Message);
        }
    }

    internal (string Json, string ETag) Snapshot()
    {
        lock (_gate)
        {
            ReadChanges();
            return (_files.Json, _files.Version);
        }
    }

    internal string? Save(string json, string version)
    {
        var root = Catalog.Prepare(json);
        Catalog.Parse(root);
        lock (_gate)
        {
            // Never overwrite an intervening manual edit, even one that cannot be parsed.
            if (version != _files.Version || !_files.Unchanged())
                return null;

            SetCurrent(_files.Save(root));
            return _files.Version;
        }
    }
}
