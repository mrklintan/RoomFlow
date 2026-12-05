namespace RoomFlow.AirPlay.OfflineMf;

public static class OfflineMfClientFirstAdmission
{
    // Public fixed-size discriminators, without credentials or authority. Both clients write first.
    public static ReadOnlySpan<byte> ControlPrefix => "RFMF-C01"u8;
    public static ReadOnlySpan<byte> DataPrefix => "RFMF-D01"u8;

    public static async Task ReadThenVerifyPeersAsync(Stream control, Stream data, Action verifyPeers, CancellationToken token)
    {
        await ReadAsync(control, ControlPrefix.ToArray(), token).ConfigureAwait(false);
        await ReadAsync(data, DataPrefix.ToArray(), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        verifyPeers(); // Both last client messages have been read before either SID impersonation.
    }

    private static async Task ReadAsync(Stream stream, byte[] prefix, CancellationToken token)
    {
        byte[] bytes = new byte[8];
        try { await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false); }
        catch (EndOfStreamException e) { throw new InvalidDataException("Offline MF admission prefix truncated.", e); }
        if (!bytes.AsSpan().SequenceEqual(prefix)) throw new InvalidDataException("Offline MF admission prefix rejected.");
    }
}
