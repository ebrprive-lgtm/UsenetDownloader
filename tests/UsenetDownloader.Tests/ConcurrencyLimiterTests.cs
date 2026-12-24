using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class ConcurrencyLimiterTests
{
    [Fact]
    public async Task AcquireAsync_QueuesWhenAtLimitAndReleasesOnDispose()
    {
        var limiter = new ConcurrencyLimiter(1);
        var first = await limiter.AcquireAsync(CancellationToken.None);
        var waiting = limiter.AcquireAsync(CancellationToken.None).AsTask();

        Assert.False(waiting.IsCompleted);

        first.Dispose();
        using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task SetLimit_WakesWaitersWhenCapacityIncreases()
    {
        var limiter = new ConcurrencyLimiter(1);
        using var first = await limiter.AcquireAsync(CancellationToken.None);
        var waiting = limiter.AcquireAsync(CancellationToken.None).AsTask();

        limiter.SetLimit(2);
        using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AcquireAsync_CanCancelWaitAndLeaseDisposalIsIdempotent()
    {
        var limiter = new ConcurrencyLimiter(1);
        var lease = await limiter.AcquireAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var waiting = limiter.AcquireAsync(cancellation.Token).AsTask();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        lease.Dispose();
        lease.Dispose();
        using var firstAvailable = await limiter.AcquireAsync(CancellationToken.None);
        var shouldWait = limiter.AcquireAsync(CancellationToken.None).AsTask();
        Assert.False(shouldWait.IsCompleted);
        firstAvailable.Dispose();
        using var secondAvailable = await shouldWait.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
