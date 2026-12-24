using System.Diagnostics;

namespace UsenetDownloader.Services;

public sealed class BandwidthThrottle
{
    private readonly object _sync = new();
    private int _kilobytesPerSecond;
    private long _nextAvailableTimestamp;

    public int KilobytesPerSecond
    {
        get
        {
            lock (_sync)
            {
                return _kilobytesPerSecond;
            }
        }
    }

    public void SetLimit(int kilobytesPerSecond)
    {
        if (kilobytesPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(kilobytesPerSecond));
        }

        lock (_sync)
        {
            if (_kilobytesPerSecond == kilobytesPerSecond)
            {
                return;
            }

            _kilobytesPerSecond = kilobytesPerSecond;
            _nextAvailableTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken cancellationToken)
    {
        if (bytes <= 0)
        {
            return;
        }

        long delayTicks;
        lock (_sync)
        {
            if (_kilobytesPerSecond == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var bytesPerSecond = _kilobytesPerSecond * 1024d;
            var readDurationTicks = (long)Math.Ceiling(bytes / bytesPerSecond * Stopwatch.Frequency);
            _nextAvailableTimestamp = Math.Max(now, _nextAvailableTimestamp) + readDurationTicks;
            delayTicks = _nextAvailableTimestamp - now;
        }

        if (delayTicks > 0)
        {
            var delay = TimeSpan.FromSeconds(delayTicks / (double)Stopwatch.Frequency);
            await Task.Delay(delay, cancellationToken);
        }
    }
}

internal sealed class BandwidthThrottledStream(Stream inner, BandwidthThrottle throttle) : Stream
{
    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => inner.CanSeek;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override void Flush() => inner.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        WaitForThrottle(read, CancellationToken.None);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        WaitForThrottle(read, CancellationToken.None);
        return read;
    }

    public override int ReadByte()
    {
        var value = inner.ReadByte();
        if (value >= 0)
        {
            WaitForThrottle(1, CancellationToken.None);
        }

        return value;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        if (read > 0)
        {
            await throttle.WaitAsync(read, cancellationToken);
        }

        return read;
    }

    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

    public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);

    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        inner.WriteAsync(buffer, offset, count, cancellationToken);

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default) =>
        inner.WriteAsync(buffer, cancellationToken);

    public override void WriteByte(byte value) => inner.WriteByte(value);

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

    public override void SetLength(long value) => inner.SetLength(value);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void WaitForThrottle(int bytes, CancellationToken cancellationToken) =>
        throttle.WaitAsync(bytes, cancellationToken).AsTask().GetAwaiter().GetResult();
}
