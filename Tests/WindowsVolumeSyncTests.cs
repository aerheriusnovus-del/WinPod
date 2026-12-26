using AirToss.Core;
using Xunit;

namespace AirToss.Tests;

public class WindowsVolumeSyncTests
{
    [Fact]
    public async Task WindowsMasterTargetAndNotificationAdvanceBeforeReceiverAcknowledges()
    {
        var endpoint = new FakeEndpoint();
        var sent = new List<int>();
        var displayed = new List<int?>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, value) => { sent.Add(value); return Task.CompletedTask; });
        sync.TargetChanged += () => displayed.Add(sync.WindowsTarget("homepod"));
        await sync.UpdateAsync(Snapshot(), true, "speakers", windowsMaster: true);
        endpoint.Emit(40);
        Assert.Equal(40, sync.WindowsTarget("homepod"));
        Assert.Equal(40, displayed.Last());
        await sync.UpdateAsync(Snapshot(28, 1, "pending", 40), true, "speakers", windowsMaster: true);
        Assert.Equal(40, sync.WindowsTarget("homepod"));
        await sync.SetUserVolumeAsync("homepod", 25);
        Assert.Equal(25, endpoint.Percent);
        Assert.Equal(25, displayed.Last());
        await sync.UpdateAsync(Snapshot(40, 1), true, "speakers", windowsMaster: true);
        Assert.Equal(25, sync.WindowsTarget("homepod"));
        await sync.UpdateAsync(Snapshot(25, 2), true, "speakers", windowsMaster: true);
        Assert.Equal([40, 25], sent);
    }

    private static readonly Receiver Receiver = new("homepod", "HomePod", "192.0.2.1");
    private static SessionSnapshot Snapshot(int? actual = 28, long sequence = 0,
        string status = "confirmed", int? target = null, bool available = true,
        PlaybackState state = PlaybackState.Streaming, string? connection = "session-1")
        => new(state, Receiver, DeviceVolume: new(actual, target, sequence, available, status), ConnectionId: connection);

    [Fact]
    public async Task InitialSyncUsesConfirmedReceiverWithoutSendingOrOwnCallbackEcho()
    {
        var endpoint = new FakeEndpoint();
        var sent = new List<int>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, percent) => { sent.Add(percent); return Task.CompletedTask; });
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        Assert.Equal(28, endpoint.Percent);
        Assert.True(endpoint.Muted);
        Assert.Equal([28], endpoint.Writes);
        Assert.Empty(sent);
        endpoint.Emit(48, own: true);
        Assert.Empty(sent);
    }

    [Fact]
    public async Task ExternalChangesFlowBothWaysAndPendingReceiverValuesCannotResetWindows()
    {
        var endpoint = new FakeEndpoint();
        var sent = new List<(string Receiver, int Percent)>();
        await using var sync = new WindowsVolumeSync(endpoint, (receiver, percent) => { sent.Add((receiver, percent)); return Task.CompletedTask; });
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        await sync.UpdateAsync(Snapshot(36), true, "speakers");
        Assert.Equal(36, endpoint.Percent);
        endpoint.Emit(62);
        Assert.Equal([("homepod", 62)], sent);
        await sync.UpdateAsync(Snapshot(36, 1, "pending", 62), true, "speakers");
        await sync.UpdateAsync(Snapshot(36, 1, "unsynced"), true, "speakers");
        Assert.Equal(62, endpoint.Percent);
        await sync.UpdateAsync(Snapshot(62, 1), true, "speakers");
        await sync.UpdateAsync(Snapshot(45, 1), true, "speakers");
        Assert.Equal(45, endpoint.Percent);
        Assert.Single(sent);
    }

    [Fact]
    public async Task RapidWindowsEditsReserveLatestValueAndDoNotWaitForReceiverCommand()
    {
        var endpoint = new FakeEndpoint();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<int>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, percent) =>
        {
            sent.Add(percent);
            return percent == 50 ? first.Task : second.Task;
        });
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        endpoint.Emit(50);
        endpoint.Emit(70);
        Assert.Equal([50, 70], sent);
        var metadataUpdate = sync.UpdateAsync(Snapshot(28), true, "speakers");
        Assert.True(metadataUpdate.IsCompleted);
        await metadataUpdate;
        await sync.UpdateAsync(Snapshot(50, 1), true, "speakers");
        Assert.Equal(70, endpoint.Percent);
        first.SetException(new IOException("stale command"));
        await sync.UpdateAsync(Snapshot(28, 1), true, "speakers");
        Assert.Equal(70, endpoint.Percent);
        await sync.UpdateAsync(Snapshot(70, 2), true, "speakers");
        second.SetResult();
        await sync.UpdateAsync(Snapshot(40, 2), true, "speakers");
        Assert.Equal(40, endpoint.Percent);
    }

    [Fact]
    public async Task CallbackReservationProtectsAgainstQueuedConfirmedSnapshot()
    {
        var endpoint = new FakeEndpoint();
        var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        endpoint.WriteGate = write.Task;
        var sent = new List<int>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, percent) => { sent.Add(percent); return Task.CompletedTask; });
        var initial = sync.UpdateAsync(Snapshot(), true, "speakers");
        var oldRead = sync.UpdateAsync(Snapshot(), true, "speakers");
        endpoint.Emit(75);
        write.SetResult();
        await initial;
        await oldRead;
        Assert.Equal(75, endpoint.Percent);
        Assert.Equal([28], endpoint.Writes);
        Assert.Equal([75], sent);
    }

    [Theory]
    [InlineData(false, PlaybackState.Streaming, "session-1", true, "confirmed", null)]
    [InlineData(true, PlaybackState.Connecting, "session-1", true, "confirmed", null)]
    [InlineData(true, PlaybackState.Streaming, null, true, "confirmed", null)]
    [InlineData(true, PlaybackState.Streaming, "session-1", false, "confirmed", null)]
    [InlineData(true, PlaybackState.Streaming, "session-1", true, "pending", 45)]
    [InlineData(true, PlaybackState.Streaming, "session-1", true, "unconfirmed", null)]
    public async Task StartsOnlyForEligibleConfirmedSession(bool enabled, PlaybackState state,
        string? connection, bool available, string status, int? target)
    {
        var endpoint = new FakeEndpoint();
        await using var sync = new WindowsVolumeSync(endpoint, (_, _) => Task.CompletedTask);
        await sync.UpdateAsync(Snapshot(state: state, connection: connection, available: available, status: status, target: target), enabled, "speakers");
        Assert.Equal(0, endpoint.Starts);
        Assert.Empty(endpoint.Writes);
    }

    [Fact]
    public async Task GroupsRequireOneLeaderAndMissingReceiverOrActualCannotStart()
    {
        var endpoint = new FakeEndpoint();
        await using var sync = new WindowsVolumeSync(endpoint, (_, _) => Task.CompletedTask);
        var group = Receiver with { Id = "stereo:group", Members = [Receiver, Receiver with { Id = "other" }] };
        await sync.UpdateAsync(Snapshot() with { Receiver = group }, true, "speakers");
        await sync.UpdateAsync(Snapshot() with { Receiver = null }, true, "speakers");
        await sync.UpdateAsync(Snapshot(actual: null), true, "speakers");
        Assert.Equal(0, endpoint.Starts);
        group = group with { Members = [Receiver with { IsLeader = true }, Receiver with { Id = "other" }] };
        await sync.UpdateAsync(Snapshot() with { Receiver = group }, true, "speakers");
        Assert.Equal(1, endpoint.Starts);
    }

    [Fact]
    public async Task WindowsMasterSupportsCompleteStereoGroupWithSingleLeader()
    {
        var endpoint = new FakeEndpoint();
        var sent = new List<(string Receiver, int Percent)>();
        await using var sync = new WindowsVolumeSync(endpoint, (id, value) => { sent.Add((id, value)); return Task.CompletedTask; });

        var noLeader = Receiver with { Id = "pair:desk", Members = [Receiver with { Id = "pod-1" }, Receiver with { Id = "pod-2" }] };
        var twoLeaders = noLeader with { Members = [Receiver with { Id = "pod-1", IsLeader = true }, Receiver with { Id = "pod-2", IsLeader = true }] };
        await sync.UpdateAsync(Snapshot() with { Receiver = noLeader }, true, "speakers", windowsMaster: true);
        await sync.UpdateAsync(Snapshot() with { Receiver = twoLeaders }, true, "speakers", windowsMaster: true);
        Assert.Equal(0, endpoint.Starts);
        Assert.Null(sync.WindowsTarget(noLeader.Id));
        Assert.False(sync.CanToggleMute(noLeader.Id));

        var validGroup = noLeader with { Members = [Receiver with { Id = "pod-1", IsLeader = true }, Receiver with { Id = "pod-2", IsLeader = false }] };
        await sync.UpdateAsync(Snapshot(actual: 28) with { Receiver = validGroup }, true, "speakers", windowsMaster: true);
        Assert.Equal(1, endpoint.Starts);
        Assert.Equal(28, sync.WindowsTarget(validGroup.Id));
        Assert.True(sync.CanToggleMute(validGroup.Id));

        await sync.SetUserVolumeAsync(validGroup.Id, 42);
        Assert.Equal(42, endpoint.Percent);
        Assert.Equal(42, sync.WindowsTarget(validGroup.Id));
        await sync.ToggleMuteAsync(validGroup.Id);
        Assert.Equal(0, endpoint.Percent);
        Assert.Equal(0, sync.WindowsTarget(validGroup.Id));
        await sync.ToggleMuteAsync(validGroup.Id);
        Assert.Equal(42, endpoint.Percent);
        Assert.Equal(42, sync.WindowsTarget(validGroup.Id));
        Assert.Equal([(validGroup.Id, 42), (validGroup.Id, 0), (validGroup.Id, 42)], sent);
    }

    [Fact]
    public async Task DifferentNativeSessionRestoresAndReinitializesWithoutOldCallback()
    {
        var endpoint = new FakeEndpoint();
        var sent = new List<int>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, percent) => { sent.Add(percent); return Task.CompletedTask; });
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        var staleCallback = endpoint.Callback;
        endpoint.Emit(65);
        await sync.UpdateAsync(Snapshot(44, connection: "session-2"), true, "speakers");
        Assert.Equal(2, endpoint.Starts);
        Assert.Equal(1, endpoint.Stops);
        Assert.Equal(44, endpoint.Percent);
        staleCallback?.Invoke(new("speakers", 95, true, false));
        endpoint.Emit(80, endpointId: "other-endpoint");
        Assert.Equal([65], sent);
    }

    [Fact]
    public async Task DisableAndDisposalRestoreOriginalVolumeAndMuteAndDetach()
    {
        var endpoint = new FakeEndpoint { Percent = 81, Muted = false };
        var sent = new List<int>();
        var sync = new WindowsVolumeSync(endpoint, (_, percent) => { sent.Add(percent); return Task.CompletedTask; });
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        await sync.UpdateAsync(Snapshot(), false, "speakers");
        Assert.Equal(81, endpoint.Percent);
        Assert.False(endpoint.Muted);
        Assert.Equal(0, endpoint.Subscribers);
        await sync.UpdateAsync(Snapshot(42), true, "speakers");
        await sync.DisposeAsync();
        Assert.Equal(81, endpoint.Percent);
        Assert.False(endpoint.Muted);
        Assert.Equal(0, endpoint.Subscribers);
        endpoint.Emit(55);
        Assert.Empty(sent);
        await sync.DisposeAsync();
    }

    [Fact]
    public async Task ReceiverFailureIsObservedAndReleasesPendingEdit()
    {
        var endpoint = new FakeEndpoint();
        var errors = new List<string>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, _) => Task.FromException(new IOException("receiver unavailable")), errors.Add);
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        endpoint.Emit(55);
        Assert.Contains(errors, message => message.Contains("receiver unavailable", StringComparison.Ordinal));
        await sync.UpdateAsync(Snapshot(33, 1), true, "speakers");
        Assert.Equal(33, endpoint.Percent);
    }

    [Fact]
    public async Task StartFailureStopsPartialEndpointAndLogsError()
    {
        var endpoint = new FakeEndpoint { StartError = new IOException("endpoint unavailable") };
        var errors = new List<string>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, _) => Task.CompletedTask, errors.Add);
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        Assert.Equal(1, endpoint.Stops);
        Assert.Equal(0, endpoint.Subscribers);
        Assert.Contains(errors, message => message.Contains("endpoint unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndpointWriteFailureIsLoggedAndNextConfirmedSnapshotRetries()
    {
        var endpoint = new FakeEndpoint { WriteError = new IOException("write unavailable") };
        var errors = new List<string>();
        await using var sync = new WindowsVolumeSync(endpoint, (_, _) => Task.CompletedTask, errors.Add);
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        Assert.Contains(errors, message => message.Contains("write unavailable", StringComparison.Ordinal));
        endpoint.WriteError = null;
        await sync.UpdateAsync(Snapshot(), true, "speakers");
        Assert.Equal(28, endpoint.Percent);
        Assert.Equal(2, endpoint.Writes.Count);
    }

    private sealed class FakeEndpoint : IWindowsVolumeEndpoint
    {
        private Action<WindowsEndpointVolume>? _changed;
        private int _originalPercent;
        private bool _originalMute;
        public int Percent { get; set; } = 90;
        public bool Muted { get; set; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;
        public List<int> Writes { get; } = [];
        public Task? WriteGate { get; set; }
        public Exception? StartError { get; set; }
        public Exception? WriteError { get; set; }
        public Action<WindowsEndpointVolume>? Callback => _changed;
        public event Action<WindowsEndpointVolume>? VolumeChanged { add => _changed += value; remove => _changed -= value; }
        public Task StartAsync(string? endpointId)
        {
            ++Starts;
            _originalPercent = Percent; _originalMute = Muted;
            Muted = true;
            return StartError is null ? Task.CompletedTask : Task.FromException(StartError);
        }
        public Task SetVolumeAsync(int percent)
        {
            Writes.Add(percent);
            if (WriteError is not null) return Task.FromException(WriteError);
            Emit(percent, own: true);
            return WriteGate ?? Task.CompletedTask;
        }
        public Task StopAsync()
        {
            ++Stops;
            Percent = _originalPercent; Muted = _originalMute;
            return Task.CompletedTask;
        }
        public void Emit(int percent, bool own = false, string endpointId = "speakers")
        {
            if (endpointId == "speakers") Percent = percent;
            _changed?.Invoke(new(endpointId, percent, Muted, own));
        }
    }
}
