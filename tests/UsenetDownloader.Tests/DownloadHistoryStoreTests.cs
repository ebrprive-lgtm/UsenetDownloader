using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class DownloadHistoryStoreTests
{
    [Fact]
    public async Task LoadAsync_ReturnsEmptyListWhenNoHistoryExists()
    {
        using var directory = new TemporaryDirectory();
        var store = new DownloadHistoryStore(Path.Combine(directory.Path, "history.json"));

        var history = await store.LoadAsync();

        Assert.Empty(history);
    }

    [Fact]
    public async Task SaveAndLoad_PreservesHistoryAndUsesAtomicReplacement()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "history.json");
        var store = new DownloadHistoryStore(path);
        var expected = new[]
        {
            new DownloadHistoryItem(
                "movie.mkv",
                "movie.nzb",
                null,
                "Completed",
                100,
                "Complete",
                "",
                "one warning",
                ["movie.mkv"],
                ["download started"],
                Guid.NewGuid(),
                "resume",
                SourceFingerprint: new string('A', 64),
                ExtractedDirectories: ["extracted"])
        };

        store.Save(expected);
        var actual = await store.LoadAsync();

        var restored = Assert.Single(actual);
        Assert.Equal(expected[0].Name, restored.Name);
        Assert.Equal(expected[0].SourcePath, restored.SourcePath);
        Assert.Equal(expected[0].Status, restored.Status);
        Assert.Equal(expected[0].Progress, restored.Progress);
        Assert.Equal(expected[0].WarningsText, restored.WarningsText);
        Assert.Equal(expected[0].OutputPaths, restored.OutputPaths);
        Assert.Equal(expected[0].LogEntries, restored.LogEntries);
        Assert.Equal(expected[0].Id, restored.Id);
        Assert.Equal(expected[0].ResumeDirectory, restored.ResumeDirectory);
        Assert.Equal(expected[0].SourceFingerprint, restored.SourceFingerprint);
        Assert.Equal(expected[0].ExtractedDirectories, restored.ExtractedDirectories);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists($"{path}.tmp"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    public async Task LoadAsync_RejectsInvalidOrEmptyHistory(string json)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "history.json");
        await File.WriteAllTextAsync(path, json);
        var store = new DownloadHistoryStore(path);

        await Assert.ThrowsAnyAsync<Exception>(() => store.LoadAsync());
    }
}
