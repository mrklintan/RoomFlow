using RoomFlow.AirPlay.Helper;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.OfflineMf;

// Default deny. This program is never launched by build/tests or RoomFlow.App.
if (args.Length != 5 || args[0] != "--execute-reviewed-offline-mf") return 2;
try
{
    using var package = new OfflineMfPackage(args[1], args[2], args[3]);
    string output = package.Evidence(args[4]);
    string mutexPath = Path.Combine(package.Manifest.Workspace, "artifacts", "containment-evidence", ".execution.lock");
    Directory.CreateDirectory(Path.GetDirectoryName(mutexPath)!);
    using var execution = ContainmentExecutionLock.Acquire(mutexPath);
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    using var finished = new ManualResetEventSlim();
    var failSafe = new Thread(() =>
    {
        if (!finished.Wait(TimeSpan.FromSeconds(30))) WindowsContainmentNative.TerminateCurrentProcess(99);
    }) { IsBackground = true, Name = "Offline MF owner maximum lifetime" };
    failSafe.Start();
    try { await new OfflineMfSupervisor(new HelperOwnershipGate()).RunAsync(package, output, execution, cancellation.Token); }
    finally { finished.Set(); failSafe.Join(1000); }
    return 0;
}
catch { Console.Error.WriteLine("Offline MF proof failed or was rejected; no audio qualification."); return 3; }
