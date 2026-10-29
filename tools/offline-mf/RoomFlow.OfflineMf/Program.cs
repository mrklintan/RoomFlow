using System.Diagnostics;
using System.Globalization;
using RoomFlow.AirPlay.Helper;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.OfflineMf;

// Neither this CLI nor its observer is invoked by build or tests. Explicit reviewed dispatch only.
try
{
    if (args.Length == 6 && args[0] == "--observe-reviewed-offline-path")
    {
        if (!Enum.TryParse<OfflineMfCase>(args[5], false, out var value) || !Enum.IsDefined(value) || args[5] != value.ToString()) return 2;
        using var package = new OfflineMfPackage(args[1], args[2], args[3]);
        string output = package.Evidence(args[4]);
        return await new OfflineMfOuterObserver().RunAsync(package, output, value) ? 0 : 4;
    }
    if (args.Length != 9 || args[0] != "--owned-reviewed-offline-path" ||
        !Enum.TryParse<OfflineMfCase>(args[5], false, out var ownedCase) || !Enum.IsDefined(ownedCase) || args[5] != ownedCase.ToString()) return 2;
    return await RunOwnerAsync(args, ownedCase);
}
catch { Console.Error.WriteLine("Offline path rejected or failed; no audio qualification."); return 3; }


static async Task<int> RunOwnerAsync(string[] args, OfflineMfCase ownedCase)
{
    long ownerStartedAt = Stopwatch.GetTimestamp();
    using var finished = new ManualResetEventSlim();
    var failSafe = new Thread(() =>
    {
        TimeSpan remaining = TimeSpan.FromSeconds(30) - Stopwatch.GetElapsedTime(ownerStartedAt);
        if (remaining <= TimeSpan.Zero || !finished.Wait(remaining)) WindowsContainmentNative.TerminateCurrentProcess(99);
    }) { IsBackground = true, Name = "Offline MF owner maximum lifetime" };
    failSafe.Start();
    try
    {
        using var pinned = new OfflineMfPackage(args[1], args[2], args[3]);
        int observerPid = int.Parse(args[7], CultureInfo.InvariantCulture);
        long observerCreated = long.Parse(args[8], CultureInfo.InvariantCulture);
        using var observer = WindowsContainmentNative.OpenProcess(WindowsContainmentNative.QueryAndSynchronize, false, checked((uint)observerPid));
        if (observer.IsInvalid || WindowsContainmentNative.CreationTime(observer) != observerCreated ||
            WindowsContainmentNative.ImagePath(observer) != Path.Combine(pinned.DirectoryPath, pinned.Manifest.Supervisor) ||
            WindowsContainmentNative.ParentPidOf(Environment.ProcessId) != observerPid || WindowsContainmentNative.WaitForSingleObject(observer, 0) != 258) return 2;
        var run = new OfflineMfRun(Guid.ParseExact(args[6], "D"), ownedCase, pinned.Manifest.Source, pinned.ManifestHash, new(observerPid, observerCreated));
        string evidence = pinned.Evidence(args[4]);
        string mutexPath = Path.Combine(pinned.Manifest.Workspace, "artifacts", "containment-evidence", ".execution.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(mutexPath)!);
        using var execution = ContainmentExecutionLock.Acquire(mutexPath);
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };

        await new OfflineMfSupervisor(new HelperOwnershipGate()).RunAsync(pinned, evidence, execution, cancellation.Token, run, ownerStartedAt);
        return 0;
    }
    finally { finished.Set(); failSafe.Join(1000); }
}
