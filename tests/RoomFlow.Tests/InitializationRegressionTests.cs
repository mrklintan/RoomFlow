using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Managed DTOs/fake leases only; no native collector, lease, Job, mapping or CLI.
public sealed class InitializationRegressionTests
{
    public static IEnumerable<object[]> Cases() => new[] { ContainmentCase.AttributeFailure, ContainmentCase.InheritanceFailure,
        ContainmentCase.CreateFailure, ContainmentCase.ContainmentFailure }.Select(v => new object[] { v });
    internal static ContainmentOwnerResult Good(ContainmentCase value)
    {
        var binding = new AccountingBinding(2, new(Guid.NewGuid(), new('1',40), new('2',64), InitializationOracle.UnsupportedAttributeWindowsBuild, value.ToString(), ContainmentCasePolicy.For(value)), new(10,100), Guid.NewGuid());
        JobSnapshot empty(int seq, string phase, long started, bool final = false) => new(binding, seq, phase,
            final ? InventoryKind.FinalEmptyJob : InventoryKind.CompleteJobSnapshot, started, started+1, 1000,
            new(true,0,0,0,0), new(true,0,0,4,8,[],0), new(true,0,0,0,0), [],[],AccountingStatus.Complete,AccountingReason.None);
        var snapshots = new[] {empty(0,"baseline",1000),empty(1,"post-rejection",1100)};
        var covers = snapshots.Select(s=>new CoverageReceipt(binding,s.Sequence,[],[],0,s.EndedAt+2)).ToArray();
        var symbol = value switch { ContainmentCase.AttributeFailure=>LaunchFault.UnknownAttribute, ContainmentCase.InheritanceFailure=>LaunchFault.InvalidInheritedHandle,
            ContainmentCase.CreateFailure=>LaunchFault.MissingWorkingDirectory,_=>LaunchFault.InvalidJobHandle };
        var site=value switch {ContainmentCase.AttributeFailure=>InitializationSite.UnknownAttributeUpdate,ContainmentCase.InheritanceFailure=>InitializationSite.ManagedHandleListGuard,_=>InitializationSite.CreateProcess};
        int code=value switch {ContainmentCase.AttributeFailure=>87,ContainmentCase.InheritanceFailure=>0,ContainmentCase.CreateFailure=>3,_=>6};
        var fault=InitializationOracle.Observe(binding,value,site,symbol,code,false,1050,1060,
            value == ContainmentCase.AttributeFailure ? new(InitializationOracle.UnsupportedAttributeKey,0,8,true,true,true) : null);
        var trace=new InitializationTrace(new(binding,100,20100),fault,new(binding,1000,100,20100,0,0,0,0,0,new(StopTrigger.ExplicitStop,1200),1200,null,1205,0),true,null);
        var a=new ProcessAccountingResult(binding,snapshots,covers,new(binding,[],[],true,1220),new(binding,[],0,true,1240,1241),
            new(binding,empty(2,"final-empty",1260,true),true,true,1225,1240,AccountingReason.None),new(binding,true,true,true,true,1280),null,AccountingStatus.Complete,AccountingReason.None,Initialization:trace);
        return new("InitializationRejected",true,false,false,false,0,1100,80,
            value is ContainmentCase.AttributeFailure or ContainmentCase.InheritanceFailure?"Attributes":"CreateProcess", code,
            InitializationOracle.IntendedReason(value),LaunchFault:symbol,Accounting:a);
    }
    private static bool Accept(ContainmentCase value,ContainmentOwnerResult r)=>ContainmentCaseOracle.Expected(value,r,true,false,0,false);

