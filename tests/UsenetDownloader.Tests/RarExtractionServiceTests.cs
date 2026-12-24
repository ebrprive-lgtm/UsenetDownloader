using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class RarExtractionServiceTests
{
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task TryExtractAsync_RejectsEmptyOrRelativeTraversalFolderNames(string folderName)
    {
        using var directory = new TemporaryDirectory();
        var archivePath = Path.Combine(directory.Path, "input.rar");
        await File.WriteAllBytesAsync(archivePath, []);

        await Assert.ThrowsAsync<ArgumentException>(
            () => new RarExtractionService().TryExtractAsync(archivePath, folderName, []));
    }

    [Fact]
    public async Task TryExtractAsync_ReturnsFailureForInvalidArchive()
    {
        using var directory = new TemporaryDirectory();
        var archivePath = Path.Combine(directory.Path, "corrupt.rar");
        await File.WriteAllTextAsync(archivePath, "not a rar archive");

        var result = await new RarExtractionService().TryExtractAsync(
            archivePath,
            "extracted",
            []);

        Assert.Null(result.OutputDirectory);
        Assert.NotNull(result.FailureReason);
        Assert.Empty(Directory.EnumerateDirectories(directory.Path, ".corrupt.extracting-*"));
        Assert.Empty(Directory.EnumerateDirectories(directory.Path, ".extracted-entry-*"));
    }

    [Fact]
    public async Task TryExtractAsync_PropagatesPreCancelledToken()
    {
        using var directory = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new RarExtractionService().TryExtractAsync(
                Path.Combine(directory.Path, "unused.rar"),
                "extracted",
                [],
                cancellation.Token));
    }
}
