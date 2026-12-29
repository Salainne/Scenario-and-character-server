using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public sealed class MigrationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("schema-").FullName;
    private string Index => Path.Combine(_root, "stories.json");
    private string Backups => Path.Combine(Index + ".state", "backups");
    private string Chats => Path.Combine(Index + ".state", "chats");
    private string Actor => Path.Combine(_root, "characters", "a.json");
    private static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(file))!.AsObject();
    private CatalogFiles Upgrade(bool check = false) => DataUpgrade.Run(Index, check, _ => { });
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void LegacyFiles()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Actor)!);
        Directory.CreateDirectory(Path.Combine(_root, "scenarios"));
        File.WriteAllText(Index, """
            {"timeZone":"Europe/Copenhagen","characters":["a"],"scenarios":["inn"],
            "models":{"demo":{"character":"a","scenario":"inn"}}}
            """);
        File.WriteAllText(Actor, """{"systemPrompt":"Ægir","periods":[]}""", Encoding.UTF8);
        File.WriteAllText(Path.Combine(_root, "scenarios", "inn.json"), """{"prompt":"På kroen."}""");
    }

    private static string AddChat(string directory, bool archived = false)
    {
        const string id = "gemt-chat";
        if (archived) directory = Path.Combine(directory, "archive");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, ActiveScenarios.Key(id) + (archived ? "-" + Guid.NewGuid().ToString("N") : "") + ".json");
        File.WriteAllText(file, """
            {"chatId":"gemt-chat","model":"demo","character":"a","scenarioId":"old",
             "scene":{"prompt":"Fra en slettet skabelon."},"createdAt":"2026-10-01T10:00:00Z",
             "title":"Min titel","notes":"Vi har skiftet pæren.","opening":{"period":"Morgen"},
             "activeClothing":{"outfitName":"Vagt","slots":{"head":{"id":"hat","name":"Hue","description":null}}}}
            """);
        return file;
    }

    [Theory]
    [InlineData(15, 15)]
    [InlineData(180, 180)]
    [InlineData(181, 180)]
    [InlineData(1440, 180)]
    public void VersionSevenCapsLegacyWaitAndPreservesRoundInterval(int oldWait, int expected)
    {
        LegacyFiles();
        var index = Read(Index);
        index[DataSchema.Field] = 6;
        index["automation"] = new JsonObject { ["intervalMinutes"] = 720, ["waitMinutes"] = oldWait };
        File.WriteAllText(Index, index.ToJsonString());

        var options = Upgrade().Data.Automation!;
        Assert.Equal(expected, options.WaitMinutes);
        Assert.Equal(720, options.IntervalMinutes);
        Assert.Equal(expected, Read(Index)["automation"]!["waitMinutes"]!.GetValue<int>());
        Assert.Equal(oldWait, Read(Path.Combine(Directory.GetDirectories(Backups).Single(), "stories.json"))
            ["automation"]!["waitMinutes"]!.GetValue<int>());
    }

    [Fact]
    public void VersionSixDoesNotDrawHairForOldChatsOrRewriteCharacterText()
    {
        LegacyFiles();
        File.WriteAllText(Actor, """
            {"schema_version":5,"systemPrompt":"Du har lyst hår.","periods":[],"hairstyles":{"a":{"name":"Fletning"}}}
            """);
        var active = AddChat(Chats);
        var archive = AddChat(Chats, archived: true);
        foreach (var path in new[] { active, archive })
        {
            var chat = Read(path);
            chat["schema_version"] = 5;
            chat.Remove("activeClothing");
            chat["revision"] = Guid.NewGuid();
            File.WriteAllText(path, chat.ToJsonString());
        }
        var upgraded = Upgrade();
        Assert.Equal("Du har lyst hår.", Read(Actor)["systemPrompt"]!.GetValue<string>());
        Assert.Empty(ActiveScenarios.Read(active).ActiveHairstyles);
        Assert.Empty(ActiveScenarios.Read(archive, archived: true).ActiveHairstyles);
        Assert.NotNull(Read(active)["activeHairstyles"]);
        Assert.Equal(upgraded.Version, Upgrade().Version);
        Assert.Single(Directory.GetDirectories(Backups));
    }

    [Fact]
    public void VersionTwoConvertsSplitDataAndChatCopiesWithoutRedrawingClothing()
    {
        LegacyFiles();
        var old = JsonNode.Parse(ClothingCategoryTests.Rules)!;
        var actor = old["characters"]!["a"]!;
        actor[DataSchema.Field] = 1;
        File.WriteAllText(Actor, actor.ToJsonString());
        var index = Read(Index);
        index["clothingCategories"] = old["clothingCategories"]!.DeepClone();
        File.WriteAllText(Index, index.ToJsonString());
        var scene = old["scenarios"]!["sea"]!;
        scene[DataSchema.Field] = 1;
        File.WriteAllText(Path.Combine(_root, "scenarios", "inn.json"), scene.ToJsonString());
        var path = AddChat(Chats);
        var chat = Read(path);
        var revision = Guid.NewGuid();
        chat[DataSchema.Field] = 1;
        chat["revision"] = revision;
        chat["scene"]!["clothing"] = scene["clothing"]!.DeepClone();
        chat["activeClothing"]!["slots"]!["head"]!["category"] = "retired";
        File.WriteAllText(path, chat.ToJsonString());
        var catalog = Upgrade();
        Assert.DoesNotContain("\"category\"", catalog.Json);
        var a = catalog.Data.Characters["a"];
        Assert.Equal(["outdoor"], a.Wardrobe!["cap"].Categories!);
        Assert.Null(a.Wardrobe["hat"].Categories);
        Assert.Equal(["outdoor"], a.Outfits!["work"].Categories!);
        Assert.Equal(["*"], a.Outfits["work"].Slots["ring1"].Single().Random!.Categories);
        Assert.True(a.Outfits["work"].Slots["head"].Single().Random!.IncludeUnset);
        Assert.Equal(["indoor"], a.Default!.Clothing!.Categories);
        Assert.Equal(["outdoor"], a.Periods[0].Clothing!.Categories);
        Assert.Equal(["outdoor"], catalog.Data.Scenarios["inn"].Clothing!["a"].Categories);
        var migrated = ActiveScenarios.Read(path);
        Assert.Equal(revision, migrated.Revision);
        Assert.Equal(["retired"], migrated.ActiveClothing!.Slots.Head.Single().Categories);
        Assert.Equal(["outdoor"], migrated.Scene.Clothing!["a"].Categories);
        Assert.Equal("Vi har skiftet pæren.", migrated.Notes);
        Assert.Equal(catalog.Version, Upgrade().Version);
        Assert.Single(Directory.GetDirectories(Backups));
    }

    [Fact]
    public void VersionThreeWrapsOldSlotsAndPreservesRetiredItemsInBothKindsOfChat()
    {
        LegacyFiles();
        File.WriteAllText(Actor, """
            {"schema_version":2,"systemPrompt":"Agnes","periods":[],
             "wardrobe":{"shirt":{"name":"Trøje","slot":"body"}},
             "outfits":{"work":{"name":"Vagt","slots":{"body":"shirt"},
               "randomSlots":{"head":["outdoor","indoor"]},"includeUnsetSlots":["head"]}}}
            """);
        var active = AddChat(Chats);
        var archived = AddChat(Chats, archived: true);
        foreach (var file in new[] { active, archived })
        {
            var doc = Read(file);
            doc[DataSchema.Field] = 2;
            doc["activeClothing"]!["modified"] = true;
            doc["activeClothing"]!["slots"]!["body"] = null;
            File.WriteAllText(file, doc.ToJsonString());
        }
        var catalog = Upgrade();
        var outfit = catalog.Data.Characters["a"].Outfits!["work"];
        Assert.Equal("shirt", Assert.Single(outfit.Slots["body"]).Item);
        var random = Assert.Single(outfit.Slots["head"]).Random!;
        Assert.Equal(["outdoor", "indoor"], random.Categories);
        Assert.True(random.IncludeUnset);
        Assert.DoesNotContain("randomSlots", catalog.Json);
        Assert.DoesNotContain("includeUnsetSlots", catalog.Json);
        foreach (var file in new[] { active, archived })
        {
            var chat = ActiveScenarios.Read(file, archived: file == archived);
            Assert.True(chat.ActiveClothing!.Modified);
            Assert.Equal("hat", Assert.Single(chat.ActiveClothing.Slots.Head).Id);
            Assert.Empty(chat.ActiveClothing.Slots.Body);
            Assert.Equal(8, Read(file)["activeClothing"]!["slots"]!.AsObject().Count);
        }
        Assert.Equal(catalog.Json, Upgrade().Json);
        Assert.Single(Directory.GetDirectories(Backups));
    }

    [Fact]
    public void VersionFourKeepsExistingChancesAndLeavesSavedOpeningsAlone()
    {
        LegacyFiles();
        var path = AddChat(Chats);
        var data = Read(path);
        data["opening"]!["activity"] = "Bryg kaffe.";
        File.WriteAllText(path, data.ToJsonString());
        var catalog = Upgrade();
        Assert.Equal(100, catalog.Data.Scenarios["inn"].Chance);
        Assert.Equal(100, Read(Path.Combine(_root, "scenarios", "inn.json"))["chance"]!.GetValue<int>());
        var chat = ActiveScenarios.Read(path);
        Assert.Equal("Bryg kaffe.", chat.Opening!.Activity);
        Assert.Equal("Fra en slettet skabelon.", chat.Scene.Prompt);
        Assert.Equal(catalog.Version, Upgrade().Version);
        Assert.Single(Directory.GetDirectories(Backups));

        var old = DataSchema.Current.Read("old", """
            {"schema_version":3,"scenarios":{"inn":{"prompt":"Kro"},"owl":{"prompt":"Ugle","chance":0}}}
            """, DocumentKind.Catalog);
        Assert.Equal(100, old["scenarios"]!["inn"]!["chance"]!.GetValue<int>());
        Assert.Equal(0, old["scenarios"]!["owl"]!["chance"]!.GetValue<int>());
    }

    [Fact]
    public void PreviewWritesNothingAndUpgradeBacksUpOnlyAffectedFilesByteForByte()
    {
        LegacyFiles();
        var active = AddChat(Chats);
        var archive = AddChat(Chats, archived: true);
        var template = Path.Combine(_root, "scenarios", "inn.json");
        var unknown = Path.Combine(_root, "characters", "private.json");
        File.WriteAllText(unknown, "unregistered");
        var current = DataSchema.Current.Write(Read(template));
        File.WriteAllText(template, current);
        File.SetLastWriteTimeUtc(template, DateTime.UtcNow.AddDays(-3));
        var stamp = File.GetLastWriteTimeUtc(template);
        var before = new[] { Index, Actor, active, archive }.ToDictionary(file => file, File.ReadAllBytes);
        var preview = Upgrade(check: true);
        Assert.False(Directory.Exists(Backups));
        foreach (var (file, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(file));

        var upgraded = Upgrade();
        Assert.Equal(preview.Json, upgraded.Json);
        Assert.DoesNotContain(DataSchema.Field, upgraded.Json);
        Assert.Equal("Ægir", upgraded.Data.Characters["a"].SystemPrompt);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(template));
        Assert.Equal("unregistered", File.ReadAllText(unknown));
        var backup = Assert.Single(Directory.GetDirectories(Backups));
        Assert.Equal(before.Count, Directory.GetFiles(backup, "*.json", SearchOption.AllDirectories).Length);
        foreach (var (file, bytes) in before)
        {
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(backup, Path.GetRelativePath(_root, file))));
            Assert.Equal(DataSchema.Current.Version, Read(file)[DataSchema.Field]!.GetValue<int>());
        }

        var chat = ActiveScenarios.Read(active);
        Assert.Equal("Vi har skiftet pæren.", chat.Notes);
        Assert.Equal("Morgen", chat.Opening!.Period);
        Assert.Equal("Hue", chat.ActiveClothing!.Slots.Head.Single().Name);
        Assert.Equal("Fra en slettet skabelon.", chat.Scene.Prompt);
        Assert.Equal(upgraded.Version, Upgrade().Version);
        Assert.Equal(chat.Revision, ActiveScenarios.Read(active).Revision);
        Assert.Single(Directory.GetDirectories(Backups));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("2147483647")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("null")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    public void InvalidOrNewerChildPreventsAllWrites(string value)
    {
        LegacyFiles();
        var before = File.ReadAllText(Index);
        var actor = File.ReadAllText(Actor).Replace("{", "{\"schema_version\":" + value + ",");
        File.WriteAllText(Actor, actor);
        var error = Assert.Throws<InvalidDataException>(() => Upgrade());
        Assert.Contains(Actor, error.Message);
        Assert.Equal(before, File.ReadAllText(Index));
        Assert.Equal(actor, File.ReadAllText(Actor));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public void BadCatalogReferenceAndFutureArchiveAreCaughtBeforeInstallingAnything()
    {
        LegacyFiles();
        var original = File.ReadAllText(Index);
        File.WriteAllText(Index, original.Replace("\"character\":\"a\"", "\"character\":\"missing\""));
        Assert.Throws<InvalidDataException>(() => Upgrade());
        Assert.False(Directory.Exists(Backups));
        File.WriteAllText(Index, original);
        var file = AddChat(Chats, archived: true);
        File.WriteAllText(file, """{"schema_version":2147483647}""");
        Assert.Throws<InvalidDataException>(() => Upgrade());
        Assert.Equal(original, File.ReadAllText(Index));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public void FailedBackupOrConcurrentEditDoesNotOverwriteAnything()
    {
        LegacyFiles();
        var before = File.ReadAllText(Index);
        Directory.CreateDirectory(Index + ".state");
        File.WriteAllText(Backups, "blocked");
        Assert.Throws<IOException>(() => Upgrade());
        Assert.Equal(before, File.ReadAllText(Index));
        File.Delete(Backups);
        Assert.Throws<IOException>(() => DataUpgrade.Run(Index, false, _ =>
        {
            if (Directory.Exists(Backups)) File.WriteAllText(Actor, "manual");
        }));
        Assert.Equal("manual", File.ReadAllText(Actor));
        Assert.Equal(before, File.ReadAllText(Index));
    }

    [Fact]
    public void ReloadIsReadOnlyAndAdminSaveBacksUpImportedFilesButRejectsNewerOnes()
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var path = Path.Combine(server.DirectoryPath, "characters", "a.json");
        const string old = """{"systemPrompt":"Ældre figur","periods":[]}""";
        File.WriteAllText(path, old);
        var snapshot = store.Snapshot();
        Assert.Equal("Ældre figur", store.Current.Characters["a"].SystemPrompt);
        Assert.Equal(old, File.ReadAllText(path));
        Assert.NotNull(store.Save(snapshot.Json.Replace("Ældre figur", "Rettet"), snapshot.ETag));
        var backup = Assert.Single(Directory.GetDirectories(server.CatalogPath + ".state/backups"));
        Assert.Equal(old, File.ReadAllText(Path.Combine(backup, "characters", "a.json")));
        Assert.Equal(DataSchema.Current.Version, Read(path)[DataSchema.Field]!.GetValue<int>());
        var saved = store.Snapshot();
        const string newer = """{"schema_version":999999,"systemPrompt":"Nyere","periods":[]}""";
        File.WriteAllText(path, newer);
        Assert.Equal(saved, store.Snapshot());
        Assert.Null(store.Save(saved.Json, saved.ETag));
        Assert.Equal(newer, File.ReadAllText(path));
    }

    [Fact]
    public void FailedReadBackRollsBackEveryReplacement()
    {
        LegacyFiles();
        var before = new[] { Index, Actor }.ToDictionary(file => file, File.ReadAllText);
        var after = before.ToDictionary(pair => pair.Key, pair => DataSchema.Current.Write(Read(pair.Key)));
        Assert.Throws<InvalidDataException>(() => FileBatch.Install<bool>(before, after, () =>
        {
            Assert.All(after, pair => Assert.Equal(pair.Value, File.ReadAllText(pair.Key)));
            throw new InvalidDataException("Simuleret fejl efter skrivning.");
        }));
        Assert.All(before, pair => Assert.Equal(pair.Value, File.ReadAllText(pair.Key)));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupAndSubsequentEditsKeepVersionsOnDiskOnly(bool split)
    {
        using var server = new TestServer { Split = split };
        var chat = AddChat(Path.Combine(server.CatalogPath + ".state", "chats"));
        var store = server.Services.GetRequiredService<CatalogStore>();
        var chats = server.Services.GetRequiredService<ActiveScenarios>();
        var snapshot = store.Snapshot();
        Assert.DoesNotContain(DataSchema.Field, snapshot.Json);
        Assert.NotNull(store.Save(snapshot.Json.Replace("Fast A", "Ny A"), snapshot.ETag));
        Assert.Equal("Ny A", store.Current.Characters["a"].SystemPrompt);
        var active = chats.Find("gemt-chat")!;
        Assert.Equal(active.Revision, Read(chat)["revision"]!.GetValue<Guid>());
        chats.Update(active.Id, new(active.Revision, active.Title, active.Scene.Prompt, "Ny note"), false);
        Assert.Equal("Ny note", chats.Find("gemt-chat")!.Notes);
        var created = chats.GetOrCreate("new", () => active with { ChatId = "new" })!;
        var files = new List<string> { server.CatalogPath, chat, Path.Combine(Path.GetDirectoryName(chat)!, created.Id + ".json") };
        if (split)
        {
            files.Add(Path.Combine(server.DirectoryPath, "characters", "a.json"));
            files.Add(Path.Combine(server.DirectoryPath, "scenarios", "inn.json"));
        }
        Assert.All(files, file => Assert.Equal(DataSchema.Current.Version, Read(file)[DataSchema.Field]!.GetValue<int>()));
        Assert.Equal(split, Read(server.CatalogPath)["characters"] is JsonArray);
    }

    private sealed class AppendStep(int version) : IDataMigration
    {
        public int Version => version;
        public void Up(DocumentKind kind, JsonObject document) =>
            document["trace"] = document["trace"]?.GetValue<string>() + Version;
    }

    [Fact]
    public void MigrationChainCannotSkipRepeatOrReorderSteps()
    {
        var first = new AppendStep(1);
        var second = new AppendStep(2);
        Assert.Throws<InvalidOperationException>(() => new DataSchema(second));
        Assert.Throws<InvalidOperationException>(() => new DataSchema(first, first));
        Assert.Throws<InvalidOperationException>(() => new DataSchema(second, first));
        var schema = new DataSchema(first, second);
        var legacy = schema.Read("test", "{}", DocumentKind.Character);
        Assert.Equal("12", legacy["trace"]!.GetValue<string>());
        var partial = schema.Read("test", """{"schema_version":1}""", DocumentKind.Scenario);
        Assert.Equal("2", partial["trace"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(legacy, schema.Read("test", schema.Write(legacy), DocumentKind.Character)));
        Assert.Throws<JsonException>(() => schema.Read("test", """{"schema_version":1,"schema_version":0}""", DocumentKind.Catalog));
    }
}
