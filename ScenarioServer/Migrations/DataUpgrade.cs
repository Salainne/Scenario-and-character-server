namespace ScenarioServer;

// Build and validate the entire plan in memory before creating a backup or touching any source file.
internal sealed class DataUpgrade
{
    private readonly Dictionary<string, string> _originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _updates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<int, int> _counts = [];

    internal bool HasChanges => _updates.Count != 0;

    internal void Add(string path, string original, string update, int version)
    {
        _originals.Add(path, original);
        _updates.Add(path, update);
        _counts[version] = _counts.GetValueOrDefault(version) + 1;
    }

    internal static CatalogFiles Run(string catalogPath, bool checkOnly, Action<string> report)
    {
        var path = Path.GetFullPath(catalogPath);
        var plan = new DataUpgrade();
        var catalog = plan.Load(path);
        var version = DataSchema.Current.Version;
        if (!plan.HasChanges)
        {
            report($"Alle datafiler er på version {version}.");
            return catalog;
        }

        foreach (var (from, count) in plan._counts)
            report($"{count} {(count == 1 ? "fil" : "filer")} skal opgraderes fra version {from} til {version}.");
        if (checkOnly)
        {
            report("Prøvekørsel. Ingen filer er ændret.");
            return catalog;
        }

        var backup = plan.Backup(path);
        report($"De oprindelige filer er gemt i '{backup}'.");
        if (!catalog.Unchanged()) throw new IOException("Kataloget blev ændret under migrering.");
        var installed = FileBatch.Install(plan._originals, plan._updates, () =>
        {
            var verification = new DataUpgrade();
            var result = verification.Load(path);
            if (verification.HasChanges)
                throw new InvalidDataException("Ikke alle datafiler blev opgraderet.");
            return result;
        });
        report($"Migreringen til version {version} er gennemført.");
        return installed;
    }

    private CatalogFiles Load(string path)
    {
        RejectLink(new FileInfo(path));
        if (!File.Exists(path))
            throw new FileNotFoundException($"Kataloget '{path}' blev ikke fundet. Kontrollér stien til catalog.json og Scenario__CatalogPath.", path);
        var catalog = new CatalogFiles(path, this);
        var state = path + ".state";
        RejectLink(new DirectoryInfo(state));
        var chats = Path.Combine(state, "chats");
        ReadChats(chats, archived: false);
        ReadChats(Path.Combine(chats, "archive"), archived: true);
        return catalog;
    }

    private void ReadChats(string folder, bool archived)
    {
        var directory = new DirectoryInfo(folder);
        RejectLink(directory);
        if (!directory.Exists) return;
        foreach (var file in directory.EnumerateFiles("*.json"))
        {
            RejectLink(file);
            try { ActiveScenarios.Read(file.FullName, this, archived); }
            catch (System.Text.Json.JsonException ex)
            {
                throw new InvalidDataException($"Kunne ikke læse chatfilen '{file.FullName}'. {ex.Message}", ex);
            }
        }
    }

    private static void RejectLink(FileSystemInfo entry)
    {
        if (entry.LinkTarget is not null)
            throw new InvalidDataException($"Kan ikke migrere gennem et link ved '{entry.FullName}'.");
    }

    internal string Backup(string path)
    {
        RejectLink(new DirectoryInfo(path + ".state"));
        var root = Path.GetDirectoryName(path)!;
        var backups = Path.Combine(path + ".state", "backups");
        RejectLink(new DirectoryInfo(backups));
        var folder = Path.Combine(backups, $"migration-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        foreach (var file in _originals.Keys)
        {
            var target = Path.Combine(folder, Path.GetRelativePath(root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return folder;
    }
}
