using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using AirToss.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
namespace AirToss.Services;

public sealed class AudioService : IAudioService, IWindowsVolumeEndpoint, IAsyncDisposable, IMMNotificationClient
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, bool> _originalMute = [];
    private readonly Dictionary<string, (float Scalar, bool Muted)> _preparedVolume = [];
    private readonly Task _initialized;
    private MMDeviceEnumerator? _notifications;
    private bool _disposed;
    private readonly Guid _volumeContext = Guid.NewGuid();
    private MMDevice? _watchedDevice;
    private AudioEndpointVolumeNotificationDelegate? _volumeCallback;
    private VolumeRecovery? _recovery;
    private long _watchGeneration;
    private int _lastObservedPercent;
    private bool _lastObservedMuted = true;
    private bool _virtualCable;
    private long _externalRevision;
    private int _volumeSignal;
    private long _lastVolumePoll;
    private bool _volumeReadFailed;
    // Only the opt-in verification command disables notifications to exercise polling.
    internal bool IgnoreNotificationsForVerification { get; set; }
    private static string RecoveryPath => Path.Combine(AppPaths.DataDirectory, "volume-recovery.json");
    public event Action? EndpointsChanged;
    public event Action<WindowsEndpointVolume>? VolumeChanged;

    public AudioService()
    {
        var thread = new Thread(() =>
        {
            try
            {
                while (!_queue.IsCompleted)
                {
                    if (_queue.TryTake(out var operation, _watchedDevice is null ? Timeout.Infinite : 25)) operation();
                    if (Interlocked.Exchange(ref _volumeSignal, 0) != 0 || Stopwatch.GetElapsedTime(_lastVolumePoll).TotalMilliseconds >= 250)
                    {
                        _lastVolumePoll = Stopwatch.GetTimestamp();
                        ObserveVolume();
                    }
                }
            }
            finally { _queue.Dispose(); _stopped.TrySetResult(); }
        }) { IsBackground = true, Name = "AirToss audio devices" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        _initialized = InvokeAsync(() =>
        {
            _notifications = new MMDeviceEnumerator();
            _notifications.RegisterEndpointNotificationCallback(this);
            return true;
        });
    }
    private Task<T> InvokeAsync<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_queue)
        {
            if (_disposed) return Task.FromException<T>(new ObjectDisposedException(nameof(AudioService)));
            _queue.Add(() => { try { result.SetResult(action()); } catch (Exception error) { result.SetException(error); } });
        }
        return result.Task;
    }
    internal async Task<T> RunAsync<T>(Func<T> action)
    {
        await _initialized.ConfigureAwait(false);
        return await InvokeAsync(action).ConfigureAwait(false);
    }
    public Task<IReadOnlyList<AudioEndpoint>> GetEndpointsAsync() => RunAsync<IReadOnlyList<AudioEndpoint>>(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoints = new List<AudioEndpoint>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device) endpoints.Add(new(device.ID, device.FriendlyName));
        return endpoints;
    });
    public Task<string?> GetDefaultEndpointIdAsync() => RunAsync(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        try { using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console); return device.ID; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    });
    public Task RecoverAsync() => RunAsync(() => { RecoverPreviousSession(); return true; });
    private bool _recovered;
    public async Task RecoverIfNeededAsync()
    {
        if (_recovered) return;
        await RecoverAsync().ConfigureAwait(false);
        if (!File.Exists(RecoveryPath)) _recovered = true;
    }
    public Task PrepareVolumeAsync(string? endpointId) => RunAsync(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = endpointId is null ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console) : enumerator.GetDevice(endpointId);
        _preparedVolume[device.ID] = (device.AudioEndpointVolume.MasterVolumeLevelScalar, device.AudioEndpointVolume.Mute);
        return true;
    });
    public Task MuteAsync(string? endpointId) => RunAsync(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = endpointId is null ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console) : enumerator.GetDevice(endpointId);
        // The interface name belongs to the driver, unlike the user-editable endpoint label.
        // VB-Cable has no physical speaker; leave its mute state available to Windows.
        if (IsVirtualCable(device)) return true;
        if (_originalMute.ContainsKey(device.ID)) { device.AudioEndpointVolume.NotificationGuid = _volumeContext; device.AudioEndpointVolume.Mute = true; return true; }
        var previous = _preparedVolume.TryGetValue(device.ID, out var prepared) ? prepared.Muted : device.AudioEndpointVolume.Mute;
        device.AudioEndpointVolume.NotificationGuid = _volumeContext;
        device.AudioEndpointVolume.Mute = true;
        _originalMute[device.ID] = previous;
        return true;
    });
    public Task RestoreAsync() => RunAsync(() => { Restore(); return true; });
    private void Restore()
    {
        StopWatching(releaseStreamMute: true);
        _preparedVolume.Clear();
        if (_originalMute.Count == 0) return;
        using var enumerator = new MMDeviceEnumerator();
        foreach (var (id, previous) in _originalMute.ToArray())
        {
            try
            {
                using var device = enumerator.GetDevice(id);
                device.AudioEndpointVolume.Mute = previous;
            }
            catch (System.Runtime.InteropServices.COMException error)
            {
                AppPaths.Log($"Skipped mute restore for unavailable endpoint {id}: {error.Message}");
            }
            finally
            {
                _originalMute.Remove(id);
            }
        }
    }
    public Task StartAsync(string? endpointId) => RunAsync(() =>
    {
        StopWatching();
        if (File.Exists(RecoveryPath))
        {
            RecoverPreviousSession();
            if (File.Exists(RecoveryPath))
                throw new IOException("A previous endpoint still needs volume recovery; reconnect it and restart AirToss.");
        }
        using var enumerator = new MMDeviceEnumerator();
        var device = endpointId is null ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console) : enumerator.GetDevice(endpointId);
        try
        {
            var volume = device.AudioEndpointVolume;
            var scalar = volume.MasterVolumeLevelScalar;
            var originalScalar = _preparedVolume.TryGetValue(device.ID, out var prepared) ? prepared.Scalar : scalar;
            var originalMute = _preparedVolume.TryGetValue(device.ID, out prepared) ? prepared.Muted :
                _originalMute.TryGetValue(device.ID, out var savedMute) ? savedMute : volume.Mute;
            using var process = Process.GetCurrentProcess();
            _recovery = new(device.ID, originalScalar, originalMute, scalar, volume.Mute, process.Id, process.StartTime.ToUniversalTime().Ticks);
            SaveRecovery(_recovery);
            _watchedDevice = device;
            _virtualCable = IsVirtualCable(device);
            _lastObservedPercent = Percent(scalar);
            _lastObservedMuted = _virtualCable ? volume.Mute : true;
            _volumeReadFailed = false;
            var generation = Interlocked.Increment(ref _watchGeneration);
            volume.NotificationGuid = _volumeContext;
            _volumeCallback = data => QueueVolumeEvent(generation, data);
            volume.OnVolumeNotification += _volumeCallback;
            if (!_virtualCable) volume.Mute = true;
            _recovery = _recovery with { LastMuted = volume.Mute };
            SaveRecovery(_recovery);
            AppPaths.Log($"Windows volume watch started: {device.ID}, saved scalar={scalar:F4}, mute={originalMute}, virtual-cable={_virtualCable}.");
        }
        catch { if (_watchedDevice is null) device.Dispose(); else StopWatching(); throw; }
        return true;
    });
    public Task SetVolumeAsync(int percent)
    {
        var revision = Interlocked.Read(ref _externalRevision);
        var generation = Interlocked.Read(ref _watchGeneration);
        return RunAsync(() =>
        {
            if (_watchedDevice is null || _recovery is null) throw new InvalidOperationException("No active Windows volume endpoint.");
            // Read current state before a delayed receiver/UI write. This also
            // catches a missed notification and reserves the newer Windows edit.
            ObserveVolume();
            if (generation != _watchGeneration || revision != Interlocked.Read(ref _externalRevision)) return true;
            percent = Math.Clamp(percent, 0, 100);
            var volume = _watchedDevice.AudioEndpointVolume;
            // Preserve the slider position when muting a virtual endpoint, just as Windows does.
            // Unmuting then supplies its real scalar instead of a guessed toggle intent.
            var scalar = _virtualCable && percent == 0 ? volume.MasterVolumeLevelScalar : percent / 100f;
            var muted = !_virtualCable || percent == 0;
            _recovery = _recovery with { LastScalar = scalar, LastMuted = muted };
            SaveRecovery(_recovery);
            if (muted) volume.Mute = true;
            volume.MasterVolumeLevelScalar = scalar;
            if (!muted) volume.Mute = false;
            // Own-write baseline is updated on this thread, not by asynchronous
            // callbacks. Never replay an older callback value into Windows.
            _lastObservedPercent = Percent(scalar);
            _lastObservedMuted = muted;
            _recovery = _recovery with { LastScalar = scalar, LastMuted = muted };
            SaveRecovery(_recovery);
            ObserveVolume();
            return true;
        });
    }
    public Task StopAsync() => RunAsync(() => { StopWatching(); return true; });
    private static int Percent(float scalar) => (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100, MidpointRounding.AwayFromZero);
    internal static bool IsVirtualCable(MMDevice device) =>
        device.DataFlow == DataFlow.Render &&
        StudioRouting.IsVirtualCableDriver(device.DeviceFriendlyName);
    private void QueueVolumeEvent(long generation, AudioVolumeNotificationData data)
    {
        // Core Audio callbacks must not wait on locks, access COM, log, or call
        // business logic. The dedicated audio thread reads the newest state.
        if (IgnoreNotificationsForVerification || data.EventContext == _volumeContext || generation != Interlocked.Read(ref _watchGeneration)) return;
        Interlocked.Increment(ref _externalRevision);
        Interlocked.Exchange(ref _volumeSignal, 1);
    }
    private void ObserveVolume()
    {
        if (_watchedDevice is null || _recovery is null) return;
        try
        {
            var device = _watchedDevice;
            var volume = device.AudioEndpointVolume;
            var scalar = volume.MasterVolumeLevelScalar;
            var muted = volume.Mute;
            var percent = Percent(scalar);
            var changed = percent != _lastObservedPercent || _virtualCable && muted != _lastObservedMuted;
            _lastObservedPercent = percent;
            _lastObservedMuted = muted;
            if (_volumeReadFailed) AppPaths.Log($"Windows volume reads recovered: {device.ID}.");
            _volumeReadFailed = false;
            if (changed)
            {
                Interlocked.Increment(ref _externalRevision);
                var target = _virtualCable && muted ? 0 : percent;
                AppPaths.Log($"Windows volume input: endpoint={device.ID}, target={target}%, local-mute={muted}.");
                VolumeChanged?.Invoke(new(device.ID, target, muted, false));
            }
            if (!_virtualCable && !muted) { volume.Mute = true; _lastObservedMuted = true; }
            var state = _recovery with { LastScalar = volume.MasterVolumeLevelScalar, LastMuted = volume.Mute };
            if (state != _recovery) { _recovery = state; SaveRecovery(state); }
        }
        catch (Exception error)
        {
            if (!_volumeReadFailed) AppPaths.Log($"Windows volume read failed; will retry: {error}");
            _volumeReadFailed = true;
        }
    }
    private void StopWatching(bool releaseStreamMute = false)
    {
        Interlocked.Increment(ref _watchGeneration);
        Interlocked.Exchange(ref _volumeSignal, 0);
        var device = _watchedDevice;
        _watchedDevice = null;
        if (device is null) return;
        try
        {
            if (_volumeCallback is not null)
            {
                try { device.AudioEndpointVolume.OnVolumeNotification -= _volumeCallback; }
                catch (System.Runtime.InteropServices.COMException error)
                {
                    AppPaths.Log($"Detached volume callback on unavailable endpoint {device.ID}: {error.Message}");
                }
            }
            if (_recovery is { } saved)
            {
                try
                {
                    device.AudioEndpointVolume.Mute = true;
                    device.AudioEndpointVolume.MasterVolumeLevelScalar = saved.OriginalScalar;
                    var streamingMute = _originalMute.ContainsKey(device.ID) && !releaseStreamMute;
                    device.AudioEndpointVolume.Mute = streamingMute || saved.OriginalMuted;
                    AppPaths.Log($"Windows volume restored: {device.ID}.");
                }
                catch (System.Runtime.InteropServices.COMException error)
                {
                    AppPaths.Log($"Windows volume restore skipped for unavailable endpoint {device.ID}: {error.Message}");
                }
                if (releaseStreamMute) _originalMute.Remove(device.ID);
                try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch (IOException) { }
            }
        }
        finally { _volumeCallback = null; _recovery = null; device.Dispose(); }
    }
    private static void SaveRecovery(VolumeRecovery state)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var temp = RecoveryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state));
            File.Move(temp, RecoveryPath, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
    }
    private static void RecoverPreviousSession()
    {
        if (!File.Exists(RecoveryPath)) return;
        try
        {
            VolumeRecovery? saved;
            try
            {
                saved = JsonSerializer.Deserialize<VolumeRecovery>(File.ReadAllText(RecoveryPath));
                if (saved is null || !ValidScalar(saved.OriginalScalar) || !ValidScalar(saved.LastScalar) || string.IsNullOrWhiteSpace(saved.EndpointId) ||
                    saved.ProcessId <= 0 || saved.ProcessStartTicks <= 0)
                    throw new InvalidDataException("Invalid Windows volume recovery record.");
            }
            catch (Exception parseError) when (parseError is JsonException or InvalidDataException)
            {
                AppPaths.Log($"Discarded invalid Windows volume recovery record: {parseError.Message}");
                try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch (IOException) { }
                return;
            }
            try
            {
                using var owner = Process.GetProcessById(saved.ProcessId);
                if (!owner.HasExited && owner.StartTime.ToUniversalTime().Ticks == saved.ProcessStartTicks)
                    throw new IOException("Another volume-sync session still owns this endpoint.");
            }
            catch (ArgumentException) { }
            using var enumerator = new MMDeviceEnumerator();
            MMDevice device;
            try
            {
                device = enumerator.GetDevice(saved.EndpointId);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                AppPaths.Log("Skipped recovery because previous Windows audio endpoint no longer exists.");
                try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch (IOException) { }
                return;
            }
            using (device)
            {
                if (device.State != DeviceState.Active)
                {
                    AppPaths.Log("Skipped recovery because previous Windows audio endpoint is not active.");
                    try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch (IOException) { }
                    return;
                }
                var volume = device.AudioEndpointVolume;
                if (Math.Abs(volume.MasterVolumeLevelScalar - saved.LastScalar) < .005f && volume.Mute == saved.LastMuted)
                {
                    volume.Mute = true;
                    volume.MasterVolumeLevelScalar = saved.OriginalScalar;
                    volume.Mute = saved.OriginalMuted;
                    AppPaths.Log("Recovered Windows volume after an interrupted custom session.");
                }
                else AppPaths.Log("Skipped recovery because Windows volume was changed after the previous session.");
            }
            try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch (IOException) { }
        }
        catch (Exception error) { AppPaths.Log($"Windows volume recovery deferred: {error.Message}"); }
    }
    private static bool ValidScalar(float value) => float.IsFinite(value) && value is >= 0 and <= 1;
    private sealed record VolumeRecovery(string EndpointId, float OriginalScalar, bool OriginalMuted, float LastScalar, bool LastMuted, int ProcessId, long ProcessStartTicks);
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { if (flow == DataFlow.Render && role == Role.Console) EndpointsChanged?.Invoke(); }
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => EndpointsChanged?.Invoke();
    public void OnDeviceAdded(string deviceId) => EndpointsChanged?.Invoke();
    public void OnDeviceRemoved(string deviceId) => EndpointsChanged?.Invoke();
    public void OnPropertyValueChanged(string deviceId, PropertyKey key) => EndpointsChanged?.Invoke();
    public async ValueTask DisposeAsync()
    {
        Task cleanup;
        lock (_queue)
        {
            if (_disposed) { cleanup = _stopped.Task; }
            else
            {
                cleanup = InvokeAsync(() =>
                {
                    try { Restore(); }
                    finally { if (_notifications is not null) { _notifications.UnregisterEndpointNotificationCallback(this); _notifications.Dispose(); } }
                    return true;
                });
                _disposed = true;
                _queue.CompleteAdding();
            }
        }
        try { await cleanup.ConfigureAwait(false); }
        finally { await _stopped.Task.ConfigureAwait(false); }
    }
}
