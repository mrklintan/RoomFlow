using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.OfflineMf;

public enum OfflineMfCase
{
    Codec, CleanPrePermit, StalledControl, StalledData, Cancellation, HelperCrash,
    RetainedDescendant, UncertainCleanup, OwnerDeathAfterCreation, OwnerDeathBeforeResume, OwnerDeathPrePermit
}

// These records are originals from one run, never fixtures establishing native acceptance.
public sealed record OfflineMfRun(Guid Run, OfflineMfCase Case, string Source, string Manifest, InertProcessIdentity Observer);
public sealed record OfflineMfCheckpoint(OfflineMfRun Run, int Sequence, string Phase, InertProcessIdentity Owner,
    InertProcessIdentity[] Children, long At, long ArmedAt, long OwnerStartedAt, long Frequency,
    long FirstStop, bool PermitIssued, JobAccountingQuery Before, JobPidQuery Pids, JobAccountingQuery After);
public sealed record OfflineMfAcknowledgement(Guid Run, int Sequence, string CheckpointSha256);
public sealed record OfflineMfRetainedExit(InertProcessIdentity Identity, long RetainedAt, long ObservedAt, int Code, long ExitTime, long ReleasedAt);

public static class OfflineMfInertContract
{
    public const int Version = 1;
    public static string Policy(OfflineMfCase value) => Enum.IsDefined(value) ? "OfflinePath." + value + ".v1" : throw new InvalidDataException("Unknown offline case.");
    public static string? DeathPoint(OfflineMfCase value) => value switch
    {
        OfflineMfCase.OwnerDeathAfterCreation => "after-creation",
        OfflineMfCase.OwnerDeathBeforeResume => "before-resume",
        OfflineMfCase.OwnerDeathPrePermit => "pre-permit",
        _ => null
    };
    public static int Children(OfflineMfCase value, string phase) =>
        phase == "pre-permit" && value is OfflineMfCase.RetainedDescendant or OfflineMfCase.OwnerDeathPrePermit ? 2 : 1;
    public static void ValidateCheckpoint(OfflineMfCheckpoint c, OfflineMfRun run, InertProcessIdentity owner, int sequence, long now)
    {
        int count = Children(run.Case, c.Phase);
        string phase = sequence switch { 0 => "after-creation", 1 => "before-resume", 2 => "pre-permit", 3 => "data-write", _ => "" };
        if (c.Run is null || c.Owner is null || c.Children is null || c.Before is null || c.After is null || c.Pids is null || c.Pids.Pids is null ||
            c.ArmedAt <= 0 || c.OwnerStartedAt <= 0 || c.Frequency > 10_000_000_000 ||
            c.Run != run || c.Owner != owner || c.Sequence != sequence || c.Phase != phase || phase == "" ||
            c.Frequency <= 0 || c.At < c.ArmedAt || c.ArmedAt < c.OwnerStartedAt || now < c.At ||
            (now - c.At) / (double)c.Frequency > .5 || (now - c.ArmedAt) / (double)c.Frequency >= 19 ||
            (now - c.OwnerStartedAt) / (double)c.Frequency >= 29 || c.FirstStop != 0 || c.PermitIssued ||
            c.Children.Length != count || c.Children.Select(x => x.ProcessId).Distinct().Count() != count || c.Children.Any(x => x.ProcessId <= 0 || x.ProcessId == owner.ProcessId || x.ProcessId == run.Observer.ProcessId || x.CreationTime < owner.CreationTime) ||
            !c.Before.Succeeded || !c.After.Succeeded || !c.Pids.Succeeded || c.Before.NativeError != 0 || c.After.NativeError != 0 || c.Pids.NativeError != 0 ||
            c.Before.TotalProcesses != count || c.After.TotalProcesses != count || c.Before.ActiveProcesses != count || c.After.ActiveProcesses != count ||
            c.Before.LimitTerminated != 0 || c.After.LimitTerminated != 0 || c.Pids.Assigned != count || c.Pids.Listed != count ||
            c.Pids.Capacity != 4 || c.Pids.ReturnedBytes < 8 + count * 8 || !c.Pids.Pids.Order().SequenceEqual(c.Children.Select(x => x.ProcessId).Order()))
            throw new InvalidDataException("Offline checkpoint rejected.");
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, MaxDepth = 12, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    public static void Write<T>(string directory, string name, T value)
    {
        string path = Path.Combine(directory, name + ".json"), temporary = path + ".writing";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(file, value, Json); file.Flush(true); }
        File.Move(temporary, path); // no overwrite, including after failure
    }
    public static void RejectDuplicateKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RejectDuplicateKeys(item);
        if (value.ValueKind != JsonValueKind.Object) return;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        { if (!keys.Add(field.Name)) throw new InvalidDataException("Duplicate offline original field."); RejectDuplicateKeys(field.Value); }
    }
    public static T Read<T>(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 65536) throw new InvalidDataException("Offline original capacity rejected.");
        using var document = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 12 });
        RejectDuplicateKeys(document.RootElement);
        return JsonSerializer.Deserialize<T>(document.RootElement, Json) ?? throw new InvalidDataException("Offline original rejected.");
    }
}
