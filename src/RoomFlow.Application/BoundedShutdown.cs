namespace RoomFlow.Application;

public sealed record ShutdownResult(bool Completed, bool CleanupSucceeded);

// Run independent cleanup branches even when another branch faults or hangs.
// A deadline limits the UI wait; it does not revoke retained cleanup owners.
public static class BoundedShutdown
{
    public static async Task<ShutdownResult> RunAsync(IEnumerable<Func<Task>> cleanups, TimeSpan deadline)
    {
        Task[] work = cleanups.Select(cleanup => Task.Run(cleanup)).ToArray();
        Task all = Task.WhenAll(work);
        try { await all.WaitAsync(deadline).ConfigureAwait(false); return new(true, true); }
        catch (TimeoutException)
        {
            _ = all.ContinueWith(done => { _ = done.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return new(false, false);
        }
        catch { return new(true, false); }
    }
}
