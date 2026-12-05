using System.Text.Json;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class WindowsEndpointMuteRoutingTests
{
    [Fact]
    public async Task AllActiveOutputsHaveDurableIntentBeforeMuteAndPriorMuteIsPreserved()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        endpoints.Values["already-muted"] = true;
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        var lease = await routing.PrepareAsync(default);
        Assert.Equal(WindowsEndpointMuteRouting.CaptureEndpoint, lease.CaptureEndpointId);
        Assert.Empty(endpoints.Writes);
        await routing.CommitAsync(lease, default);
        Assert.All(endpoints.Values.Values, Assert.True);
        await routing.RestoreAsync(lease, default);
        Assert.True(endpoints.Values["already-muted"]);
        Assert.False(endpoints.Values["speaker"]);
        Assert.False(endpoints.Values["explicit-app-output"]);
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task SetterFailureAfterMutationStillRestoresEveryChangedOutput()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal) { ThrowAfterMute = "speaker" };
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        var lease = await routing.PrepareAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => routing.CommitAsync(lease, default));
        await routing.RestoreAsync(lease, default);
        Assert.All(endpoints.Values.Values, Assert.False);
    }

    [Fact]
    public async Task LaterExternalMuteChoiceIsNeverOverwrittenAndFailureStopsSession()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        var lease = await routing.PrepareAsync(default);
        await routing.CommitAsync(lease, default);
        endpoints.External("speaker", false);
        endpoints.External("speaker", true);
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.Failure.WaitAsync(TimeSpan.FromSeconds(5)));
        await routing.RestoreAsync(lease, default);
        Assert.True(endpoints.Values["speaker"]);
        Assert.False(endpoints.Values["explicit-app-output"]);
    }

    [Fact]
    public async Task ExternalVolumeNotificationWithUnchangedMutePreservesRestorationOwnership()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        var lease = await routing.PrepareAsync(default);
        await routing.CommitAsync(lease, default);
        endpoints.External("speaker", true);
        await routing.RestoreAsync(lease, default);
        Assert.False(endpoints.Values["speaker"]);
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task NewlyActiveOutputFailsCoverageWithoutMutatingThatOutput()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        var lease = await routing.PrepareAsync(default);
        await routing.CommitAsync(lease, default);
        endpoints.AddOutput("new-output");
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.Failure.WaitAsync(TimeSpan.FromSeconds(5)));
        await routing.RestoreAsync(lease, default);
        Assert.False(endpoints.Values["new-output"]);
        Assert.DoesNotContain(endpoints.Writes, write => write.Endpoint == "new-output");
    }

    [Fact]
    public async Task CompetingOwnerAndChangedJournalFailClosed()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await using var competitor = new WindowsEndpointMuteRouting(new Endpoints(state.Journal), state.Directory);
        var lease = await routing.PrepareAsync(default);
        await Assert.ThrowsAnyAsync<IOException>(() => competitor.PrepareAsync(default));
        File.AppendAllText(state.Journal, " ");
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.CommitAsync(lease, default));
        Assert.Empty(endpoints.Writes);
        await Assert.ThrowsAsync<RoomFlowException>(async () => await routing.DisposeAsync());
        Assert.True(File.Exists(state.Journal));
    }

    [Fact]
    public async Task SurvivingUiWitnessRestoresOnlyTheObservedOriginalTransactionAfterGuardianDeath()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        endpoints.Values["already-muted"] = true;
        await using var witness = new ActiveMuteRollbackWitness(endpoints);
        var guardian = new Lifetime();
        var lease = new RoutingLease(Guid.NewGuid(), WindowsEndpointMuteRouting.CaptureEndpoint);
        witness.Arm(lease, guardian);
        WriteFailedGuardianJournal(state, endpoints, lease, notify: true);
        guardian.Signal();
        await using var rollback = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await rollback.RestoreWithWitnessAsync(lease, witness, default);
        Assert.False(endpoints.Values["speaker"]);
        Assert.False(endpoints.Values["explicit-app-output"]);
        Assert.True(endpoints.Values["already-muted"]);
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task WitnessPreservesLaterExternalChoiceAndUnchangedVolumeNotifications()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var witness = new ActiveMuteRollbackWitness(endpoints);
        var guardian = new Lifetime();
        var lease = new RoutingLease(Guid.NewGuid(), WindowsEndpointMuteRouting.CaptureEndpoint);
        witness.Arm(lease, guardian);
        WriteFailedGuardianJournal(state, endpoints, lease, notify: true);
        endpoints.External("speaker", false);
        endpoints.External("speaker", true);
        endpoints.External("explicit-app-output", true); // volume-only notification
        guardian.Signal();
        await using var rollback = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await rollback.RestoreWithWitnessAsync(lease, witness, default);
        Assert.True(endpoints.Values["speaker"]);
        Assert.False(endpoints.Values["explicit-app-output"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WitnessRejectsUnsignalledOrDisposedGuardianAndUnobservedMutation(bool disposedGuardian, bool unseenMutation)
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var witness = new ActiveMuteRollbackWitness(endpoints);
        var guardian = new Lifetime();
        var lease = new RoutingLease(Guid.NewGuid(), WindowsEndpointMuteRouting.CaptureEndpoint);
        witness.Arm(lease, guardian);
        WriteFailedGuardianJournal(state, endpoints, lease, notify: !unseenMutation);
        if (disposedGuardian) guardian.Fail();
        else if (unseenMutation) guardian.Signal();
        await using var rollback = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await Assert.ThrowsAsync<RoomFlowException>(() => rollback.RestoreWithWitnessAsync(lease, witness, default));
        Assert.True(File.Exists(state.Journal));
        Assert.Empty(endpoints.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WitnessRejectsDifferentTransactionOrChangedInventory(bool changedTransaction)
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var witness = new ActiveMuteRollbackWitness(endpoints);
        var guardian = new Lifetime();
        var lease = new RoutingLease(Guid.NewGuid(), WindowsEndpointMuteRouting.CaptureEndpoint);
        witness.Arm(lease, guardian);
        WriteFailedGuardianJournal(state, endpoints, lease, notify: true);
        guardian.Signal();
        if (changedTransaction) lease = lease with { TransactionId = Guid.NewGuid() };
        else endpoints.AddOutput("later-output");
        await using var rollback = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await Assert.ThrowsAsync<RoomFlowException>(() => rollback.RestoreWithWitnessAsync(lease, witness, default));
        Assert.Empty(endpoints.Writes);
        Assert.True(File.Exists(state.Journal));
    }

    [Fact]
    public async Task WitnessCannotArmAfterAUserMuteChangeOrGuardianDeath()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        await using var witness = new ActiveMuteRollbackWitness(endpoints);
        var lease = new RoutingLease(Guid.NewGuid(), WindowsEndpointMuteRouting.CaptureEndpoint);
        var guardian = new Lifetime();
        endpoints.External("speaker", true);
        endpoints.External("speaker", false);
        Assert.Throws<RoomFlowException>(() => witness.Arm(lease, guardian));
        guardian.Signal();
        Assert.Throws<RoomFlowException>(() => witness.Arm(lease, guardian));
    }

    private static void WriteFailedGuardianJournal(State state, Endpoints endpoints, RoutingLease lease, bool notify)
    {
        var snapshots = endpoints.Values.Select(pair => new EndpointMuteSnapshot(pair.Key, pair.Value, !pair.Value, false)).ToArray();
        File.WriteAllText(state.Journal, JsonSerializer.Serialize(new EndpointMuteJournal(1, lease.TransactionId, snapshots)));
        foreach (var output in snapshots.Where(output => output.Intent))
            endpoints.OwnedMute(output.Endpoint, lease.TransactionId, notify);
    }

    private sealed class Lifetime : IGuardianLifetime
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ended => _ended.Task;
        public void Signal() => _ended.TrySetResult();
        public void Fail() => _ended.TrySetException(new ObjectDisposedException(nameof(Lifetime)));
    }

    [Fact]
    public async Task RecoveryDoesNotGuessOwnershipAcrossAGuardianObservationGap()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        endpoints.Values["speaker"] = true;
        var journal = new EndpointMuteJournal(1, Guid.NewGuid(), [new("speaker", false, true, false)]);
        File.WriteAllText(state.Journal, JsonSerializer.Serialize(journal));
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.RecoverAsync(default));
        Assert.True(endpoints.Values["speaker"]);
        Assert.Empty(endpoints.Writes);
        Assert.True(File.Exists(state.Journal));
    }

    [Fact]
    public async Task RecoveryClearsAlreadyRestoredOrUnchangedJournalWithoutMutatingWindows()
    {
        using var state = new State();
        var endpoints = new Endpoints(state.Journal);
        var journal = new EndpointMuteJournal(1, Guid.NewGuid(), [new("speaker", false, true, false)]);
        File.WriteAllText(state.Journal, JsonSerializer.Serialize(journal));
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await routing.RecoverAsync(default);
        Assert.Empty(endpoints.Writes);
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task SoftwareOnlyOutputIsRejectedBeforeAnyMuteOrJournalWrite()
    {
        using var state = new State(); var endpoints = new Endpoints(state.Journal) { HardwareSupported = false };
        await using var routing = new WindowsEndpointMuteRouting(endpoints, state.Directory);
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.PrepareAsync(default));
        Assert.Empty(endpoints.Writes); Assert.False(File.Exists(state.Journal)); Assert.All(endpoints.Values.Values, Assert.False);
    }

    private sealed class Endpoints(string journalPath) : IWindowsEndpointMute
    {
        private readonly object _gate = new();
        public Dictionary<string, bool> Values { get; } = new(StringComparer.Ordinal) { ["speaker"] = false, ["explicit-app-output"] = false };
        public List<(string Endpoint, bool Muted)> Writes { get; } = [];
        public string? ThrowAfterMute;
        public event Action<string, bool, Guid>? Changed;
        public IReadOnlyList<string> ListActiveOutputs() { lock (_gate) return Values.Keys.ToArray(); }
        public bool GetMute(string endpoint) { lock (_gate) return Values[endpoint]; }
        public bool HardwareSupported = true;
        public bool SupportsHardwareMute(string endpoint) => HardwareSupported;
        public void SetMute(string endpoint, bool muted, Guid context)
        {
            var journal = JsonSerializer.Deserialize<EndpointMuteJournal>(File.ReadAllBytes(journalPath))!;
            Assert.Contains(journal.Outputs, output => output.Endpoint == endpoint && output.Intent);
            lock (_gate) { Values[endpoint] = muted; Writes.Add((endpoint, muted)); }
            Changed?.Invoke(endpoint, muted, context);
            if (muted && endpoint == ThrowAfterMute) throw new InvalidOperationException("Synthetic post-write failure.");
        }
        public void External(string endpoint, bool muted)
        {
            lock (_gate) Values[endpoint] = muted;
            Changed?.Invoke(endpoint, muted, Guid.NewGuid());
        }
        public void AddOutput(string endpoint) { lock (_gate) Values.Add(endpoint, false); }
        public void OwnedMute(string endpoint, Guid transaction, bool notify)
        {
            lock (_gate) Values[endpoint] = true;
            if (notify) Changed?.Invoke(endpoint, true, transaction);
        }
        public void Dispose() { }
    }

    private sealed class State : IDisposable
    {
        public string Directory { get; } = Path.Combine(AppContext.BaseDirectory, "synthetic-endpoint-mute", Guid.NewGuid().ToString("N"));
        public string Journal => Path.Combine(Directory, "endpoint-mute-v1.json");
        public State() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }
}
