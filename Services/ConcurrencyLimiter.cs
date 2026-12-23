namespace UsenetDownloader.Services;

internal sealed class ConcurrencyLimiter
{
    private readonly object _gate = new();
    private int _active;
    private int _limit;
    private TaskCompletionSource _changed = CreateSignal();

    public ConcurrencyLimiter(int limit)
    {
        _limit = limit;
    }

    public void SetLimit(int limit)
    {
        lock (_gate)
        {
            _limit = limit;
            Pulse();
        }
    }

    public async ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task waitTask;
            lock (_gate)
            {
                if (_active < _limit)
                {
                    _active++;
                    return new Lease(this);
                }

                waitTask = _changed.Task;
            }

            await waitTask.WaitAsync(cancellationToken);
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            _active--;
            Pulse();
        }
    }

    private void Pulse()
    {
        var previous = _changed;
        _changed = CreateSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Lease(ConcurrencyLimiter owner) : IDisposable
    {
        private ConcurrencyLimiter? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
