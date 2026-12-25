using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class NzbDownloadServiceTests
{
    [Fact]
    public async Task DownloadAsync_WritesDecodedOutputAndReusesCompletedFile()
    {
        using var directory = new TemporaryDirectory();
        var outputDirectory = Path.Combine(directory.Path, "downloads");
        var nzbPath = await WriteNzbAsync(directory.Path, "single.nzb", """
            <file subject='&quot;payload.bin&quot;'><segments>
              <segment number="1">&lt;one@example&gt;</segment>
            </segments></file>
            """);
        var payload = new byte[] { 10, 20, 30, 40 };
        await using var server = CreateArticleServer((messageId, _) =>
            messageId == "<one@example>"
                ? ArticleResponse.Available(payload, "payload.bin")
                : ArticleResponse.Missing);
        var settings = CreateSettings(server.Port, outputDirectory);
        var resumeDirectory = Path.Combine(directory.Path, "resume");
        var service = new NzbDownloadService();
        var progress = new InlineProgress<DownloadProgress>();

        var first = await service.DownloadAsync(
            nzbPath,
            settings,
            "",
            resumeDirectory,
            _ => Task.CompletedTask,
            progress,
            CancellationToken.None);
        var second = await service.DownloadAsync(
            nzbPath,
            settings,
            "",
            resumeDirectory,
            _ => Task.CompletedTask,
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        var outputPath = Assert.Single(first.OutputPaths);
        Assert.Equal(payload, await File.ReadAllBytesAsync(outputPath));
        Assert.Equal(outputPath, Assert.Single(second.OutputPaths));
        Assert.Equal(1, server.Commands.Count(command => command.StartsWith("ARTICLE ", StringComparison.Ordinal)));
        Assert.Equal(100, progress.Values[^1].Percentage);
        Assert.False(first.HasWarnings);
        Assert.Equal(payload.Length, first.CompletedDataBytes);
        Assert.Equal(payload.Length, first.TransferredBytes);
        Assert.Equal(0, second.TransferredBytes);
        Assert.True(first.ElapsedSeconds >= 0);
        Assert.Single(Directory.EnumerateFiles(resumeDirectory, "resume.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DownloadAsync_ResumesMultipartPartialOutputWithoutRefetchingSavedSegment()
    {
        using var directory = new TemporaryDirectory();
        var outputDirectory = Path.Combine(directory.Path, "downloads");
        var nzbPath = await WriteNzbAsync(directory.Path, "multipart.nzb", """
            <file subject='&quot;joined.bin&quot;'><segments>
              <segment number="1">&lt;part-one@example&gt;</segment>
              <segment number="2">&lt;part-two@example&gt;</segment>
            </segments></file>
            """);
        var partOne = new byte[] { 1, 2, 3 };
        var partTwo = new byte[] { 4, 5, 6 };
        var secondPartAttempts = 0;
        await using var server = CreateArticleServer((messageId, _) =>
        {
            if (messageId == "<part-one@example>")
            {
                return ArticleResponse.Available(
                    partOne,
                    "joined.bin",
                    fileSize: 6,
                    partNumber: 1,
                    totalParts: 2,
                    partBegin: 1,
                    partEnd: 3);
            }

            var attempt = Interlocked.Increment(ref secondPartAttempts);
            return attempt == 1
                ? ArticleResponse.Missing
                : ArticleResponse.Available(
                    partTwo,
                    "joined.bin",
                    fileSize: 6,
                    partNumber: 2,
                    totalParts: 2,
                    partBegin: 4,
                    partEnd: 6);
        });
        var settings = CreateSettings(server.Port, outputDirectory);
        var service = new NzbDownloadService();
        var resumeDirectory = Path.Combine(directory.Path, "resume");

        var partial = await service.DownloadAsync(
            nzbPath,
            settings,
            "",
            resumeDirectory,
            _ => Task.CompletedTask,
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        Assert.True(partial.HasWarnings);
        Assert.Equal(1, partial.MissingSegmentCount);
        var partialPath = Assert.Single(partial.OutputPaths);
        var resumedProgress = new InlineProgress<DownloadProgress>();
        var resumed = await service.DownloadAsync(
            nzbPath,
            settings,
            "",
            resumeDirectory,
            _ => Task.CompletedTask,
            resumedProgress,
            CancellationToken.None);

        Assert.False(resumed.HasWarnings);
        Assert.Equal(0, resumed.MissingSegmentCount);
        Assert.True(
            string.Equals(partialPath, Assert.Single(resumed.OutputPaths), StringComparison.Ordinal),
            string.Join(Environment.NewLine, resumedProgress.Values.Select(value => value.Status)));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, await File.ReadAllBytesAsync(partialPath));
        Assert.Equal(2, secondPartAttempts);
        Assert.Equal(
            3,
            server.Commands.Count(command => command.StartsWith("ARTICLE ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DownloadAsync_ReportsMissingSingleSegmentWithoutCreatingOutput()
    {
        using var directory = new TemporaryDirectory();
        var nzbPath = await WriteNzbAsync(directory.Path, "missing.nzb", """
            <file subject='&quot;missing.bin&quot;'><segments>
              <segment number="1">&lt;gone@example&gt;</segment>
            </segments></file>
            """);
        await using var server = CreateArticleServer((_, _) => ArticleResponse.Missing);

        var result = await new NzbDownloadService().DownloadAsync(
            nzbPath,
            CreateSettings(server.Port, Path.Combine(directory.Path, "downloads")),
            "",
            Path.Combine(directory.Path, "resume"),
            _ => Task.CompletedTask,
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        Assert.True(result.HasWarnings);
        Assert.Equal(1, result.MissingSegmentCount);
        Assert.Empty(result.OutputPaths);
        Assert.Contains("unavailable", result.WarningsText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAsync_RetriesTransientNntpFailureAndReportsRetryProgress()
    {
        using var directory = new TemporaryDirectory();
        var outputDirectory = Path.Combine(directory.Path, "downloads");
        var nzbPath = await WriteNzbAsync(directory.Path, "retry.nzb", """
            <file subject='&quot;retry.bin&quot;'><segments>
              <segment number="1">&lt;retry@example&gt;</segment>
            </segments></file>
            """);
        var payload = new byte[] { 7, 8, 9 };
        var attempts = 0;
        await using var server = CreateArticleServer((_, _) =>
            Interlocked.Increment(ref attempts) == 1
                ? ArticleResponse.TemporaryFailure
                : ArticleResponse.Available(payload, "retry.bin"));
        var progress = new InlineProgress<DownloadProgress>();
        var retryHistory = new List<string>();
        var settings = CreateSettings(server.Port, outputDirectory);
        settings.MaxTransientArticleRetries = 1;
        settings.RetryBackoffBaseSeconds = 0;

        var result = await new NzbDownloadService().DownloadAsync(
            nzbPath,
            settings,
            "",
            Path.Combine(directory.Path, "resume"),
            _ => Task.CompletedTask,
            progress,
            CancellationToken.None,
            retryHistory.Add);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Assert.Single(result.OutputPaths)));
        Assert.Equal(2, attempts);
        Assert.Contains(progress.Values, item => item.Status.StartsWith("Retrying", StringComparison.Ordinal));
        Assert.Contains(progress.Values, item => item.Status.Contains("retry 1 of 1", StringComparison.Ordinal));
        Assert.Single(retryHistory);
        Assert.Contains("retry 1 of 1", retryHistory[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadAsync_DoesNotRetryWhenRetryLimitIsZero()
    {
        using var directory = new TemporaryDirectory();
        var nzbPath = await WriteNzbAsync(directory.Path, "no-retry.nzb", """
            <file subject='&quot;no-retry.bin&quot;'><segments>
              <segment number="1">&lt;retry@example&gt;</segment>
            </segments></file>
            """);
        var attempts = 0;
        await using var server = CreateArticleServer((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return ArticleResponse.TemporaryFailure;
        });
        var settings = CreateSettings(server.Port, Path.Combine(directory.Path, "downloads"));
        settings.MaxTransientArticleRetries = 0;

        var exception = await Assert.ThrowsAsync<IOException>(() => new NzbDownloadService().DownloadAsync(
            nzbPath,
            settings,
            "",
            Path.Combine(directory.Path, "resume"),
            _ => Task.CompletedTask,
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None));

        Assert.Equal(1, attempts);
        Assert.Contains("after 1 attempt", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAsync_RejectsCorruptResumeManifest()
    {
        using var directory = new TemporaryDirectory();
        var nzbPath = await WriteNzbAsync(directory.Path, "manifest.nzb", """
            <file subject='&quot;manifest.bin&quot;'><segments>
              <segment number="1">manifest@example</segment>
            </segments></file>
            """);
        var resumeDirectory = Path.Combine(directory.Path, "resume");
        var stateDirectory = Path.Combine(resumeDirectory, await ComputeNzbFingerprintAsync(nzbPath));
        Directory.CreateDirectory(stateDirectory);
        await File.WriteAllTextAsync(Path.Combine(stateDirectory, "resume.json"), "{");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => new NzbDownloadService().DownloadAsync(
                nzbPath,
                CreateSettings(119, Path.Combine(directory.Path, "downloads")),
                "",
                resumeDirectory,
                _ => Task.CompletedTask,
                new InlineProgress<DownloadProgress>(),
                CancellationToken.None));

        Assert.Contains("resume manifest is invalid", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAsync_DiscardsInvalidSegmentCheckpointAndRefetchesArticle()
    {
        using var directory = new TemporaryDirectory();
        var outputDirectory = Path.Combine(directory.Path, "downloads");
        var nzbPath = await WriteNzbAsync(directory.Path, "checkpoint.nzb", """
            <file subject='&quot;checkpoint.bin&quot;'><segments>
              <segment number="1">&lt;checkpoint@example&gt;</segment>
            </segments></file>
            """);
        var resumeDirectory = Path.Combine(directory.Path, "resume");
        var fingerprint = await ComputeNzbFingerprintAsync(nzbPath);
        var stateDirectory = Path.Combine(resumeDirectory, fingerprint);
        var segmentDirectory = Path.Combine(stateDirectory, "segments", "0000");
        Directory.CreateDirectory(segmentDirectory);
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(stateDirectory, "resume.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                NzbFingerprint = fingerprint,
                OutputDirectory = Path.GetFullPath(outputDirectory),
                OutputFileNames = new Dictionary<int, object>()
            }));
        await File.WriteAllBytesAsync(Path.Combine(segmentDirectory, "000000.part"), [0]);
        await File.WriteAllTextAsync(Path.Combine(segmentDirectory, "000000.json"), "{");
        var payload = new byte[] { 1, 2, 3 };
        await using var server = CreateArticleServer((_, _) => ArticleResponse.Available(payload, "checkpoint.bin"));
        var progress = new InlineProgress<DownloadProgress>();

        var result = await new NzbDownloadService().DownloadAsync(
            nzbPath,
            CreateSettings(server.Port, outputDirectory),
            "",
            resumeDirectory,
            _ => Task.CompletedTask,
            progress,
            CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(Assert.Single(result.OutputPaths)));
        Assert.Contains(progress.Values, item =>
            item.Status.Contains("Discarding invalid saved checkpoint", StringComparison.Ordinal));
        Assert.Single(
            server.Commands,
            command => command.StartsWith("ARTICLE ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadAsync_PreservesExistingOutputAndChoosesUnusedName()
    {
        using var directory = new TemporaryDirectory();
        var outputDirectory = Path.Combine(directory.Path, "downloads");
        Directory.CreateDirectory(outputDirectory);
        var existingPath = Path.Combine(outputDirectory, "same.bin");
        await File.WriteAllTextAsync(existingPath, "keep existing");
        var nzbPath = await WriteNzbAsync(directory.Path, "collision.nzb", """
            <file subject='&quot;same.bin&quot;'><segments>
              <segment number="1">&lt;collision@example&gt;</segment>
            </segments></file>
            """);
        var payload = new byte[] { 4, 5 };
        await using var server = CreateArticleServer((_, _) => ArticleResponse.Available(payload, "same.bin"));

        var result = await new NzbDownloadService().DownloadAsync(
            nzbPath,
            CreateSettings(server.Port, outputDirectory),
            "",
            Path.Combine(directory.Path, "resume"),
            _ => Task.CompletedTask,
            new InlineProgress<DownloadProgress>(),
            CancellationToken.None);

        var outputPath = Assert.Single(result.OutputPaths);
        Assert.Equal(Path.Combine(outputDirectory, "same (1).bin"), outputPath);
        Assert.Equal("keep existing", await File.ReadAllTextAsync(existingPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(outputPath));
    }

    [Fact]
    public async Task DownloadAsync_PropagatesCancellationWhileReadingNzb()
    {
        using var directory = new TemporaryDirectory();
        var nzbPath = await WriteNzbAsync(directory.Path, "cancel.nzb", """
            <file subject='&quot;file.bin&quot;'><segments>
              <segment number="1">id@example</segment>
            </segments></file>
            """);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new NzbDownloadService().DownloadAsync(
                nzbPath,
                CreateSettings(119, Path.Combine(directory.Path, "downloads")),
                "",
                Path.Combine(directory.Path, "resume"),
                _ => Task.CompletedTask,
                new InlineProgress<DownloadProgress>(),
                cancellation.Token));
    }

    private static ServerSettings CreateSettings(int port, string downloadPath) => new()
    {
        Host = "127.0.0.1",
        Port = port,
        UseTls = false,
        DownloadPath = downloadPath,
        ConnectionsPerDownload = 1,
        MaxServerConnections = 1,
        MaxSimultaneousDownloads = 1
    };

    private static async Task<string> WriteNzbAsync(string directory, string filename, string fileElements)
    {
        var path = Path.Combine(directory, filename);
        await File.WriteAllTextAsync(path, $"<nzb>{fileElements}</nzb>");
        return path;
    }

    private static async Task<string> ComputeNzbFingerprintAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
    }

    private static LocalNntpServer CreateArticleServer(
        Func<string, int, ArticleResponse> getResponse) =>
        new(async (server, stream, _, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            while (await server.ReadCommandAsync(reader, cancellationToken) is { } command)
            {
                if (!command.StartsWith("ARTICLE ", StringComparison.Ordinal))
                {
                    await LocalNntpServer.WriteLineAsync(stream, "500 unsupported command", cancellationToken);
                    continue;
                }

                var messageId = command["ARTICLE ".Length..];
                var attempt = server.Commands.Count(item => string.Equals(item, command, StringComparison.Ordinal));
                var response = getResponse(messageId, attempt);
                if (!response.IsAvailable)
                {
                    await LocalNntpServer.WriteLineAsync(stream, response.FailureResponse, cancellationToken);
                    continue;
                }

                await LocalNntpServer.WriteLineAsync(stream, "220 article follows", cancellationToken);
                foreach (var line in response.Lines)
                {
                    var wireLine = line.StartsWith(".", StringComparison.Ordinal) ? "." + line : line;
                    await LocalNntpServer.WriteLineAsync(stream, wireLine, cancellationToken);
                }

                await LocalNntpServer.WriteLineAsync(stream, ".", cancellationToken);
            }
        });

    private sealed record ArticleResponse(bool IsAvailable, string[] Lines, string FailureResponse)
    {
        public static ArticleResponse Missing { get; } = new(false, [], "430 article not found");

        public static ArticleResponse TemporaryFailure { get; } = new(false, [], "400 try again later");

        public static ArticleResponse Available(
            byte[] payload,
            string name,
            long? fileSize = null,
            int? partNumber = null,
            int? totalParts = null,
            long? partBegin = null,
            long? partEnd = null) =>
            new(
                true,
                YencTestData.CreateArticleLines(
                    payload,
                    name,
                    fileSize,
                    partNumber,
                    totalParts,
                    partBegin,
                    partEnd),
                "");
    }
}
