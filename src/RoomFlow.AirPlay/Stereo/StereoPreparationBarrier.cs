using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Stereo;

public sealed record StereoMemberPrepared(Guid Generation, ReceiverId Member,
    bool Authenticated, bool Encrypted, ImmutableArray<ReceiverId> Peers, Guid Timeline,
    int SampleRate, int Channels, int FramesPerAccessUnit, int StreamType, ulong AudioFormat, uint RtpSelector,
    bool AnchorResponseValidated);

// Pure acknowledgement barrier, not a transport or evidence of real stereo.
// One generation has one common profile/timeline; invalid/partial state never becomes ready.
public sealed class StereoPreparationBarrier
{
    private readonly object _sync = new();
    private readonly ImmutableHashSet<ReceiverId> _members;
    private readonly HashSet<ReceiverId> _prepared = [];
    private bool _failed;
    public Guid Generation { get; } = Guid.NewGuid();
    public Guid Timeline { get; } = Guid.NewGuid();
    public bool Ready { get { lock (_sync) return !_failed && _prepared.Count == 2; } }

    public StereoPreparationBarrier(LogicalReceiver pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        if (pair.Id is null || pair.Grouping != ReceiverGrouping.AdvertisedPair || pair.GroupEvidence != GroupEvidence.ProtocolAdvertisement ||
            pair.Members.IsDefault || pair.Members.Length != 2 || pair.Members.Any(m => m is null) ||
            pair.Members.Distinct().Count() != 2 || pair.Members.Contains(pair.Id))
            throw new ArgumentException("A complete, unambiguous existing pair is required.", nameof(pair));
        _members = pair.Members.ToImmutableHashSet();
    }

    public bool Acknowledge(StereoMemberPrepared prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        lock (_sync)
        {
            // Stale generations cannot mutate or invalidate a new operation.
            if (prepared.Generation != Generation || _failed) return false;
            if (!_members.Contains(prepared.Member) || !prepared.Authenticated || !prepared.Encrypted ||
                prepared.Peers.IsDefault || prepared.Peers.Length != 2 || !_members.SetEquals(prepared.Peers) ||
                prepared.Timeline != Timeline || prepared.SampleRate != 44100 || prepared.Channels != 2 ||
                prepared.FramesPerAccessUnit != 1024 || prepared.StreamType != 103 || prepared.AudioFormat != 0x400000 ||
                prepared.RtpSelector != 0x16000000 ||
                !prepared.AnchorResponseValidated)
            {
                _failed = true; _prepared.Clear();
                return false;
            }
            return _prepared.Add(prepared.Member);
        }
    }

    public void Invalidate()
    {
        lock (_sync) { _failed = true; _prepared.Clear(); }
    }
}
