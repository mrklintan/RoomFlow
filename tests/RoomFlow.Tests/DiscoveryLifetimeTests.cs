using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class DiscoveryLifetimeTests
{
    [Fact]
    [Trait("Evidence", "TestDoubleOnly")]
    public async Task DISC03_DISC04_DiscoveryStopTimeoutRestartDoNotTouchActiveSession()
    {
        var audio = new TestSessionPipeline(); var session = new SessionCoordinator(audio);
        await session.StartAsync(new([new(new("test-only:receiver"), new(20, 50))]));
        var before = audio.Calls.ToArray();
        var active = session.Snapshot.Active;
        var clock = new ManualTime(); var source = new DiscoveryFake();
        await using var controller = new ReceiverDiscoveryController(source, (_, _) => Task.CompletedTask, timeProvider: clock);
        await controller.ResumeAsync(); await controller.PauseAsync(); await controller.ResumeAsync();
        clock.Advance(TimeSpan.FromSeconds(60)); await Until(() => controller.State == DiscoveryRunState.Completed);
        await controller.ToggleAsync(); await controller.ToggleAsync();
        Assert.Equal(SessionPhase.Streaming, session.Snapshot.Phase);
        Assert.Equal(active, session.Snapshot.Active); Assert.Equal(before, audio.Calls);
        await session.CloseAsync(); // Synthetic session only; no real audio was produced.
    }
    [Fact]
    public async Task DISC04_StopsAtSixtySecondsRetainsObservationAndNeverRestartsItself()
    {
        var clock = new ManualTime(); var source = new DiscoveryFake(); var observed = new ConcurrentQueue<DiscoveryChange>();
        await using var controller = new ReceiverDiscoveryController(source, (c, delivery) => { delivery.TryApply(() => observed.Enqueue(c)); return Task.CompletedTask; }, timeProvider: clock);
        await controller.ResumeAsync(); Assert.Equal(1, source.Active);
        clock.Advance(TimeSpan.FromSeconds(59)); Assert.Equal(DiscoveryRunState.Running, controller.State);
        await controller.ResumeAsync(); // Idempotent; must not extend the current deadline.
        clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => controller.State == DiscoveryRunState.Completed);
        Assert.Equal(0, source.Active); Assert.Equal(1, source.Disposed);
        Assert.Equal(DiscoveryChangeKind.Added, Assert.Single(observed).Kind);
        clock.Advance(TimeSpan.FromHours(2)); Assert.Equal(1, source.Starts);
        await controller.ToggleAsync(); Assert.Equal(2, source.Starts);
        clock.Advance(TimeSpan.FromSeconds(60)); await Until(() => controller.State == DiscoveryRunState.Completed);
        Assert.Equal(2, source.Disposed);
    }
    [Fact]
    public async Task DISC03_MinimizeStopsListenerAndOpeningStartsFreshBoundedRun()
    {
        var clock = new ManualTime(); var source = new DiscoveryFake(); int snapshots = 0;
        var observed = new ConcurrentQueue<DiscoveryChange>();
        await using var controller = new ReceiverDiscoveryController(source, (c, delivery) => { delivery.TryApply(() => observed.Enqueue(c)); return Task.CompletedTask; },
            delivery => { delivery.TryApply(() => snapshots++); return Task.CompletedTask; }, clock);
        await controller.ResumeAsync(); clock.Advance(TimeSpan.FromSeconds(10)); await controller.PauseAsync();
        Assert.Equal(DiscoveryRunState.Paused, controller.State); Assert.Equal(0, source.Active);
        clock.Advance(TimeSpan.FromMinutes(5)); Assert.Equal(1, source.Starts); Assert.Single(observed);
        Assert.DoesNotContain(observed, c => c.Kind == DiscoveryChangeKind.Removed); // Pause is not an offline event.
        await controller.ResumeAsync(); Assert.Equal(2, snapshots); Assert.Equal(1, source.Active);
        clock.Advance(TimeSpan.FromSeconds(59)); Assert.Equal(DiscoveryRunState.Running, controller.State);
        clock.Advance(TimeSpan.FromSeconds(1)); await Until(() => controller.State == DiscoveryRunState.Completed);
    }
    [Fact]
    public async Task DISC04_RapidToggleAndVisibilityChangesNeverOverlapWatchers()
    {
        var source = new DiscoveryFake(); var clock = new ManualTime();
        var controller = new ReceiverDiscoveryController(source, (_, _) => Task.CompletedTask, timeProvider: clock);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => controller.ToggleAsync()));
        Assert.Equal(DiscoveryRunState.Paused, controller.State); Assert.Equal(10, source.Starts);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => controller.ResumeAsync()));
        Assert.Equal(11, source.Starts);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => controller.PauseAsync()));
        Assert.Equal(0, source.Active); Assert.Equal(1, source.MaximumActive);
        await controller.DisposeAsync(); await controller.DisposeAsync();
        Assert.Equal(DiscoveryRunState.Closed, controller.State);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.ResumeAsync());
    }
    private static async Task Until(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!predicate()) await Task.Delay(1, timeout.Token);
    }
    private sealed class DiscoveryFake : IReceiverDiscovery
    {
        public int Starts, Active, Disposed, MaximumActive;
        public async IAsyncEnumerable<DiscoveryChange> WatchAsync([EnumeratorCancellation] CancellationToken token)
        {
            Starts++; Active++; MaximumActive = Math.Max(MaximumActive, Active);
            try
            {
                yield return new(DiscoveryChangeKind.Added, new(new("synthetic"), "Synthetic", [],
                    ImmutableDictionary<string, ushort>.Empty, ReceiverKind.Unknown, ImmutableDictionary<string, string>.Empty, DateTimeOffset.UnixEpoch));
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally { Active--; Disposed++; }
        }
    }
    internal sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        private readonly List<ManualTimer> _timers = [];
        public override DateTimeOffset GetUtcNow() { lock (_timers) return _now; }
        public override long GetTimestamp() => GetUtcNow().Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state); lock (_timers) _timers.Add(timer);
            timer.Change(dueTime, period); return timer;
        }
        public void Advance(TimeSpan time)
        {
            ManualTimer[] due;
            lock (_timers)
            {
                _now += time; due = _timers.Where(t => t.Due <= _now).ToArray();
                foreach (var t in due) t.Due = DateTimeOffset.MaxValue;
            }
            foreach (var t in due) t.Fire();
        }
        private sealed class ManualTimer(ManualTime owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due = DateTimeOffset.MaxValue;
            private bool _disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period); // Controller deadlines are one-shot.
                lock (owner._timers)
                {
                    if (_disposed) return false;
                    Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._now + dueTime; return true;
                }
            }
            public void Fire() { lock (owner._timers) { if (_disposed) return; } callback(state); }
            public void Dispose() { lock (owner._timers) { _disposed = true; owner._timers.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
