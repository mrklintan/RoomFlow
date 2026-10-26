using System.Collections.Immutable;
using RoomFlow.AirPlay.Stereo;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class StereoPreparationTests
{
    private static readonly ReceiverId One = new("synthetic:member-a");
    private static readonly ReceiverId Two = new("synthetic:member-b");
    private static LogicalReceiver Pair() => new(new("synthetic:pair"), "Synthetic pair", [One, Two], false,
        GroupEvidence.ProtocolAdvertisement) { Grouping = ReceiverGrouping.AdvertisedPair };
    private static StereoMemberPrepared Ack(StereoPreparationBarrier barrier, ReceiverId member)
        => new(barrier.Generation, member, true, true, [One, Two], barrier.Timeline, 44100, 2, 1024, 103, 0x400000, 0x16000000, true);

    [Fact]
    [Trait("Evidence", "TestDoubleOnly")]
    public void BothAuthenticatedMembersMustShareCompletePeersProfileAndTimelineBeforeReady()
    {
        var pair = Pair(); var barrier = new StereoPreparationBarrier(pair);
        Assert.False(barrier.Ready); Assert.True(barrier.Acknowledge(Ack(barrier, Two))); Assert.False(barrier.Ready);
        Assert.False(barrier.Acknowledge(Ack(barrier, Two))); Assert.False(barrier.Ready);
        Assert.True(barrier.Acknowledge(Ack(barrier, One))); Assert.True(barrier.Ready);
        Assert.False(pair.StereoConfirmed); // A synthetic acknowledgement is never hardware confirmation.
        barrier.Invalidate(); Assert.False(barrier.Ready); Assert.False(barrier.Acknowledge(Ack(barrier, One)));
    }

    [Theory]
    [InlineData("authentication")]
    [InlineData("encryption")]
    [InlineData("member")]
    [InlineData("missing-peer")]
    [InlineData("duplicate-peer")]
    [InlineData("timeline")]
    [InlineData("rate")]
    [InlineData("channels")]
    [InlineData("frames")]
    [InlineData("stream")]
    [InlineData("format")]
    [InlineData("selector")]
    [InlineData("anchor")]
    public void PartialOrMismatchedPreparationFailsWholeGeneration(string invalid)
    {
        var barrier = new StereoPreparationBarrier(Pair());
        Assert.True(barrier.Acknowledge(Ack(barrier, One)));
        var ack = Ack(barrier, Two);
        ack = invalid switch
        {
            "authentication" => ack with { Authenticated = false },
            "encryption" => ack with { Encrypted = false },
            "member" => ack with { Member = new("synthetic:other") },
            "missing-peer" => ack with { Peers = [Two] },
            "duplicate-peer" => ack with { Peers = [Two, Two] },
            "timeline" => ack with { Timeline = Guid.NewGuid() },
            "rate" => ack with { SampleRate = 48000 },
            "channels" => ack with { Channels = 1 },
            "frames" => ack with { FramesPerAccessUnit = 960 },
            "stream" => ack with { StreamType = 96 },
            "format" => ack with { AudioFormat = 23 },
            "selector" => ack with { RtpSelector = 0 },
            _ => ack with { AnchorResponseValidated = false }
        };
        Assert.False(barrier.Acknowledge(ack)); Assert.False(barrier.Ready);
        Assert.False(barrier.Acknowledge(Ack(barrier, Two))); // No retry repairs a failed generation.
    }

    [Fact]
    public void StaleGenerationCannotSatisfyOrPoisonNewPairPreparation()
    {
        var previous = new StereoPreparationBarrier(Pair()); var current = new StereoPreparationBarrier(Pair());
        Assert.False(current.Acknowledge(Ack(previous, One))); Assert.False(current.Ready);
        Assert.True(current.Acknowledge(Ack(current, One))); Assert.True(current.Acknowledge(Ack(current, Two)));
        Assert.True(current.Ready);
    }

    [Fact]
    public void IncompleteConflictingAndIdentitylessGroupsAreNotInventedAsStereoPairs()
    {
        var pair = Pair();
        foreach (var invalid in new[] { pair with { Members = [One] }, pair with { Members = [One, One] },
            pair with { Members = default }, pair with { Grouping = ReceiverGrouping.ConflictingGroup },
            pair with { GroupEvidence = GroupEvidence.Unknown }, pair with { Members = [pair.Id, Two] } })
            Assert.Throws<ArgumentException>(() => new StereoPreparationBarrier(invalid));
    }
}
