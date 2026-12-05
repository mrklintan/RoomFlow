using System.Collections.Immutable;
using RoomFlow.Core;
namespace RoomFlow.Application;

// Current discovery governs future Start only. Running sessions retain their own
// immutable preparation snapshot; disappearing advertisements never unpair devices.
public sealed class ReceiverRegistry : IReceiverCatalog
{
    private readonly object _sync = new();
    private ImmutableDictionary<ReceiverId, ResolvedReceiver> _receivers = ImmutableDictionary<ReceiverId, ResolvedReceiver>.Empty;
    public void ObserveSnapshot(IEnumerable<LogicalReceiver> logicalReceivers, IEnumerable<ReceiverDescriptor> physical)
    {
        var logical = logicalReceivers.Take(513).ToArray();
        var descriptors = physical.Take(1025).ToArray();
        if (logical.Length > 512 || descriptors.Length > 1024)
            throw new RoomFlowException(ErrorCode.DiscoveryUnavailable, "The receiver inventory exceeds its capacity.");
        var valid = ImmutableDictionary.CreateBuilder<ReceiverId, ResolvedReceiver>();
        foreach (var receiver in logical)
        {
            var members = descriptors.Where(p => receiver.Members.Contains(p.Id)).ToImmutableArray();
            if (logical.Count(l => l.Id == receiver.Id) != 1 || receiver.Grouping is not (ReceiverGrouping.Single or ReceiverGrouping.AdvertisedPair) ||
                receiver.Members.IsDefaultOrEmpty || members.Length != receiver.Members.Length ||
                members.Length != (receiver.Grouping == ReceiverGrouping.AdvertisedPair ? 2 : 1) ||
                receiver.Grouping == ReceiverGrouping.Single && receiver.Id != receiver.Members[0] ||
                receiver.Grouping == ReceiverGrouping.AdvertisedPair && (receiver.Members.Contains(receiver.Id) || receiver.GroupEvidence != GroupEvidence.ProtocolAdvertisement || members.Any(m => m.ConflictingGroupMembership)) ||
                members.Any(m => m.ConflictingIdentity || m.IdentityEvidence == ReceiverIdentityEvidence.UnresolvedService || !ReceiverTargetSnapshot.HasEndpoint(m)) ||
                members.Select(m => m.Id).Distinct().Count() != members.Length) continue;
            valid.Add(receiver.Id, new(receiver, members));
        }
        lock (_sync) _receivers = valid.ToImmutable();
    }
    public bool IsSelectable(ReceiverId id) { lock (_sync) return _receivers.ContainsKey(id); }
    public ResolvedReceiver Resolve(ReceiverId id)
    {
        lock (_sync) return ResolveLocked(id);
    }
    private ResolvedReceiver ResolveLocked(ReceiverId id) => _receivers.TryGetValue(id, out var receiver) ? receiver :
        throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "The receiver has no current, unambiguous identity and endpoint. Restart the network scan.");
    public ImmutableArray<ResolvedReceiver> ResolveSelection(IEnumerable<ReceiverId> logicalReceivers)
    {
        var ids = logicalReceivers.Take(513).ToArray();
        if (ids.Length > 512) throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "Too many rooms were selected.");
        lock (_sync)
        {
            var result = ids.Select(ResolveLocked).ToImmutableArray();
            var members = new HashSet<ReceiverId>();
            foreach (var room in result)
                foreach (var member in room.Members)
                    if (!members.Add(member.Id)) throw new RoomFlowException(ErrorCode.UnsupportedReceiver,
                        "The selected rooms overlap. Choose either a pair or its individual endpoints, without using any speaker twice.");
            return result;
        }
    }
}
