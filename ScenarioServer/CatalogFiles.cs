using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScenarioServer;

// On disk the two ordered lists reference individual files. The admin API still exchanges a complete catalog.
internal sealed class CatalogFiles
{
    private static readonly string[] Groups = ["characters", "scenarios"];
    private readonly string _path;
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _split;
    private readonly DataUpgrade? _pendingUpgrade;
    internal string Json { get; }
    internal Catalog Data { get; }
    internal string Version { get; }

    internal CatalogFiles(string path, DataUpgrade? upgrade = null)
    {
        _path = path;
        // Files imported while running are read in memory. Back them up if a later admin save upgrades them.
        var plan = upgrade ?? new DataUpgrade();
        var text = _files[path] = File.ReadAllText(path);
        var root = DataSchema.Current.Read(path, text, DocumentKind.Catalog, plan);
        _split = root["characters"] is JsonArray || root["scenarios"] is JsonArray;
        if (_split)
        {
            foreach (var group in Groups)
            {
                if (root[group] is not JsonArray ids)
                    throw new InvalidDataException($"Mangler id-liste for {group}.");
                var items = new JsonObject();
                foreach (var node in ids)
                {
                    if (node is not JsonValue value || !value.TryGetValue<string>(out var id))
                        throw new InvalidDataException($"Ugyldigt id i {group}.");
                    var file = FileFor(group, id);
                    if (_files.ContainsKey(file))
                        throw new InvalidDataException($"Gentaget fil i {group} for '{id}'.");
                    var content = _files[file] = File.ReadAllText(file);
                    var kind = group == "characters" ? DocumentKind.Character : DocumentKind.Scenario;
                    items[id] = DataSchema.Current.Read(file, content, kind, plan);
                }
                root[group] = items;
            }
        }
        Json = root.ToJsonString(DataSchema.Pretty);
        Data = Catalog.Parse(root);
        if (upgrade is null && plan.HasChanges) _pendingUpgrade = plan;
        Version = $"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', _files.Values))))}\"";
    }

    internal static void ValidateFileId(string group, string id)
    {
        // Never let user-entered IDs supply a path, a Windows device name or an alternate data stream.
        if (!Regex.IsMatch(id, @"\A[\p{L}\p{N}_-][\p{L}\p{N}_. -]{0,99}\z") || id.EndsWith('.') || id.EndsWith(' ') ||
            Regex.IsMatch(id, @"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException($"Ugyldigt fil-id i {group} for '{id}'.");
    }

    private string FileFor(string group, string id)
    {
        ValidateFileId(group, id);
        var folder = Path.Combine(Path.GetDirectoryName(_path)!, group);
        if (new DirectoryInfo(folder).LinkTarget is not null)
            throw new InvalidDataException($"Mappen {group} må ikke være et link.");
        var file = Path.Combine(folder, id + ".json");
        if (new FileInfo(file).LinkTarget is not null)
            throw new InvalidDataException($"Filen for '{id}' må ikke være et link.");
        return file;
    }

    internal bool Unchanged() => FileBatch.Unchanged(_files);

    internal static void Split(string path)
    {
        var files = new CatalogFiles(path);
        if (files._split) return;
        var backup = Path.Combine(path + ".state", "backups");
        Directory.CreateDirectory(backup);
        File.Copy(path, Path.Combine(backup, $"catalog-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json"));
        files.Save(DataSchema.ParseObject(files.Json), split: true);
    }

    internal CatalogFiles Save(JsonObject root, bool split = false)
    {
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_split || split)
        {
            foreach (var group in Groups)
            {
                var ids = new JsonArray();
                foreach (var (id, value) in root[group]!.AsObject())
                {
                    var file = FileFor(group, id);
                    if (!next.TryAdd(file, DataSchema.Current.Write(value!.AsObject())))
                        throw new InvalidDataException($"Gentaget fil i {group} for '{id}'.");
                    ids.Add(id);
                }
                root[group] = ids;
            }
        }
        next[_path] = DataSchema.Current.Write(root);
        if (!split) _pendingUpgrade?.Backup(_path);
        return FileBatch.Install(_files, next, () => new CatalogFiles(_path));
    }
}
