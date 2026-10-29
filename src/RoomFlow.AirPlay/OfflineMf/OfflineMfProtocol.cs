using System.Buffers.Binary;
using System.Security.Cryptography;

namespace RoomFlow.AirPlay.OfflineMf;

public enum OfflineMfKind : uint { Hello = 1, OfflineMf = 2, Ready = 3, Completed = 4, Stop = 5, Stopped = 6, InertProceed = 7 }
public sealed class OfflineMfBudget
{
    public long ArmedAt { get; }
    public long Frequency { get; }
    public long WorkDue { get; }
    private long _firstStop;
    public long FirstStop => Volatile.Read(ref _firstStop);
    public OfflineMfBudget(long armedAt, long frequency)
    {
        if (armedAt <= 0 || frequency is <= 0 or > 10_000_000_000) throw new ArgumentOutOfRangeException(nameof(frequency));
        ArmedAt = armedAt; Frequency = frequency; WorkDue = checked(armedAt + 20 * frequency);
    }
    public void Stop(long now)
    {
        if (now < ArmedAt) throw new ArgumentOutOfRangeException(nameof(now));
        Interlocked.CompareExchange(ref _firstStop, now, 0);
    }
    public TimeSpan RemainingReap(long now)
    {
        long first = FirstStop;
        return first == 0 || now < first ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Max(0, 3 - (now - first) / (double)Frequency));
    }
}
public sealed record OfflineMfBinding(int ChildPid, long ChildCreated, int ParentPid, long ParentCreated,
    Guid Generation, string Nonce, string Source, string Manifest, string InputHash, long WorkDue, long Frequency, int InputBytes)
{
    public const int PacketBytes = 192;
    public byte[] Encode(OfflineMfKind kind) => EncodeCore(kind, false);
    internal byte[] Bootstrap() => EncodeCore(0, true);
    private byte[] EncodeCore(OfflineMfKind kind, bool bootstrap)
    {
        Validate(bootstrap);
        if (!bootstrap && !Enum.IsDefined(kind)) throw Invalid();
        var bytes = new byte[PacketBytes]; "RFMF0001"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)kind);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 1); // OfflineMf only; never Inspect or streaming.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), ChildPid);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(20), ChildCreated);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), ParentPid);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32), ParentCreated);
        Generation.TryWriteBytes(bytes.AsSpan(40, 16));
        Convert.FromHexString(Nonce).CopyTo(bytes, 56); Convert.FromHexString(Source).CopyTo(bytes, 88);
        Convert.FromHexString(Manifest).CopyTo(bytes, 108); Convert.FromHexString(InputHash).CopyTo(bytes, 140);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(172), WorkDue);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(180), Frequency);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(188), InputBytes);
        return bytes;
    }
    public static (OfflineMfKind Kind, OfflineMfBinding Binding) Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != PacketBytes || !bytes[..8].SequenceEqual("RFMF0001"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]) != 1) throw Invalid();
        var kind = (OfflineMfKind)BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if (!Enum.IsDefined(kind)) throw Invalid();
        var value = new OfflineMfBinding(BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]), BinaryPrimitives.ReadInt64LittleEndian(bytes[20..]),
            BinaryPrimitives.ReadInt32LittleEndian(bytes[28..]), BinaryPrimitives.ReadInt64LittleEndian(bytes[32..]), new Guid(bytes.Slice(40, 16)),
            Convert.ToHexString(bytes.Slice(56, 32)), Convert.ToHexString(bytes.Slice(88, 20)), Convert.ToHexString(bytes.Slice(108, 32)),
            Convert.ToHexString(bytes.Slice(140, 32)), BinaryPrimitives.ReadInt64LittleEndian(bytes[172..]),
            BinaryPrimitives.ReadInt64LittleEndian(bytes[180..]), BinaryPrimitives.ReadInt32LittleEndian(bytes[188..]));
        value.Validate(false); return (kind, value);
    }
    private void Validate(bool bootstrap)
    {
        static bool Hex(string s, int length) => s.Length == length && s.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
        if ((bootstrap ? ChildPid != 0 || ChildCreated != 0 : ChildPid <= 0 || ChildCreated <= 0) || ParentPid <= 0 || ParentCreated <= 0 ||
            Generation == Guid.Empty || !Hex(Nonce, 64) || Nonce.All(c => c == '0') || !Hex(Source, 40) || !Hex(Manifest, 64) || !Hex(InputHash, 64) ||
            Frequency is <= 0 or > 10_000_000_000 || WorkDue <= 0 || InputBytes <= 0 || InputBytes > OfflinePcmWindow.MaximumInputBytes || InputBytes % 4096 != 0) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("Offline MF binding rejected.");
}

