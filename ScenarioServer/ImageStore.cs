using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ScenarioServer;

// The browser crops and rasterises the source. Only bounded PNGs are served, behind admin auth.
internal sealed class ImageStore(CatalogStore catalog)
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private readonly string _directory = Path.Combine(catalog.StateDirectory, "images");

    internal static bool ValidId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigitLower);

    internal static void ValidateReferences(string id, string? portrait, string? banner)
    {
        if (portrait is not null && !ValidId(portrait) || banner is not null && !ValidId(banner))
            throw new InvalidDataException($"Ugyldig billedreference for '{id}'.");
    }

    internal static bool IsPng(ReadOnlySpan<byte> data, bool fullSize = false)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (data.Length < 57 || !data.StartsWith(signature) ||
            !data[8..].StartsWith("\0\0\0\rIHDR"u8))
            return false;
        var width = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        if (width == 0 || height == 0 || (fullSize
            ? width > 8192 || height > 8192 || (long)width * height > 24_000_000
            : width > 1600 || height > 512)) return false;

        var hasPixels = false;
        for (var offset = 33; offset <= data.Length - 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > data.Length - offset - 12)
                return false;
            var type = data.Slice(offset + 4, 4);
            if (type.SequenceEqual("IDAT"u8) && length > 0)
                hasPixels = true;
            if (type.SequenceEqual("IEND"u8))
                return hasPixels && length == 0 && offset + 12 == data.Length;
            offset += (int)length + 12;
        }
        return false;
    }

    internal async Task<IResult> Upload(HttpRequest request, CancellationToken token)
    {
        if (request.ContentType != "image/png" || request.ContentLength is not (>= 57 and <= MaxBytes))
            return Results.BadRequest("Vælg en PNG på højst 4 MB.");
        var bytes = new byte[(int)request.ContentLength.Value];
        await request.Body.ReadExactlyAsync(bytes, token);
        if (!IsPng(bytes))
            return Results.BadRequest("Ugyldig PNG eller for stort billede.");

        var id = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, id + ".png");
        if (!File.Exists(path))
        {
            var temp = Path.Combine(_directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, token);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
        return Results.Ok(new { id });
    }

    internal IResult Get(string id, HttpResponse response)
    {
        if (!ValidId(id))
            return Results.NotFound();
        var path = Path.Combine(_directory, id + ".png");
        response.Headers.XContentTypeOptions = "nosniff";
        return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
    }
}
