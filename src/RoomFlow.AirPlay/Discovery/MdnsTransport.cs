using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;

namespace RoomFlow.AirPlay.Discovery;

public sealed record DiscoveryDatagram(int InterfaceIndex, byte[] Bytes);
public sealed record TransportStatus(int JoinedInterfaces, long Received, long Dropped, long Errors)
{
    public ImmutableArray<int> ActiveInterfaces { get; init; } = [];
}

public interface IMdnsTransport : IAsyncDisposable
{
    IEnumerable<DiscoveryDatagram> Drain(int maximum);
    Task QueryAsync(ImmutableArray<DnsQuestion> questions, CancellationToken cancellationToken);
    TransportStatus Status { get; }
}

/// <summary>DNS queries only: UDP/5353 to link-local multicast. No TCP, pairing, or audio operations.</summary>
public sealed class MdnsTransport : IMdnsTransport
{
    private sealed record Membership(int Index, IPAddress LocalAddress);
    private sealed class Listener(Socket socket)
    {
        public Socket Socket { get; } = socket;
        public Dictionary<string, Membership> Memberships { get; } = new();
        public Task Receive { get; set; } = Task.CompletedTask;
    }
    private readonly List<Listener> _listeners = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Channel<DiscoveryDatagram> _inbox = Channel.CreateBounded<DiscoveryDatagram>(new BoundedChannelOptions(256)
    { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });
    private long _received, _dropped, _errors;
    private int _joined;
    private ImmutableArray<int> _activeInterfaces = [];
    public TransportStatus Status => new(Volatile.Read(ref _joined), Interlocked.Read(ref _received), Interlocked.Read(ref _dropped), Interlocked.Read(ref _errors))
    { ActiveInterfaces = _activeInterfaces };

