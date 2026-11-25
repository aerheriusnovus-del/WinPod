namespace WinPod.Core;

public sealed record WindowsEndpointVolume(string EndpointId, int Percent, bool Muted, bool IsOwnChange, bool IsMuteToggle = false);

public interface IWindowsVolumeEndpoint
{
    event Action<WindowsEndpointVolume>? VolumeChanged;
    Task StartAsync(string? endpointId);
    Task SetVolumeAsync(int percent);
    Task StopAsync();
}

public sealed class WindowsVolumeSync(IWindowsVolumeEndpoint endpoint,
    Func<string, int, Task> sendReceiverVolume, Action<string>? log = null) : IAsyncDisposable
{
    private sealed record SessionKey(string ConnectionId, string ReceiverId, string? EndpointId, bool WindowsMaster);
    private sealed record PendingEdit(long Generation, long Edit, int Percent, long ReceiverSequence);
    private readonly object _sync = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private SessionKey? _desired;
    private SessionKey? _active;
    private SessionSnapshot _snapshot = new(PlaybackState.Idle);
    private PendingEdit? _pending;
    private CancellationTokenSource? _pendingTimeout;
    private string? _resolvedEndpoint;
    private long _generation;
    private long _activeGeneration;
    private long _update;
    private long _edit;
    private int? _windowsPercent;
    private int? _lastNonZeroPercent;
    private bool _ready;
    private bool _attached;
    private Action<WindowsEndpointVolume>? _callback;
    private bool _disposed;
    private long _lastCorrection;
    private int _corrections;
    private bool _limitLogged;
    public event Action? TargetChanged;

    public int? WindowsTarget(string receiverId)
    {
        lock (_sync) return !_disposed && _ready && _active == _desired &&
            _active is { WindowsMaster: true } active && active.ReceiverId == receiverId
            ? _windowsPercent : null;
    }

    public bool CanToggleMute(string receiverId)
    {
        lock (_sync) return WindowsTarget(receiverId) is { } value && (value > 0 || _lastNonZeroPercent is > 0);
    }

    public Task ToggleMuteAsync(string receiverId)
    {
        lock (_sync)
        {
            if (!CanToggleMute(receiverId)) return Task.CompletedTask;
            return SetUserVolumeAsync(receiverId, _windowsPercent == 0 ? _lastNonZeroPercent!.Value : 0);
        }
    }

    public async Task SetUserVolumeAsync(string receiverId, int percent)
    {
        long generation, edit;
        int? previous;
        int? previousNonZero;
        lock (_sync)
        {
            if (_disposed || !_ready || _active != _desired || _active is not { WindowsMaster: true } active ||
                active.ReceiverId != receiverId || _windowsPercent is null)
                throw new InvalidOperationException("Windows master volume is not ready for this receiver.");
            percent = Math.Clamp(percent, 0, 100);
            generation = _generation;
            edit = ++_edit;
            previous = _windowsPercent;
            previousNonZero = _lastNonZeroPercent;
            _windowsPercent = percent;
            if (percent > 0) _lastNonZeroPercent = percent;
            ClearPendingLocked();
            // Hold correction until this deliberate endpoint edit has completed.
            _pending = new(generation, edit, percent, _snapshot.DeviceVolume?.Sequence ?? 0);
            _corrections = 0;
            _limitLogged = false;
            _lastCorrection = 0;
            NotifyTargetChanged();
        }
        await _serial.WaitAsync().ConfigureAwait(false);
        try
        {
            Task write;
            lock (_sync)
            {
                if (_disposed || generation != _generation || edit != _edit || _active != _desired) return;
                write = endpoint.SetVolumeAsync(percent);
            }
            await write.ConfigureAwait(false);
            lock (_sync)
            {
                if (_disposed || generation != _generation || edit != _edit || _active != _desired) return;
                BeginReceiverEditLocked(percent);
            }
        }
        catch
        {
            lock (_sync)
            {
                if (generation == _generation && edit == _edit)
                {
                    ClearPendingLocked();
                    _windowsPercent = previous;
                    _lastNonZeroPercent = previousNonZero;
                    NotifyTargetChanged();
                }
            }
            throw;
        }
        finally { _serial.Release(); }
    }

    private void NotifyTargetChanged()
    {
        try { TargetChanged?.Invoke(); }
        catch (Exception error) { Log("target notification", error); }
    }

    public Task UpdateAsync(SessionSnapshot snapshot, bool enabled, string? endpointId, bool windowsMaster = false)
    {
        long generation, update, edit;
        lock (_sync)
        {
            if (_disposed) return Task.CompletedTask;
            var receiver = snapshot.Receiver;
            var eligible = enabled && snapshot.State is PlaybackState.Streaming or PlaybackState.Standby
                && snapshot.ConnectionId is not null && receiver is not null && receiver.Complete
                && (!receiver.IsGroup || receiver.Peers.Count(peer => peer.IsLeader) == 1)
                && (!windowsMaster || !receiver.IsGroup && receiver.Peers.Count() == 1);
            var desired = eligible ? new SessionKey(snapshot.ConnectionId!, receiver!.Id, endpointId, windowsMaster) : null;
            if (_desired != desired)
            {
                _desired = desired;
                ++_generation;
                ClearPendingLocked();
                _ready = false;
                _lastCorrection = 0;
                _corrections = 0;
                _limitLogged = false;
            }
            _snapshot = snapshot;
            generation = _generation; update = ++_update; edit = _edit;
        }
        return ReconcileAsync(generation, update, edit);
    }

    private static bool Confirmed(DeviceVolumeState? volume) => volume is
        { Available: true, Actual: >= 0 and <= 100, Target: null, Status: "confirmed" };

    private async Task ReconcileAsync(long generation, long update, long edit)
    {
        await _serial.WaitAsync().ConfigureAwait(false);
        try
        {
            SessionKey? desired;
            bool start;
            lock (_sync)
            {
                if (_disposed || generation != _generation || update != _update) return;
                desired = _desired;
            }
            if (_active != desired || _activeGeneration != generation) await StopEndpointAsync().ConfigureAwait(false);
            lock (_sync)
            {
                if (_disposed || generation != _generation || update != _update || desired is null) return;
                if (_active is null && !Confirmed(_snapshot.DeviceVolume)) return;
                start = _active is null;
                if (start)
                {
                    _active = desired;
                    _activeGeneration = generation;
                    _resolvedEndpoint = desired.EndpointId;
                    _callback = value => OnWindowsVolumeChanged(value, generation);
                    endpoint.VolumeChanged += _callback;
                    _attached = true;
                }
            }
            if (start)
            {
                try { await endpoint.StartAsync(desired.EndpointId).ConfigureAwait(false); }
                catch (Exception error)
                {
                    Log("start", error);
                    await StopEndpointAsync().ConfigureAwait(false);
                    return;
                }
            }
            Task? write = null;
            lock (_sync)
            {
                if (_disposed || generation != _generation || update != _update || _active != desired) return;
                _ready = true;
                var volume = _snapshot.DeviceVolume;
                if (!Confirmed(volume) || edit != _edit) return;
                if (_pending is { } pending)
                {
                    if (volume!.Actual != pending.Percent || volume.Sequence <= pending.ReceiverSequence) return;
                    ClearPendingLocked();
                }
                var percent = volume!.Actual!.Value;
                if (desired.WindowsMaster && _windowsPercent is { } expected)
                {
                    if (percent == expected) return;
                    if (_corrections >= 3)
                    {
                        if (!_limitLogged)
                        {
                            _limitLogged = true;
                            LogMessage("Windows master: correction limit reached; receiver volume may differ. Change Windows volume or reconnect to resume correction.");
                        }
                        return;
                    }
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (_lastCorrection != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastCorrection).TotalSeconds < 5) return;
                    _lastCorrection = now;
                    ++_corrections;
                    LogMessage($"Windows master: correcting receiver volume {percent}% to {expected}% ({_corrections}/3).");
                    BeginReceiverEditLocked(expected);
                    return;
                }
                if (_windowsPercent == percent) return;
                _windowsPercent = percent;
                if (percent > 0) _lastNonZeroPercent = percent;
                NotifyTargetChanged();
                // Invoke under the same lock as callback reservation; await outside it.
                write = endpoint.SetVolumeAsync(percent);
            }
            if (write is not null) await write.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (_sync) { if (generation == _generation && edit == _edit) _windowsPercent = null; }
            Log("update", error);
        }
        finally { _serial.Release(); }
    }

    private void OnWindowsVolumeChanged(WindowsEndpointVolume value, long generation)
    {
        lock (_sync)
        {
            if (_disposed || generation != _generation || _active is null || _active != _desired) return;
            if (_resolvedEndpoint is not null && value.EndpointId != _resolvedEndpoint) return;
            _resolvedEndpoint ??= value.EndpointId;
            if (value.IsOwnChange || !_ready) return;
            if (value.IsMuteToggle && _active.WindowsMaster)
            {
                _ = ObserveMuteToggleAsync(ToggleMuteAsync(_active.ReceiverId));
                return;
            }
            var percent = Math.Clamp(value.Percent, 0, 100);
            if (_windowsPercent == percent) return;
            _windowsPercent = percent;
            if (percent > 0) _lastNonZeroPercent = percent;
            NotifyTargetChanged();
            _corrections = 0;
            _limitLogged = false;
            _lastCorrection = 0;
            BeginReceiverEditLocked(percent);
        }
    }

    // Caller holds _sync so a newer Windows edit cannot be overtaken by correction.
    private void BeginReceiverEditLocked(int percent)
    {
        ClearPendingLocked();
        var pending = new PendingEdit(_generation, ++_edit, percent, _snapshot.DeviceVolume?.Sequence ?? 0);
        _pending = pending;
        _pendingTimeout = new();
        var timeout = _pendingTimeout.Token;
        // SessionController supplies the debounce and publishes its pending target synchronously.
        Task command;
        try { command = sendReceiverVolume(_active!.ReceiverId, percent); }
        catch (Exception error)
        {
            ClearPendingLocked();
            Log("receiver command", error);
            return;
        }
        _ = ObserveCommandAsync(command, pending);
        _ = ExpirePendingAsync(pending, timeout);
    }

    private async Task ObserveCommandAsync(Task command, PendingEdit pending)
    {
        try { await command.ConfigureAwait(false); }
        catch (Exception error)
        {
            lock (_sync) { if (_pending == pending) ClearPendingLocked(); }
            Log("receiver command", error);
        }
    }

    private async Task ObserveMuteToggleAsync(Task command)
    {
        try { await command.ConfigureAwait(false); }
        catch (Exception error) { Log("mute toggle", error); }
    }

    private async Task ExpirePendingAsync(PendingEdit pending, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), cancellation).ConfigureAwait(false);
            lock (_sync) { if (_pending == pending) ClearPendingLocked(); }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { Log("receiver timeout", error); }
    }

    private void ClearPendingLocked()
    {
        _pending = null;
        _pendingTimeout?.Cancel();
        _pendingTimeout?.Dispose();
        _pendingTimeout = null;
    }

    private async Task StopEndpointAsync()
    {
        bool stop;
        lock (_sync)
        {
            _ready = false;
            if (_attached) endpoint.VolumeChanged -= _callback;
            _attached = false;
            _callback = null;
            stop = _active is not null;
            _active = null;
            _resolvedEndpoint = null;
            _windowsPercent = null;
            _lastNonZeroPercent = null;
            NotifyTargetChanged();
            ClearPendingLocked();
        }
        if (stop)
        {
            try { await endpoint.StopAsync().ConfigureAwait(false); }
            catch (Exception error) { Log("stop", error); }
        }
    }

    private void Log(string operation, Exception error)
    {
        LogMessage($"Windows volume sync {operation} failed: {error.Message}");
    }

    private void LogMessage(string message)
    {
        try { log?.Invoke(message); }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _desired = null;
            ++_generation;
            ClearPendingLocked();
            _ready = false;
        }
        await _serial.WaitAsync().ConfigureAwait(false);
        try { await StopEndpointAsync().ConfigureAwait(false); }
        finally { _serial.Release(); }
    }
}
