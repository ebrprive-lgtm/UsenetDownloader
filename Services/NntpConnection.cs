using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public static class NntpConnection
{
    public static async Task TestAsync(
        ServerSettings settings,
        string password,
        CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        await using var session = await ConnectAsync(settings, password, cancellationToken, progress);
    }

    public static async Task<YencArticle> FetchArticleAsync(
        ServerSettings settings,
        string password,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(settings, password, cancellationToken);
        var response = await session.SendCommandAsync($"ARTICLE {messageId}", cancellationToken);
        if (!response.StartsWith("220", StringComparison.Ordinal))
        {
            if (response.StartsWith("423", StringComparison.Ordinal)
                || response.StartsWith("430", StringComparison.Ordinal))
            {
                throw new NntpArticleUnavailableException(
                    $"The server does not have article {messageId}: {response}");
            }

            throw new IOException($"The server rejected article {messageId}: {response}");
        }

        var lines = new List<string>();
        while (true)
        {
            var line = await session.ReadLineAsync(cancellationToken)
                ?? throw new IOException("The server closed the connection before the article ended.");
            if (line == ".")
            {
                break;
            }

            lines.Add(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line);
        }

        return YencDecoder.Decode(lines);
    }

    private static async Task<NntpSession> ConnectAsync(
        ServerSettings settings,
        string password,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(settings.Host)
            || settings.Host.Contains('\r')
            || settings.Host.Contains('\n')
            || settings.Port is < 1 or > 65535)
        {
            throw new ArgumentException("Enter a valid Usenet server name and port.");
        }

        if (settings.Username.Contains('\r')
            || settings.Username.Contains('\n')
            || password.Contains('\r')
            || password.Contains('\n'))
        {
            throw new ArgumentException("Username and password cannot contain line breaks.");
        }

        var client = new TcpClient();
        NntpSession? session = null;
        var transferred = false;
        try
        {
            progress?.Report("Connecting to the NNTP server.");
            await client.ConnectAsync(settings.Host, settings.Port, cancellationToken);
            progress?.Report("TCP connection established.");
            Stream stream = client.GetStream();
            if (settings.UseTls)
            {
                progress?.Report("Starting the TLS handshake.");
                var tlsStream = new SslStream(stream, leaveInnerStreamOpen: false);
                await tlsStream.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = settings.Host },
                    cancellationToken);
                stream = tlsStream;
                progress?.Report("TLS handshake completed.");
            }
            else
            {
                progress?.Report("TLS is disabled.");
            }

            session = new NntpSession(client, stream);
            progress?.Report("Waiting for the NNTP server greeting.");
            var greeting = await session.ReadLineAsync(cancellationToken);
            if (greeting is null || (!greeting.StartsWith("200", StringComparison.Ordinal)
                && !greeting.StartsWith("201", StringComparison.Ordinal)))
            {
                throw new IOException($"The server did not accept the connection: {greeting ?? "No greeting received."}");
            }

            progress?.Report("NNTP server greeting accepted.");
            if (!string.IsNullOrEmpty(settings.Username))
            {
                progress?.Report("Authenticating with the configured account.");
                var userResponse = await session.SendCommandAsync($"AUTHINFO USER {settings.Username}", cancellationToken);
                if (userResponse.StartsWith("381", StringComparison.Ordinal))
                {
                    var passwordResponse = await session.SendCommandAsync($"AUTHINFO PASS {password}", cancellationToken);
                    if (!passwordResponse.StartsWith("281", StringComparison.Ordinal))
                    {
                        throw new AuthenticationException($"Usenet authentication failed: {passwordResponse}");
                    }
                }
                else if (!userResponse.StartsWith("281", StringComparison.Ordinal))
                {
                    throw new AuthenticationException($"Usenet authentication failed: {userResponse}");
                }

                progress?.Report("NNTP authentication accepted.");
            }
            else
            {
                progress?.Report("Authentication skipped because no username is configured.");
            }

            transferred = true;
            return session;
        }
        finally
        {
            if (!transferred)
            {
                if (session is not null)
                {
                    await session.DisposeAsync();
                }
                else
                {
                    client.Dispose();
                }
            }
        }
    }

    private sealed class NntpSession(TcpClient client, Stream stream) : IAsyncDisposable
    {
        private readonly StreamReader _reader = new(stream, Encoding.Latin1, false, 8192, leaveOpen: true);
        private readonly StreamWriter _writer = new(stream, Encoding.ASCII, 1024, leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true
        };

        public Task<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            _reader.ReadLineAsync(cancellationToken).AsTask();

        public async Task<string> SendCommandAsync(string command, CancellationToken cancellationToken)
        {
            await _writer.WriteLineAsync(command.AsMemory(), cancellationToken);
            return await ReadLineAsync(cancellationToken)
                ?? throw new IOException("The server closed the connection while processing a command.");
        }

        public async ValueTask DisposeAsync()
        {
            await _writer.DisposeAsync();
            _reader.Dispose();
            await stream.DisposeAsync();
            client.Dispose();
        }
    }
}
