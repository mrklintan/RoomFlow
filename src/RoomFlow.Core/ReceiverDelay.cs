namespace RoomFlow.Core;

/// <summary>User compensation in addition to shared protocol timing, per logical receiver.</summary>
public sealed record ReceiverDelay
{
    public const int MinimumMilliseconds = 0;
    public const int MaximumMilliseconds = 1000;
    public const int StepMilliseconds = 5;
    public static ReceiverDelay Zero { get; } = new(0);
    public int Milliseconds { get; }

    public ReceiverDelay(int milliseconds)
    {
        if (milliseconds is < MinimumMilliseconds or > MaximumMilliseconds || milliseconds % StepMilliseconds != 0)
            throw new ArgumentOutOfRangeException(nameof(milliseconds), "Delay must be 0–1000 ms in exact 5 ms steps.");
        Milliseconds = milliseconds;
    }
}

// Applied remains the last engine-confirmed offset while a continuous transition runs.
// Merely accepting a command must never confirm that it has reached the speakers.
public enum DelayTransitionState { NotApplied, Pending, Applying, Applied, Cancelled, Failed, Unsupported }

public sealed record DelayState(ReceiverId Receiver, ReceiverDelay Requested, ReceiverDelay? Applied,
    DelayTransitionState Transition, SessionError? Error = null)
{
    public bool IsPending => Requested != Applied;
}

public interface IReceiverDelayController
{
    /// <summary>
    /// During streaming, request extra compensation for one logical receiver (including an
    /// existing stereo pair). Apply continuously, also when decreasing the offset: no pause,
    /// flush, restart, disconnect, or new session. Preserve the shared clock/timeline.
    /// Cancellation cancels the command/transition, never the underlying audio session;
    /// return the actual confirmed applied value, not just the requested target.
    /// Rapid changes use latest-target-wins with bounded queues/buffers, never change other
    /// receivers, and report transition state/error per stable ReceiverId. An incapable
    /// engine must reject with LiveDelayUnsupported without changing audio.
    /// </summary>
    Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested,
        CancellationToken cancellationToken = default);
}
