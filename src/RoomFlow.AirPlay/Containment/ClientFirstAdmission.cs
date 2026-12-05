using System.Text;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public static class ClientFirstAdmission
{
    // Public, fixed-size protocol discriminator. No nonce/credential or variable allocation.
    private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("RoomFlow-P03-admission/1\n");

    public static async Task SendAsync(Stream client, CancellationToken token)
    {
        await client.WriteAsync(Prefix, token).ConfigureAwait(false);
        await client.FlushAsync(token).ConfigureAwait(false);
    }

    // The callback must perform the real SID check and must propagate any failure.
    // Caller verifies OS PID/session first; no Hello/nonce is sent until this returns.
    public static async Task ReadThenVerifySidAsync(Stream server, Action verifySid, CancellationToken token)
    {
        byte[] bytes = new byte[Prefix.Length];
        try { await server.ReadExactlyAsync(bytes, token).ConfigureAwait(false); }
        catch (EndOfStreamException) { throw new HelperRejectionException(HelperRejectionReason.AdmissionPrefixInvalid); }
        if (!bytes.AsSpan().SequenceEqual(Prefix)) throw new HelperRejectionException(HelperRejectionReason.AdmissionPrefixInvalid);
        token.ThrowIfCancellationRequested();
        verifySid(); // Impersonation is legal only after the successful CLIENT-originated read.
    }
}
