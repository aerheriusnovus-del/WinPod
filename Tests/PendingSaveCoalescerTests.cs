using AirToss.Core;
using Xunit;

namespace AirToss.Tests;

public class PendingSaveCoalescerTests
{
    [Fact]
    public async Task StageWithoutStart_FlushesLatestValueOnClose()
    {
        var sent = new List<int>();
        var idleCalls = 0;
        var coalescer = new PendingSaveCoalescer<int>(
            v => { sent.Add(v); return Task.CompletedTask; },
            () => Interlocked.Increment(ref idleCalls));

        // Simulate IdleMinutesChanged staging during the 300ms debounce window.
        coalescer.Stage(12);
        coalescer.Stage(25);
        Assert.True(coalescer.HasPending);
        Assert.True(coalescer.IsBusy);
        Assert.Empty(sent);

        // Simulate window closing before the debounce timer ticks.
        await coalescer.FlushAsync();

        Assert.Equal([25], sent);
        Assert.False(coalescer.HasPending);
        Assert.False(coalescer.IsBusy);
        Assert.Equal(1, idleCalls);
    }

    [Fact]
    public async Task EditWhileInFlight_DrainsSecondEditAfterClose()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<int>();

        var coalescer = new PendingSaveCoalescer<int>(async v =>
        {
            sent.Add(v);
            if (v == 1)
            {
                firstEntered.SetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
        });

        var t1 = coalescer.Enqueue(1);
        await firstEntered.Task;
        Assert.True(coalescer.IsRunning);
        Assert.False(coalescer.HasPending);

        // User edits while request #1 is still in flight, then immediately closes window.
        coalescer.Stage(2);
        Assert.True(coalescer.HasPending);
        Assert.True(coalescer.IsBusy);

        var flush = coalescer.FlushAsync();
        releaseFirst.SetResult();
        await Task.WhenAll(t1, flush);

        Assert.Equal([1, 2], sent);
        Assert.False(coalescer.IsBusy);
    }

    [Fact]
    public async Task RapidEditsWhileInFlight_CoalescesToLatestValue()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<int>();

        var coalescer = new PendingSaveCoalescer<int>(async v =>
        {
            sent.Add(v);
            if (v == 1)
            {
                firstEntered.SetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
        });

        var t1 = coalescer.Enqueue(1);
        await firstEntered.Task;

        _ = coalescer.Enqueue(2);
        _ = coalescer.Enqueue(3);
        _ = coalescer.Enqueue(4);
        releaseFirst.SetResult();
        await t1;

        Assert.Equal([1, 4], sent);
        Assert.False(coalescer.IsBusy);
    }

    [Fact]
    public async Task FlushWhenIdle_CompletesImmediately()
    {
        var called = false;
        var coalescer = new PendingSaveCoalescer<string>(_ => { called = true; return Task.CompletedTask; });
        await coalescer.FlushAsync();
        Assert.False(called);
        Assert.False(coalescer.IsBusy);
    }
}
