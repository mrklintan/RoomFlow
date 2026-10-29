namespace RoomFlow.AirPlay.Helper;

// One shared gate per future adapter host. Reserve BEFORE creating any child.
// No launcher exists in this foundation. Unconfirmed cleanup deliberately retains ownership.
public sealed class HelperOwnershipGate
{
    private int _occupied;
    public bool IsOccupied => Volatile.Read(ref _occupied) != 0;

    public HelperReservation Reserve()
    {
        if (Interlocked.CompareExchange(ref _occupied, 1, 0) != 0)
            throw new InvalidOperationException("A helper is already owned or awaiting cleanup.");
        return new HelperReservation(this);
    }

    public sealed class HelperReservation
    {
        private readonly HelperOwnershipGate _owner;
        private int _attached;
        private int _released;
        internal HelperReservation(HelperOwnershipGate owner) => _owner = owner;
        internal void Attach()
        {
            if (Volatile.Read(ref _released) != 0 || Interlocked.Exchange(ref _attached, 1) != 0)
                throw new InvalidOperationException("This helper reservation has already been used.");
        }
        internal void ConfirmReaped()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) Volatile.Write(ref _owner._occupied, 0);
        }
    }
}
