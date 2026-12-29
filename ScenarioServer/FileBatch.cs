namespace ScenarioServer;

// Used by both admin edits and upgrades. Keep the old files until the new catalog has been read back.
internal static class FileBatch
{
    internal static bool Unchanged(Dictionary<string, string> files) =>
        files.All(pair => File.Exists(pair.Key) && File.ReadAllText(pair.Key) == pair.Value);

    internal static T Install<T>(Dictionary<string, string> originals, Dictionary<string, string> next,
        Func<T> verify)
    {
        // Prepare every change first. Install new entries before the index and remove retired entries last.
        var changes = new List<(string Path, string? Temp, string? Backup)>();
        var applied = 0;
        try
        {
            foreach (var file in next.Keys.Union(originals.Keys, next.Comparer))
            {
                var old = originals.GetValueOrDefault(file);
                var content = next.GetValueOrDefault(file);
                if (old == content || old is not null && content is not null &&
                    DataSchema.ParseObject(old).ToJsonString() == DataSchema.ParseObject(content).ToJsonString())
                    continue;
                if (old is null && File.Exists(file))
                    throw new InvalidDataException($"Filen '{Path.GetFileName(file)}' findes allerede.");
                var temp = $"{file}.{Guid.NewGuid():N}.tmp";
                changes.Add((file, content is null ? null : temp, old is null ? null : temp + ".bak"));
                if (content is null) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(temp, content);
            }
            if (!Unchanged(originals)) throw new IOException("Data blev ændret under gemning.");
            foreach (var (file, temp, backup) in changes)
            {
                if (temp is null) File.Move(file, backup!);
                else if (backup is null) File.Move(temp, file);
                else File.Replace(temp, file, backup);
                applied++;
            }
            return verify();
        }
        catch
        {
            while (applied > 0)
            {
                var (file, _, backup) = changes[--applied];
                if (backup is null) File.Delete(file);
                else File.Move(backup, file, overwrite: true);
            }
            throw;
        }
        finally
        {
            foreach (var (_, temp, backup) in changes)
            {
                if (temp is not null) File.Delete(temp);
                if (backup is not null && applied == changes.Count) File.Delete(backup);
            }
        }
    }
}
