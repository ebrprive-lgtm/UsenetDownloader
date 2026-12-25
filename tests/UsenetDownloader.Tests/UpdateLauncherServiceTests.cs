using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class UpdateLauncherServiceTests
{
    [Fact]
    public void UpdateStoragePath_UsesPhysicalPackageLocalCacheForPackagedApp()
    {
        var localAppData = Path.Combine(Path.GetTempPath(), "test-user", "AppData", "Local");
        var packageFamilyName = "TestDownloader_12345";

        var result = UpdateStoragePath.GetUpdatesRoot(localAppData, packageFamilyName);

        Assert.Equal(
            Path.Combine(
                localAppData,
                "Packages",
                packageFamilyName,
                "LocalCache",
                "Local",
                "UsenetDownloader",
                "Updates"),
            result);
    }

    [Fact]
    public void UpdateStoragePath_DoesNotDuplicateAnExistingPackageLocalCachePath()
    {
        var packageFamilyName = "TestDownloader_12345";
        var localAppData = Path.Combine(
            Path.GetTempPath(),
            "test-user",
            "AppData",
            "Local",
            "Packages",
            packageFamilyName,
            "LocalCache",
            "Local");

        var result = UpdateStoragePath.GetUpdatesRoot(localAppData, packageFamilyName);

        Assert.Equal(Path.Combine(localAppData, "UsenetDownloader", "Updates"), result);
    }

    [Fact]
    public void FindNewerCachedExecutable_ReturnsHighestNewerRelease()
    {
        var updatesRoot = CreateTemporaryDirectory();
        try
        {
            var older = AddCachedExecutable(updatesRoot, "1.1.0", "old.exe");
            var newer = AddCachedExecutable(updatesRoot, "1.3.0", "new.exe");
            AddCachedExecutable(updatesRoot, "1.2.0", "current.exe");
            var service = new UpdateLauncherService(updatesRoot);

            var result = service.FindNewerCachedExecutable(new Version(1, 2, 0));

            Assert.Equal(newer, result);
            Assert.NotEqual(older, result);
        }
        finally
        {
            Directory.Delete(updatesRoot, recursive: true);
        }
    }

    [Fact]
    public void FindNewerCachedExecutable_IgnoresInvalidFoldersAndMissingExecutables()
    {
        var updatesRoot = CreateTemporaryDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(updatesRoot, "not-a-version", "staging"));
            Directory.CreateDirectory(Path.Combine(updatesRoot, "2.0.0", "empty-staging"));
            var service = new UpdateLauncherService(updatesRoot);

            var result = service.FindNewerCachedExecutable(new Version(1, 0, 0));

            Assert.Null(result);
        }
        finally
        {
            Directory.Delete(updatesRoot, recursive: true);
        }
    }

    private static string AddCachedExecutable(string root, string version, string filename)
    {
        var stagingDirectory = Path.Combine(root, version, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        var path = Path.Combine(stagingDirectory, "UsenetDownloader.exe");
        File.WriteAllText(path, filename);
        return path;
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"UsenetDownloaderTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
