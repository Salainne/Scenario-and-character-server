using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;

namespace ScenarioServer;

internal sealed class ComfyUi(CatalogStore catalog, IDataProtectionProvider protection,
    IHttpClientFactory clients, TimeProvider clock)
{
    internal sealed record Settings(string Url, string? Workflow, string PromptNode, string PromptInput = "text",
        string? OutputNode = null, string? Model = null, bool RandomSeed = true, string? SeedNode = null);
    internal sealed record Upload(string Workflow);
    internal sealed record Request(string Prompt);
    private sealed record Job(string Url, string PromptId, string? OutputNode, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private readonly string _path = Path.Combine(catalog.StateDirectory, "comfyui.dat");
    private readonly IDataProtector _protector = protection.CreateProtector("Scenebook.ComfyUI.v1");
    private readonly Lock _gate = new();

    internal sealed record Queued(Guid Id);

    internal Settings? Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return null;
            try { return JsonSerializer.Deserialize<Settings>(_protector.Unprotect(File.ReadAllText(_path))); }
            catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
            {
                return null;
            }
        }
    }

    internal IResult Status()
    {
        var settings = Read();
        if (settings is null) return Results.Ok(new { configured = false });
        return Results.Ok(new
        {
            configured = true, settings.Url, settings.Model, settings.PromptNode, settings.PromptInput,
            settings.OutputNode, settings.RandomSeed, settings.SeedNode,
            layout = new ComfyWorkflow(settings.Workflow).Fields
        });
    }

    internal IResult Save(Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Url) || settings.Url.Length > 2048 ||
            !Uri.TryCreate(settings.Url.Trim(), UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.Host.Length == 0 ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.Query.Length != 0)
            return Results.BadRequest("Angiv en HTTP- eller HTTPS-adresse til ComfyUI uden login, parametre eller fragment.");
        if (settings.Model?.Length > 512 || settings.Model?.Any(char.IsControl) == true)
            return Results.BadRequest("Kontrollér model-id i Open WebUI.");

        lock (_gate)
        {
            var url = address.AbsoluteUri.TrimEnd('/');
            if (settings.Workflow is null)
            {
                var old = Read();
                if (old?.Url != url) return Results.BadRequest("Vælg en workflowfil til den nye ComfyUI-adresse.");
                settings = settings with { Workflow = old.Workflow };
            }
            settings = settings with { Url = url, Model = settings.Model?.Trim() };
            new ComfyWorkflow(settings.Workflow).Validate(settings);
            Directory.CreateDirectory(catalog.StateDirectory);
            var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, _protector.Protect(JsonSerializer.Serialize(settings)));
                File.Move(temp, _path, overwrite: true);
            }
            finally { File.Delete(temp); }
            _jobs.Clear();
        }
        return Results.NoContent();
    }

    internal IResult Clear()
    {
        lock (_gate)
        {
            File.Delete(_path);
            _jobs.Clear();
        }
        return Results.NoContent();
    }

    private static IResult Error(string message, int? status = null) =>
        Results.Problem(message, statusCode: 502, extensions: new Dictionary<string, object?> { ["upstreamStatus"] = status });

    private async Task<IResult> Connected(string url, Func<HttpClient, Task<IResult>> action, CancellationToken token)
    {
        using var http = clients.CreateClient("ComfyUI");
        http.BaseAddress = new Uri(url + "/");
        try { return await action(http); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Error("ComfyUI svarede ikke i tide.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or NotSupportedException)
        {
            // No provider bodies or workflow values in the debug log or error response.
            return Error("Kunne ikke læse svaret fra ComfyUI. Kontrollér serveradressen og workflowet.",
                (int?)(ex as HttpRequestException)?.StatusCode);
        }
    }

    internal async Task<IResult> Start(Request request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 20000)
            return Results.BadRequest("Angiv en billedprompt på højst 20.000 tegn.");
        var settings = Read();
        if (settings is null) return Results.BadRequest("Tilslut ComfyUI under Indstillinger.");
        var prompt = new ComfyWorkflow(settings.Workflow).Render(settings, request.Prompt.Trim());
        var now = clock.GetUtcNow();
        foreach (var (key, job) in _jobs)
            if (job.Expires <= now) _jobs.TryRemove(key, out _);
        if (_jobs.Count >= 128) return Results.StatusCode(429);

        return await Connected(settings.Url, async http =>
        {
            using var queued = await http.PostAsJsonAsync("prompt", new { prompt }, token);
            if (!queued.IsSuccessStatusCode)
                return Error("ComfyUI afviste workflowet. Kontrollér noder og modeller i ComfyUI.", (int)queued.StatusCode);
            var data = await queued.Content.ReadFromJsonAsync<JsonElement>(token);
            var promptId = Text(data, "prompt_id");
            if (string.IsNullOrWhiteSpace(promptId) || promptId.Length > 200 ||
                !promptId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                return Error("ComfyUI returnerede ikke et job-id.");
            var id = Guid.NewGuid();
            _jobs[id] = new(settings.Url, promptId, settings.OutputNode, now.AddMinutes(20));
            return Results.Ok(new Queued(id));
        }, token);
    }

    private static JsonElement Get(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement obj, string name) =>
        Get(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement? FindImage(JsonElement outputs, string? selected)
    {
        if (outputs.ValueKind != JsonValueKind.Object) return null;
        JsonElement? preview = null;
        foreach (var output in outputs.EnumerateObject())
        {
            if (!string.IsNullOrEmpty(selected) && output.Name != selected) continue;
            var images = Get(output.Value, "images");
            if (images.ValueKind != JsonValueKind.Array) continue;
            foreach (var image in images.EnumerateArray())
            {
                if (string.IsNullOrWhiteSpace(Text(image, "filename"))) continue;
                if (Text(image, "type") is null or "output") return image;
                if (Text(image, "type") == "temp") preview ??= image;
            }
        }
        return preview;
    }

    internal static string? ImageType(ReadOnlySpan<byte> bytes)
    {
        if (ImageStore.IsPng(bytes, fullSize: true)) return "image/png";
        if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "image/jpeg";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "image/webp";
        return null;
    }

    // Poll in short HTTP requests so reverse proxies need not hold a connection during generation.
    internal async Task<IResult> Result(Guid id, CancellationToken token)
    {
        if (!_jobs.TryGetValue(id, out var job) || clock.GetUtcNow() >= job.Expires)
            return Results.BadRequest("Billedjobbet er udløbet. Generér igen.");
        var result = await Connected(job.Url, async http =>
        {
            var history = await http.GetFromJsonAsync<JsonElement>("history/" + job.PromptId, token);
            if (history.ValueKind != JsonValueKind.Object) return Error("Ugyldigt svar fra ComfyUI.");
            if (!history.TryGetProperty(job.PromptId, out var entry)) return Results.NoContent();
            var status = Get(entry, "status");
            if (Text(status, "status_str") == "error" || Get(status, "completed").ValueKind == JsonValueKind.False)
                return Error("ComfyUI kunne ikke færdiggøre billedet. Se loggen i ComfyUI.");
            if (FindImage(Get(entry, "outputs"), job.OutputNode) is not { } image)
                return Error("Ingen billeder fra den valgte node. Kontrollér billednodens id.");
            var filename = Text(image, "filename")!;
            var folder = Text(image, "subfolder") ?? "";
            var type = Text(image, "type") ?? "output";
            if (filename.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || filename is "." or ".." ||
                folder.IndexOfAny([':', '\0']) >= 0 || folder.Replace('\\', '/').Split('/').Contains("..") ||
                folder.StartsWith('/') || folder.StartsWith('\\'))
                return Error("Ugyldig billedsti fra ComfyUI.");
            var query = $"view?filename={Uri.EscapeDataString(filename)}&subfolder={Uri.EscapeDataString(folder)}&type={type}";
            var bytes = await http.GetByteArrayAsync(query, token);
            if (ImageType(bytes) is { } contentType) return Results.Bytes(bytes, contentType);
            return Error("ComfyUI returnerede ikke et understøttet billede.");
        }, token);
        if (result is not IStatusCodeHttpResult { StatusCode: 204 }) _jobs.TryRemove(id, out _);
        return result;
    }
}
