using UsenetDownloader.Models;

namespace UsenetDownloader.Tests;

public sealed class DownloadEntryTests
{
    [Fact]
    public void Status_UpdatesDownloadCapabilities()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");
        var notifications = new List<string?>();
        entry.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        entry.Status = "Downloading";

        Assert.True(entry.IsActive);
        Assert.True(entry.CanPause);
        Assert.False(entry.CanRetry);
        Assert.Contains(nameof(DownloadEntry.CanPause), notifications);
        Assert.Contains(nameof(DownloadEntry.DisplayStatus), notifications);
    }

    [Fact]
    public async Task PauseAndResume_BlockAndReleaseWaiters()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb") { Status = "Downloading" };

        Assert.True(entry.Pause());
        Assert.True(entry.IsPaused);
        Assert.Equal("Paused", entry.DisplayStatus);
        Assert.False(entry.CanPause);
        Assert.True(entry.CanResume);
        var pausedTask = entry.WaitWhilePausedAsync(CancellationToken.None);
        Assert.False(pausedTask.IsCompleted);

        Assert.True(entry.Resume());
        await pausedTask;

        Assert.False(entry.IsPaused);
        Assert.Equal("Downloading", entry.DisplayStatus);
        Assert.True(entry.CanPause);
        Assert.False(entry.CanResume);
    }

    [Fact]
    public async Task WaitWhilePausedAsync_CanBeCancelled()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb") { Status = "Downloading" };
        entry.Pause();
        using var cancellation = new CancellationTokenSource();

        var wait = entry.WaitWhilePausedAsync(cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public void AddLog_NormalizesLinesAndBoundsEntryCountAndLength()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");
        entry.AddLog(" first\r\nsecond ");
        entry.AddLog(new string('x', 600));
        Assert.Equal(500, entry.LogEntries[0].Length);
        Assert.EndsWith("...", entry.LogEntries[0]);
        for (var index = 0; index < 205; index++)
        {
            entry.AddLog($"entry {index}");
        }

        Assert.Equal(200, entry.LogEntries.Count);
        Assert.Contains("entry 204", entry.LogEntries[0]);
        Assert.Contains("entry 5", entry.LogEntries[^1]);
        Assert.All(entry.LogEntries, entryLog => Assert.DoesNotContain('\n', entryLog));
    }

    [Fact]
    public void AddLog_IgnoresBlankMessages()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");

        entry.AddLog(" \r\n\t ");

        Assert.Empty(entry.LogEntries);
    }

    [Fact]
    public void Restore_ConvertsInterruptedAndUnknownStatusesToRetryableFailures()
    {
        var interrupted = DownloadEntry.Restore(HistoryItem(status: "Downloading", progress: 35));
        var unknown = DownloadEntry.Restore(HistoryItem(status: "Future status", progress: double.NaN));

        Assert.Equal("Failed", interrupted.Status);
        Assert.Contains("closed", interrupted.FailureDetails, StringComparison.OrdinalIgnoreCase);
        Assert.True(interrupted.CanRetry);
        Assert.Equal("Failed", unknown.Status);
        Assert.Contains("not recognized", unknown.FailureDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, unknown.Progress);
        Assert.True(unknown.CanRetry);
    }

    [Fact]
    public void Restore_ConvertsInterruptedExtractionToRetryableFailure()
    {
        var entry = DownloadEntry.Restore(HistoryItem(status: "Extracting", progress: 100));

        Assert.Equal("Failed", entry.Status);
        Assert.Contains("closed", entry.FailureDetails, StringComparison.OrdinalIgnoreCase);
        Assert.True(entry.CanRetry);
    }

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(25, 25)]
    [InlineData(150, 100)]
    public void Restore_ClampsProgress(double savedProgress, double expectedProgress)
    {
        var entry = DownloadEntry.Restore(HistoryItem(progress: savedProgress));

        Assert.Equal(expectedProgress, entry.Progress);
    }

    [Fact]
    public void HistoryRoundTrip_PreservesEntryAndLogState()
    {
        using var directory = new TemporaryDirectory();
        var extractedDirectory = Path.Combine(directory.Path, "extracted");
        Directory.CreateDirectory(extractedDirectory);
        var id = Guid.NewGuid();
        var entry = new DownloadEntry("sample.bin", "sample.nzb", "staging", id, "resume")
        {
            Progress = 42,
            ProgressText = "Downloading",
            OutputPaths = ["output.bin"],
            RetryableSegmentCount = 3,
            Status = "Failed"
        };
        entry.RecordCompletedMetrics(4096, 2048, 12.5);
        entry.SetSourceFingerprint(new string('A', 64));
        entry.AddExtractedDirectory(extractedDirectory);
        entry.SetFailureDetails("temporary network failure");
        entry.SetExtractionFailure("a RAR entry was truncated");
        entry.SetDownloadWarnings("one missing article");
        entry.AddLog("started");

        var restored = DownloadEntry.Restore(entry.ToHistoryItem());

        Assert.Equal(id, restored.Id);
        Assert.Equal(entry.Name, restored.Name);
        Assert.Equal(entry.SourcePath, restored.SourcePath);
        Assert.Equal(entry.TemporaryDirectory, restored.TemporaryDirectory);
        Assert.Equal(entry.ResumeDirectory, restored.ResumeDirectory);
        Assert.Equal(entry.Progress, restored.Progress);
        Assert.Equal(entry.ProgressText, restored.ProgressText);
        Assert.Equal(entry.OutputPaths, restored.OutputPaths);
        Assert.Equal(entry.FailureDetails, restored.FailureDetails);
        Assert.Equal(entry.ExtractionFailureDetails, restored.ExtractionFailureDetails);
        Assert.True(restored.HasExtractionFailure);
        Assert.Equal(entry.WarningsText, restored.WarningsText);
        Assert.Equal(entry.RetryableSegmentCount, restored.RetryableSegmentCount);
        Assert.Equal(entry.SourceFingerprint, restored.SourceFingerprint);
        Assert.Equal(entry.ExtractedDirectories, restored.ExtractedDirectories);
        Assert.Equal(entry.LogEntries, restored.LogEntries);
        Assert.Equal(4096, restored.CompletedDataBytes);
        Assert.Equal(12.5, restored.CompletedElapsedSeconds);
        Assert.Equal(2048, restored.CompletedTransferBytes);
        Assert.True(restored.CanRetry);
    }

    [Fact]
    public void ExtractionFailureDoesNotKeepACompletedCardActive()
    {
        var entry = new DownloadEntry("movie.rar", "movie.nzb")
        {
            Status = "Completed with warnings"
        };

        entry.SetExtractionFailure("The first volume is missing.");

        Assert.False(entry.IsActive);
        Assert.True(entry.HasExtractionFailure);
    }

    [Fact]
    public void CanRemoveRelatedFiles_RequiresFailureAndRelatedPaths()
    {
        var entry = new DownloadEntry("movie.rar", "movie.nzb");
        var notifications = new List<string?>();
        entry.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        entry.SetExtractionFailure("The first volume is missing.");
        Assert.False(entry.CanRemoveRelatedFiles);

        entry.OutputPaths = ["movie.part1.rar"];

        Assert.True(entry.CanRemoveRelatedFiles);
        Assert.Contains(nameof(DownloadEntry.CanRemoveRelatedFiles), notifications);

        entry.OutputPaths = [];

        Assert.False(entry.CanRemoveRelatedFiles);
    }

    [Fact]
    public void RetryLifecycle_OnlyAllowsOneRetryAtATime()
    {
        var entry = DownloadEntry.Restore(HistoryItem(status: "Failed"));

        Assert.True(entry.CanRetry);
        Assert.True(entry.TryBeginRetry());
        Assert.False(entry.CanRetry);
        Assert.False(entry.TryBeginRetry());
        entry.CancelRetryPreparation();
        Assert.True(entry.CanRetry);

        entry.ResetForRetry();

        Assert.Equal("Queued", entry.Status);
        Assert.False(entry.CanRetry);
        Assert.Empty(entry.FailureDetails);
        Assert.Empty(entry.WarningsText);
    }

    [Fact]
    public void ResumeDirectory_IsScopedToEntryIdentity()
    {
        var id = Guid.NewGuid();
        var entry = new DownloadEntry("file.bin", "file.nzb", id: id);
        var path = entry.EnsureResumeDirectory(Path.GetTempPath());

        Assert.True(entry.IsValidResumeDirectory(path));
        Assert.EndsWith(id.ToString("N"), path, StringComparison.OrdinalIgnoreCase);
        Assert.False(entry.IsValidResumeDirectory(Path.Combine(Path.GetTempPath(), "elsewhere")));

        var restoredWithUnsafePath = DownloadEntry.Restore(HistoryItem(resumeDirectory: Path.GetTempPath()));
        Assert.False(restoredWithUnsafePath.IsValidResumeDirectory(restoredWithUnsafePath.ResumeDirectory));
    }

    [Fact]
    public void GetRunnableOutputPath_SkipsExecutablesAndRecoveryFiles()
    {
        using var directory = new TemporaryDirectory();
        var executable = Path.Combine(directory.Path, "installer.exe");
        var par2 = Path.Combine(directory.Path, "repair.par2");
        var media = Path.Combine(directory.Path, "video.mkv");
        File.WriteAllText(executable, "");
        File.WriteAllText(par2, "");
        File.WriteAllText(media, "");
        var entry = new DownloadEntry("download", "source.nzb")
        {
            OutputPaths = [executable, par2, media]
        };

        Assert.Equal(media, entry.GetRunnableOutputPath());
        Assert.True(entry.CanRun);
    }

    [Fact]
    public void AddExtractedDirectory_MakesExistingFolderRunnableAndPersistsIt()
    {
        using var directory = new TemporaryDirectory();
        var extractedDirectory = Path.Combine(directory.Path, "extracted");
        Directory.CreateDirectory(extractedDirectory);
        var entry = new DownloadEntry("download", "source.nzb");

        entry.AddExtractedDirectory(extractedDirectory);
        entry.AddExtractedDirectory(extractedDirectory);
        var restored = DownloadEntry.Restore(entry.ToHistoryItem());

        Assert.True(entry.CanRun);
        Assert.Equal(Path.GetFullPath(extractedDirectory), entry.GetRunnableOutputDirectory());
        Assert.Single(entry.ExtractedDirectories);
        Assert.Equal(entry.ExtractedDirectories, restored.ExtractedDirectories);
        Assert.Equal(entry.GetRunnableOutputDirectory(), restored.GetRunnableOutputDirectory());
    }

    [Fact]
    public void Warnings_AreDeduplicatedAndExposeState()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");
        var notifications = new List<string?>();
        entry.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        entry.ReportUnavailableArticles(2, "first issue");
        entry.AddWarning("one more");
        entry.AddWarning("one more");

        Assert.True(entry.HasWarnings);
        Assert.Contains("2 article(s)", entry.WarningsText);
        Assert.Contains("one more", entry.WarningsText);
        Assert.Equal(1, entry.WarningsText.Split("one more", StringSplitOptions.None).Length - 1);
        entry.SetDownloadWarnings("specific download warning");
        Assert.Equal("specific download warning", entry.WarningsText);
        Assert.Contains(nameof(DownloadEntry.HasWarnings), notifications);
    }

    [Fact]
    public void Cancel_CancelsCurrentAttemptToken()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");

        entry.Cancel();

        Assert.True(entry.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task TransferMetrics_ReportSpeedEtaAndFinalAverage()
    {
        var entry = new DownloadEntry("file.bin", "file.nzb");
        var attempt = entry.BeginDownloadAttempt();
        entry.Status = "Downloading";
        await Task.Delay(25);

        entry.UpdateTransferMetrics(2048, 4096);

        Assert.True(entry.HasMetrics);
        Assert.Contains("KB/s", entry.MetricsText);
        Assert.Contains("ETA", entry.MetricsText);
        Assert.True(entry.IsCurrentDownloadAttempt(attempt));
        Assert.False(entry.IsCurrentDownloadAttempt(attempt + 1));

        entry.CompleteDownloadAttempt();

        Assert.Contains("Average", entry.MetricsText);
        Assert.Contains("Elapsed", entry.MetricsText);
    }

    private static DownloadHistoryItem HistoryItem(
        string status = "Queued",
        double progress = 0,
        string? resumeDirectory = null) =>
        new(
            "sample.bin",
            "sample.nzb",
            null,
            status,
            progress,
            "Waiting",
            "",
            "",
            [],
            [],
            Guid.NewGuid(),
            resumeDirectory);
}
