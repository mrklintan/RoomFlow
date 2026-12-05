using System.Diagnostics;
using RoomFlow.AirPlay.OfflineMf;

namespace RoomFlow.Tests;

public sealed class OfflineMfR03Tests
{
    [Theory]
    [InlineData("observation-lock")] [InlineData("cleanup")] [InlineData("cancel")] [InlineData("finalization")]
    public void ActualAbsoluteDeadlineRunsThroughStalledWorkWithoutWaitingOrExtending(string stall)
    {
        long now = 31000; const long started = 1000;
        using var release = new ManualResetEventSlim(); using var forced = new ManualResetEventSlim();
        using var cancelled = new ManualResetEventSlim(); using var hard = new ManualResetEventSlim();
        using var holderReady = new ManualResetEventSlim(); object observation = new();
        var holder = new Thread(() => { lock (observation) { holderReady.Set(); release.Wait(); } });
        holder.Start(); Assert.True(holderReady.Wait(2000));
        int cleanupCalls = 0, hardCalls = 0;
        var deadline = new OfflineMfOuterDeadline(started, 1000, () =>
        {
            Interlocked.Increment(ref cleanupCalls); forced.Set();
            if (stall == "observation-lock") { lock (observation) { } }
            if (stall == "cleanup") release.Wait();
        }, () => { cancelled.Set(); if (stall == "cancel") release.Wait(); },
        () => { Interlocked.Increment(ref hardCalls); hard.Set(); }, () => Volatile.Read(ref now));
        Thread? finalizer = null;
        try
        {
            if (stall == "finalization") { finalizer = new Thread(() => release.Wait()); finalizer.Start(); }
            Assert.False(forced.Wait(30));
            Volatile.Write(ref now, 33000); // absolute started+32s, independent of worker startup
            Assert.True(forced.Wait(2000)); Assert.True(cancelled.Wait(2000)); Assert.True(deadline.Forced);
            Assert.False(hard.IsSet);
            Volatile.Write(ref now, 36000); // original started+35s; cleanup/cancel/finalizer still held
            Assert.True(hard.Wait(2000)); Assert.Equal(1, hardCalls); Assert.Equal(1, cleanupCalls);
            Assert.False(deadline.Complete());
        }
        finally { release.Set(); Assert.True(holder.Join(2000)); if (finalizer is not null) Assert.True(finalizer.Join(2000)); }
    }

    [Fact]
    public void LateWorkerStartupUsesOriginalAbsoluteDeadlinesAndCompletionIncludesFinalization()
    {
        using var hard = new ManualResetEventSlim(); using var cleanup = new ManualResetEventSlim();
        var deadline = new OfflineMfOuterDeadline(1000, 1000, () => cleanup.Set(), () => { }, () => hard.Set(), () => 36001);
        Assert.True(hard.Wait(2000)); Assert.True(cleanup.Wait(2000)); Assert.False(deadline.Complete());
        var complete = new OfflineMfOuterDeadline(1000, 1000, () => Assert.Fail("unexpected cleanup"), () => { },
            () => Assert.Fail("unexpected hard stop"), () => 1001);
        Assert.True(complete.Complete());
    }

    private static OfflineMfBinding Binding() => new(30, 300, 20, 200, Guid.Parse("10000000-0000-0000-0000-000000000001"),
        new('A', 64), new('B', 40), new('C', 64), OfflineMfInput.ExpectedSha256, 21000, 1000, 491520);

    [Theory]
    [InlineData("valid")] [InlineData("absent")] [InlineData("kind")] [InlineData("binding")]
    [InlineData("stale-generation")] [InlineData("stale-clock")] [InlineData("backpressure")]
    public async Task ActualStopExchangeRequiresBoundedFreshAcknowledgementIndependentlyOfData(string mode)
    {
        var binding = Binding();
        var reply = mode switch { "binding" => binding with { ChildCreated = 301 }, "stale-generation" => binding with { Generation = Guid.NewGuid() }, _ => binding };
        byte[] bytes = mode == "absent" ? [] : reply.Encode(mode == "kind" ? OfflineMfKind.Ready : OfflineMfKind.Stopped);
        using var stream = new ControlStream(bytes, mode == "backpressure");
        using var token = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        long sent = 0, time = mode == "stale-clock" ? 5101 : 2101;
        var exchange = OfflineMfStopExchange.ExchangeAsync(stream, binding, 2100, at => sent = at, token.Token, () => time);
        if (mode != "valid") { await Assert.ThrowsAnyAsync<Exception>(() => exchange); return; }
        // An unrelated blocked data task cannot prevent this control receipt.
        var data = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipt = await exchange.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(data.Task.IsCompleted); Assert.Equal(2101, sent); Assert.Equal(sent, receipt.SentAt);
        Assert.Equal(30, receipt.Child.ProcessId); Assert.Equal(20, receipt.Owner.ProcessId); Assert.Equal(64, receipt.PacketSha256.Length);
        var request = OfflineMfBinding.Decode(stream.Written.ToArray()); Assert.Equal(OfflineMfKind.Stop, request.Kind); Assert.Equal(binding, request.Binding);
    }

    private sealed class ControlStream(byte[] response, bool blockWrite) : Stream
    {
        private readonly MemoryStream _response = new(response);
        public MemoryStream Written { get; } = new();
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (blockWrite) await Task.Delay(Timeout.Infinite, cancellationToken);
            await Written.WriteAsync(buffer, cancellationToken);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _response.ReadAsync(buffer, cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { Written.Dispose(); _response.Dispose(); } base.Dispose(disposing); }
    }
}