    public MdnsTransport()
    {
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            Socket? socket = null;
            try
            {
                socket = new(family, SocketType.Dgram, ProtocolType.Udp);
                socket.ExclusiveAddressUse = false;
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.ReceiveBufferSize = 256 * 1024;
                if (family == AddressFamily.InterNetworkV6) socket.DualMode = false;
                var level = family == AddressFamily.InterNetwork ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
                socket.SetSocketOption(level, SocketOptionName.PacketInformation, true);
                socket.SetSocketOption(level, SocketOptionName.MulticastTimeToLive, 255);
                socket.Bind(new IPEndPoint(family == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 5353));
                var listener = new Listener(socket);
                _listeners.Add(listener);
                listener.Receive = ReceiveAsync(listener, _shutdown.Token);
            }
            catch (SocketException) { socket?.Dispose(); Interlocked.Increment(ref _errors); }
        }
        if (_listeners.Count == 0) throw new RoomFlow.Core.RoomFlowException(RoomFlow.Core.ErrorCode.DiscoveryUnavailable,
            "mDNS kunde inte öppnas. Kontrollera nätverksanslutningen och brandväggens åtkomst för RoomFlow.");
    }

    private async Task ReceiveAsync(Listener listener, CancellationToken token)
    {
        byte[] buffer = new byte[DnsProtocol.MaximumDatagramBytes + 1];
        EndPoint any = new IPEndPoint(listener.Socket.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        try
        {
            while (!token.IsCancellationRequested)
            {
                SocketReceiveMessageFromResult result;
                try { result = await listener.Socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, any, token).ConfigureAwait(false); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                { Interlocked.Increment(ref _dropped); continue; }
                if (result.RemoteEndPoint is not IPEndPoint sender || sender.Port != 5353 ||
                    result.ReceivedBytes > DnsProtocol.MaximumDatagramBytes || (result.SocketFlags & SocketFlags.Truncated) != 0)
                { Interlocked.Increment(ref _dropped); continue; }
                Interlocked.Increment(ref _received);
                if (!_inbox.Writer.TryWrite(new(result.PacketInformation.Interface, buffer[..result.ReceivedBytes]))) Interlocked.Increment(ref _dropped);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        catch (SocketException) { if (!token.IsCancellationRequested) Interlocked.Increment(ref _errors); }
    }

    public IEnumerable<DiscoveryDatagram> Drain(int maximum)
    {
        for (int i = 0; i < maximum && _inbox.Reader.TryRead(out var item); i++) yield return item;
    }

    private static Dictionary<string, Membership> Interfaces(AddressFamily family)
    {
        var result = new Dictionary<string, Membership>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            try
            {
                var properties = adapter.GetIPProperties();
                int? index = family == AddressFamily.InterNetwork ? properties.GetIPv4Properties()?.Index : properties.GetIPv6Properties()?.Index;
                if (index is null or <= 0) continue;
                foreach (var ip in properties.UnicastAddresses.Select(a => a.Address).Where(a => a.AddressFamily == family && !IPAddress.IsLoopback(a)))
                {
                    string key = family == AddressFamily.InterNetwork ? index + ":" + ip : index.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    result.TryAdd(key, new(index.Value, ip));
                }
            }
            catch (NetworkInformationException) { }
        }
        return result;
    }

    public async Task QueryAsync(ImmutableArray<DnsQuestion> questions, CancellationToken cancellationToken)
    {
        int joined = 0;
        var active = ImmutableHashSet.CreateBuilder<int>();
        if (_listeners.All(l => l.Receive.IsCompleted))
            throw new RoomFlow.Core.RoomFlowException(RoomFlow.Core.ErrorCode.DiscoveryUnavailable, "mDNS-lyssningen har stoppats.");
        foreach (var listener in _listeners)
        {
            if (listener.Receive.IsCompleted) continue;
            var socket = listener.Socket;
            bool v4 = socket.AddressFamily == AddressFamily.InterNetwork;
            var level = v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
            IPAddress multicast = IPAddress.Parse(v4 ? "224.0.0.251" : "ff02::fb");
            var current = Interfaces(socket.AddressFamily);
            foreach (var old in listener.Memberships.Where(p => !current.ContainsKey(p.Key)).ToArray())
            {
                try { socket.SetSocketOption(level, SocketOptionName.DropMembership,
                    v4 ? new MulticastOption(multicast, old.Value.LocalAddress) : new IPv6MulticastOption(multicast, old.Value.Index)); }
                catch (SocketException) { Interlocked.Increment(ref _errors); }
                listener.Memberships.Remove(old.Key);
            }
            foreach (var (key, nic) in current)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!listener.Memberships.ContainsKey(key))
                    {
                        socket.SetSocketOption(level, SocketOptionName.AddMembership,
                            v4 ? new MulticastOption(multicast, nic.LocalAddress) : new IPv6MulticastOption(multicast, nic.Index));
                        listener.Memberships.Add(key, nic);
                    }
                    if (v4) socket.SetSocketOption(level, SocketOptionName.MulticastInterface, nic.LocalAddress.GetAddressBytes());
                    else socket.SetSocketOption(level, SocketOptionName.MulticastInterface, nic.Index);
                    var destination = new IPEndPoint(v4 ? multicast : new IPAddress(multicast.GetAddressBytes(), nic.Index), 5353);
                    foreach (var batch in questions.Chunk(16))
                        await socket.SendToAsync(DnsProtocol.Query(batch), SocketFlags.None, destination, cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException) { Interlocked.Increment(ref _errors); }
            }
            joined += listener.Memberships.Count;
            active.UnionWith(listener.Memberships.Values.Select(m => m.Index));
        }
        _activeInterfaces = active.ToImmutableArray();
        Volatile.Write(ref _joined, joined);
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        foreach (var listener in _listeners) listener.Socket.Dispose();
        await Task.WhenAll(_listeners.Select(l => l.Receive)).ConfigureAwait(false);
        _inbox.Writer.TryComplete();
        _shutdown.Dispose();
    }
}
