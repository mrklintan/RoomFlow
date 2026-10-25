using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Text;

namespace RoomFlow.AirPlay.Discovery;

public sealed record DnsName(ImmutableArray<string> Labels)
{
    public string Key => string.Join('.', Labels.Select(l => Convert.ToHexString(Encoding.UTF8.GetBytes(l.ToLowerInvariant()))));
    public string Value => string.Join('.', Labels.Select(l => l.Replace("\\", "\\\\").Replace(".", "\\."))) + ".";
    public static DnsName ParseConstant(string value) => new(value.TrimEnd('.').Split('.').ToImmutableArray());
}

public enum DnsType : ushort { A = 1, Ptr = 12, Txt = 16, Aaaa = 28, Srv = 33 }
public sealed record DnsQuestion(DnsName Name, DnsType Type);
public sealed record DnsRecord(DnsName Name, DnsType Type, uint Ttl, bool CacheFlush,
    string DataKey, DnsName? Target = null, ushort Port = 0, IPAddress? Address = null,
    ImmutableDictionary<string, string>? Text = null, ImmutableArray<byte> TxtWire = default, ushort Priority = 0, ushort Weight = 0);

/// <summary>Bounded DNS wire reader. DNS compression pointers cannot loop or leave the datagram.</summary>
public static class DnsProtocol
{
    public const int MaximumDatagramBytes = 9000;
    public const int MaximumRecords = 128;
    public const int MaximumTxtBytes = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public static DnsName AirPlay { get; } = DnsName.ParseConstant("_airplay._tcp.local.");
    public static DnsName Raop { get; } = DnsName.ParseConstant("_raop._tcp.local.");

