namespace RoomFlow.AirPlay.Containment;

[Flags]
public enum HelperMilestone
{
    None = 0, PeerFactsChecked = 1, ClientPrefixRead = 2, SidVerified = 4,
    HelloSent = 8, HelloAccepted = 16, InspectSent = 32, InspectAccepted = 64, RootExited = 128
}

public enum LaunchFault { None, UnknownAttribute, MissingWorkingDirectory, InvalidJobHandle, RestrictedHostNesting, InvalidInheritedHandle }
public sealed record InertProcessIdentity(int ProcessId, long CreationTime);
public sealed record ContainmentCheckpoint(string Phase, InertProcessIdentity Owner, InertProcessIdentity[] Children,
    long Timestamp, long DeadlineArmedAt, long FirstTerminationAt, bool TerminationRequested, bool DeadlineExpired,
    long OwnerStartedAt = 0, bool PreResumeMembershipVerified = false,
    bool JobOwnerHandleNonInheritable = false, bool InheritedParentHandleVerified = false, InventoryKind InventoryKind = InventoryKind.KnownRootOnly);
public enum ProcessWaitState { Alive, Exited, Failed, Missing }
public sealed record InertProcessObservation(InertProcessIdentity Identity, ProcessWaitState State, long Timestamp);

public static class ParentDeathOracle
{
    // Pure admission predicate used by the real observer immediately before killing owner.
    public static bool CanInject(ContainmentCheckpoint phase, string expectedPhase, InertProcessIdentity owner,
        int requiredChildren, IReadOnlyList<InertProcessObservation> observed, long now, long frequency,
        long terminationLatch, bool ownerAlive)
    {
        if (frequency <= 0 || phase.Owner != owner || !ownerAlive || phase.Phase != expectedPhase ||
            phase.FirstTerminationAt != 0 || phase.TerminationRequested || phase.DeadlineExpired || terminationLatch != 0 ||
            phase.Timestamp <= 0 || phase.DeadlineArmedAt <= 0 || now < phase.Timestamp ||
            phase.OwnerStartedAt <= 0 || now < phase.OwnerStartedAt || (now - phase.OwnerStartedAt) / (double)frequency > 29 ||
            (now - phase.Timestamp) / (double)frequency > .5 || now < phase.DeadlineArmedAt ||
            (now - phase.DeadlineArmedAt) / (double)frequency > 19 ||
            phase.Children.Length != requiredChildren || requiredChildren is < 1 or > 2 ||
            phase.Children.Any(i => i.ProcessId <= 0 || i.CreationTime <= 0) ||
            phase.Children.Distinct().Count() != requiredChildren || observed.Count != requiredChildren) return false;
        if (phase.Children.Select(i => i.ProcessId).Distinct().Count() != requiredChildren) return false;
        if (expectedPhase is "before-resume" or "before-native-permit" &&
            (!phase.PreResumeMembershipVerified || !phase.JobOwnerHandleNonInheritable || !phase.InheritedParentHandleVerified)) return false;
        foreach (var identity in phase.Children)
        {
            var matches = observed.Where(x => x.Identity == identity).ToArray();
            if (matches.Length != 1 || matches[0].State != ProcessWaitState.Alive || matches[0].Timestamp <= 0 || matches[0].Timestamp > now ||
                (now - matches[0].Timestamp) / (double)frequency > .025) return false;
        }
        return true;
    }

    public static bool ConfirmsPostKill(ContainmentCheckpoint phase, IReadOnlyList<InertProcessObservation> before,
        IReadOnlyList<InertProcessObservation> after, long killAt, long killReturnedAt, long frequency, bool killed,
        long latchBefore, long latchAfter, bool forcedCleanup)
    {
        if (!killed || forcedCleanup || frequency <= 0 || killReturnedAt < killAt || latchBefore != 0 || latchAfter != 0 ||
            before.Count != phase.Children.Length || after.Count != phase.Children.Length || before.Count == 0) return false;
        foreach (var identity in phase.Children)
        {
            var prior = before.Where(o => o.Identity == identity).ToArray();
            var post = after.Where(o => o.Identity == identity).ToArray();
            if (prior.Length != 1 || post.Length != 1 || prior[0].State != ProcessWaitState.Alive ||
                prior[0].Timestamp > killAt || (killAt - prior[0].Timestamp) / (double)frequency > .025 ||
                (killReturnedAt - prior[0].Timestamp) / (double)frequency > .025 ||
                post[0].State != ProcessWaitState.Exited || post[0].Timestamp < killAt ||
                (post[0].Timestamp - killAt) / (double)frequency > 3) return false;
        }
        return true;
    }
}
