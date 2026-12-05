using System.Buffers.Binary;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public static class ControlFrame
{
    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        if (payload.IsEmpty || payload.Length > HelperControlPacket.MaximumBytes)
            throw new InvalidDataException("Invalid control frame length.");
        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)payload.Length);
        await stream.WriteAsync(length, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<ReadOnlyMemory<byte>> ReadAsync(Stream stream, CancellationToken token)
    {
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        if (length is 0 or > HelperControlPacket.MaximumBytes)
            throw new InvalidDataException("Invalid control frame length.");
        byte[] payload = new byte[(int)length]; // Allocate only AFTER rejecting the length.
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        try { _ = HelperControlPacket.Decode(payload); }
        catch (InvalidDataException) { throw new HelperRejectionException(HelperRejectionReason.InvalidControlFrame); }
        return payload;
    }
}
