namespace D2BotNG.Engine;

/// <summary>
/// Lets game launches be held back while a handoff takes its snapshot of running games.
/// </summary>
/// <remarks>
/// A launch holds a pass from just before the game is created until its process is recorded on
/// the profile. <see cref="CloseAsync"/> stops new passes being issued and waits for the ones
/// already out, so once it completes every game this manager started is in the snapshot and no
/// other will start until <see cref="Open"/>. Without this, a game launched after the handoff
/// manifest was written was in neither manager's care: the predecessor skips killing games on
/// its way out, and the successor only adopts what the manifest lists.
/// </remarks>
internal sealed class LaunchGate
{
    private readonly Lock _lock = new();
    private int _inFlight;

    // Non-null while closed; completed by Open.
    private TaskCompletionSource? _reopened;

    // Non-null while a close waits for the launches already under way.
    private TaskCompletionSource? _drained;

    public bool IsClosed
    {
        get
        {
            lock (_lock) return _reopened != null;
        }
    }

    /// <summary>Waits until launches are allowed, then counts this one in until disposed.</summary>
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task reopened;
            lock (_lock)
            {
                if (_reopened == null)
                {
                    _inFlight++;
                    return new Pass(this);
                }

                reopened = _reopened.Task;
            }

            await reopened.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Stops new launches, and completes once those already under way have finished.</summary>
    public Task CloseAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _reopened ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inFlight == 0) return Task.CompletedTask;
            _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _drained.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Lets launches proceed again, including any waiting in <see cref="EnterAsync"/>.</summary>
    public void Open()
    {
        TaskCompletionSource? reopened;
        lock (_lock)
        {
            reopened = _reopened;
            _reopened = null;
        }

        reopened?.TrySetResult();
    }

    private void Exit()
    {
        TaskCompletionSource? drained = null;
        lock (_lock)
        {
            if (--_inFlight == 0)
            {
                drained = _drained;
                _drained = null;
            }
        }

        drained?.TrySetResult();
    }

    private sealed class Pass(LaunchGate gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.Exit();
        }
    }
}
