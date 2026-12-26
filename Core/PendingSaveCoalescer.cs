namespace AirToss.Core;

/// <summary>
/// Thread-safe save coalescer that keeps staged and in-flight edits alive across window close.
/// </summary>
public sealed class PendingSaveCoalescer<T>(Func<T, Task> send, Action? onIdle = null)
{
    private readonly object _sync = new();
    private T? _pending;
    private bool _hasPending;
    private bool _running;
    private Task _drainTask = Task.CompletedTask;

    public bool HasPending { get { lock (_sync) return _hasPending; } }
    public bool IsRunning { get { lock (_sync) return _running; } }
    public bool IsBusy { get { lock (_sync) return _hasPending || _running; } }

    /// <summary>Records the latest pending value without starting delivery (e.g., during debounce).</summary>
    public void Stage(T value)
    {
        lock (_sync)
        {
            _pending = value;
            _hasPending = true;
        }
    }

    /// <summary>Stages the latest value and ensures the background drain loop is running.</summary>
    public Task Enqueue(T value)
    {
        lock (_sync)
        {
            _pending = value;
            _hasPending = true;
            if (!_running)
            {
                _running = true;
                _drainTask = DrainAsync();
            }
            return _drainTask;
        }
    }

    /// <summary>Starts draining any staged value and returns the active drain task.</summary>
    public Task FlushAsync()
    {
        lock (_sync)
        {
            if (_hasPending && !_running)
            {
                _running = true;
                _drainTask = DrainAsync();
            }
            return _running ? _drainTask : Task.CompletedTask;
        }
    }

    private async Task DrainAsync()
    {
        try
        {
            while (true)
            {
                T next;
                lock (_sync)
                {
                    if (!_hasPending)
                    {
                        _running = false;
                        break;
                    }
                    next = _pending!;
                    _pending = default;
                    _hasPending = false;
                }
                await send(next).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sync)
            {
                _running = false;
            }
        }
        onIdle?.Invoke();
    }
}
