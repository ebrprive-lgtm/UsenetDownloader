using System.Diagnostics;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class DownloadConfigurationTests
{
    [Fact]
    public void DownloadSchedule_UsesInclusiveStartAndExclusiveEnd()
    {
        Assert.True(DownloadSchedule.IsWithinWindow(new TimeOnly(9, 0), new TimeOnly(9, 0), new TimeOnly(17, 0)));
        Assert.True(DownloadSchedule.IsWithinWindow(new TimeOnly(16, 59), new TimeOnly(9, 0), new TimeOnly(17, 0)));
        Assert.False(DownloadSchedule.IsWithinWindow(new TimeOnly(17, 0), new TimeOnly(9, 0), new TimeOnly(17, 0)));
        Assert.False(DownloadSchedule.IsWithinWindow(new TimeOnly(8, 59), new TimeOnly(9, 0), new TimeOnly(17, 0)));
    }

    [Fact]
    public void DownloadSchedule_SupportsOvernightWindows()
    {
        Assert.True(DownloadSchedule.IsWithinWindow(new TimeOnly(23, 0), new TimeOnly(22, 0), new TimeOnly(7, 0)));
        Assert.True(DownloadSchedule.IsWithinWindow(new TimeOnly(6, 59), new TimeOnly(22, 0), new TimeOnly(7, 0)));
        Assert.False(DownloadSchedule.IsWithinWindow(new TimeOnly(12, 0), new TimeOnly(22, 0), new TimeOnly(7, 0)));
    }

    [Fact]
    public void DownloadSchedule_ReturnsTheNextWindowStart()
    {
        var now = new DateTime(2026, 12, 24, 18, 30, 0);

        var nextStart = DownloadSchedule.GetNextWindowStart(
            now,
            new TimeOnly(9, 0),
            new TimeOnly(17, 0));

        Assert.Equal(new DateTime(2026, 12, 25, 9, 0, 0), nextStart);
    }

    [Fact]
    public async Task BandwidthThrottle_SharesTheConfiguredLimitAcrossConcurrentReads()
    {
        var throttle = new BandwidthThrottle();
        throttle.SetLimit(16);
        var stopwatch = Stopwatch.StartNew();

        await Task.WhenAll(
            throttle.WaitAsync(1024, CancellationToken.None).AsTask(),
            throttle.WaitAsync(1024, CancellationToken.None).AsTask());

        Assert.True(stopwatch.ElapsedMilliseconds >= 80, $"Expected throttling, got {stopwatch.ElapsedMilliseconds} ms.");
    }

    [Fact]
    public async Task DiskSpacePreflight_ChecksDeclaredSegmentSizes()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "large.nzb");
        await File.WriteAllTextAsync(path, """
            <nzb><file subject='"file.bin"'><segments>
              <segment number="1" bytes="2048">one@example</segment>
            </segments></file></nzb>
            """);
        var service = new DiskSpacePreflightService(_ => 1024);

        var result = await service.CheckAsync([path], directory.Path);

        Assert.NotNull(result);
        Assert.Equal(2048, result.EstimatedBytes);
        Assert.Equal(1024, result.AvailableBytes);
        Assert.Contains("Estimated NZB size", result.Warning);
        Assert.Contains("exceeds available disk space", result.Warning);
    }

    [Fact]
    public async Task DiskSpacePreflight_SkipsTheDriveCheckWhenSegmentSizeIsUnknown()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "unknown.nzb");
        await File.WriteAllTextAsync(path, """
            <nzb><file><segments><segment number="1">one@example</segment></segments></file></nzb>
            """);
        var service = new DiskSpacePreflightService(_ => throw new InvalidOperationException("Should not be called."));

        var result = await service.CheckAsync([path], directory.Path);

        Assert.NotNull(result);
        Assert.Null(result.EstimatedBytes);
        Assert.Contains("do not declare their size", result.Warning);
    }
}
