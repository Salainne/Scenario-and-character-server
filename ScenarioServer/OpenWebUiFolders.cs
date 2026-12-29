using System.Net;
using System.Text.Json.Serialization;

namespace ScenarioServer;

// Folder IDs belong to one Open WebUI account. Look up the current name on each start,
// so renames, deletions and changes of server or API key do not leave stale IDs behind.
internal sealed class OpenWebUiFolders
{
    private const string Endpoint = "api/v1/folders/";
    private readonly SemaphoreSlim _gate = new(1, 1);

    private sealed record Folder(string Id, string Name,
        [property: JsonPropertyName("parent_id")] string? ParentId = null,
        [property: JsonPropertyName("owner_name")] string? OwnerName = null,
        [property: JsonPropertyName("write_access")] bool? WriteAccess = null)
    {
        // In Open WebUI 0.14.1 owner_name is set on folders shared with OR by the user.
        internal bool Matches(string name) => ParentId is null && OwnerName is null && WriteAccess is not false &&
            string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

        internal string CheckedId() => !string.IsNullOrWhiteSpace(Id) && !Id.Any(char.IsControl)
            ? Id : throw new InvalidDataException("Open WebUI returnerede et ugyldigt mappe-id.");
    }

    private static async Task<string?> FindAsync(HttpClient http, string name, CancellationToken token)
    {
        var folders = await http.GetFromJsonAsync<Folder[]>(Endpoint, token);
        if (folders is null || folders.Any(f => f is null || f.Name is null))
            throw new InvalidDataException("Open WebUI returnerede en ugyldig mappeliste.");
        var matches = folders.Where(f => f.Matches(name)).Take(2).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0].CheckedId(),
            _ => throw new InvalidDataException("Flere private mapper har samme navn.")
        };
    }

    internal async Task<string> ResolveAsync(HttpClient http, string name, CancellationToken token)
    {
        // Serialize only the folder lookup/create pair, never the chat or the model call.
        await _gate.WaitAsync(token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            if (await FindAsync(http, name, ct) is { } id) return id;

            using var created = await http.PostAsJsonAsync(Endpoint, new { name }, ct);
            if (created.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                // A concurrent client may have created it. Re-read once, never repeat the POST.
                if (await FindAsync(http, name, ct) is { } existing) return existing;
            }
            created.EnsureSuccessStatusCode();
            var folder = await created.Content.ReadFromJsonAsync<Folder>(ct);
            if (folder is null || !folder.Matches(name))
                throw new InvalidDataException("Open WebUI bekræftede ikke den ønskede mappe.");
            return folder.CheckedId();
        }
        finally
        {
            _gate.Release();
        }
    }
}