// Pure single-use admission. Any invalid/stale/replayed command poisons this instance.
public sealed class OfflineMfAdmission(OfflineMfBinding expected)
{
    private int _state;
    public bool Poisoned => Volatile.Read(ref _state) == 3;
    public void Hello(OfflineMfBinding actual, long now) => Move(0, 1, actual, now);
    public void Permit(OfflineMfKind kind, OfflineMfBinding actual, long now)
    {
        if (kind != OfflineMfKind.OfflineMf) { Interlocked.Exchange(ref _state, 3); throw new InvalidDataException("Offline MF mode rejected."); }
        Move(1, 2, actual, now);
    }
    private void Move(int from, int to, OfflineMfBinding actual, long now)
    {
        if (actual != expected || now <= 0 || now >= expected.WorkDue || expected.WorkDue - now > 20 * expected.Frequency ||
            Interlocked.CompareExchange(ref _state, to, from) != from)
        { Interlocked.Exchange(ref _state, 3); throw new InvalidDataException("Offline MF admission rejected."); }
    }
    public void Cancel() => Interlocked.Exchange(ref _state, 3);
}

// Each wire frame is <=64KiB including its 24-byte header. At most eight frames are outstanding.
public sealed class OfflinePcmWindow
{
    public const int HeaderBytes = 24, MaximumPayload = 15 * 4096, Capacity = 8, MaximumInputBytes = Capacity * MaximumPayload;
    private ulong _next, _ack, _origin;
    private int _bytes;
    private bool _ended;
    public bool Poisoned { get; private set; }
    public byte[] Queue(ReadOnlySpan<byte> pcm, int rate = 44100, int channels = 2, int bits = 16)
    {
        if (Poisoned || _ended || rate != 44100 || channels != 2 || bits != 16 || pcm.IsEmpty || pcm.Length > MaximumPayload || pcm.Length % 4096 != 0 ||
            _next >= Capacity || _next - _ack >= Capacity || _bytes + pcm.Length > MaximumInputBytes)
        { Poisoned = true; throw new InvalidDataException("Offline PCM capacity/format rejected."); }
        byte[] result = new byte[HeaderBytes + pcm.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(result, _next++);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(8), _origin);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(16), pcm.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(20), 0xAC440210); // 44100/stereo/S16LE contract identifier.
        pcm.CopyTo(result.AsSpan(HeaderBytes)); _origin += (ulong)pcm.Length / 4; _bytes += pcm.Length;
        return result;
    }
    public void Acknowledge(ulong sequence)
    {
        if (Poisoned || _ended || sequence != _ack || _ack >= _next) { Poisoned = true; throw new InvalidDataException("Offline PCM acknowledgement rejected."); }
        _ack++;
    }
    public byte[] End()
    {
        if (Poisoned || _ended || _next != _ack || _bytes == 0) { Poisoned = true; throw new InvalidDataException("Offline PCM is incomplete."); }
        _ended = true;
        byte[] end = new byte[HeaderBytes]; BinaryPrimitives.WriteUInt64LittleEndian(end, _next);
        BinaryPrimitives.WriteUInt64LittleEndian(end.AsSpan(8), _origin); BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(20), 0xAC440210); return end;
    }
    public void UncertainSubmission() => Poisoned = true; // No retry after partial/unknown acceptance.
}

public static class OfflineMfInput
{
    public const string ExpectedSha256 = "2EBD3E269259F48B0F6D133BF4577D6DCED173B32874AAC03BBE8739A1B4C025";
    // Deterministic, low-amplitude, different band-limited sequences. Never capture/read private audio.
    public static byte[] Create()
    {
        byte[] input = new byte[8 * OfflinePcmWindow.MaximumPayload]; uint left = 0x13579BDF, right = 0x2468ACE1;
        int l = 0, r = 0;
        for (int i = 0; i < input.Length; i += 4)
        {
            left ^= left << 13; left ^= left >> 17; left ^= left << 5;
            right ^= right << 13; right ^= right >> 17; right ^= right << 5;
            l = (7 * l + ((left & 1) == 0 ? -6000 : 6000)) / 8;
            r = (7 * r + ((right & 1) == 0 ? -6000 : 6000)) / 8;
            BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(i), (short)l);
            BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(i + 2), (short)r);
        }
        // Silence and distinct isolated impulses expose priming, tails and channel routing.
        input.AsSpan(0, 4096).Clear();
        input.AsSpan(32768 * 4, 2048 * 4).Clear();
        input.AsSpan(1024 * 4, 2048 * 4).Clear();
        BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(1024 * 4), 6000);
        BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(2048 * 4 + 2), -6000);
        return input;
    }
    public static string Hash(ReadOnlySpan<byte> pcm) => Convert.ToHexString(SHA256.HashData(pcm));
}
