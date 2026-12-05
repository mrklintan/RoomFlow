using System.Collections.Immutable;

namespace RoomFlow.Core;

public sealed record ResolvedReceiver(LogicalReceiver Logical, ImmutableArray<ReceiverDescriptor> Members);

public interface IReceiverCatalog
{
    ResolvedReceiver Resolve(ReceiverId logicalReceiver);
    bool IsSelectable(ReceiverId logicalReceiver)
    {
        try { _ = Resolve(logicalReceiver); return true; }
        catch (RoomFlowException error) when (error.Code == ErrorCode.UnsupportedReceiver) { return false; }
    }
    void EnsureCurrentSelection(ImmutableArray<ResolvedReceiver> expected, PreparationCheckpoint checkpoint=PreparationCheckpoint.Unknown)
    {
        ImmutableArray<ResolvedReceiver> current;
        try { current=ResolveSelection(expected.Select(r=>r.Logical.Id)); }
        catch(RoomFlowException error) when(error.Code==ErrorCode.UnsupportedReceiver)
        { throw new RoomFlowException(error.Code,error.Message){PreparationCheckpoint=checkpoint,TargetChange=ReceiverTargetChange.UnavailableOrOverlapping}; }
        var change=current.Length!=expected.Length ? ReceiverTargetChange.LogicalMembership : current.Select((item,index)=>ReceiverTargetSnapshot.Change(item,expected[index])).FirstOrDefault(value=>value!=ReceiverTargetChange.None);
        if(change!=ReceiverTargetChange.None)
            throw new RoomFlowException(ErrorCode.UnsupportedReceiver,"The receiver topology or endpoint changed during preparation. Review the selection and Start again."){PreparationCheckpoint=checkpoint,TargetChange=change,TargetComparison=ReceiverTargetComparison.Capture(expected,current)};
    }
    ImmutableArray<ResolvedReceiver> ResolveSelection(IEnumerable<ReceiverId> logicalReceivers)
    {
        var ids = logicalReceivers.Take(513).ToArray();
        if (ids.Length > 512) throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "Too many rooms were selected.");
        var result = ids.Select(Resolve).ToImmutableArray();
        var physical = new HashSet<ReceiverId>();
        foreach (var receiver in result)
            foreach (var member in receiver.Members)
                if (!physical.Add(member.Id))
                    throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "The selected rooms overlap. Choose either a pair or its individual endpoints, without using any speaker twice.");
        return result;
    }
}

// A Start owns only the targets validated for that request. Subsequent scans
// can populate another request without redirecting a connection in progress.
public sealed class SessionReceiverCatalog : IReceiverCatalog
{
    private readonly ImmutableDictionary<ReceiverId, ResolvedReceiver> _targets;
    public SessionReceiverCatalog(IReceiverCatalog discovery, IEnumerable<ReceiverId> selected)
    {
        _targets = discovery.ResolveSelection(selected).ToImmutableDictionary(room => room.Logical.Id);
    }
    public ResolvedReceiver Resolve(ReceiverId id) => _targets.TryGetValue(id, out var room) ? room :
        throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "This room was not selected for this session.");
}
