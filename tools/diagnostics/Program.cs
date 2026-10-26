using System.Text;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;

if (args.Length == 0 || args[0] != "scan")
{
    Console.WriteLine("RoomFlow.Diagnostics scan [--seconds 3..60] --output SANITIZED.json [--raw-output LOCAL-NEW-FILE.json]");
    return 2;
}
int seconds = 15;
string? output = null, raw = null;
try
{
    var seenOptions = new HashSet<string>(StringComparer.Ordinal);
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || !seenOptions.Add(args[i])) throw new ArgumentException();
        switch (args[i])
        {
            case "--seconds": seconds = int.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture); break;
            case "--output": output = Path.GetFullPath(args[i + 1]); break;
            case "--raw-output": raw = DiscoveryReport.ValidateRawDestination(args[i + 1]); break;
            default: throw new ArgumentException();
        }
    }
    if (seconds is < 3 or > 60 || output is null || File.Exists(output) ||
        !Directory.Exists(Path.GetDirectoryName(output)) || StringComparer.OrdinalIgnoreCase.Equals(output, raw)) throw new ArgumentException();
}
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Invalid arguments. Choose 3–60 seconds and new output files in existing directories. Raw data must be outside Git repositories and linked paths.");
    return 2;
}

var discovery = new MdnsReceiverDiscovery();
var receivers = new Dictionary<ReceiverId, ReceiverDescriptor>();
using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
try
{
    await foreach (var change in discovery.WatchAsync(cancel.Token))
    {
        if (change.Kind == DiscoveryChangeKind.Removed) receivers.Remove(change.Receiver.Id);
        else receivers[change.Receiver.Id] = change.Receiver;
    }
}
catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
catch (Exception ex) when (ex is RoomFlowException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException)
{
    Console.Error.WriteLine("Discovery failed. Check the LAN and access to UDP 5353; no firewall rules were changed.");
    return 3;
}
try
{
    await using (var stream = new FileStream(output!, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        await stream.WriteAsync(Encoding.UTF8.GetBytes(DiscoveryReport.Sanitize(receivers.Values, discovery.Statistics)));
    if (raw is not null)
    {
        DiscoveryReport.ValidateRawDestination(raw);
        await using var stream = new FileStream(raw, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(DiscoveryReport.RawLocal(receivers.Values, discovery.Statistics)));
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine("The report could not be saved completely. Check the destination directories and free space.");
    return 4;
}
Console.WriteLine($"Discovered physical identities: {receivers.Count}. Logical entries: {ReceiverProjection.Logical(receivers.Values).Length}.");
Console.WriteLine($"mDNS interfaces: {discovery.Statistics.JoinedInterfaces}. Received packets: {discovery.Statistics.Received}. Transport errors: {discovery.Statistics.TransportErrors}.");
Console.WriteLine("Sanitized report saved. No receivers were paired or connected for audio.");
return discovery.Statistics.JoinedInterfaces == 0 ? 3 : 0;
