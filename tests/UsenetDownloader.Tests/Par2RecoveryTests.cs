using System.Buffers.Binary;
using System.Text;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class Par2RecoveryTests
{
    [Theory]
    [InlineData("set.vol00+01.par2", true)]
    [InlineData("set.VOL12+3.PAR2", true)]
    [InlineData("set.par2", false)]
    [InlineData("set.vol.par2", false)]
    public void IsRecoveryVolume_RecognizesVolumeFileNames(string name, bool expected)
    {
        Assert.Equal(expected, Par2RecoveryFileCleaner.IsRecoveryVolume(name));
    }

    [Fact]
    public void Par2ExecutableResolver_FindsConfiguredExecutablePath()
    {
        using var directory = new TemporaryDirectory();
        var executable = Path.Combine(directory.Path, "par2.exe");
        File.WriteAllText(executable, "");

        Assert.Equal(Path.GetFullPath(executable), Par2ExecutableResolver.Resolve(executable));
        Assert.True(Par2ExecutableResolver.IsAvailable(executable));
        Assert.Null(Par2ExecutableResolver.Resolve(Path.Combine(directory.Path, "missing.exe")));
        Assert.False(Par2ExecutableResolver.IsAvailable("\0"));
    }

    [Fact]
    public void DeleteRecoverySetFiles_RemovesOnlyFilesWithMatchingSetId()
    {
        using var directory = new TemporaryDirectory();
        var index = Path.Combine(directory.Path, "set.par2");
        var volume = Path.Combine(directory.Path, "set.vol00+01.par2");
        var unrelated = Path.Combine(directory.Path, "other.par2");
        WritePar2File(index, 0x11);
        WritePar2File(volume, 0x11);
        WritePar2File(unrelated, 0x22);

        var warning = Par2RecoveryFileCleaner.DeleteRecoverySetFiles(directory.Path, index);

        Assert.Null(warning);
        Assert.False(File.Exists(index));
        Assert.False(File.Exists(volume));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void GetRecoverySetFiles_ReturnsOnlyVerifiedFilesWithoutDeletingThem()
    {
        using var directory = new TemporaryDirectory();
        var index = Path.Combine(directory.Path, "set.par2");
        var volume = Path.Combine(directory.Path, "set.vol00+01.par2");
        var unrelated = Path.Combine(directory.Path, "other.par2");
        WritePar2File(index, 0x11);
        WritePar2File(volume, 0x11);
        WritePar2File(unrelated, 0x22);

        var (files, warning) = Par2RecoveryFileCleaner.GetRecoverySetFiles(directory.Path, index);

        Assert.Null(warning);
        Assert.Equal(new[] { index, volume }, files);
        Assert.True(File.Exists(index));
        Assert.True(File.Exists(volume));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void DeleteRecoverySetFiles_KeepsFilesWhenSetCannotBeVerified()
    {
        using var directory = new TemporaryDirectory();
        var index = Path.Combine(directory.Path, "invalid.par2");
        File.WriteAllBytes(index, Encoding.ASCII.GetBytes("not a PAR2 packet"));

        var warning = Par2RecoveryFileCleaner.DeleteRecoverySetFiles(directory.Path, index);

        Assert.NotNull(warning);
        Assert.True(File.Exists(index));
    }

    [Fact]
    public async Task ProcessDirectoryAsync_ReturnsSuccessWhenNoPar2FilesArePresent()
    {
        using var directory = new TemporaryDirectory();
        var service = new Par2RecoveryService();
        var result = await service.ProcessDirectoryAsync(
            directory.Path,
            [],
            "missing-par2-tool",
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        Assert.Equal(new Par2RecoveryResult("", false), result);
    }

    [Fact]
    public async Task ProcessDirectoryAsync_ReportsRecoveryVolumesWithoutIndex()
    {
        using var directory = new TemporaryDirectory();
        var volume = Path.Combine(directory.Path, "set.vol00+01.par2");
        File.WriteAllText(volume, "");
        var result = await new Par2RecoveryService().ProcessDirectoryAsync(
            directory.Path,
            [volume],
            "missing-par2-tool",
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        Assert.True(result.HasWarnings);
        Assert.Contains("without an index", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(volume));
    }

    [Fact]
    public async Task ProcessDirectoryAsync_ReportsMissingToolAndPreservesIndex()
    {
        using var directory = new TemporaryDirectory();
        var index = Path.Combine(directory.Path, "set.par2");
        WritePar2File(index, 0x44);
        var result = await new Par2RecoveryService().ProcessDirectoryAsync(
            directory.Path,
            [index],
            Path.Combine(directory.Path, "missing-par2-tool.exe"),
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        Assert.True(result.HasWarnings);
        Assert.Contains("not found", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(index));
    }

    [Fact]
    public async Task ProcessDirectoryAsync_ObservesCancellationBeforeStartingRepair()
    {
        using var directory = new TemporaryDirectory();
        var index = Path.Combine(directory.Path, "set.par2");
        var executable = Path.Combine(directory.Path, "par2.exe");
        WritePar2File(index, 0x44);
        File.WriteAllText(executable, "");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new Par2RecoveryService().ProcessDirectoryAsync(
                directory.Path,
                [index],
                executable,
                new InlineProgress<DownloadProgress>(),
                cancellation.Token));
    }

    private static void WritePar2File(string path, byte setIdByte)
    {
        var packet = new byte[64];
        Encoding.ASCII.GetBytes("PAR2\0PKT").CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(8), 64);
        packet.AsSpan(32, 16).Fill(setIdByte);
        File.WriteAllBytes(path, packet);
    }
}
