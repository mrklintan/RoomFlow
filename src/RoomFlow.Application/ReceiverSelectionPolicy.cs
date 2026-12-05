using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.Application;

public sealed record ReceiverSelectionObservation(ReceiverId Id, bool Selected);
public sealed record ReceiverSelectionUpdate(ReceiverId Id, bool CanSelect, bool Deselect);

public static class ReceiverSelectionPolicy
{
    public static bool RetainsSelection(SessionSnapshot session, ReceiverId receiver) => session.Selected.Contains(receiver) &&
        (session.Phase is SessionPhase.Preparing or SessionPhase.Streaming or SessionPhase.Stopping || session.CleanupPending || session.RoutingOwned);
    // An explicit new choice wins over overlapping alternatives. Authoritative
    // ResolveSelection still rejects overlap if callers bypass this UI policy.
    public static ImmutableArray<ReceiverId> OverlappingSelections(IReceiverCatalog catalog, ReceiverId chosen, IEnumerable<ReceiverId> selected)
    {
        var members = catalog.Resolve(chosen).Members.Select(m => m.Id).ToHashSet();
        return selected.Where(id => id != chosen && catalog.IsSelectable(id) &&
            catalog.Resolve(id).Members.Any(m => members.Contains(m.Id))).ToImmutableArray();
    }
    public static ImmutableArray<ReceiverSelectionUpdate> Reconcile(IReceiverCatalog catalog,
        IEnumerable<ReceiverSelectionObservation> observations, IEnumerable<ReceiverId> activeReceivers)
    {
        var active = activeReceivers.ToHashSet();
        return observations.Select(row =>
        {
            bool selectable = catalog.IsSelectable(row.Id);
            // A running session keeps its own snapshot. Only future selections change.
            return new ReceiverSelectionUpdate(row.Id, selectable, row.Selected && !selectable && !active.Contains(row.Id));
        }).ToImmutableArray();
    }
}
