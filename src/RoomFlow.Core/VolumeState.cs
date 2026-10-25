namespace RoomFlow.Core;

public sealed record VolumeState
{
    public int Individual { get; }
    public int Master { get; }
    public int RequestedEffective => (int)Math.Round(Individual * Master / 100.0, MidpointRounding.AwayFromZero);
    public int? ConfirmedEffective { get; }
    public bool IsPending => ConfirmedEffective != RequestedEffective;

    public VolumeState(int individual, int master, int? confirmedEffective = null)
    {
        Validate(individual);
        Validate(master);
        if (confirmedEffective.HasValue) Validate(confirmedEffective.Value);
        Individual = individual;
        Master = master;
        ConfirmedEffective = confirmedEffective;
    }

    public VolumeState WithMaster(int master) => new(Individual, master, ConfirmedEffective);
    public VolumeState WithIndividual(int individual) => new(individual, Master, ConfirmedEffective);
    public VolumeState Confirm(int effective) => new(Individual, Master, effective);

    private static void Validate(int value)
    {
        if (value is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(value));
    }
}
