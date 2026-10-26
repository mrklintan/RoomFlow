using System.Text;

namespace RoomFlow.AirPlay.Containment;

public enum ContainmentCase
{
    Inspection, Deadline, Cancellation, MalformedControl, WrongNonce, WrongRequest, WrongPid,
    ChildCrash, Descendant, AttributeFailure, CreateFailure, ContainmentFailure, NestingFailure,
    InheritanceFailure, HashMismatch, PeerPidMismatch, PeerSessionMismatch, AclMismatch,
    CleanupTimeout, NoParallel, ParentDeathDuringCreation, ParentDeathAfterCreation,
    ParentDeathBeforeResume, ParentDeathBeforeNativePermit
}

public static class ContainmentArguments
{
    // CreateProcessW receives an explicit application path; no shell ever parses this string.
    public static string Quote(string value)
    {
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') result.Append('\\', slashes * 2 + 1).Append(c);
            else result.Append('\\', slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    public static ContainmentCase ParseCase(string text)
    {
        if (!Enum.GetNames<ContainmentCase>().Contains(text, StringComparer.Ordinal))
            throw new ArgumentException("Unknown containment case.");
        return Enum.Parse<ContainmentCase>(text);
    }
}
