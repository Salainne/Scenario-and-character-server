using System.Security.Cryptography;

namespace ScenarioServer;

// Keep full-resolution backgrounds independent of thumbnail references and chat snapshots.
internal sealed class ScenarioGallery(CatalogStore catalog)
{
    internal const int MaxBytes = 24 * 1024 * 1024;
    private readonly string _root = Path.Combine(catalog.StateDirectory, "gallery");

    private string? DirectoryFor(string scene)
    {
        if (!catalog.Current.Scenarios.ContainsKey(scene)) return null;
        CatalogFiles.ValidateFileId("gallery", scene);
        var directory = Path.Combine(_root, scene);
        if (new DirectoryInfo(_root).LinkTarget is not null || new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidDataException("Gallerimappen må ikke være et link.");
        return directory;
    }

    internal IResult List(string scene)
    {
        if (DirectoryFor(scene) is not { } directory) return Results.NotFound("Ukendt scenarie.");
        var ids = Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.png").Where(file => file.LinkTarget is null)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Select(file => Path.GetFileNameWithoutExtension(file.Name)).Where(ImageStore.ValidId).ToArray()
            : [];
        return Results.Ok(ids);
    }

    internal async Task<IResult> Add(string scene, HttpRequest request, CancellationToken token)
    {
        if (DirectoryFor(scene) is not { } directory) return Results.NotFound("Ukendt scenarie.");
        if (request.ContentType != "image/png" || request.ContentLength is not (>= 57 and <= MaxBytes))
            return Results.BadRequest("Vælg en PNG på højst 24 MB til galleriet.");
        var bytes = new byte[(int)request.ContentLength.Value];
        await request.Body.ReadExactlyAsync(bytes, token);
        if (!ImageStore.IsPng(bytes, fullSize: true))
            return Results.BadRequest("Ugyldigt galleribillede. Brug PNG på højst 24 megapixel og 8192 pixel pr. side.");
        Directory.CreateDirectory(directory);
        var id = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var target = Path.Combine(directory, id + ".png");
        var temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token);
            File.Move(temp, target, overwrite: true);
        }
        finally { File.Delete(temp); }
        return Results.Ok(new { id });
    }

    private string? Find(string scene, string id)
    {
        if (!ImageStore.ValidId(id) || DirectoryFor(scene) is not { } directory) return null;
        var file = new FileInfo(Path.Combine(directory, id + ".png"));
        return file.Exists && file.LinkTarget is null ? file.FullName : null;
    }

    internal IResult Image(string scene, string id, HttpResponse response)
    {
        response.Headers.XContentTypeOptions = "nosniff";
        return Find(scene, id) is { } path ? Results.File(path, "image/png") : Results.NotFound();
    }

    internal IResult Remove(string scene, string id)
    {
        if (Find(scene, id) is not { } path) return Results.NotFound();
        File.Delete(path);
        return Results.NoContent();
    }
}
