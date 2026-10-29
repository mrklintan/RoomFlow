using System.Diagnostics;
using System.Security.Cryptography;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.OfflineMf;

public sealed record OfflineMfStopReceipt(long SentAt, long StoppedAt, InertProcessIdentity Child,
    InertProcessIdentity Owner, string BindingSha256, string PacketSha256);

// Shared actual control exchange and pure fake-stream tests. No data pipe or native API dependency.
public static class OfflineMfStopExchange
{
    public static bool Required(OfflineMfCase value) => value is OfflineMfCase.Codec or OfflineMfCase.CleanPrePermit or
        OfflineMfCase.StalledData or OfflineMfCase.Cancellation or OfflineMfCase.RetainedDescendant or OfflineMfCase.UncertainCleanup;

    public static async Task<OfflineMfStopReceipt> ExchangeAsync(Stream control, OfflineMfBinding expected, long firstStop,
        Action<long> sent, CancellationToken token, Func<long>? now = null)
    {
        now ??= Stopwatch.GetTimestamp;
        void CheckTime(long tick)
        {
            if (firstStop <= 0 || tick < firstStop || tick - firstStop >= 3 * expected.Frequency)
                throw new InvalidDataException("Stop exchange exceeded original reap clock.");
        }
        long start = now(); CheckTime(start);
        await control.WriteAsync(expected.Encode(OfflineMfKind.Stop), token).ConfigureAwait(false);
        long sentAt = now(); CheckTime(sentAt); sent(sentAt);
        byte[] packet = new byte[OfflineMfBinding.PacketBytes];
        await control.ReadExactlyAsync(packet, token).ConfigureAwait(false);
        long stoppedAt = now(); CheckTime(stoppedAt);
        var decoded = OfflineMfBinding.Decode(packet);
        if (decoded.Kind != OfflineMfKind.Stopped || decoded.Binding != expected) throw new InvalidDataException("Stop acknowledgement rejected.");
        return new(sentAt, stoppedAt, new(expected.ChildPid, expected.ChildCreated), new(expected.ParentPid, expected.ParentCreated),
            Convert.ToHexString(SHA256.HashData(expected.Encode(OfflineMfKind.Hello))), Convert.ToHexString(SHA256.HashData(packet)));
    }
}
