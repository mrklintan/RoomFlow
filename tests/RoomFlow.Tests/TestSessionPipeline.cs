using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

// Test double only. It neither contacts receivers nor touches Windows audio.
internal sealed class TestSessionPipeline : ISessionPipeline, ISessionPipelineFactory
{
    public TaskCompletionSource EnteredPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ContinuePrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource EnteredStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ContinueStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<string> Calls { get; } = [];
    public bool HoldPrepare { get; init; }
    public bool HoldStop { get; init; }
    public bool FailPrepare { get; init; }
    public bool FailStart { get; init; }
    public bool FailStop { get; set; }
    public bool FailRestore { get; set; }
    public bool RoutingOwned { get; private set; }
    public int CreateCount { get; private set; }
    public bool CleanupReceivedCancellation { get; private set; }
    private int _inCall;
    public bool ConcurrentCalls { get; private set; }

    public ISessionPipeline Create() { CreateCount++; return this; }
    private void Enter(string name)
    {
        if (Interlocked.Increment(ref _inCall) != 1) ConcurrentCalls = true;
        Calls.Add(name);
    }
    private void Leave() => Interlocked.Decrement(ref _inCall);

    public async Task PrepareAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        Enter("prepare");
        try
        {
            RoutingOwned = true; // Simulates partial acquisition; not a real routing claim.
            EnteredPrepare.TrySetResult();
            if (HoldPrepare) await ContinuePrepare.Task.WaitAsync(cancellationToken);
            if (FailPrepare) throw new RoomFlowException(ErrorCode.RoutingFailed, "Test preparation failure.");
        }
        finally { Leave(); }
    }
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Enter("start");
        try
        {
            if (FailStart) throw new InvalidOperationException("Secret details must not reach snapshots.");
            return Task.CompletedTask;
        }
        finally { Leave(); }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Enter("stop");
        try
        {
            CleanupReceivedCancellation |= cancellationToken.CanBeCanceled;
            EnteredStop.TrySetResult();
            if (HoldStop) await ContinueStop.Task;
            if (FailStop) throw new InvalidOperationException("Test stop failure.");
        }
        finally { Leave(); }
    }
    public Task RestoreAsync(CancellationToken cancellationToken)
    {
        Enter("restore");
        try
        {
            CleanupReceivedCancellation |= cancellationToken.CanBeCanceled;
            if (FailRestore) throw new InvalidOperationException("Test restore failure.");
            RoutingOwned = false;
            return Task.CompletedTask;
        }
        finally { Leave(); }
    }
}
