using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UsenetDownloader.Models;
using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        $"UsenetDownloader.Tests-{Guid.NewGuid():N}");

    public TemporaryDirectory() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

internal sealed class InlineProgress<T>(Action<T>? report = null) : IProgress<T>
{
    public List<T> Values { get; } = [];

    public void Report(T value)
    {
        Values.Add(value);
        report?.Invoke(value);
    }
}

internal sealed class FakeSettingsStore : ISettingsStore
{
    public ServerSettings Settings { get; set; } = new();
    public string Password { get; set; } = "";
    public string ArchivePasswords { get; set; } = "";
    public int SaveCount { get; private set; }
    public Exception? LoadFailure { get; set; }
    public Exception? SaveFailure { get; set; }

    public Task<(ServerSettings Settings, string Password, string ArchivePasswords)> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (LoadFailure is not null)
        {
            return Task.FromException<(ServerSettings Settings, string Password, string ArchivePasswords)>(
                LoadFailure);
        }

        return Task.FromResult((Settings, Password, ArchivePasswords));
    }

    public Task SaveAsync(
        ServerSettings settings,
        string password,
        string archivePasswords,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SaveFailure is not null)
        {
            return Task.FromException(SaveFailure);
        }

        Settings = settings;
        Password = password;
        ArchivePasswords = archivePasswords;
        SaveCount++;
        return Task.CompletedTask;
    }
}

internal sealed class LocalNntpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<LocalNntpServer, Stream, int, CancellationToken, Task> _handler;
    private readonly ConcurrentBag<Task> _connectionTasks = [];
    private readonly Task _acceptTask;
    private int _connectionCount;

    public ConcurrentQueue<string> Commands { get; } = new();

    public int Port { get; }

    public LocalNntpServer(
        Func<LocalNntpServer, Stream, int, CancellationToken, Task> handler,
        string greeting = "200 local NNTP test server ready")
    {
        _handler = handler;
        Greeting = greeting;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = AcceptConnectionsAsync();
    }

    private string Greeting { get; }

    private async Task AcceptConnectionsAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
            }
            catch (Exception exception) when (_shutdown.IsCancellationRequested
                && exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            var connectionNumber = Interlocked.Increment(ref _connectionCount);
            _connectionTasks.Add(HandleConnectionAsync(client, connectionNumber));
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, int connectionNumber)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            await WriteLineAsync(stream, Greeting, _shutdown.Token);
            await _handler(this, stream, connectionNumber, _shutdown.Token);
        }
    }

    public static StreamReader CreateReader(Stream stream) =>
        new(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);

    public async Task<string?> ReadCommandAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var command = await reader.ReadLineAsync(cancellationToken);
        if (command is not null)
        {
            Commands.Enqueue(command);
        }

        return command;
    }

    public static async Task WriteLineAsync(
        Stream stream,
        string line,
        CancellationToken cancellationToken = default)
    {
        var bytes = Encoding.Latin1.GetBytes(line + "\r\n");
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        _listener.Stop();
        try
        {
            await _acceptTask;
            await Task.WhenAll(_connectionTasks).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or SocketException
            or ObjectDisposedException
            or IOException)
        {
        }
        finally
        {
            _shutdown.Dispose();
        }
    }
}

internal static class YencTestData
{
    public static string[] CreateArticleLines(
        byte[] payload,
        string name,
        long? fileSize = null,
        int? partNumber = null,
        int? totalParts = null,
        long? partBegin = null,
        long? partEnd = null,
        bool includeChecksum = true)
    {
        var size = fileSize ?? payload.LongLength;
        var begin = $"=ybegin line=128 size={size}";
        if (partNumber.HasValue)
        {
            begin += $" part={partNumber.Value} total={totalParts}";
        }

        begin += $" name={name}";
        var encoded = Encode(payload);
        var lines = new List<string> { begin };
        if (partBegin.HasValue && partEnd.HasValue)
        {
            lines.Add($"=ypart begin={partBegin.Value} end={partEnd.Value}");
        }

        lines.Add(encoded);
        var end = $"=yend size={payload.LongLength}";
        if (includeChecksum)
        {
            end += $" {(partNumber.HasValue ? "pcrc32" : "crc32")}={ComputeCrc32(payload):x8}";
        }

        lines.Add(end);
        return lines.ToArray();
    }

    private static string Encode(IEnumerable<byte> payload)
    {
        var encoded = new StringBuilder();
        foreach (var value in payload)
        {
            var shifted = unchecked((byte)(value + 42));
            if (shifted is 0 or 9 or 10 or 13 or 61)
            {
                encoded.Append('=');
                encoded.Append((char)unchecked((byte)(shifted + 64)));
            }
            else
            {
                encoded.Append((char)shifted);
            }
        }

        return encoded.ToString();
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
}
