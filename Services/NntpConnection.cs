using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public static class NntpConnection
{
    public static async Task TestAsync(
        ServerSettings settings,
        string password,
        CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(settings, password, cancellationToken);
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

        return DecodeYenc(lines);
    }

    private static async Task<NntpSession> ConnectAsync(
        ServerSettings settings,
        string password,
        CancellationToken cancellationToken)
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
            await client.ConnectAsync(settings.Host, settings.Port, cancellationToken);
            Stream stream = client.GetStream();
            if (settings.UseTls)
            {
                var tlsStream = new SslStream(stream, leaveInnerStreamOpen: false);
                await tlsStream.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = settings.Host },
                    cancellationToken);
                stream = tlsStream;
            }

            session = new NntpSession(client, stream);
            var greeting = await session.ReadLineAsync(cancellationToken);
            if (greeting is null || (!greeting.StartsWith("200", StringComparison.Ordinal)
                && !greeting.StartsWith("201", StringComparison.Ordinal)))
            {
                throw new IOException($"The server did not accept the connection: {greeting ?? "No greeting received."}");
            }

            if (!string.IsNullOrEmpty(settings.Username))
            {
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

    private static YencArticle DecodeYenc(IReadOnlyList<string> lines)
    {
        var begin = -1;
        var end = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("=ybegin ", StringComparison.Ordinal))
            {
                begin = i;
            }
            else if (begin >= 0 && lines[i].StartsWith("=yend ", StringComparison.Ordinal))
            {
                end = i;
                break;
            }
        }

        if (begin < 0 || end < 0)
        {
            throw new InvalidDataException("The downloaded article does not contain a complete yEnc payload.");
        }

        var beginLine = lines[begin];
        if (!TryGetYencValue(beginLine, "size", out var fileSizeText)
            || !long.TryParse(fileSizeText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var fileSize)
            || fileSize < 1)
        {
            throw new InvalidDataException("The yEnc article contains an invalid file size.");
        }

        var hasPartNumber = TryGetYencValue(beginLine, "part", out var partNumberText);
        var hasTotalParts = TryGetYencValue(beginLine, "total", out var totalPartsText);
        int? partNumber = null;
        int? totalParts = null;
        if (hasPartNumber != hasTotalParts
            || (hasPartNumber
                && (!int.TryParse(partNumberText, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedPartNumber)
                    || !int.TryParse(totalPartsText, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedTotalParts)
                    || parsedPartNumber < 1
                    || parsedTotalParts < parsedPartNumber)))
        {
            throw new InvalidDataException("The yEnc article contains invalid multipart metadata.");
        }

        if (hasPartNumber)
        {
            partNumber = int.Parse(partNumberText, System.Globalization.CultureInfo.InvariantCulture);
            totalParts = int.Parse(totalPartsText, System.Globalization.CultureInfo.InvariantCulture);
        }

        long? partBegin = null;
        long? partEnd = null;
        var partLine = lines.Skip(begin + 1).Take(end - begin - 1)
            .FirstOrDefault(line => line.StartsWith("=ypart ", StringComparison.Ordinal));
        if (partLine is not null)
        {
            if (!TryGetYencValue(partLine, "begin", out var partBeginText)
                || !long.TryParse(partBeginText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedPartBegin)
                || !TryGetYencValue(partLine, "end", out var partEndText)
                || !long.TryParse(partEndText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedPartEnd)
                || parsedPartBegin < 1
                || parsedPartEnd < parsedPartBegin
                || parsedPartEnd > fileSize)
            {
                throw new InvalidDataException("The yEnc article contains invalid part boundaries.");
            }

            partBegin = parsedPartBegin;
            partEnd = parsedPartEnd;
        }

        if (hasPartNumber != (partBegin.HasValue && partEnd.HasValue))
        {
            throw new InvalidDataException("The yEnc article is missing multipart boundary metadata.");
        }

        using var decoded = new MemoryStream();
        var escaped = false;
        for (var lineIndex = begin + 1; lineIndex < end; lineIndex++)
        {
            var line = lines[lineIndex];
            if (line.StartsWith("=ypart ", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var character in line)
            {
                var value = (byte)character;
                if (escaped)
                {
                    decoded.WriteByte(unchecked((byte)(value - 64 - 42)));
                    escaped = false;
                }
                else if (value == (byte)'=')
                {
                    escaped = true;
                }
                else
                {
                    decoded.WriteByte(unchecked((byte)(value - 42)));
                }
            }
        }

        if (escaped)
        {
            throw new InvalidDataException("The yEnc payload ends with an incomplete escape sequence.");
        }

        var payload = decoded.ToArray();
        var endLine = lines[end];
        if (!TryGetYencValue(endLine, "size", out var sizeText)
            || !long.TryParse(sizeText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var expectedSize)
            || expectedSize != payload.LongLength
            || (partBegin.HasValue && payload.LongLength != partEnd - partBegin + 1))
        {
            throw new InvalidDataException("The yEnc segment size does not match its article metadata.");
        }

        var hasPartChecksum = TryGetYencValue(endLine, "pcrc32", out var partChecksum);
        var hasWholeChecksum = TryGetYencValue(endLine, "crc32", out var wholeChecksum);
        if (hasPartChecksum || (!hasPartNumber && hasWholeChecksum))
        {
            var checksumText = hasPartChecksum ? partChecksum : wholeChecksum;
            if (!uint.TryParse(checksumText, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var expectedChecksum)
                || ComputeCrc32(payload) != expectedChecksum)
            {
                throw new InvalidDataException("The yEnc segment failed its CRC-32 checksum.");
            }
        }

        return new YencArticle(
            payload,
            new YencArticleMetadata(fileSize, partNumber, totalParts, partBegin, partEnd));
    }

    private static bool TryGetYencValue(string line, string key, out string value)
    {
        var prefix = $"{key}=";
        foreach (var token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith(prefix, StringComparison.Ordinal))
            {
                value = token[prefix.Length..];
                return true;
            }
        }

        value = "";
        return false;
    }

    private static uint ComputeCrc32(IEnumerable<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xEDB88320;
            }
        }

        return ~crc;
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
