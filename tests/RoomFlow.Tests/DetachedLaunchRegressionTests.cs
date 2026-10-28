using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Pure values and in-memory leases only. Never creates a process, Job, mapping or native collector.
public sealed partial class ProcessAccountingRegressionTests
{
    [Theory]
    [InlineData(0x08080404u)] // Previous NO_WINDOW profile.
    [InlineData(0x0808040cu)] // NO_WINDOW plus DETACHED is not the contract.
    [InlineData(0x00080408u)] // Missing SUSPENDED.
    [InlineData(0x0008000cu)] // Missing UNICODE.
    [InlineData(0x0000040cu)] // Missing extended startup.
    [InlineData(0x0008041cu)] // NEW_CONSOLE.
    [InlineData(0x0108040cu)] // BREAKAWAY.
    [InlineData(0x0008060cu)] // NEW_PROCESS_GROUP.
    public void OnlyExactDetachedHelperCreationMaskIsEligible(uint flags)
    {
        var value = InertLaunchContract.Arguments(Owner);
        Assert.Equal(0x0008040cu, value.CreationFlags);
        Assert.True(InertLaunchContract.Valid(value, Owner));
        Assert.False(InertLaunchContract.Valid(value with { CreationFlags = flags }, Owner));
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("stdio")]
    [InlineData("input")]
    [InlineData("output")]
    [InlineData("error")]
    [InlineData("show")]
    [InlineData("parent")]
    [InlineData("inherit-count")]
    [InlineData("inherit-kind")]
    [InlineData("job-list")]
    public void LaunchConfigurationCannotExpandHandlesOrChangeConsoleProfile(string changed)
    {
        var value = InertLaunchContract.Arguments(Owner);
        var invalid = changed switch
        {
            "profile" => value with { Profile = "Unreviewed.v1" },
            "stdio" => value with { StartupFlags = 0x101 },
            "input" => value with { StandardInput = 123 },
            "output" => value with { StandardOutput = 123 },
            "error" => value with { StandardError = 123 },
            "show" => value with { ShowWindow = 1 },
            "parent" => value with { Parent = new(10, 101) },
            "inherit-count" => value with { InheritedHandleCount = 2 },
            "inherit-kind" => value with { ParentOnly = false },
            _ => value with { CreationTimeJobList = false }
        };
        Assert.False(InertLaunchContract.Valid(invalid, Owner));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("binding")]
    [InlineData("old-schema")]
    [InlineData("root")]
    [InlineData("image")]
    [InlineData("hash")]
    [InlineData("subsystem")]
    [InlineData("api")]
    [InlineData("native-error")]
    [InlineData("profile")]
    [InlineData("flags")]
    [InlineData("null-arguments")]
    [InlineData("return-before-call")]
    [InlineData("identity-before-return")]
    [InlineData("receipt-before-identity")]
    [InlineData("receipt-after-snapshot")]
    public void CompletePhysicalCleanupCannotQualifyMissingOrMismatchedLaunchEvidence(string changed)
    {
        var good = Good(); var launch = good.Launch!;
        var invalid = changed switch
        {
            "missing" => null,
            "binding" => launch with { Binding = launch.Binding with { JobGeneration = Guid.NewGuid() } },
            "old-schema" => launch with { Binding = launch.Binding with { Schema = 1 } },
            "root" => launch with { Root = new(20, 201) },
            "image" => launch with { ImagePath = @"C:\wrong.exe" },
            "hash" => launch with { Sha256 = new('B', 64) },
            "subsystem" => launch with { Subsystem = 2 },
            "api" => launch with { ApiSucceeded = false },
            "native-error" => launch with { NativeError = 5 },
            "profile" => launch with { Arguments = launch.Arguments with { Profile = "Unreviewed.v1" } },
            "flags" => launch with { Arguments = launch.Arguments with { CreationFlags = 0x08080404 } },
            "null-arguments" => launch with { Arguments = null! },
            "return-before-call" => launch with { ReturnedAt = 1049 },
            "identity-before-return" => launch with { RetainedAt = 1059 },
            "receipt-before-identity" => launch with { BeforeResumeAt = 1069 },
            _ => launch with { BeforeResumeAt = 1201 }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(good with { Launch = invalid }));
    }

