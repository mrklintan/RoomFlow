using System.Text;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;

if (args.Length == 0 || args[0] != "scan")
{
    Console.WriteLine("RoomFlow.Diagnostics scan [--seconds 3..120] --output SANITIZED.json [--raw-output LOCAL-NEW-FILE.json]");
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
    if (seconds is < 3 or > 120 || output is null || File.Exists(output) ||
        !Directory.Exists(Path.GetDirectoryName(output)) || StringComparer.OrdinalIgnoreCase.Equals(output, raw)) throw new ArgumentException();
}
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Ogiltiga argument. Välj 3–120 sekunder och nya utdatafiler i befintliga mappar. Rådata måste ligga utanför Git och länkar.");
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
    Console.Error.WriteLine("Upptäckten kunde inte genomföras. Kontrollera LAN och åtkomst till UDP 5353; inga brandväggsregler har ändrats.");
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
    Console.Error.WriteLine("Rapporten kunde inte sparas fullständigt. Kontrollera målmappar och ledigt utrymme.");
    return 4;
}
Console.WriteLine($"Upptäckta fysiska identiteter: {receivers.Count}. Logiska poster: {ReceiverProjection.Logical(receivers.Values).Length}.");
Console.WriteLine($"mDNS-gränssnitt: {discovery.Statistics.JoinedInterfaces}. Mottagna paket: {discovery.Statistics.Received}. Transportfel: {discovery.Statistics.TransportErrors}.");
Console.WriteLine("Sanerad rapport sparad. Inga mottagare har parkopplats eller anslutits för ljud.");
return discovery.Statistics.JoinedInterfaces == 0 ? 3 : 0;