    public static bool TryRead(ReadOnlySpan<byte> packet, out ImmutableArray<DnsRecord> records)
    {
        records = [];
        try
        {
            if (packet.Length is < 12 or > MaximumDatagramBytes) return false;
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
            if ((flags & 0x8000) == 0 || (flags & 0x780f) != 0 || (flags & 0x0200) != 0) return false;
            int questions = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
            int count = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) +
                BinaryPrimitives.ReadUInt16BigEndian(packet[8..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
            if (questions > 32 || count > MaximumRecords) return false;
            int offset = 12;
            for (int i = 0; i < questions; i++) { ReadName(packet, ref offset); Need(packet, offset, 4); offset += 4; }
            var output = ImmutableArray.CreateBuilder<DnsRecord>();
            for (int i = 0; i < count; i++)
            {
                var name = ReadName(packet, ref offset);
                Need(packet, offset, 10);
                var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
                ushort cls = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
                uint ttl = BinaryPrimitives.ReadUInt32BigEndian(packet[(offset + 4)..]);
                int length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 8)..]);
                offset += 10;
                Need(packet, offset, length);
                int end = offset + length;
                if ((cls & 0x7fff) != 1) { offset = end; continue; }
                DnsName? target = null;
                IPAddress? address = null;
                ushort port = 0, priority = 0, weight = 0;
                ImmutableArray<byte> txtWire = [];
                ImmutableDictionary<string, string>? txt = null;
                string key;
                switch (type)
                {
                    case DnsType.Ptr:
                        target = ReadName(packet, ref offset);
                        if (offset != end) return false;
                        key = target.Key;
                        break;
                    case DnsType.Srv:
                        if (length < 7) return false;
                        priority = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
                        weight = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
                        port = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 4)..]);
                        offset += 6;
                        target = ReadName(packet, ref offset);
                        if (offset != end) return false;
                        key = priority + ":" + weight + ":" + port + ":" + target.Key;
                        break;
                    case DnsType.A when length == 4:
                    case DnsType.Aaaa when length == 16:
                        address = new IPAddress(packet.Slice(offset, length));
                        key = address.ToString();
                        break;
                    case DnsType.Txt:
                        if (length > MaximumTxtBytes) return false;
                        txt = ReadTxt(packet.Slice(offset, length));
                        txtWire = packet.Slice(offset, length).ToArray().ToImmutableArray();
                        key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packet.Slice(offset, length)));
                        break;
                    case DnsType.A:
                    case DnsType.Aaaa: return false;
                    default: offset = end; continue;
                }
                output.Add(new(name, type, ttl, (cls & 0x8000) != 0, key, target, port, address, txt, txtWire, priority, weight));
                offset = end;
            }
            records = output.ToImmutable();
            return true;
        }
        catch (FormatException) { return false; }
        catch (DecoderFallbackException) { return false; }
    }

    private static void Need(ReadOnlySpan<byte> packet, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > packet.Length - length) throw new FormatException("Truncated DNS record.");
    }

    private static DnsName ReadName(ReadOnlySpan<byte> packet, ref int offset)
    {
        var labels = ImmutableArray.CreateBuilder<string>();
        int pos = offset, consumed = -1, expandedLength = 1, steps = 0;
        var visited = new HashSet<int>();
        while (true)
        {
            Need(packet, pos, 1);
            if (++steps > 128 || !visited.Add(pos)) throw new FormatException("Invalid DNS compression.");
            byte length = packet[pos++];
            if ((length & 0xc0) == 0xc0)
            {
                Need(packet, pos, 1);
                int pointer = ((length & 0x3f) << 8) | packet[pos++];
                consumed = consumed < 0 ? pos : consumed;
                // RFC compression points to an earlier name. Reject forward references as well as loops.
                if (pointer >= pos - 2) throw new FormatException("Forward compression pointer.");
                pos = pointer;
                continue;
            }
            if ((length & 0xc0) != 0) throw new FormatException("Invalid DNS label.");
            if (length == 0) { offset = consumed < 0 ? pos : consumed; return new(labels.ToImmutable()); }
            expandedLength += length + 1;
            if (expandedLength > 255 || labels.Count >= 127) throw new FormatException("DNS name exceeds limit.");
            Need(packet, pos, length);
            labels.Add(StrictUtf8.GetString(packet.Slice(pos, length)));
            pos += length;
        }
    }

    private static ImmutableDictionary<string, string> ReadTxt(ReadOnlySpan<byte> data)
    {
        var result = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        int offset = 0;
        while (offset < data.Length)
        {
            int length = data[offset++];
            Need(data, offset, length);
            var item = data.Slice(offset, length);
            offset += length;
            if (length == 0) continue;
            int equal = item.IndexOf((byte)'=');
            var keyBytes = equal < 0 ? item : item[..equal];
            if (keyBytes.IsEmpty || keyBytes.Length > 63) throw new FormatException("Invalid TXT key.");
            foreach (byte b in keyBytes) if (b is < 0x20 or > 0x7e) throw new FormatException("Non-ASCII TXT key.");
            string key = Encoding.ASCII.GetString(keyBytes);
            var value = equal < 0 ? ReadOnlySpan<byte>.Empty : item[(equal + 1)..];
            string text;
            try { text = StrictUtf8.GetString(value); }
            catch (DecoderFallbackException) { text = "base64:" + Convert.ToBase64String(value); }
            // DNS-SD duplicate keys: first occurrence wins, without case sensitivity.
            if (!result.ContainsKey(key)) result.Add(key, text);
            if (result.Count > 64) throw new FormatException("Too many TXT keys.");
        }
        return result.ToImmutable();
    }

    public static byte[] Query(IEnumerable<DnsQuestion> questions) => QueryPackets(questions, []).Single();

    public static ImmutableArray<byte[]> QueryPackets(IEnumerable<DnsQuestion> questions, IEnumerable<DnsRecord> knownAnswers)
    {
        var list = questions.Take(32).ToArray();
        using var output = new MemoryStream();
        var header = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)list.Length);
        output.Write(header);
        foreach (var question in list)
        {
            foreach (var label in question.Name.Labels)
            {
                byte[] bytes = StrictUtf8.GetBytes(label);
                if (bytes.Length is < 1 or > 63) throw new ArgumentException("Invalid query label.");
                output.WriteByte((byte)bytes.Length);
                output.Write(bytes);
            }
            output.WriteByte(0);
            output.WriteByte((byte)((ushort)question.Type >> 8));
            output.WriteByte((byte)question.Type);
            output.WriteByte(0); output.WriteByte(1); // IN, multicast response requested.
        }
        if (output.Length > MaximumDatagramBytes) throw new ArgumentException("Query exceeds limit.");
        var packets = ImmutableArray.CreateBuilder<byte[]>();
        int answerCount = 0;
        void Flush(bool more)
        {
            byte[] bytes = output.ToArray();
            if (more) bytes[2] |= 2; // TC: remaining known answers follow (RFC 6762 section 7.2).
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), (ushort)answerCount);
            packets.Add(bytes);
            output.SetLength(0); output.Position = 0; output.Write(new byte[12]); answerCount = 0;
        }
        foreach (var rr in knownAnswers.Take(DiscoveryCache.MaximumCachedRecords))
        {
            byte[] wire = WriteKnownAnswer(rr);
            if (output.Length + wire.Length > MaximumDatagramBytes || answerCount >= MaximumRecords) Flush(true);
            if (wire.Length + 12 > MaximumDatagramBytes) throw new ArgumentException("Known answer exceeds packet limit.");
            output.Write(wire); answerCount++;
        }
        Flush(false);
        return packets.ToImmutable();
    }

    private static byte[] WriteKnownAnswer(DnsRecord r)
    {
        static void Name(Stream stream, DnsName name)
        {
            foreach (string label in name.Labels) { byte[] b = StrictUtf8.GetBytes(label); stream.WriteByte((byte)b.Length); stream.Write(b); }
            stream.WriteByte(0);
        }
        using var data = new MemoryStream();
        switch (r.Type)
        {
            case DnsType.Ptr: Name(data, r.Target!); break;
            case DnsType.Srv:
                byte[] srv = new byte[6];
                BinaryPrimitives.WriteUInt16BigEndian(srv, r.Priority); BinaryPrimitives.WriteUInt16BigEndian(srv.AsSpan(2), r.Weight);
                BinaryPrimitives.WriteUInt16BigEndian(srv.AsSpan(4), r.Port); data.Write(srv); Name(data, r.Target!); break;
            case DnsType.A: case DnsType.Aaaa: data.Write(r.Address!.GetAddressBytes()); break;
            case DnsType.Txt:
                if (!r.TxtWire.IsDefaultOrEmpty) data.Write(r.TxtWire.AsSpan());
                else if (r.Text is not null) foreach (var pair in r.Text)
                { byte[] b = StrictUtf8.GetBytes(pair.Key + "=" + pair.Value); if (b.Length > 255) throw new ArgumentException("TXT item exceeds limit."); data.WriteByte((byte)b.Length); data.Write(b); }
                break;
            default: throw new ArgumentException("Unsupported known answer type.");
        }
        using var record = new MemoryStream(); Name(record, r.Name);
        byte[] header = new byte[10]; BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)r.Type);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), 1); // Never cache-flush in a query known answer.
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), r.Ttl);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), checked((ushort)data.Length));
        record.Write(header); data.Position = 0; data.CopyTo(record); return record.ToArray();
    }
}
