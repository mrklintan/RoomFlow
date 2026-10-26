namespace RoomFlow.AirPlay.Containment;

public static class ContainmentCasePolicy
{
    public const int ManifestVersion = 5;
    public static bool Allowed(ContainmentCase value) => value is ContainmentCase.Inspection or ContainmentCase.Cancellation or ContainmentCase.Deadline;
    public static string For(ContainmentCase value) => value switch
    {
        ContainmentCase.Inspection => ProcessAccountingContract.Policy,
        ContainmentCase.Cancellation => "Cancellation.RootHelperOnly.v1",
        ContainmentCase.Deadline => "Deadline.RootHelperOnly.v1",
        _ => throw new ArgumentException("Case remains held.", nameof(value))
    };
    public static bool ValidManifestPolicies(string[]? policies) => policies is not null && policies.SequenceEqual(
        new[] { For(ContainmentCase.Inspection), For(ContainmentCase.Cancellation), For(ContainmentCase.Deadline) }, StringComparer.Ordinal);
    public static bool ValidRequest(AccountingRequest request) => request.Case switch
    {
        "Inspection" => request.CasePolicy == For(ContainmentCase.Inspection),
        "Cancellation" => request.CasePolicy == For(ContainmentCase.Cancellation),
        "Deadline" => request.CasePolicy == For(ContainmentCase.Deadline),
        _ => false
    };
    public static string[] Phases(string value) => value switch
    {
        "Inspection" => ["baseline", "after-creation", "before-resume", "pre-inspect", "post-inspect", "pre-stop"],
        "Cancellation" or "Deadline" => ["baseline", "after-creation", "before-resume", "pre-inspect"],
        _ => []
    };
}
