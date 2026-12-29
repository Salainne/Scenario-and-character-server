using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace ScenarioServer.Tests;

public class CatalogFileTests
{
    [Fact]
    public void SplitPreservesOrderAndDataAndOnlySavesEditedFiles()
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(TestServer.Json), JsonNode.Parse(original.Json)));
        var index = File.ReadAllText(server.CatalogPath);
        Assert.DoesNotContain("Fast A", index);
        Assert.Equal(["harbour", "inn"], store.Current.Scenarios.Keys);
        var folder = Path.Combine(server.DirectoryPath, "characters");
        var first = Path.Combine(folder, "a.json");
        var second = Path.Combine(folder, "b.json");
        var backup = Assert.Single(Directory.GetFiles(server.CatalogPath + ".state/backups"));
        Assert.Equal(TestServer.Json, File.ReadAllText(backup));
        var timestamp = DateTime.UtcNow.AddYears(-1);
        File.SetLastWriteTimeUtc(second, timestamp);
        var before = File.GetLastWriteTimeUtc(second);
        var updated = original.Json.Replace("Fast A", "Ændret");
        var etag = store.Save(updated, original.ETag);
        Assert.NotNull(etag);
        Assert.Equal(before, File.GetLastWriteTimeUtc(second));
        Assert.Equal(index, File.ReadAllText(server.CatalogPath));
        Assert.Contains("Ændret", File.ReadAllText(first));
        Assert.Equal(etag, new CatalogFiles(server.CatalogPath).Version);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(updated), JsonNode.Parse(new CatalogFiles(server.CatalogPath).Json)));
        Assert.Null(store.Save(original.Json, original.ETag));
    }

    [Fact]
    public void ManualEditsAreReloadedAndBrokenOrMissingFilesPreventOverwrites()
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var path = Path.Combine(server.DirectoryPath, "scenarios", "inn.json");
        var original = store.Snapshot();
        var manual = File.ReadAllText(path).Replace("På kroen.", "I skoven.");
        File.WriteAllText(path, "{");
        store.Reload();
        Assert.Equal(original, store.Snapshot());
        Assert.Null(store.Save(original.Json, original.ETag));
        File.Delete(path);
        Assert.Null(store.Save(original.Json, original.ETag));
        File.WriteAllText(path, manual);
        Assert.Null(store.Save(original.Json, original.ETag));
        store.Reload();
        Assert.Equal("I skoven.", store.Current.Scenarios["inn"].Prompt);
        Assert.NotEqual(original.ETag, store.Snapshot().ETag);
    }

    [Fact]
    public void ReplacingTheCatalogCreatesAndRemovesFilesButProtectsUnregisteredFiles()
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var path = Path.Combine(server.DirectoryPath, "scenarios", "island.json");
        var original = store.Snapshot();
        File.WriteAllText(path, "Manual");
        Assert.Throws<InvalidDataException>(() => store.Save(WardrobeTests.Json, original.ETag));
        Assert.Equal("Manual", File.ReadAllText(path));
        Assert.Equal(original, store.Snapshot());
        File.Delete(path);
        Assert.NotNull(store.Save(WardrobeTests.Json, original.ETag));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(Path.Combine(server.DirectoryPath, "characters", "b.json")));
        Assert.Equal(["island", "boat", "beach"], store.Current.Scenarios.Keys);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("NUL")]
    [InlineData("A")]
    public void BadOrConflictingFileNamesCannotChangeTheCatalog(string key)
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        var next = JsonNode.Parse(original.Json)!;
        next["characters"]![key] = next["characters"]!["a"]!.DeepClone();
        Assert.Throws<InvalidDataException>(() => store.Save(next.ToJsonString(), original.ETag));
        Assert.Equal(original, store.Snapshot());
    }

    [Fact]
    public void AFailedInstallRestoresPreviouslyReplacedFiles()
    {
        using var server = new TestServer { Split = true };
        var store = server.Services.GetRequiredService<CatalogStore>();
        var original = store.Snapshot();
        // This directory blocks installation after a.json and island.json have been written.
        Directory.CreateDirectory(Path.Combine(server.DirectoryPath, "scenarios", "boat.json"));
        var error = Record.Exception(() => store.Save(WardrobeTests.Json, original.ETag));
        Assert.True(error is IOException or UnauthorizedAccessException);
        var restored = new CatalogFiles(server.CatalogPath);
        Assert.Equal(original.ETag, restored.Version);
        Assert.False(File.Exists(Path.Combine(server.DirectoryPath, "scenarios", "island.json")));
        Assert.Empty(Directory.GetFiles(server.DirectoryPath, "*.tmp*", SearchOption.AllDirectories));
    }
}
