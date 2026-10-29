using System.Text;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

public sealed class HelperPreflightTests
{
    [Fact]
    [Trait("Evidence", "TestDoubleOnly")]
    public async Task InspectionNeverGrantsNativePermissionAndAlwaysReapsOwnedLease()
    {
        var gate = new HelperOwnershipGate(); var lease = new MemoryLease();
        var session = Create(lease, gate); var first = session.RunAsync();
        Assert.Same(first, session.RunAsync());
        Assert.Equal(new(HelperPreflightOutcome.Inspected, true), await first);
        Assert.Equal([HelperControlKind.Hello, HelperControlKind.Inspect], lease.Requests.Select(r => r.Kind));
        Assert.Equal(["terminate", "exit", "release"], lease.Cleanup);
        Assert.False(gate.IsOccupied);
        Assert.True(await session.RetryReapAsync());
        Assert.Equal(3, lease.Cleanup.Count); // Never touch handles after ownership is released.
    }

    [Fact]
    public async Task ParentDeadlineDoesNotWaitForAnExchangeThatIgnoresCancellation()
    {
        var clock = new DiscoveryLifetimeTests.ManualTime();
        var blocked = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new MemoryLease { Reply = _ => blocked.Task }; var gate = new HelperOwnershipGate();
        var session = Create(lease, gate, clock); var run = session.RunAsync();
        await lease.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(new(HelperPreflightOutcome.DeadlineExceeded, true), await run.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(gate.IsOccupied); Assert.Single(lease.Requests);
        blocked.SetException(new InvalidOperationException("Late synthetic failure"));
        Assert.Same(run, session.RunAsync()); // No late reply/retry can launch another operation.
    }

    [Fact]
    public async Task WholeOperationDeadlineIsNotResetAfterHello()
    {
        var clock = new DiscoveryLifetimeTests.ManualTime();
        var hello = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inspect = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new MemoryLease { Reply = p => { if (p.Kind == HelperControlKind.Hello) return hello.Task; second.SetResult(); return inspect.Task; } };
        var session = Create(lease, new(), clock); var run = session.RunAsync();
        await lease.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(19));
        hello.SetResult(lease.Requests[0].Encode());
        await second.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HelperPreflightOutcome.DeadlineExceeded, (await run.WaitAsync(TimeSpan.FromSeconds(3))).Outcome);
        inspect.SetResult((lease.Requests[1] with { Kind = HelperControlKind.Inspected }).Encode());
    }

    [Fact]
    public async Task CancelledCallerStillTerminatesAndReapsWithoutSendingControl()
    {
        var lease = new MemoryLease(); var gate = new HelperOwnershipGate(); var session = Create(lease, gate);
        using var caller = new CancellationTokenSource(); caller.Cancel();
        Assert.Equal(new(HelperPreflightOutcome.Cancelled, true), await session.RunAsync(caller.Token));
        Assert.Empty(lease.Requests); Assert.False(gate.IsOccupied); Assert.Equal(3, lease.Cleanup.Count);
    }

    [Fact]
    public async Task ExplicitStopCancelsStalledInspectionWithoutSuppressingCleanup()
    {
        var blocked = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new MemoryLease { Reply = _ => blocked.Task }; var session = Create(lease, new());
        var run = session.RunAsync(); await lease.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        session.Cancel(); session.Cancel();
        Assert.Equal(new(HelperPreflightOutcome.Cancelled, true), await run.WaitAsync(TimeSpan.FromSeconds(3)));
        blocked.SetResult(lease.Requests[0].Encode());
    }

    [Theory]
    [InlineData("session")]
    [InlineData("request")]
    [InlineData("pid")]
    [InlineData("kind")]
    public async Task MismatchedOrStaleResponseRejectsBeforeInspection(string changed)
    {
        var lease = new MemoryLease { Reply = p => Task.FromResult<ReadOnlyMemory<byte>>((changed switch
        {
            "session" => p with { SessionId = Guid.NewGuid() },
            "request" => p with { RequestId = p.RequestId + 1 },
            "pid" => p with { ProcessId = p.ProcessId + 1 },
            _ => p with { Kind = HelperControlKind.Inspected }
        }).Encode()) };
        var result = await Create(lease, new()).RunAsync();
        var reason = changed switch
        {
            "session" => HelperRejectionReason.ReplyNonceMismatch,
            "request" => HelperRejectionReason.ReplyRequestMismatch,
            "pid" => HelperRejectionReason.ReplyProcessMismatch,
            _ => HelperRejectionReason.ReplyKindMismatch
        };
        Assert.Equal(new(HelperPreflightOutcome.ProtocolRejected, true, reason), result); Assert.Single(lease.Requests);
    }

    [Fact]
    public async Task UnconfirmedTreeExitQuarantinesSlotUntilExplicitSuccessfulReap()
    {
        var clock = new DiscoveryLifetimeTests.ManualTime();
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new MemoryLease { Exit = _ => exit.Task }; var gate = new HelperOwnershipGate();
        var session = Create(lease, gate, clock); var run = session.RunAsync();
        await lease.Terminated.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(gate.IsOccupied); Assert.Throws<InvalidOperationException>(() => gate.Reserve());
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False((await run.WaitAsync(TimeSpan.FromSeconds(3))).Reaped);
        Assert.True(gate.IsOccupied); Assert.DoesNotContain("release", lease.Cleanup);
        var retry = session.RetryReapAsync();
        Assert.Same(retry, session.RetryReapAsync());
        Assert.Equal(1, lease.TreeWaits); // Reuse the pending wait; do not grow stuck OS/IPC operations.
        clock.Advance(TimeSpan.FromSeconds(3)); Assert.False(await retry.WaitAsync(TimeSpan.FromSeconds(3)));
        exit.SetResult(); Assert.True(await session.RetryReapAsync()); Assert.False(gate.IsOccupied);
        var replacement = gate.Reserve();
        Assert.True(await session.RetryReapAsync()); Assert.True(gate.IsOccupied); // Old callback cannot release new owner.
        var next = new HelperPreflightSession(new MemoryLease(), replacement, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        Assert.Equal(new(HelperPreflightOutcome.Inspected, true), await next.RunAsync());
        Assert.False(gate.IsOccupied);
    }

    [Fact]
    public async Task TerminationFailureIsNotReportedAsSuccessfulCleanupOrAutomaticRetry()
    {
        var lease = new MemoryLease { TerminationFails = true }; var gate = new HelperOwnershipGate();
        var result = await Create(lease, gate).RunAsync();
        Assert.False(result.Reaped); Assert.True(gate.IsOccupied); Assert.Equal(["terminate"], lease.Cleanup);
    }

    [Fact]
    public void OneReservationCannotOwnTwoHelperSessions()
    {
        var reservation = new HelperOwnershipGate().Reserve();
        _ = new HelperPreflightSession(new MemoryLease(), reservation, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        Assert.Throws<InvalidOperationException>(() => new HelperPreflightSession(new MemoryLease(), reservation,
            TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"version\":1,\"version\":1}")]
    [InlineData("{\"secret\":\"synthetic-sensitive-marker\"}")]
    [InlineData("{\"version\":999,\"sessionId\":\"bad\",\"requestId\":1,\"processId\":7,\"kind\":\"Hello\"}")]
    public void MalformedPacketsHaveSanitizedErrors(string json)
    {
        var ex = Assert.Throws<InvalidDataException>(() => HelperControlPacket.Decode(Encoding.UTF8.GetBytes(json)));
        Assert.Equal("Invalid helper control packet.", ex.Message); Assert.Null(ex.InnerException);
    }

    [Fact]
    public void ExactWireVocabularyRejectsExtraDuplicateNumericAndActivationFields()
    {
        var packet = new HelperControlPacket(Guid.NewGuid(), 1, 7, HelperControlKind.Hello);
        string json = Encoding.UTF8.GetString(packet.Encode());
        foreach (string invalid in new[] { json.Replace("\"Hello\"", "\"Activate\""),
            json.Replace("\"Hello\"", "\"0\""), json.Replace("\"Hello\"", "0"),
            json.Replace("\"version\":1", "\"version\":1,\"version\":1"),
            json.Replace("\"version\":1", "\"version\":1,\"extra\":true"),
            json.Replace("\"requestId\":1", "\"requestId\":0"),
            json.Replace("\"processId\":7", "\"processId\":0"),
            json.Replace("\"version\":1", "\"version\":2") })
            Assert.Throws<InvalidDataException>(() => HelperControlPacket.Decode(Encoding.UTF8.GetBytes(invalid)));
        Assert.Equal(packet, HelperControlPacket.Decode(packet.Encode()));
        Assert.Throws<InvalidDataException>(() => HelperControlPacket.Decode(new byte[HelperControlPacket.MaximumBytes + 1]));
        Assert.Throws<InvalidDataException>(() => HelperControlPacket.Decode(ReadOnlyMemory<byte>.Empty));
    }

    private static HelperPreflightSession Create(MemoryLease lease, HelperOwnershipGate gate, TimeProvider? clock = null)
        => new(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3), clock);

    private sealed class MemoryLease : IContainedHelperLease
    {
        public int ProcessId => 7;
        public List<HelperControlPacket> Requests { get; } = [];
        public List<string> Cleanup { get; } = [];
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Terminated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<HelperControlPacket, Task<ReadOnlyMemory<byte>>>? Reply { get; init; }
        public Func<CancellationToken, Task>? Exit { get; init; }
        public bool TerminationFails { get; init; }
        public int TreeWaits { get; private set; }
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken cancellationToken)
        {
            var packet = HelperControlPacket.Decode(request); Requests.Add(packet); Entered.TrySetResult();
            return Reply?.Invoke(packet) ?? Task.FromResult<ReadOnlyMemory<byte>>((packet with
            { Kind = packet.Kind == HelperControlKind.Inspect ? HelperControlKind.Inspected : HelperControlKind.Hello }).Encode());
        }
        public void RequestTermination()
        {
            Cleanup.Add("terminate"); Terminated.TrySetResult();
            if (TerminationFails) throw new IOException("Synthetic termination failure");
        }
        public Task WaitForTreeExitAsync(CancellationToken cancellationToken)
        { Cleanup.Add("exit"); TreeWaits++; return Exit?.Invoke(cancellationToken) ?? Task.CompletedTask; }
        public void ReleaseHandles() => Cleanup.Add("release");
    }
}
