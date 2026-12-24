using System.Diagnostics;
using System.Security.Authentication;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class NntpConnectionTests
{
    [Fact]
    public async Task TestAsync_AcceptsServerWithoutAuthentication()
    {
        await using var server = new LocalNntpServer(ReadUntilClientClosesAsync);

        await NntpConnection.TestAsync(CreateSettings(server.Port), "");

        Assert.Empty(server.Commands);
    }

    [Fact]
    public async Task TestAsync_AuthenticatesWhenUsernameIsConfigured()
    {
        await using var server = new LocalNntpServer(async (testServer, stream, connectionNumber, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            Assert.Equal(
                "AUTHINFO USER test-user",
                await testServer.ReadCommandAsync(reader, cancellationToken));
            await LocalNntpServer.WriteLineAsync(stream, "381 password required", cancellationToken);
            Assert.Equal(
                "AUTHINFO PASS test-password",
                await testServer.ReadCommandAsync(reader, cancellationToken));
            await LocalNntpServer.WriteLineAsync(stream, "281 authentication accepted", cancellationToken);
            await ReadUntilClientClosesAsync(testServer, stream, connectionNumber, cancellationToken);
        });

        await NntpConnection.TestAsync(
            CreateSettings(server.Port, username: "test-user"),
            "test-password");

        Assert.Equal(
            new[] { "AUTHINFO USER test-user", "AUTHINFO PASS test-password" },
            server.Commands.ToArray());
    }

    [Fact]
    public async Task TestAsync_RejectsUnexpectedServerGreeting()
    {
        await using var server = new LocalNntpServer(
            ReadUntilClientClosesAsync,
            greeting: "502 server unavailable");

        await Assert.ThrowsAsync<NntpPermanentFailureException>(
            () => NntpConnection.TestAsync(CreateSettings(server.Port), ""));
    }

    [Fact]
    public async Task TestAsync_ReportsAuthenticationFailure()
    {
        await using var server = new LocalNntpServer(async (testServer, stream, connectionNumber, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            await testServer.ReadCommandAsync(reader, cancellationToken);
            await LocalNntpServer.WriteLineAsync(stream, "481 invalid credentials", cancellationToken);
            await ReadUntilClientClosesAsync(testServer, stream, connectionNumber, cancellationToken);
        });

        await Assert.ThrowsAsync<AuthenticationException>(
            () => NntpConnection.TestAsync(
                CreateSettings(server.Port, username: "bad-user"),
                "bad-password"));
    }

    [Fact]
    public async Task FetchArticleAsync_DecodesDotStuffedYencPayload()
    {
        var expectedPayload = new byte[] { 4 };
        await using var server = new LocalNntpServer(async (testServer, stream, connectionNumber, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            var command = await testServer.ReadCommandAsync(reader, cancellationToken);
            Assert.Equal("ARTICLE <dot@example>", command);
            await LocalNntpServer.WriteLineAsync(stream, "220 article follows", cancellationToken);
            foreach (var line in YencTestData.CreateArticleLines(expectedPayload, "dot.bin"))
            {
                var wireLine = line.StartsWith(".", StringComparison.Ordinal) ? "." + line : line;
                await LocalNntpServer.WriteLineAsync(stream, wireLine, cancellationToken);
            }

            await LocalNntpServer.WriteLineAsync(stream, ".", cancellationToken);
            await ReadUntilClientClosesAsync(testServer, stream, connectionNumber, cancellationToken);
        });

        var article = await NntpConnection.FetchArticleAsync(
            CreateSettings(server.Port),
            "",
            "<dot@example>");

        Assert.Equal(expectedPayload, article.Payload);
    }

    [Fact]
    public async Task FetchArticleAsync_AppliesTheSharedBandwidthLimitToArticleReads()
    {
        var expectedPayload = Enumerable.Range(0, 8192).Select(value => (byte)value).ToArray();
        await using var server = new LocalNntpServer(async (testServer, stream, connectionNumber, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            Assert.Equal(
                "ARTICLE <throttled@example>",
                await testServer.ReadCommandAsync(reader, cancellationToken));
            await LocalNntpServer.WriteLineAsync(stream, "220 article follows", cancellationToken);
            foreach (var line in YencTestData.CreateArticleLines(expectedPayload, "throttled.bin"))
            {
                var wireLine = line.StartsWith(".", StringComparison.Ordinal) ? "." + line : line;
                await LocalNntpServer.WriteLineAsync(stream, wireLine, cancellationToken);
            }

            await LocalNntpServer.WriteLineAsync(stream, ".", cancellationToken);
            await ReadUntilClientClosesAsync(testServer, stream, connectionNumber, cancellationToken);
        });
        var throttle = new BandwidthThrottle();
        throttle.SetLimit(32);
        var stopwatch = Stopwatch.StartNew();

        var article = await NntpConnection.FetchArticleAsync(
            CreateSettings(server.Port),
            "",
            "<throttled@example>",
            bandwidthThrottle: throttle);

        Assert.Equal(expectedPayload, article.Payload);
        Assert.True(stopwatch.ElapsedMilliseconds >= 150, $"Expected throttling, got {stopwatch.ElapsedMilliseconds} ms.");
    }

    [Theory]
    [InlineData("430 no such article", typeof(NntpArticleUnavailableException))]
    [InlineData("400 try again later", typeof(NntpTransientFailureException))]
    [InlineData("503 article command rejected", typeof(NntpPermanentFailureException))]
    public async Task FetchArticleAsync_MapsServerResponseToFailureCategory(
        string response,
        Type expectedException)
    {
        await using var server = new LocalNntpServer(async (testServer, stream, connectionNumber, cancellationToken) =>
        {
            using var reader = LocalNntpServer.CreateReader(stream);
            await testServer.ReadCommandAsync(reader, cancellationToken);
            await LocalNntpServer.WriteLineAsync(stream, response, cancellationToken);
            await ReadUntilClientClosesAsync(testServer, stream, connectionNumber, cancellationToken);
        });

        var exception = await Record.ExceptionAsync(
            () => NntpConnection.FetchArticleAsync(
                CreateSettings(server.Port),
                "",
                "<missing@example>"));

        Assert.NotNull(exception);
        Assert.Equal(expectedException, exception.GetType());
    }

    [Fact]
    public async Task TestAsync_RejectsInvalidConnectionFieldsBeforeConnecting()
    {
        var settings = CreateSettings(119);
        settings.Host = "bad\nhost";

        await Assert.ThrowsAsync<ArgumentException>(() => NntpConnection.TestAsync(settings, ""));
    }

    private static ServerSettings CreateSettings(int port, string username = "") => new()
    {
        Host = "127.0.0.1",
        Port = port,
        Username = username,
        UseTls = false
    };

    private static async Task ReadUntilClientClosesAsync(
        LocalNntpServer server,
        Stream stream,
        int connectionNumber,
        CancellationToken cancellationToken)
    {
        using var reader = LocalNntpServer.CreateReader(stream);
        while (await server.ReadCommandAsync(reader, cancellationToken) is not null)
        {
        }
    }
}
