using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class RelatedDownloadFilesServiceTests
{
    [Fact]
    public void Remove_DeletesRelatedPathsWithinRootAndKeepsPathsOutsideRoot()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var downloadRoot = Path.Combine(temporaryDirectory.Path, "downloads");
        var extractedDirectory = Path.Combine(downloadRoot, "extracted");
        var unrelatedDirectory = Path.Combine(temporaryDirectory.Path, "other");
        Directory.CreateDirectory(extractedDirectory);
        Directory.CreateDirectory(unrelatedDirectory);
        var downloadedFile = Path.Combine(downloadRoot, "movie.part1.rar");
        var extractedFile = Path.Combine(extractedDirectory, "movie.mkv");
        var outsideFile = Path.Combine(unrelatedDirectory, "keep.txt");
        File.WriteAllText(downloadedFile, "download");
        File.WriteAllText(extractedFile, "extracted");
        File.WriteAllText(outsideFile, "keep");

        var result = new RelatedDownloadFilesService().Remove(
            downloadRoot,
            [downloadedFile, outsideFile],
            [extractedDirectory]);

        Assert.False(File.Exists(downloadedFile));
        Assert.False(Directory.Exists(extractedDirectory));
        Assert.True(File.Exists(outsideFile));
        Assert.Contains(downloadedFile, result.RemovedFiles);
        Assert.Contains(extractedDirectory, result.RemovedDirectories);
        Assert.Contains(result.Warnings, warning => warning.Contains("outside", StringComparison.OrdinalIgnoreCase));
    }
}
