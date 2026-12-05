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
public enum ReceiverIdentityEvidence { AdvertisedDeviceId, RaopInstanceId, UnresolvedService }
public enum ReceiverGrouping { Single, AdvertisedPair, IncompletePair, ConflictingGroup }

public sealed record ServiceAdvertisement(string ServiceType, string Instance, string Host,
    int InterfaceIndex, ushort Port, ImmutableArray<string> Addresses,
    ImmutableDictionary<string, string> Txt, DateTimeOffset LastSeen, DateTimeOffset ExpiresAt);

public sealed record ReceiverCapabilities(ulong? FeatureBits, string? Model, string? SoftwareVersion,
    bool? BufferedAudioAdvertised, bool? PtpAdvertised, ImmutableDictionary<string, string> GroupFields);

// Values originate from protocol evidence, never from matching display names.
public sealed record ReceiverDescriptor(
    ReceiverId Id, string DisplayName, ImmutableArray<string> Addresses,
    ImmutableDictionary<string, ushort> Ports, ReceiverKind Kind,
    ImmutableDictionary<string, string> AdvertisedCapabilities, DateTimeOffset LastSeen)
{
    public ReceiverIdentityEvidence IdentityEvidence { get; init; } = ReceiverIdentityEvidence.UnresolvedService;
    public ImmutableArray<ServiceAdvertisement> Services { get; init; } = [];
    public ReceiverCapabilities? Capabilities { get; init; }
    public bool ConflictingIdentity { get; init; }
    public bool ConflictingGroupMembership { get; init; }
}

public sealed record LogicalReceiver(
    ReceiverId Id, string DisplayName, ImmutableArray<ReceiverId> Members,
    bool StereoConfirmed, GroupEvidence GroupEvidence)
{
    public ReceiverGrouping Grouping { get; init; }
    public bool IsIndividualAlternative { get; init; }
    public string Status { get; init; } = "Audio support is not verified.";
}

public sealed record DiscoveryChange(DiscoveryChangeKind Kind, ReceiverDescriptor Receiver);