    [Theory,MemberData(nameof(Cases))]
    public void OnlyCompleteMeasuredNoRootAttemptCanQualify(ContainmentCase value)
    {
        var r=Good(value);Assert.True(InitializationOracle.Assess(r.Accounting).Qualified);Assert.True(Accept(value,r));
        foreach(var bad in new[]{r with{Accounting=null},r with{Reaped=false},r with{KillError=5},r with{DeadlineExpired=true},r with{Outcome="Failed"},
            r with{FailureReason=HelperRejectionReason.ExpectedFaultNotInstalled},r with{Milestones=HelperMilestone.RootExited},r with{HelperProcessId=20},
            r with{HelperCreationTime=200},r with{ActualHelperExitCode=0x504F33},r with{Stage="PipePeer"},r with{NativeError=1234}})Assert.False(Accept(value,bad));
        foreach(var other in ContainmentCasePolicy.Cases.Where(v=>v!=value))Assert.False(ContainmentCaseOracle.Expected(other,r,true,false,0,false));
    }
    [Theory,MemberData(nameof(Cases))]
    public void FailedAssociationsAndMissingEmptyCoverageAreNeverNormalized(ContainmentCase value)
    {
        var r=Good(value);var a=r.Accounting!;var s=a.Snapshots[1];
        foreach(var bad in new[]{
            a with{Snapshots=[a.Snapshots[0],s with{Before=s.Before with{TotalProcesses=1},After=s.After with{TotalProcesses=1}}]},
            a with{Snapshots=[a.Snapshots[0],s with{Before=s.Before with{Succeeded=false,NativeError=5}}]},
            a with{Coverage=[a.Coverage[0],a.Coverage[1] with{Retained=[new(20,200)]}]},
            a with{Snapshots=[a.Snapshots[0]]}, a with{Coverage=[a.Coverage[0]]},
            a with{ObserverTerminal=a.ObserverTerminal! with{OmissionCount=1}},
            a with{FinalJob=a.FinalJob! with{Snapshot=a.FinalJob.Snapshot with{Sequence=6}}},
            a with{FinalJob=a.FinalJob! with{OwnerReferencesReleasedAt=9000}},
            a with{Release=a.Release! with{Timestamp=4201}},a with{Release=a.Release! with{JobClosed=false}}})
            Assert.False(Accept(value,r with{Accounting=bad}));
        var raw=ProcessAccountingClassification.Snapshot(s with{Before=s.Before with{Succeeded=false,NativeError=5}},AccountingPhase.PostRejection);
        Assert.Equal(5,raw!.NativeError);Assert.Equal(AccountingPhase.PostRejection,raw.Phase);
    }
    [Theory,MemberData(nameof(Cases))]
    public void WrongSiteCodeCountsOrUnavailableRecordsReject(ContainmentCase value)
    {
        var r=Good(value);var a=r.Accounting!;var t=a.Initialization!;var f=t.Fault!;
        foreach(var bad in new[]{t with{Fault=null},t with{Fault=f with{FaultInputVerified=false}},t with{Fault=f with{CreationAttempts=9}},
            t with{Fault=f with{NativeError=122}},t with{Fault=f with{Site=(InitializationSite)99}},t with{Fault=f with{ProcessInformationAuthenticated=true}},
            t with{NoRootReferencesAllocated=false},t with{ExitEvidence="AllExited"},t with{Start=t.Start with{ArmedAt=200}},
            t with{Stop=t.Stop with{First=new(StopTrigger.WorkDeadline,1200)}},t with{Stop=t.Stop with{TerminationLatch=0}},
            t with{Stop=t.Stop with{IoDrainedAt=0}}})Assert.False(Accept(value,r with{Accounting=a with{Initialization=bad}}));
    }
    [Theory]
    [InlineData(ContainmentCase.CreateFailure)]
    [InlineData(ContainmentCase.ContainmentFailure)]
    public void UnexpectedTrueIsNeverResumedOrQualifiedAndRequiresReturnedHandleCleanup(ContainmentCase value)
    {
        var r=Good(value);var a=r.Accounting!;var t=a.Initialization!;var f=t.Fault!;
        var success=InitializationOracle.Observe(a.Binding,value,InitializationSite.CreateProcess,f.Fault,0,true,1050,1060);
        Assert.Equal(HelperRejectionReason.ExpectedFaultNotInstalled,success.Reason);Assert.True(InitializationOracle.RequiresOwnedReturnedCleanup(success));
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(f));
        foreach(bool? member in new bool?[]{null,false,true})
        {
            var cleanup=new ReturnedProcessCleanup(true,true,null,member,true,0,true,0x504F33,true);
            var bad=a with{Initialization=t with{Fault=success,NoRootReferencesAllocated=false,UnexpectedReturnedProcess=cleanup}};
            Assert.False(InitializationOracle.Assess(bad).Qualified);
        }
        var unavailable=InitializationOracle.Observe(a.Binding,value,InitializationSite.CreateProcess,f.Fault,5,false,1050,1060);
        Assert.Equal(HelperRejectionReason.NativeInitializationFailed,unavailable.Reason);Assert.Equal(5,unavailable.NativeError);
    }
    [Fact]
    public void AttributeUnexpectedAcceptanceStopsBeforeCreationAndManagedGuardDoesNotBorrowProbeError()
    {
        var a=Good(ContainmentCase.AttributeFailure).Accounting!;
        var accepted=InitializationOracle.Observe(a.Binding,ContainmentCase.AttributeFailure,InitializationSite.UnknownAttributeUpdate,LaunchFault.UnknownAttribute,0,true,1050,1060);
        Assert.Equal(0,accepted.CreationAttempts);Assert.Equal(HelperRejectionReason.ExpectedFaultNotInstalled,accepted.Reason);
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(accepted));
        var managed=Good(ContainmentCase.InheritanceFailure).Accounting!.Initialization!.Fault!;
        Assert.Equal(0,managed.NativeError);Assert.Equal(0,managed.CreationAttempts);Assert.False(managed.OperationSucceeded);
    }
    [Fact]
    public async Task Intended87CannotReplaceCapturedWork5OrIndependentFinal87()
    {
        var intended=Good(ContainmentCase.AttributeFailure).Accounting!.Initialization!.Fault!;
        var lease=new InitMemoryLease();var gate=new HelperOwnershipGate();
        var result=await HelperPreflightSession.ReapInitializationAsync(lease,gate.Reserve(),new(HelperPreflightOutcome.Failed,false),TimeSpan.FromSeconds(3));
        Assert.Equal(5,result.NativeError);Assert.Equal(lease.WorkAccountingRejection,result.PrimaryAccountingRejection);
        Assert.Equal(87,result.SecondaryAccountingRejection!.NativeError);Assert.Equal(87,intended.NativeError);Assert.True(result.Reaped);
    }
    [Theory]
    [InlineData(ContainmentCase.CreateFailure)]
    [InlineData(ContainmentCase.ContainmentFailure)]
    public void ReturnedHandleMetadataFailureRetainsActualNativeCauseBeforeLaterGap(ContainmentCase value)
    {
        var a = Good(value).Accounting!;
        var fault = InitializationOracle.Observe(a.Binding, value, InitializationSite.CreateProcess,
            a.Initialization!.Fault!.Fault, 0, true, 1050, 1060);
        var gap = new AccountingRejection(AccountingReason.LifetimeAccountingGap,
            AccountingStatus.Incomplete, AccountingPhase.PostRejection);
        var actual = InitializationOracle.FirstUnexpectedWork(new System.ComponentModel.Win32Exception(5), gap, fault);
        Assert.Equal(new AccountingRejection(AccountingReason.QueryFailed,
            AccountingStatus.Incomplete, AccountingPhase.Initialization, 5), actual);
        var identity = new AccountingRejection(AccountingReason.IdentityMismatch,
            AccountingStatus.Incomplete, AccountingPhase.Initialization);
        Assert.Equal(identity, InitializationOracle.FirstUnexpectedWork(new ProcessAccountingRejectedException(identity), gap, fault));
        Assert.Equal(gap, InitializationOracle.FirstUnexpectedWork(new InvalidOperationException(), gap, fault));
        Assert.Equal(HelperRejectionReason.ExpectedFaultNotInstalled, fault.Reason);
    }

    [Fact]
    public void FailedOrUnauthenticatedProcessInformationNeverAuthorizesReturnedHandleCleanup()
    {
        var fault = Good(ContainmentCase.CreateFailure).Accounting!.Initialization!.Fault!;
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(null));
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(fault));
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(fault with { OperationSucceeded = true }));
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(fault with { ProcessInformationAuthenticated = true }));
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(fault with {
            Site = InitializationSite.UnknownAttributeUpdate, OperationSucceeded = true, ProcessInformationAuthenticated = true }));
        Assert.Null(InitializationOracle.FirstUnexpectedWork(new System.ComponentModel.Win32Exception(5), null, fault));
    }

    private sealed class InitMemoryLease:IContainedHelperLease,IProcessAccountingRejectionSource
    {
        public int ProcessId=>0;
        public AccountingRejection WorkAccountingRejection=>new(AccountingReason.QueryFailed,AccountingStatus.Incomplete,AccountingPhase.PostRejection,5);
        public AccountingRejection FinalAccountingRejection=>new(AccountingReason.QueryFailed,AccountingStatus.Incomplete,AccountingPhase.Final,87);
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request,CancellationToken token)=>throw new InvalidOperationException();
        public void RequestTermination(){}
        public Task WaitForTreeExitAsync(CancellationToken token)=>Task.CompletedTask;
        public void ReleaseHandles(){}
    }
}
