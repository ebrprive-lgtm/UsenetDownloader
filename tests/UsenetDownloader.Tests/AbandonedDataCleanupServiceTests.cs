using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class AbandonedDataCleanupServiceTests
{
    [Fact]
    public void Preview_FindsOldUntrackedResumeAndStagingFoldersOnly()
    {
        using var directory = new TemporaryDirectory();
        var downloadRoot = Path.Combine(directory.Path, "downloads");
        var temporaryRoot = Path.Combine(directory.Path, "temp");
        var resumeRoot = Path.Combine(downloadRoot, ".usenet-resume");
        Directory.CreateDirectory(resumeRoot);
        Directory.CreateDirectory(temporaryRoot);

        var staleResume = Path.Combine(resumeRoot, Guid.NewGuid().ToString("N"));
        var trackedResume = Path.Combine(resumeRoot, Guid.NewGuid().ToString("N"));
        var staleStaging = Path.Combine(temporaryRoot, $"UsenetDownloader-Nzb-{Guid.NewGuid():N}");
        var trackedStaging = Path.Combine(temporaryRoot, $"UsenetDownloader-Nzb-{Guid.NewGuid():N}");
        var recentStaging = Path.Combine(temporaryRoot, $"UsenetDownloader-Nzb-{Guid.NewGuid():N}");
        CreateOldFolder(staleResume);
        CreateOldFolder(trackedResume);
        CreateOldFolder(staleStaging);
        CreateOldFolder(trackedStaging);
        CreateOldFolder(recentStaging);
        SetFolderLastWriteTime(recentStaging, DateTime.UtcNow);
        var now = DateTimeOffset.UtcNow;

        var preview = new AbandonedDataCleanupService(temporaryRoot).Preview(
            downloadRoot,
            [trackedResume, trackedStaging],
            30,
            now);

        Assert.Equal(
            new[] { staleResume, staleStaging }.OrderBy(path => path, StringComparer.OrdinalIgnoreCase),
            preview.Candidates.Select(candidate => candidate.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        Assert.Contains(preview.Candidates, candidate => candidate.Kind == "Resume data");
        Assert.Contains(preview.Candidates, candidate => candidate.Kind == "Staged NZB data");
        Assert.All(preview.Candidates, candidate => Assert.Equal(1, candidate.FileCount));
    }

    [Fact]
    public void Cleanup_RechecksAgeAndProtectionBeforeDeletingPreviewedFolders()
    {
        using var directory = new TemporaryDirectory();
        var downloadRoot = Path.Combine(directory.Path, "downloads");
        var temporaryRoot = Path.Combine(directory.Path, "temp");
        var resumeRoot = Path.Combine(downloadRoot, ".usenet-resume");
        Directory.CreateDirectory(resumeRoot);
        Directory.CreateDirectory(temporaryRoot);

        var protectedPath = Path.Combine(resumeRoot, Guid.NewGuid().ToString("N"));
        var becameRecentPath = Path.Combine(resumeRoot, Guid.NewGuid().ToString("N"));
        var removablePath = Path.Combine(resumeRoot, Guid.NewGuid().ToString("N"));
        CreateOldFolder(protectedPath);
        CreateOldFolder(becameRecentPath);
        CreateOldFolder(removablePath);
        var service = new AbandonedDataCleanupService(temporaryRoot);
        var now = DateTimeOffset.UtcNow;
        var preview = service.Preview(downloadRoot, [], 30, now);
        SetFolderLastWriteTime(becameRecentPath, now.UtcDateTime);

        var result = service.Cleanup(
            downloadRoot,
            [protectedPath],
            30,
            now,
            preview.Candidates.Select(candidate => candidate.Path));

        Assert.Equal([removablePath], result.RemovedPaths);
        Assert.False(Directory.Exists(removablePath));
        Assert.True(Directory.Exists(protectedPath));
        Assert.True(Directory.Exists(becameRecentPath));
    }

    private static void CreateOldFolder(string path)
    {
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "resume.part"), "data");
        SetFolderLastWriteTime(path, DateTime.UtcNow.AddDays(-60));
    }

    private static void SetFolderLastWriteTime(string path, DateTime lastWriteTimeUtc)
    {
        foreach (var filePath in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(filePath, lastWriteTimeUtc);
        }

        foreach (var directoryPath in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
            .OrderByDescending(value => value.Length))
        {
            Directory.SetLastWriteTimeUtc(directoryPath, lastWriteTimeUtc);
        }

        Directory.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
    }
}
