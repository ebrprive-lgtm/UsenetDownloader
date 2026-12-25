using System.IO.Compression;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class DiagnosticsExportServiceTests
{
    [Fact]
    public async Task ExportAsync_CreatesZipAndRedactsCredentialsPathsAndDownloadNames()
    {
        using var directory = new TemporaryDirectory();
        var exportPath = Path.Combine(directory.Path, "support.zip");
        var snapshot = new DiagnosticsExportSnapshot(
            "v1.0.4",
            "Windows test",
            "X64",
            ServerConfigured: true,
            ConnectionTestCount: 3,
            SuccessfulConnectionTestCount: 2,
            SettingsValid: false,
            SettingsValidationMessage: "Server news.secret.test failed validation",
            ServerTestSucceeded: false,
            "Connection failed for news.secret.test",
            "AUTHINFO PASS super-secret",
            "Could not access C:\\Users\\Alice\\AppData\\Local\\settings.json",
            ["account=private-user password=super-secret"],
            [
                new DiagnosticsDownload(
                    "Failed",
                    42,
                    "Failed for confidential-movie.mkv",
                    "Source C:\\Users\\Alice\\Downloads\\confidential-movie.nzb",
                    "",
                    "",
                    ["Could not open C:\\Users\\Alice\\Downloads\\confidential-movie.mkv"])
            ],
            [
                "news.secret.test",
                "private-user",
                "super-secret",
                "C:\\Users\\Alice\\Downloads",
                "confidential-movie"
            ]);
        var service = new DiagnosticsExportService();

        await service.ExportAsync(exportPath, snapshot);

        using var archive = ZipFile.OpenRead(exportPath);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("diagnostics.json", entry.FullName);
        using var reader = new StreamReader(entry.Open());
        var contents = await reader.ReadToEndAsync();
        Assert.Contains("[REDACTED]", contents, StringComparison.Ordinal);
        Assert.Contains("[PATH]", contents, StringComparison.Ordinal);
        Assert.Contains("SettingsValid", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("news.secret.test", contents, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-user", contents, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("super-secret", contents, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\Alice", contents, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("confidential-movie", contents, StringComparison.OrdinalIgnoreCase);
    }
}
