using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace ScenarioServer;

// Kept outside the editable catalog. Only the server may read the saved token.
internal sealed class OpenWebUiConnection(CatalogStore catalog, IDataProtectionProvider protection, IHttpClientFactory clients)
{
    internal sealed record Settings(string Url, string? ApiKey = null, string? FilterId = null);
    private readonly IDataProtector _protector = protection.CreateProtector("OpenWebUI.Connection.v1");
    private readonly string _path = Path.Combine(catalog.StateDirectory, "open-webui.dat");
    private readonly Lock _gate = new();

    internal Settings? Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return null;
            try
            {
                return JsonSerializer.Deserialize<Settings>(_protector.Unprotect(File.ReadAllText(_path)));
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
            {
                throw new InvalidDataException("Indtast adressen og nøglen til Open WebUI igen.");
            }
        }
    }

    internal HttpClient CreateClient(Settings settings)
    {
        var http = clients.CreateClient("OpenWebUI");
        http.BaseAddress = new Uri(settings.Url + "/");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        return http;
    }

    // The writer's model picker only receives id and name. Never relay arbitrary metadata.
    internal sealed record RemoteModel(string Id, string? Name,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)] JsonElement Info = default);
    private sealed record ModelList(RemoteModel[]? Data);
    internal sealed record ModelCheck(RemoteModel[]? Models, int? Status = null)
    {
        // Some installations grant API keys only the three chat endpoints.
        internal RemoteModel? Find(string id) => Models?.FirstOrDefault(m => m.Id == id);
        internal bool Restricted => Status is 403 or 404 or 405;
        internal bool Allows(string id) => Restricted || Find(id) is not null;

        // A display name or a casing difference is a hint, never permission to switch identity.
        internal string? Suggest(string id)
        {
            var matches = Models?.Where(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.Name, id, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches is [var match] ? match.Id : null;
        }
    }

    internal static async Task<ModelCheck> CheckModels(HttpClient http, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await http.GetAsync("api/models", timeout.Token);
            if (!response.IsSuccessStatusCode) return new(null, (int)response.StatusCode);
            var list = await response.Content.ReadFromJsonAsync<ModelList>(timeout.Token);
            if (list?.Data is null || list.Data.Any(m => m is null || string.IsNullOrWhiteSpace(m.Id)))
                return new(null);
            return new(list.Data);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or TaskCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(null);
        }
    }

    internal sealed record ToolPreview(string Model, bool EnableWebSearch = false);

    internal async Task<IResult> PreviewToolsAsync(ToolPreview request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Model)) return Results.BadRequest("Kontrollér model-id i Open WebUI.");
        var settings = Read();
        if (settings is null) return Results.BadRequest("Tilslut Open WebUI under Indstillinger.");

        using var http = CreateClient(settings);
        var check = await CheckModels(http, token);
        if (check.Models is null)
            return Results.Problem(detail: "Kunne ikke hente modeller. Kontrollér forbindelsen til Open WebUI.",
                statusCode: 502, extensions: new Dictionary<string, object?> { ["upstreamStatus"] = check.Status });
        return check.Find(request.Model) is { } model
            ? Results.Ok(ModelTools.From(model, settings.FilterId, request.EnableWebSearch))
            : Results.NotFound("Kontrollér model-id i Open WebUI.");
    }

    internal IResult Status()
    {
        var settings = Read();
        return Results.Ok(new { settings?.Url, settings?.FilterId, configured = settings is not null });
    }

    internal IResult Save(Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Url) || settings.Url.Length > 2048 ||
            !Uri.TryCreate(settings.Url.Trim(), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.Host.Length == 0 ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.Query.Length != 0)
            return Results.BadRequest("Angiv en HTTP- eller HTTPS-adresse til Open WebUI uden login, parametre eller fragment.");
        var url = address.AbsoluteUri.TrimEnd('/');
        var filter = settings.FilterId?.Trim();
        if (filter is { Length: > 200 } || filter?.Any(char.IsControl) == true)
            return Results.BadRequest("Ugyldigt filter-id.");
        lock (_gate)
        {
            var key = settings.ApiKey?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                var old = Read();
                // Never send an existing secret to a different address.
                if (old?.Url != url) return Results.BadRequest("Angiv API-nøglen til denne Open WebUI-adresse.");
                key = old.ApiKey;
            }
            if (string.IsNullOrWhiteSpace(key) || key.Length > 4096 || key.Any(c => c is < '!' or > '~'))
                return Results.BadRequest("Angiv en gyldig Open WebUI-nøgle uden Bearer.");
            var encrypted = _protector.Protect(JsonSerializer.Serialize(new Settings(url, key, filter)));
            Directory.CreateDirectory(catalog.StateDirectory);
            var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, encrypted);
                File.Move(temp, _path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
            return Results.NoContent();
        }
    }

    internal IResult Clear()
    {
        lock (_gate) File.Delete(_path);
        return Results.NoContent();
    }
}
