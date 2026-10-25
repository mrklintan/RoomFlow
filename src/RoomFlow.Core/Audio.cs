using System.Collections.Immutable;

namespace RoomFlow.Core;

public enum AudioSampleType { Pcm16, Pcm24, Pcm32, Float32 }
public enum AudioByteOrder { LittleEndian, BigEndian }
public enum AudioChannel { Left, Right }
public sealed record AudioFormat(int SampleRate, AudioSampleType SampleType,
    AudioByteOrder ByteOrder, ImmutableArray<AudioChannel> ChannelOrder);

// Owns an immutable copy. Pooled leases may replace this only with explicit lifetime rules.
public sealed class AudioFrame
{
    public long Sequence { get; }
    public long SamplePosition { get; }
    public AudioFormat Format { get; }
    public ImmutableArray<byte> Data { get; }

    public AudioFrame(long sequence, long samplePosition, AudioFormat format, ReadOnlySpan<byte> data)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentOutOfRangeException.ThrowIfNegative(samplePosition);
        ArgumentNullException.ThrowIfNull(format);
        Sequence = sequence;
        SamplePosition = samplePosition;
        Format = format;
        Data = ImmutableArray.Create(data.ToArray());
    }
}
