using System.ComponentModel;
using System.Text.Json;
using RoomFlow.AirPlay.Containment;
using RoomFlow.Containment;

namespace RoomFlow.Tests;

// Memory-only injected faults; never invokes Program, processes, tokens, Jobs or native APIs.
public sealed class ObserverDiagnosticsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(nameof(ObserverStage.BindingRead))]
    [InlineData(nameof(ObserverStage.BindingValidation))]
    [InlineData(nameof(ObserverStage.SnapshotRead))]
    [InlineData(nameof(ObserverStage.SnapshotValidation))]
    [InlineData(nameof(ObserverStage.CoverageCollection))]
    [InlineData(nameof(ObserverStage.CoverageWrite))]
    [InlineData(nameof(ObserverStage.ExitRead))]
    [InlineData(nameof(ObserverStage.ExitValidation))]
    [InlineData(nameof(ObserverStage.TerminalWrite))]
    [InlineData(nameof(ObserverStage.ResultRead))]
    [InlineData(nameof(ObserverStage.LaunchRead))]
    [InlineData(nameof(ObserverStage.FaultRead))]
    public void SameInjectedFaultGainsThreeSafeFieldsAtEachBoundary(string stageName)
    {
        var stage = Enum.Parse<ObserverStage>(stageName);
        var fault = new Win32Exception(5, "private nonce SID path message");
        // Original outer catch set only failed; no failure object was retained.
        bool oldFailed = false;
        try { throw fault; }
        catch (Exception) { oldFailed = true; }
        var diagnostics = new ObserverDiagnostics();
        diagnostics.Mark(stage);
        try { throw fault; }
        catch (Exception error) { diagnostics.Capture(error); }
        Assert.True(oldFailed);
        Assert.True(diagnostics.Failed);
        Assert.Equal(new(stage.ToString(), "Win32Exception", 5), diagnostics.PrimaryFailure);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(diagnostics.PrimaryFailure));
        Assert.Equal(3, json.RootElement.EnumerateObject().Count());
        Assert.Null(diagnostics.CleanupFailure);
        output.WriteLine("Before: Failed=true, retained diagnostic fields=0; After: Failed=true, retained diagnostic fields=3; " +
            JsonSerializer.Serialize(diagnostics.PrimaryFailure));
    }

    [Theory]
    [InlineData("json", "JsonException")]
    [InlineData("binding", "InvalidDataException")]
    [InlineData("io", "IOException")]
    [InlineData("access", "UnauthorizedAccessException")]
    [InlineData("timeout", "TimeoutException")]
    [InlineData("cancel", "OperationCanceledException")]
    [InlineData("disposed", "ObjectDisposedException")]
    [InlineData("operation", "InvalidOperationException")]
    [InlineData("custom", "OtherException")]
    public void TypeMappingNeverSerializesMessagesStacksInnerErrorsOrCustomTypeNames(string kind, string expected)
    {
        string secret = new('x', 100000);
        Exception error = kind switch
        {
            "json" => new JsonException(secret),
            "binding" => new InvalidDataException(secret),
            "io" => new IOException(secret),
            "access" => new UnauthorizedAccessException(secret),
            "timeout" => new TimeoutException(secret),
            "cancel" => new OperationCanceledException(secret),
            "disposed" => new ObjectDisposedException(secret),
            "operation" => new InvalidOperationException(secret),
            _ => new PrivateException(secret, new Win32Exception(87, secret))
        };
        var diagnostics = new ObserverDiagnostics();
        diagnostics.Mark((ObserverStage)int.MaxValue);
        diagnostics.Capture(error);
        Assert.Equal(new("Unknown", expected, 0), diagnostics.PrimaryFailure);
        string json = JsonSerializer.Serialize(diagnostics.PrimaryFailure);
        Assert.True(json.Length < 128);
        Assert.DoesNotContain(secret, json);
        Assert.DoesNotContain(nameof(PrivateException), json);
    }

    [Fact]
    public async Task CleanupFaultCannotEraseOriginalAndLaterCleanupStillRuns()
    {
        var diagnostics = new ObserverDiagnostics();
        diagnostics.Mark(ObserverStage.SnapshotRead);
        diagnostics.Capture(new JsonException("private"));
        var original = diagnostics.PrimaryFailure;
        await diagnostics.CleanupAsync(ObserverStage.CleanupOwner,
            () => Task.FromException(new Win32Exception(87, "private")));
        var firstCleanup = diagnostics.CleanupFailure;
        await diagnostics.CleanupAsync(ObserverStage.CleanupHandles,
            () => Task.FromException(new IOException("private")));
        bool continued = false;
        await diagnostics.CleanupAsync(ObserverStage.CleanupHandles, () =>
        {
            continued = true; return Task.CompletedTask;
        });
        diagnostics.Capture(new InvalidDataException("later result"));
        Assert.Same(original, diagnostics.PrimaryFailure);
        Assert.Same(firstCleanup, diagnostics.CleanupFailure);
        Assert.Equal(new("CleanupOwner", "Win32Exception", 87), firstCleanup);
        Assert.True(continued);
        Assert.True(diagnostics.Failed);
    }

    [Fact]
    public async Task CleanupOnlyFailureRejectsAndSuccessfulCleanupDoesNotInventFaults()
    {
        var diagnostics = new ObserverDiagnostics();
        await diagnostics.CleanupAsync(ObserverStage.CleanupOwner, () => Task.CompletedTask);
        Assert.False(diagnostics.Failed);
        await diagnostics.CleanupAsync(ObserverStage.CleanupHandles,
            () => Task.FromException(new TimeoutException("private")));
        Assert.Null(diagnostics.PrimaryFailure);
        Assert.True(diagnostics.Failed);
        Assert.Equal(new("CleanupHandles", "TimeoutException", 0), diagnostics.CleanupFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiagnosticsCannotQualifyMissingOriginalDeadlineEvidence(bool capture)
    {
        var diagnostics = new ObserverDiagnostics();
        if (capture) diagnostics.Capture(new InvalidDataException("private"));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Deadline, null, false, true, 0, false));
    }

    private sealed class PrivateException(string message, Exception inner) : Exception(message, inner);
}
