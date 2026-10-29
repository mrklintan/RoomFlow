using System.Diagnostics;

namespace RoomFlow.AirPlay.OfflineMf;

// Actual observer scheduling, with injectable pure actions/clock for stalled-path controls.
// Neither worker depends on the observation lock, task pool, cancellation callbacks or the other worker.
public sealed class OfflineMfOuterDeadline
{
    private readonly ManualResetEventSlim _finished = new();
    private readonly Func<long> _now;
    private readonly long _hardDue;
    private int _forced;
    public bool Forced => Volatile.Read(ref _forced) != 0;

    public OfflineMfOuterDeadline(long started, long frequency, Action cleanup, Action cancel, Action hardStop,
        Func<long>? now = null, TimeSpan? forceAfter = null, TimeSpan? hardAfter = null)
    {
        _now = now ?? Stopwatch.GetTimestamp;
        _hardDue = checked(started + (long)((hardAfter ?? TimeSpan.FromSeconds(35)).TotalSeconds * frequency));
        long forceDue = checked(started + (long)((forceAfter ?? TimeSpan.FromSeconds(32)).TotalSeconds * frequency));
        if (started <= 0 || frequency <= 0 || forceDue <= started || _hardDue <= forceDue) throw new ArgumentOutOfRangeException(nameof(started));
        void WaitUntil(long due)
        {
            while (!_finished.IsSet && _now() < due)
                _finished.Wait(TimeSpan.FromSeconds(Math.Min(.01, Math.Max(0, (due - _now()) / (double)frequency))));
        }
        // Arm hard termination first, BEFORE starting anything which may block.
        new Thread(() => { WaitUntil(_hardDue); if (!_finished.IsSet) hardStop(); })
            { IsBackground = true, Name = "Offline absolute 35-second hard deadline" }.Start();
        new Thread(() =>
        {
            WaitUntil(forceDue);
            if (_finished.IsSet) return;
            Interlocked.Exchange(ref _forced, 1);
            new Thread(() => { try { cancel(); } catch { } }) { IsBackground = true, Name = "Offline forced cancellation" }.Start();
            try { cleanup(); } catch { } // hard worker remains independent even if this never returns
        }) { IsBackground = true, Name = "Offline absolute 32-second owned cleanup" }.Start();
    }

    // Called only AFTER output flush, reference/resource disposal and finalization.
    public bool Complete()
    {
        if (_now() >= _hardDue) return false;
        _finished.Set();
        return !Forced;
    }
}