    [Fact]
    public void SchemaOneAndMissingLaunchConstructorFieldCannotBecomeNewPositiveEvidence()
    {
        var good = Good(); Assert.Equal(AccountingReason.None, Qualify(good));
        Assert.NotEqual(AccountingReason.None, Qualify(good with { Binding = good.Binding with { Schema = 1 } }));
        var json = JsonNode.Parse(JsonSerializer.SerializeToUtf8Bytes(good, AccountingFiles.Json))!.AsObject();
        json.Remove("Launch");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProcessAccountingResult>(json.ToJsonString(), AccountingFiles.Json));
    }

    [Fact]
    public void CompleteSyntheticTwoMemberCleanupStillRejectsTheObservedUnknownSystemImageShape()
    {
        var good = Good(); var snapshots = good.Snapshots.ToArray(); var coverage = good.Coverage.ToArray();
        var extra = RootRow() with { ObservedPid = 30, Identity = new(30, 300), Role = ProcessRole.Unknown,
            ImagePath = @"C:\Windows\System32\conhost.exe", ImageStatus = ImageEvidenceStatus.NotReadUnreviewedImage,
            Sha256 = null, FileBytes = null, ParentPid = Root.ProcessId, ParentIdentity = Root,
            Relationship = RelationshipStatus.BoundToRetainedMember };
        for (int i = 3; i < snapshots.Length; i++)
        {
            var count = new JobAccountingQuery(true, 2, 2, 0, 0);
            var root = snapshots[i].Members.Single();
            snapshots[i] = snapshots[i] with { Before = count, After = count, Pids = new(true, 2, 2, 4, 24, [20, 30], 0),
                Members = [root, extra], Ledger = [root, extra] };
            coverage[i] = Cover(snapshots[i]);
            Assert.Equal(AccountingReason.None, ProcessAccountingOracle.CoverageFailure(snapshots[i], coverage[i]));
        }
        var extraExit = Exit(1900) with { Identity = extra.Identity!, ImagePath = extra.ImagePath, ExitTime = 400 };
        var final = good.FinalJob!; var total = new JobAccountingQuery(true, 2, 0, 0, 0);
        var model = good with { Snapshots = snapshots, Coverage = coverage,
            OwnerExits = good.OwnerExits! with { Ledger = [RootRow(), extra], Exits = [Exit(1900), extraExit] },
            ObserverTerminal = good.ObserverTerminal! with { Exits = [Exit(2100), extraExit with { Timestamp = 2100 }] },
            FinalJob = final with { Snapshot = final.Snapshot with { Before = total, After = total, Ledger = [RootRow(), extra] } } };
        Assert.Equal(AccountingReason.UnexpectedMember, Qualify(model));
        Assert.True(model.Release!.JobClosed); Assert.True(model.FinalJob!.Snapshot.Pids.Listed == 0);
    }
}

public sealed class AccountingCauseRegressionTests
{
    private static readonly AccountingRejection Unexpected = new(AccountingReason.UnexpectedMember, AccountingStatus.Fail, AccountingPhase.PreInspect);
    private static readonly AccountingRejection FinalMissing = new(AccountingReason.MissingRecord, AccountingStatus.Incomplete, AccountingPhase.Final);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidHelloThenAccountingRejectionKeepsCauseAndActualCleanup(bool cleanupFails)
    {
        var gate = new HelperOwnershipGate(); var lease = new AccountingMemoryLease { Work = Unexpected, CleanupFails = cleanupFails };
        var result = await Session(lease, gate).RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(Unexpected, result.PrimaryAccountingRejection);
        Assert.Null(result.SecondaryAccountingRejection); Assert.Equal(!cleanupFails, result.Reaped);
        Assert.Equal(cleanupFails, gate.IsOccupied); Assert.Equal([HelperControlKind.Hello, HelperControlKind.Inspect], lease.Requests);
        Assert.Equal(cleanupFails ? new[] { "terminate", "exit" } : ["terminate", "exit", "release"], lease.Cleanup);
        Assert.Equal(1, lease.AcceptedReplies); // Inspect request was rejected before sending/accepting an Inspect reply.
    }

