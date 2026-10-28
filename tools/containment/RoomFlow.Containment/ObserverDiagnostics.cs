using System.ComponentModel;
using System.Text.Json;

namespace RoomFlow.Containment;

// Only fixed stage/type labels and an integer error code may cross this boundary.
internal enum ObserverStage
{
    Poll, BindingRead, BindingValidation, SnapshotRead, SnapshotValidation,
    CoverageCollection, CoverageWrite, ExitRead, ExitValidation, ExitCollection,
    TerminalRelease, TerminalWrite, OwnerStop, OwnerWait, CleanupOwner, CleanupHandles,
    ResultRead, LaunchRead, FaultRead
}

internal sealed record ObserverFailure(string Stage, string ExceptionType, int NativeError);

internal sealed class ObserverDiagnostics
{
    public ObserverStage Stage { get; private set; } = ObserverStage.Poll;
    public ObserverFailure? PrimaryFailure { get; private set; }
    public ObserverFailure? CleanupFailure { get; private set; }
    public bool Failed => PrimaryFailure is not null || CleanupFailure is not null;

    public void Mark(ObserverStage stage) => Stage = stage;

    public void Capture(Exception error, bool cleanup = false)
    {
        var failure = new ObserverFailure(Enum.IsDefined(Stage) ? Stage.ToString() : "Unknown",
            error switch
            {
                Win32Exception => "Win32Exception",
                InvalidDataException => "InvalidDataException",
                JsonException => "JsonException",
                UnauthorizedAccessException => "UnauthorizedAccessException",
                IOException => "IOException",
                TimeoutException => "TimeoutException",
                OperationCanceledException => "OperationCanceledException",
                ObjectDisposedException => "ObjectDisposedException",
                InvalidOperationException => "InvalidOperationException",
                _ => "OtherException"
            }, error is Win32Exception native ? native.NativeErrorCode : 0);
        if (cleanup) CleanupFailure ??= failure;
        else PrimaryFailure ??= failure;
    }

    // Also used with memory-only injected actions: a cleanup fault must not replace the origin.
    public async Task CleanupAsync(ObserverStage stage, Func<Task> action)
    {
        Mark(stage);
        try { await action(); }
        catch (Exception error) { Capture(error, cleanup: true); }
    }
}
