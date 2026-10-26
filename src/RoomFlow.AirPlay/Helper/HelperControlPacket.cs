using System.Text.Json;

namespace RoomFlow.AirPlay.Helper;

// Pre-native inspection only. There is deliberately no activation or audio opcode.
public enum HelperControlKind { Hello, Inspect, Inspected }

public sealed record HelperControlPacket(Guid SessionId, long RequestId, int ProcessId, HelperControlKind Kind)
{
    public const int Version = 1;
    public const int MaximumBytes = 4096;

    public byte[] Encode()
    {
        Validate();
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = Version, sessionId = SessionId, requestId = RequestId,
            processId = ProcessId, kind = Kind.ToString()
        });
    }

    public static HelperControlPacket Decode(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length > MaximumBytes) throw Invalid();
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (property.Name is not ("version" or "sessionId" or "requestId" or "processId" or "kind") ||
                    !keys.Add(property.Name)) throw Invalid();
            }
            if (keys.Count != 5 || root.GetProperty("version").GetInt32() != Version) throw Invalid();
            string? kindText = root.GetProperty("kind").GetString();
            // Enum.TryParse alone also accepts numbers; the wire vocabulary is exact.
            var kind = kindText switch
            {
                "Hello" => HelperControlKind.Hello,
                "Inspect" => HelperControlKind.Inspect,
                "Inspected" => HelperControlKind.Inspected,
                _ => throw Invalid()
            };
            var packet = new HelperControlPacket(root.GetProperty("sessionId").GetGuid(),
                root.GetProperty("requestId").GetInt64(), root.GetProperty("processId").GetInt32(), kind);
            packet.Validate();
            return packet;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            // Never echo untrusted payloads, JSON paths, credentials or receiver data.
            throw Invalid();
        }
    }

    private void Validate()
    {
        if (SessionId == Guid.Empty || RequestId <= 0 || ProcessId <= 0 || !Enum.IsDefined(Kind)) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Invalid helper control packet.");
}
