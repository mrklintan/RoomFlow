using RoomFlow.Core;

namespace RoomFlow.Tests;

[Trait("Requirement", "VOL-02")]
[Trait("Evidence", "AutomatedContract")]
public sealed class VolumeTests
{
    [Theory]
    [InlineData(40, 50, 20)]
    [InlineData(80, 50, 40)]
    [InlineData(33, 50, 17)]
    [InlineData(100, 0, 0)]
    [InlineData(0, 100, 0)]
    [InlineData(100, 100, 100)]
    public void MasterScalesRequestedLevel(int individual, int master, int expected) =>
        Assert.Equal(expected, new VolumeState(individual, master).RequestedEffective);

    [Fact]
    public void RestoringMasterPreservesIndividualAndDoesNotInventConfirmation()
    {
        var volume = new VolumeState(80, 100).Confirm(80).WithMaster(50);
        Assert.Equal(80, volume.Individual);
        Assert.Equal(40, volume.RequestedEffective);
        Assert.Equal(80, volume.ConfirmedEffective);
        Assert.True(volume.IsPending);
        Assert.Equal(80, volume.WithMaster(100).RequestedEffective);
        Assert.False(volume.Confirm(40).IsPending);
    }

    [Theory]
    [InlineData(-1, 50, 50)]
    [InlineData(101, 50, 50)]
    [InlineData(50, -1, 50)]
    [InlineData(50, 101, 50)]
    [InlineData(50, 50, -1)]
    [InlineData(50, 50, 101)]
    public void InvalidLevelsAreRejected(int individual, int master, int confirmed) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new VolumeState(individual, master, confirmed));
}