    [Theory]
    [InlineData(AccountingPhase.Initialization, false)]
    [InlineData(AccountingPhase.Baseline, false)]
    [InlineData(AccountingPhase.AfterCreation, false)]
    [InlineData(AccountingPhase.BeforeResume, false)]
    [InlineData(AccountingPhase.BeforeResume, true)]
    public async Task ActualInitializationCleanupSeamPreservesFiniteCauseWithoutASupervisor(AccountingPhase phase, bool cleanupFails)
    {
        var primary = new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, phase, 5);
        var lease = new AccountingMemoryLease { Work = primary, CleanupFails = cleanupFails, Final = FinalMissing };
        var gate = new HelperOwnershipGate(); var reservation = gate.Reserve();
        HelperPreflightResult result;
        try { lease.Initialize(); throw new InvalidOperationException("Synthetic initialization was expected to reject."); }
        catch (ProcessAccountingRejectedException error)
        {
            result = await HelperPreflightSession.ReapInitializationAsync(lease, reservation,
                HelperPreflightSession.FromAccountingRejection(error.Rejection, false), TimeSpan.FromSeconds(3));
        }
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(primary, result.PrimaryAccountingRejection); Assert.Equal(FinalMissing, result.SecondaryAccountingRejection);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(5, result.NativeError);
        Assert.Equal(!cleanupFails, result.Reaped); Assert.Equal(cleanupFails, gate.IsOccupied); Assert.Empty(lease.Requests);
    }

    [Theory]
    [InlineData(AccountingPhase.Final)]
    [InlineData(AccountingPhase.ResourceRelease)]
    public async Task CompletedProtocolWithMissingFinalEvidenceIsAccountingRejectedDespitePhysicalReap(AccountingPhase phase)
    {
        var cause = FinalMissing with { Phase = phase };
        var lease = new AccountingMemoryLease { Final = cause }; var gate = new HelperOwnershipGate();
        var result = await Session(lease, gate).RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome); Assert.True(result.Reaped);
        Assert.Equal(cause, result.PrimaryAccountingRejection); Assert.Null(result.SecondaryAccountingRejection);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(2, lease.AcceptedReplies); Assert.False(gate.IsOccupied);
    }

    [Theory]
    [InlineData("frame", HelperRejectionReason.InvalidControlFrame)]
    [InlineData("nonce", HelperRejectionReason.ReplyNonceMismatch)]
    [InlineData("request", HelperRejectionReason.ReplyRequestMismatch)]
    [InlineData("pid", HelperRejectionReason.ReplyProcessMismatch)]
    public async Task RealPacketFailuresRemainPrimaryWhenFinalAccountingAlsoFails(string corruption, HelperRejectionReason reason)
    {
        var lease = new AccountingMemoryLease { Corruption = corruption, Final = FinalMissing };
        var result = await Session(lease, new()).RunAsync();
        Assert.Equal(HelperPreflightOutcome.ProtocolRejected, result.Outcome); Assert.Equal(reason, result.Reason);
        Assert.Null(result.PrimaryAccountingRejection); Assert.Equal(FinalMissing, result.SecondaryAccountingRejection);
        Assert.True(result.Reaped); Assert.Equal(0, result.NativeError);
    }

    [Fact]
    public async Task TypedCleanupThrowCannotErasePrimaryAccountingOrClaimPhysicalReap()
    {
        var lease = new AccountingMemoryLease { Work = Unexpected, CleanupRejection = FinalMissing }; var gate = new HelperOwnershipGate();
        var result = await Session(lease, gate).RunAsync();
        Assert.Equal(Unexpected, result.PrimaryAccountingRejection); Assert.Equal(FinalMissing, result.SecondaryAccountingRejection);
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome); Assert.False(result.Reaped); Assert.True(gate.IsOccupied);
        Assert.DoesNotContain("release", lease.Cleanup);
    }

    [Fact]
    public async Task GenuineLaunchCauseRemainsPrimaryThroughInitializationCleanup()
    {
        var lease = new AccountingMemoryLease { Final = FinalMissing }; var gate = new HelperOwnershipGate();
        var primary = new HelperPreflightResult(HelperPreflightOutcome.Failed, false, HelperRejectionReason.JobListRejected, 87);
        var result = await HelperPreflightSession.ReapInitializationAsync(lease, gate.Reserve(), primary, TimeSpan.FromSeconds(3));
        Assert.Equal(HelperPreflightOutcome.Failed, result.Outcome); Assert.Equal(HelperRejectionReason.JobListRejected, result.Reason);
        Assert.Equal(87, result.NativeError); Assert.Null(result.PrimaryAccountingRejection);
        Assert.Equal(FinalMissing, result.SecondaryAccountingRejection); Assert.True(result.Reaped);
    }

    [Fact]
    public void DedicatedAccountingExceptionIsSanitizedAndDistinctFromPacketDataErrors()
    {
        Exception error = new ProcessAccountingRejectedException(Unexpected);
        Assert.IsAssignableFrom<IOException>(error); Assert.IsNotType<InvalidDataException>(error);
        Assert.Null(error.InnerException); Assert.Equal("UnexpectedMember", error.Message);
        Assert.Throws<ArgumentException>(() => new ProcessAccountingRejectedException(Unexpected with { Reason = AccountingReason.None }));
        Assert.Throws<ArgumentException>(() => new ProcessAccountingRejectedException(Unexpected with { Phase = (AccountingPhase)999 }));
    }

    private static HelperPreflightSession Session(AccountingMemoryLease lease, HelperOwnershipGate gate)
        => new(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));

    private sealed class AccountingMemoryLease : IContainedHelperLease, IProcessAccountingRejectionSource
    {
        public int ProcessId => 20;
        public AccountingRejection? Work { get; init; }
        public AccountingRejection? Final { get; init; }
        public AccountingRejection? CleanupRejection { get; init; }
        public AccountingRejection? FinalAccountingRejection { get; private set; }
        public bool CleanupFails { get; init; }
        public string? Corruption { get; init; }
        public int AcceptedReplies { get; private set; }
        public List<HelperControlKind> Requests { get; } = [];
        public List<string> Cleanup { get; } = [];
        public void Initialize() => throw new ProcessAccountingRejectedException(Work!);
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            var packet = HelperControlPacket.Decode(bytes); Requests.Add(packet.Kind);
            if (packet.Kind == HelperControlKind.Inspect && Work is not null) throw new ProcessAccountingRejectedException(Work);
            if (Corruption == "frame") return Task.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2 });
            var reply = packet with { Kind = packet.Kind == HelperControlKind.Inspect ? HelperControlKind.Inspected : HelperControlKind.Hello };
            reply = Corruption switch
            {
                "nonce" => reply with { SessionId = Guid.NewGuid() },
                "request" => reply with { RequestId = reply.RequestId + 1 },
                "pid" => reply with { ProcessId = reply.ProcessId + 1 }, _ => reply
            };
            AcceptedReplies++; return Task.FromResult<ReadOnlyMemory<byte>>(reply.Encode());
        }
        public void RequestTermination() => Cleanup.Add("terminate");
        public Task WaitForTreeExitAsync(CancellationToken cancellationToken)
        {
            Cleanup.Add("exit"); FinalAccountingRejection = Final;
            if (CleanupRejection is not null) throw new ProcessAccountingRejectedException(CleanupRejection);
            if (CleanupFails) throw new IOException("Synthetic unconfirmed physical cleanup.");
            return Task.CompletedTask;
        }
        public void ReleaseHandles() { Cleanup.Add("release"); FinalAccountingRejection = Final; }
    }
}
