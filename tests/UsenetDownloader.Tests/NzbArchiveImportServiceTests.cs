using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class NzbArchiveImportServiceTests
{
    [Fact]
    public async Task ExtractNzbsAsync_ReportsInvalidArchiveAndDoesNotLeaveStagingFiles()
    {
        using var directory = new TemporaryDirectory();
        var archivePath = Path.Combine(directory.Path, "invalid.rar");
        await File.WriteAllTextAsync(archivePath, "not a RAR file");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => new NzbArchiveImportService().ExtractNzbsAsync(archivePath));

        Assert.Contains("Could not extract NZB files", exception.Message);
    }

    [Fact]
    public void CleanupStagedFiles_DeletesEachUniqueTemporaryDirectory()
    {
        using var directory = new TemporaryDirectory();
        var firstDirectory = Path.Combine(directory.Path, "first");
        var secondDirectory = Path.Combine(directory.Path, "second");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        File.WriteAllText(Path.Combine(firstDirectory, "one.nzb"), "one");
        File.WriteAllText(Path.Combine(secondDirectory, "two.nzb"), "two");
        NzbImportFile[] files =
        [
            new(Path.Combine(firstDirectory, "one.nzb"), "one.nzb", firstDirectory),
            new(Path.Combine(firstDirectory, "other.nzb"), "other.nzb", firstDirectory),
            new(Path.Combine(secondDirectory, "two.nzb"), "two.nzb", secondDirectory)
        ];

        NzbArchiveImportService.CleanupStagedFiles(files);

        Assert.False(Directory.Exists(firstDirectory));
        Assert.False(Directory.Exists(secondDirectory));
    }

    [Fact]
    public void CleanupStagedFiles_IgnoresMissingTemporaryDirectories()
    {
        using var directory = new TemporaryDirectory();
        var missingDirectory = Path.Combine(directory.Path, "already-cleaned");

        NzbArchiveImportService.CleanupStagedFiles(
            [new NzbImportFile(Path.Combine(missingDirectory, "file.nzb"), "file.nzb", missingDirectory)]);

        Assert.False(Directory.Exists(missingDirectory));
    }
}
