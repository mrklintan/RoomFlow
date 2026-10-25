using System.Collections.Immutable;

namespace RoomFlow.Core;

public sealed record ReceiverId
{
    public string Value { get; }
    public ReceiverId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }
}

public enum ReceiverKind { Unknown, Speaker, Television }
public enum GroupEvidence { Unknown, ProtocolAdvertisement, EngineConfirmed }
public enum DiscoveryChangeKind { Added, Updated, Removed }

// Values originate from protocol evidence, never from matching display names.
public sealed record ReceiverDescriptor(
    ReceiverId Id, string DisplayName, ImmutableArray<string> Addresses,
    ImmutableDictionary<string, ushort> Ports, ReceiverKind Kind,
    ImmutableDictionary<string, string> AdvertisedCapabilities, DateTimeOffset LastSeen);

public sealed record LogicalReceiver(
    ReceiverId Id, string DisplayName, ImmutableArray<ReceiverId> Members,
    bool StereoConfirmed, GroupEvidence GroupEvidence);

public sealed record DiscoveryChange(DiscoveryChangeKind Kind, ReceiverDescriptor Receiver);
