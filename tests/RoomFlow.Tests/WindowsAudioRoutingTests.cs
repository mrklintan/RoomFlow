using System.Text.Json;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class WindowsAudioRoutingTests
{
    [Fact]
    public async Task PrepareIsReadOnlyAndCommitAlwaysHasDurableRollbackBeforeChangingDefaults()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path);
        await using var routing = new WindowsAudioRouting(endpoints, state.Path);
        var lease = await routing.PrepareAsync(default);
        Assert.Empty(endpoints.Changes);
        Assert.True(File.Exists(state.Journal));
        await routing.CommitAsync(lease, default);
        Assert.All(endpoints.Defaults.Values, id => Assert.Equal("virtual", id));
        await routing.RestoreAsync(lease, default);
        Assert.All(endpoints.Defaults, pair => Assert.Equal("old-" + pair.Key, pair.Value));
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task RestorePreservesAUsersLaterDefaultOutputChoice()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path);
        await using var routing = new WindowsAudioRouting(endpoints, state.Path);
        var lease = await routing.PrepareAsync(default);
        await routing.CommitAsync(lease, default);
        endpoints.Defaults[AudioEndpointRole.Console] = "later-user-choice";
        await routing.RestoreAsync(lease, default);
        Assert.Equal("later-user-choice", endpoints.Defaults[AudioEndpointRole.Console]);
        Assert.Equal("old-Multimedia", endpoints.Defaults[AudioEndpointRole.Multimedia]);
        Assert.Equal("old-Communications", endpoints.Defaults[AudioEndpointRole.Communications]);
        Assert.DoesNotContain(endpoints.Changes, c => c == (AudioEndpointRole.Console, "old-Console"));
    }

    [Fact]
    public async Task PartialCommitCanRestoreEveryAlreadyChangedRole()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path) { FailSwitch = AudioEndpointRole.Multimedia };
        await using var routing = new WindowsAudioRouting(endpoints, state.Path);
        var lease = await routing.PrepareAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => routing.CommitAsync(lease, default));
        Assert.Equal("virtual", endpoints.Defaults[AudioEndpointRole.Console]);
        await routing.RestoreAsync(lease, default);
        Assert.All(endpoints.Defaults, pair => Assert.Equal("old-" + pair.Key, pair.Value));
        Assert.False(File.Exists(state.Journal));
    }

    [Fact]
    public async Task ASecondInstanceCannotAcquireACompetingRoutingTransaction()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path);
        await using var first = new WindowsAudioRouting(endpoints, state.Path);
        await using var second = new WindowsAudioRouting(endpoints, state.Path);
        var firstLease = await first.PrepareAsync(default);
        await Assert.ThrowsAnyAsync<IOException>(() => second.PrepareAsync(default));
        await first.RestoreAsync(firstLease, default);
        var secondLease = await second.PrepareAsync(default);
        await second.RestoreAsync(secondLease, default);
    }

    [Fact]
    public async Task ExplicitRecoveryUsesTheSavedOwnershipConditionAndDoesNotReconnectAnything()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path);
        // Synthetic crash-state fixture, never evidence of an actual process-kill recovery.
        var journal = new RoutingJournal(1, Guid.NewGuid(), "virtual",
            Enum.GetValues<AudioEndpointRole>().Select(r => new RoutingRoleSnapshot(r, "old-" + r)).ToArray());
        File.WriteAllText(state.Journal, JsonSerializer.Serialize(journal));
        foreach (var role in Enum.GetValues<AudioEndpointRole>()) endpoints.Defaults[role] = "virtual";
        endpoints.Defaults[AudioEndpointRole.Communications] = "later-user-choice";
        await using var routing = new WindowsAudioRouting(endpoints, state.Path);
        await routing.RecoverAsync(default);
        Assert.Equal("old-Console", endpoints.Defaults[AudioEndpointRole.Console]);
        Assert.Equal("later-user-choice", endpoints.Defaults[AudioEndpointRole.Communications]);
        Assert.False(File.Exists(state.Journal));
        Assert.DoesNotContain(endpoints.Changes, c => c.Item2 == "virtual");
    }

    [Fact]
    public async Task ChangedJournalFailsClosedBeforeRestoringAnyEndpoint()
    {
        using var state = new StateDirectory();
        var endpoints = new Endpoints(state.Path);
        var routing = new WindowsAudioRouting(endpoints, state.Path);
        var lease = await routing.PrepareAsync(default);
        await routing.CommitAsync(lease, default);
        File.AppendAllText(state.Journal, " ");
        int changes = endpoints.Changes.Count;
        await Assert.ThrowsAsync<RoomFlowException>(() => routing.RestoreAsync(lease, default));
        Assert.Equal(changes, endpoints.Changes.Count);
        Assert.True(File.Exists(state.Journal));
        await Assert.ThrowsAsync<RoomFlowException>(async () => await routing.DisposeAsync());
    }

    private sealed class Endpoints(string directory) : IWindowsAudioEndpoints
    {
        public readonly Dictionary<AudioEndpointRole, string> Defaults = Enum.GetValues<AudioEndpointRole>().ToDictionary(r => r, r => "old-" + r);
        public readonly List<(AudioEndpointRole, string)> Changes = [];
        public AudioEndpointRole? FailSwitch;
        public IReadOnlyList<WindowsOutputEndpoint> ListActiveOutputs() => [new("virtual", "CABLE Input (synthetic test only)")];
        public string GetDefault(AudioEndpointRole role) => Defaults[role];
        public void SetDefault(AudioEndpointRole role, string endpointId)
        {
            Assert.True(File.Exists(System.IO.Path.Combine(directory, "routing-v1.json")));
            if (endpointId == "virtual" && role == FailSwitch) throw new InvalidOperationException("Synthetic switch failure.");
            Changes.Add((role, endpointId));
            Defaults[role] = endpointId;
        }
    }

    private sealed class StateDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "synthetic-routing-tests", Guid.NewGuid().ToString("N"));
        public string Journal => System.IO.Path.Combine(Path, "routing-v1.json");
        public StateDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
