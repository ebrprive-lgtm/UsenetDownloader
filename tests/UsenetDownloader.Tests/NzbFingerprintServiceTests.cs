using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class NzbFingerprintServiceTests
{
    [Fact]
    public async Task ComputeAsync_ReturnsTheSameFingerprintForIdenticalFilesAtDifferentPaths()
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "first.nzb");
        var secondPath = Path.Combine(directory.Path, "renamed-copy.nzb");
        var contents = "<nzb>same content</nzb>";
        await File.WriteAllTextAsync(firstPath, contents);
        await File.WriteAllTextAsync(secondPath, contents);

        var firstFingerprint = await NzbFingerprintService.ComputeAsync(firstPath);
        var secondFingerprint = await NzbFingerprintService.ComputeAsync(secondPath);

        Assert.Equal(firstFingerprint, secondFingerprint);
        Assert.Equal(64, firstFingerprint.Length);
    }

    [Fact]
    public async Task ComputeAsync_ReturnsDifferentFingerprintsForDifferentContents()
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "first.nzb");
        var secondPath = Path.Combine(directory.Path, "second.nzb");
        await File.WriteAllTextAsync(firstPath, "<nzb>first</nzb>");
        await File.WriteAllTextAsync(secondPath, "<nzb>second</nzb>");

        var firstFingerprint = await NzbFingerprintService.ComputeAsync(firstPath);
        var secondFingerprint = await NzbFingerprintService.ComputeAsync(secondPath);

        Assert.NotEqual(firstFingerprint, secondFingerprint);
    }
}
