using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class DiscoveryDeliveryTests
{
    [Theory]
    [InlineData("deadline")]
    [InlineData("pause")]
    [InlineData("close")]
    [Trait("Evidence", "TestDoubleOnly")]
    public async Task R02_BlockedChangeDoesNotHoldTransportAndCannotWriteAfterRestartOrClose(string trigger)
    {
        var transports = new SyntheticTransports();
        var source = new MdnsReceiverDiscovery(transports.Create);
        var clock = new DiscoveryLifetimeTests.ManualTime();
        var entered = Signal(); var release = Signal(); var delivered = Signal();
        var list = new ConcurrentDictionary<ReceiverId, ReceiverDescriptor>();
        var applied = new ConcurrentQueue<DiscoveryChangeKind>();
        int calls = 0; bool? lateAccepted = null; Task? oldCallback = null;
        var audio = new TestSessionPipeline(); var session = new SessionCoordinator(audio);
        await session.StartAsync(new([new(new("test-only:receiver"), new(20, 50))]));
        var audioCalls = audio.Calls.ToArray(); var activeAudio = session.Snapshot.Active;

        void Apply(DiscoveryChange change)
        {
            applied.Enqueue(change.Kind);
            if (change.Kind == DiscoveryChangeKind.Removed) list.TryRemove(change.Receiver.Id, out _);
            else list[change.Receiver.Id] = change.Receiver;
        }
        async Task Blocked(DiscoveryChange change, DiscoveryDelivery delivery)
        {
            entered.TrySetResult();
            await release.Task; // Deliberately ignores cancellation, like work already in another queue.
            lateAccepted = delivery.TryApply(() => Apply(change));
            delivered.TrySetResult();
        }
        await using var controller = new ReceiverDiscoveryController(source, (change, delivery) =>
        {
            if (Interlocked.Increment(ref calls) == 2) return oldCallback = Blocked(change, delivery);
            delivery.TryApply(() => Apply(change)); return Task.CompletedTask;
        }, delivery => { delivery.TryApply(list.Clear); return Task.CompletedTask; }, clock);
        try
        {
            await controller.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Single(list); Assert.Equal(1, transports.Active);
            var historical = list.Keys.ToArray();

            await Stop(controller, clock, trigger);
            Assert.Equal(0, transports.Active); Assert.Equal(1, transports.Disposed);
            Assert.False(release.Task.IsCompleted); Assert.False(oldCallback!.IsCompleted);
            Assert.Equal(historical, list.Keys); // Stopping is not offline/removal.
            Assert.DoesNotContain(DiscoveryChangeKind.Removed, applied);
            AssertAudioUnchanged();

            if (trigger != "close")
            {
                await controller.ResumeAsync();
                await Until(() => list.Count == 2 && transports.Starts == 2);
                Assert.All(list.Values, receiver => Assert.StartsWith("Synthetic2-", receiver.DisplayName));
                Assert.Equal(1, transports.Active); Assert.Equal(1, transports.MaximumActive);
            }
            else await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.ResumeAsync());
            var current = list.Keys.OrderBy(id => id.Value).ToArray();
            release.TrySetResult(); await delivered.Task.WaitAsync(TimeSpan.FromSeconds(3)); await oldCallback;
            Assert.False(lateAccepted); Assert.Equal(current, list.Keys.OrderBy(id => id.Value));
            Assert.DoesNotContain(DiscoveryChangeKind.Removed, applied);
            AssertAudioUnchanged();
            await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(DiscoveryRunState.Closed, controller.State); Assert.Equal(0, transports.Active);
            Assert.Equal(transports.Starts, transports.Disposed);
            AssertAudioUnchanged();
        }
        finally { release.TrySetResult(); await session.CloseAsync(); }

        void AssertAudioUnchanged()
        {
            Assert.Equal(SessionPhase.Streaming, session.Snapshot.Phase);
            Assert.Equal(activeAudio, session.Snapshot.Active); Assert.Equal(audioCalls, audio.Calls);
        }
    }

    [Theory]
    [InlineData("deadline")]
    [InlineData("pause")]
    [InlineData("close")]
    public async Task R02_BlockedNewObservationIsCancellableAndCannotClearLaterList(string trigger)
    {
        var transports = new SyntheticTransports();
        var source = new MdnsReceiverDiscovery(transports.Create);
        var clock = new DiscoveryLifetimeTests.ManualTime();
        var entered = Signal(); var release = Signal(); var delivered = Signal();
        var list = new ConcurrentDictionary<string, bool>(); list["historical"] = true;
        int initializations = 0; bool? lateAccepted = null;
        async Task Blocked(DiscoveryDelivery delivery)
        {
            entered.TrySetResult(); await release.Task;
            lateAccepted = delivery.TryApply(list.Clear); delivered.TrySetResult();
        }
        await using var controller = new ReceiverDiscoveryController(source, (change, delivery) =>
        {
            delivery.TryApply(() => list[change.Receiver.Id.Value] = true); return Task.CompletedTask;
        }, delivery =>
        {
            if (Interlocked.Increment(ref initializations) == 1) return Blocked(delivery);
            delivery.TryApply(list.Clear); return Task.CompletedTask;
        }, clock);
        try
        {
            // In particular, Resume must not hold the command gate while initialization is queued.
            await controller.ResumeAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Stop(controller, clock, trigger);
            Assert.Equal(0, transports.Starts); Assert.Equal("historical", Assert.Single(list).Key);
            Assert.False(release.Task.IsCompleted);
            if (trigger != "close")
            {
                await controller.ResumeAsync(); await Until(() => list.Count == 2);
                Assert.False(list.ContainsKey("historical")); Assert.Equal(1, transports.Active);
            }
            else await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.ResumeAsync());
            var current = list.Keys.Order().ToArray();
            release.TrySetResult(); await delivered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(lateAccepted); Assert.Equal(current, list.Keys.Order());
            await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, transports.Active); Assert.Equal(transports.Starts, transports.Disposed);
            Assert.InRange(transports.MaximumActive, 0, 1);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task R02_FaultedDeliveryRevokesQueuedWritesAndAllowsCleanRestart()
    {
        var transports = new SyntheticTransports();
        DiscoveryDelivery? old = null; int calls = 0, writes = 0;
        await using var controller = new ReceiverDiscoveryController(new MdnsReceiverDiscovery(transports.Create), (_, delivery) =>
        {
            if (Interlocked.Increment(ref calls) == 1) { old = delivery; return Task.FromException(new InvalidOperationException("Synthetic failure")); }
            delivery.TryApply(() => Interlocked.Increment(ref writes)); return Task.CompletedTask;
        });
        await controller.ResumeAsync();
        await Until(() => controller.State == DiscoveryRunState.Faulted && transports.Disposed == 1);
        Assert.False(old!.TryApply(() => writes++)); Assert.Equal(0, transports.Active);
        await controller.ResumeAsync(); await Until(() => Volatile.Read(ref writes) == 2);
        Assert.False(old.TryApply(() => writes++)); Assert.Equal(2, writes); Assert.Equal(1, transports.MaximumActive);
    }

    [Fact]
    public async Task R02_LateCallbackFaultCannotFaultReplacementRun()
    {
        var transports = new SyntheticTransports(); var clock = new DiscoveryLifetimeTests.ManualTime();
        var entered = Signal(); var pending = Signal(); int calls = 0;
        await using var controller = new ReceiverDiscoveryController(new MdnsReceiverDiscovery(transports.Create), (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1) { entered.TrySetResult(); return pending.Task; }
            return Task.CompletedTask;
        }, timeProvider: clock);
        await controller.ResumeAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await controller.PauseAsync().WaitAsync(TimeSpan.FromSeconds(3)); Assert.Equal(1, transports.Disposed);
        await controller.ResumeAsync(); await Until(() => Volatile.Read(ref calls) >= 3);
        pending.SetException(new InvalidOperationException("Synthetic late failure"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending.Task);
        Assert.Equal(DiscoveryRunState.Running, controller.State); Assert.Equal(1, transports.Active);
        Assert.Equal(1, transports.MaximumActive);
    }

    private static async Task Stop(ReceiverDiscoveryController controller, DiscoveryLifetimeTests.ManualTime clock, string trigger)
    {
        var expected = trigger switch { "deadline" => DiscoveryRunState.Completed, "pause" => DiscoveryRunState.Paused, _ => DiscoveryRunState.Closed };
        if (trigger == "deadline") clock.Advance(TimeSpan.FromSeconds(60));
        else if (trigger == "pause") await controller.PauseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        else await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await Until(() => controller.State == expected);
    }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Until(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!predicate()) await Task.Delay(1, timeout.Token);
    }

    // Real controller + MdnsReceiverDiscovery; only packet input/transport and audio are doubles.
    // This fixture never opens sockets and its addresses/identifiers are synthetic.
    private sealed class SyntheticTransports
    {
        public int Starts, Active, Disposed, MaximumActive;
        public IMdnsTransport Create()
        {
            int generation = Interlocked.Increment(ref Starts);
            int active = Interlocked.Increment(ref Active);
            MaximumActive = Math.Max(MaximumActive, active);
            return new SyntheticTransport(this, generation);
        }
    }
    private sealed class SyntheticTransport(SyntheticTransports owner, int generation) : IMdnsTransport
    {
        private bool _sent;
        public TransportStatus Status => new(1, 1, 0, 0) { ActiveInterfaces = [1], NetworkRevision = 1 };
        public void RefreshInterfaces(CancellationToken token) => token.ThrowIfCancellationRequested();
        public IEnumerable<DiscoveryDatagram> Drain(int maximum)
        {
            if (_sent) yield break;
            _sent = true; var records = new List<DnsRecord>();
            for (int peer = 1; peer <= 2; peer++)
            {
                var instance = DnsName.ParseConstant($"Synthetic{generation}-{peer}._airplay._tcp.local.");
                var host = DnsName.ParseConstant($"synthetic{generation}-{peer}.local.");
                records.AddRange([
                    new(DnsProtocol.AirPlay, DnsType.Ptr, 120, false, $"ptr{peer}", Target: instance),
                    new(instance, DnsType.Srv, 120, true, $"srv{peer}", Target: host, Port: 7000),
                    new(instance, DnsType.Txt, 120, true, $"txt{peer}", Text: ImmutableDictionary<string, string>.Empty.Add("deviceid", $"02:00:00:00:{generation:X2}:{peer:X2}")),
                    new(host, DnsType.A, 120, true, $"a{peer}", Address: IPAddress.Parse($"192.0.2.{peer}"))]);
            }
            byte[] packet = DnsProtocol.QueryPackets([], records).Single(); packet[2] = 0x84;
            yield return new(1, packet) { NetworkRevision = 1 };
        }
        public Task QueryAsync(DnsQueryBatch batch, CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref owner.Active); Interlocked.Increment(ref owner.Disposed);
            return ValueTask.CompletedTask;
        }
    }
}
