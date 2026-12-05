using System.Collections.Concurrent;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class ReceiverControlDispatcherTests
{
    private static readonly ReceiverId Receiver = new("synthetic-room");
    private static ReceiverControlResult Success(ReceiverControlRequest request) => new(request, request.Volume.RequestedEffective,
        new(request.Receiver, request.Delay, request.Delay, DelayTransitionState.Applied));

    [Fact]
    public async Task LatestSliderTargetCancelsOnlyThePriorTransitionWithinTheSameSession()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource<ReceiverControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var dispatcher = new ReceiverControlDispatcher(async (request, token) =>
        {
            if (request.Delay.Milliseconds == 1000)
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
            }
            return Success(request);
        }, (result, _) => { published.TrySetResult(result); return Task.CompletedTask; });
        await dispatcher.BeginSessionAsync(); dispatcher.Submit(Receiver, new(20,100), new(1000));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3)); dispatcher.Submit(Receiver, new(20,100), new(5));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var result = await published.Task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.Equal(5,result.Delay!.Applied!.Milliseconds);
        Assert.True(dispatcher.IsCurrent(result.Request.Generation));
    }

    [Fact]
    public async Task PendingOldGenerationCannotSuppressTheNewSessionsLatestControl()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldReply = new TaskCompletionSource<ReceiverControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newestPublished = new TaskCompletionSource<ReceiverControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ReceiverControlRequest? oldRequest = null;
        var published = new ConcurrentQueue<ReceiverControlResult>();
        await using var dispatcher = new ReceiverControlDispatcher((request, _) =>
        {
            if (request.Volume.Individual == 10) { oldRequest = request; firstStarted.TrySetResult(); return oldReply.Task; }
            return Task.FromResult(Success(request));
        }, (result, _) => { published.Enqueue(result); newestPublished.TrySetResult(result); return Task.CompletedTask; });
        await dispatcher.BeginSessionAsync();
        dispatcher.Submit(Receiver, new(10, 100), new(0));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await dispatcher.EndSessionAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await dispatcher.BeginSessionAsync();
        dispatcher.Submit(Receiver, new(42, 100), new(25));
        var latest = await newestPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(42, latest.ConfirmedVolume);
        Assert.Equal(25, latest.Delay!.Applied!.Milliseconds);
        oldReply.TrySetResult(Success(oldRequest!));
        await dispatcher.EndSessionAsync();
        Assert.Single(published);
        Assert.DoesNotContain(published, result => result.Request == oldRequest);
    }

    [Fact]
    public async Task RapidChangesKeepOnlyTheLatestPendingValuePerReceiver()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var latestPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new ConcurrentQueue<int>();
        await using var dispatcher = new ReceiverControlDispatcher(async (request, _) =>
        {
            sent.Enqueue(request.Volume.Individual);
            if (request.Volume.Individual == 10) { firstStarted.TrySetResult(); await release.Task; }
            return Success(request);
        }, (result, _) => { if (result.ConfirmedVolume == 30) latestPublished.TrySetResult(); return Task.CompletedTask; });
        await dispatcher.BeginSessionAsync();
        dispatcher.Submit(Receiver, new(10, 100), new(0));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        dispatcher.Submit(Receiver, new(20, 100), new(5));
        dispatcher.Submit(Receiver, new(30, 100), new(10));
        release.TrySetResult();
        await latestPublished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([10, 30], sent.ToArray());
    }

    [Fact]
    public async Task ControlsAfterStopCannotCreateAnotherSendOrReconnect()
    {
        int sent = 0;
        await using var dispatcher = new ReceiverControlDispatcher((request, _) =>
        { Interlocked.Increment(ref sent); return Task.FromResult(Success(request)); }, (_, _) => Task.CompletedTask);
        await dispatcher.BeginSessionAsync();
        await dispatcher.EndSessionAsync();
        dispatcher.Submit(Receiver, new(70, 100), new(1000));
        Assert.Equal(0, Volatile.Read(ref sent));
    }
}
