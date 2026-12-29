using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScenarioServer;

internal enum DocumentKind { Catalog, Character, Scenario, Chat }

internal interface IDataMigration
{
    int Version { get; }
    void Up(DocumentKind kind, JsonObject document);
}

// Versions belong to physical files. Embedded characters and scenes follow their containing file.
internal sealed class DataSchema
{
    internal const string Field = "schema_version";
    internal static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal static readonly DataSchema Current = new(new V001InitialSchema(), new V002ClothingCategories(),
        new V003ClothingLayers(), new V004ScenarioChance(), new V005Activities(), new V006Hairstyles(),
        new V007FollowUpWait());

    private readonly IDataMigration[] _steps;
    internal int Version => _steps.Length;

    internal DataSchema(params IDataMigration[] steps)
    {
        for (var i = 0; i < steps.Length; i++)
            if (steps[i].Version != i + 1)
                throw new InvalidOperationException($"Forventede migrering {i + 1}, fik {steps[i].Version}.");
        _steps = steps;
    }

    internal static JsonObject ParseObject(string text) =>
        JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
        ?? throw new InvalidDataException("Forventede et JSON-objekt.");

    internal JsonObject Read(string path, string text, DocumentKind kind, DataUpgrade? upgrade = null)
    {
        JsonObject data;
        try { data = ParseObject(text); }
        catch (JsonException ex) { throw new JsonException($"Ugyldig JSON i '{path}'. {ex.Message}", ex); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"'{path}' skal indeholde et JSON-objekt.", ex); }
        var version = 0;
        if (data.Remove(Field, out var value) &&
            (value is not JsonValue number || !number.TryGetValue(out version) || version < 0))
            throw new InvalidDataException($"Ugyldig {Field} i '{path}'. Brug et ikke-negativt heltal.");
        if (version > Version)
            throw new InvalidDataException($"'{path}' har {Field} {version}. Serveren understøtter højst {Version}. Opdatér serveren.");

        if (version < Version)
        {
            for (var i = version; i < Version; i++)
                _steps[i].Up(kind, data);
            upgrade?.Add(path, text, Write(data), version);
        }
        return data;
    }

    internal string Write(JsonObject data)
    {
        data.Insert(0, Field, Version);
        try { return data.ToJsonString(Pretty) + "\n"; }
        finally { data.Remove(Field); }
    }
}
