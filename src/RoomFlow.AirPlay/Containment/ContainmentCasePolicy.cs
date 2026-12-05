namespace RoomFlow.AirPlay.Containment;

public static class ContainmentCasePolicy
{
    public const int ManifestVersion = 9;
    public static ContainmentCase[] Cases => [ContainmentCase.Inspection, ContainmentCase.Cancellation, ContainmentCase.Deadline,
        ContainmentCase.ChildCrash, ContainmentCase.MalformedControl, ContainmentCase.WrongNonce, ContainmentCase.WrongRequest,
        ContainmentCase.WrongPid, ContainmentCase.PeerPidMismatch, ContainmentCase.PeerSessionMismatch, ContainmentCase.AttributeFailure, ContainmentCase.InheritanceFailure, ContainmentCase.CreateFailure, ContainmentCase.ContainmentFailure,
        ContainmentCase.Descendant, ContainmentCase.ParentDeathAfterCreation, ContainmentCase.ParentDeathBeforeResume, ContainmentCase.ParentDeathBeforeNativePermit];
    public static bool IsDeath(ContainmentCase value) => value is ContainmentCase.ParentDeathAfterCreation or ContainmentCase.ParentDeathBeforeResume or ContainmentCase.ParentDeathBeforeNativePermit;
    public static bool HasDescendant(ContainmentCase value) => value is ContainmentCase.Descendant or ContainmentCase.ParentDeathBeforeNativePermit;
    public static string DeathPhase(ContainmentCase value) => value switch
    {
        ContainmentCase.ParentDeathAfterCreation => "after-creation",
        ContainmentCase.ParentDeathBeforeResume => "before-resume",
        ContainmentCase.ParentDeathBeforeNativePermit => "before-native-permit",
        _ => throw new ArgumentException("Not an instrumented death case.", nameof(value))
    };
    public static bool Allowed(ContainmentCase value) => Cases.Contains(value);
    public static bool IsInitialization(ContainmentCase value) => value is ContainmentCase.AttributeFailure or ContainmentCase.InheritanceFailure or ContainmentCase.CreateFailure or ContainmentCase.ContainmentFailure;
    public static bool IsBlocked(ContainmentCase value) => value is ContainmentCase.Cancellation or ContainmentCase.Deadline;
    public static bool IsProtocol(ContainmentCase value) => value is ContainmentCase.ChildCrash or ContainmentCase.MalformedControl or
        ContainmentCase.WrongNonce or ContainmentCase.WrongRequest or ContainmentCase.WrongPid or ContainmentCase.PeerPidMismatch or ContainmentCase.PeerSessionMismatch;
    public static bool IsPeer(ContainmentCase value) => value is ContainmentCase.PeerPidMismatch or ContainmentCase.PeerSessionMismatch;
    public static string For(ContainmentCase value) => value switch
    {
        ContainmentCase.Descendant => "Descendant.RetainedTwoRole.v1",
        ContainmentCase.ParentDeathAfterCreation or ContainmentCase.ParentDeathBeforeResume => value + ".InstrumentedRoot.v1",
        ContainmentCase.ParentDeathBeforeNativePermit => "ParentDeathBeforeNativePermit.InstrumentedTwoRole.v1",
        ContainmentCase.AttributeFailure or ContainmentCase.InheritanceFailure => value + ".NoReturnedRoot.v2",
        ContainmentCase.CreateFailure => "CreateFailure.FailedCreation.v2",
        ContainmentCase.ContainmentFailure => "ContainmentFailure.FailedAssociation.v2",
        _ => Allowed(value) ? value + ".RootHelperOnly.v1" : throw new ArgumentException("Case remains held.", nameof(value))
    };
    public static bool ValidManifestPolicies(string[]? policies) => policies is not null && policies.SequenceEqual(Cases.Select(For), StringComparer.Ordinal);
    public static bool ValidRequest(AccountingRequest request) => Enum.TryParse<ContainmentCase>(request.Case, out var value) &&
        Allowed(value) && value.ToString() == request.Case && request.CasePolicy == For(value);
    public static int ExitCode(string value) => value == "ChildCrash" ? 17 : 0x504f33;
    public static string[] Phases(string value) => value switch
    {
        "AttributeFailure" or "InheritanceFailure" or "CreateFailure" or "ContainmentFailure" => ["baseline", "post-rejection"],
        "Inspection" or "Descendant" or "ParentDeathBeforeNativePermit" => ["baseline", "after-creation", "before-resume", "pre-inspect", "post-inspect", "pre-stop"],
        "ParentDeathAfterCreation" => ["baseline", "after-creation"],
        "ParentDeathBeforeResume" => ["baseline", "after-creation", "before-resume"],
        "Cancellation" or "Deadline" or "ChildCrash" => ["baseline", "after-creation", "before-resume", "pre-inspect"],
        "MalformedControl" or "WrongNonce" or "WrongRequest" or "WrongPid" or "PeerPidMismatch" or "PeerSessionMismatch" => ["baseline", "after-creation", "before-resume"],
        _ => []
    };
}
