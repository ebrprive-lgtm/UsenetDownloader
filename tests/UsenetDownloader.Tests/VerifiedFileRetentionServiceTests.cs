using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class VerifiedFileRetentionServiceTests
{
    [Fact]
    public void ScheduleAndCleanupDue_PersistUntilTheConfiguredRetentionPeriodExpires()
    {
        using var directory = new TemporaryDirectory();
        var downloadRoot = Path.Combine(directory.Path, "downloads");
        Directory.CreateDirectory(downloadRoot);
        var archive = Path.Combine(downloadRoot, "movie.rar");
        var recoveryFile = Path.Combine(downloadRoot, "repair.par2");
        File.WriteAllText(archive, "archive");
        File.WriteAllText(recoveryFile, "recovery");
        var schedulePath = Path.Combine(directory.Path, "retention.json");
        var now = DateTimeOffset.Parse("2025-01-01T12:00:00Z");
        var service = new VerifiedFileRetentionService(schedulePath);

        var scheduled = service.Schedule([archive, recoveryFile], downloadRoot, 2, now);
        var beforeExpiry = new VerifiedFileRetentionService(schedulePath)
            .CleanupDue(now.AddDays(2).AddTicks(-1));

        Assert.Equal(2, scheduled.ScheduledFileCount);
        Assert.Empty(scheduled.Warnings);
        Assert.Equal(0, beforeExpiry.RemovedFileCount);
        Assert.True(File.Exists(archive));
        Assert.True(File.Exists(recoveryFile));

        var afterExpiry = new VerifiedFileRetentionService(schedulePath)
            .CleanupDue(now.AddDays(2));

        Assert.Equal(2, afterExpiry.RemovedFileCount);
        Assert.Empty(afterExpiry.Warnings);
        Assert.False(File.Exists(archive));
        Assert.False(File.Exists(recoveryFile));
    }

    [Fact]
    public void Schedule_RejectsUnsupportedAndOutOfRootFiles()
    {
        using var directory = new TemporaryDirectory();
        var downloadRoot = Path.Combine(directory.Path, "downloads");
        Directory.CreateDirectory(downloadRoot);
        var textFile = Path.Combine(downloadRoot, "notes.txt");
        var outsideArchive = Path.Combine(directory.Path, "outside.rar");
        File.WriteAllText(textFile, "keep");
        File.WriteAllText(outsideArchive, "keep");
        var service = new VerifiedFileRetentionService(Path.Combine(directory.Path, "retention.json"));

        var result = service.Schedule(
            [textFile, outsideArchive],
            downloadRoot,
            1,
            DateTimeOffset.UtcNow);

        Assert.Equal(0, result.ScheduledFileCount);
        Assert.Equal(2, result.Warnings.Count);
        var cleanup = service.CleanupDue(DateTimeOffset.UtcNow.AddDays(2));
        Assert.Equal(0, cleanup.RemovedFileCount);
        Assert.True(File.Exists(textFile));
        Assert.True(File.Exists(outsideArchive));
    }
}
