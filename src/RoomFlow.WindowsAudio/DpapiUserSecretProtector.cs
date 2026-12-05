using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RoomFlow.WindowsAudio;

public interface IUserSecretProtector
{
    byte[] Protect(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> purpose);
    byte[] Unprotect(ReadOnlySpan<byte> protectedSecret, ReadOnlySpan<byte> purpose);
}

// No CRYPTPROTECT_LOCAL_MACHINE. DPAPI protection is scoped to the current user;
// UI prompts are forbidden so a background session cannot block on a credential UI.
public sealed class DpapiUserSecretProtector : IUserSecretProtector
{
    public byte[] Protect(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> purpose) => Transform(secret, purpose, true);
    public byte[] Unprotect(ReadOnlySpan<byte> protectedSecret, ReadOnlySpan<byte> purpose) => Transform(protectedSecret, purpose, false);

    private static byte[] Transform(ReadOnlySpan<byte> value, ReadOnlySpan<byte> purpose, bool protect)
    {
        if (value.Length is <= 0 or > 65536 || purpose.Length is <= 0 or > 4096)
            throw new ArgumentException("Invalid protected secret size.");
        using var input = new SecretBlob(value);
        using var entropy = new SecretBlob(purpose);
        Blob output = default;
        nint description = 0;
        try
        {
            Blob inputBlob = input.Value, entropyBlob = entropy.Value;
            bool success = protect
                ? CryptProtectData(ref inputBlob, null, ref entropyBlob, 0, 0, 1, out output)
                : CryptUnprotectData(ref inputBlob, out description, ref entropyBlob, 0, 0, 1, out output);
            if (!success) throw new CryptographicException("Current-user credential protection failed.", new Win32Exception(Marshal.GetLastWin32Error()));
            if (output.Size is <= 0 or > 65536 || output.Data == 0) throw new CryptographicException("Invalid protected credential response.");
            byte[] result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.Data != 0)
            {
                if (output.Size is > 0 and <= 65536) Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                _ = LocalFree(output.Data);
            }
            if (description != 0) _ = LocalFree(description);
        }
    }

    private sealed class SecretBlob : IDisposable
    {
        public Blob Value { get; }
        public SecretBlob(ReadOnlySpan<byte> data)
        {
            byte[] copy = data.ToArray();
            nint memory = Marshal.AllocHGlobal(copy.Length);
            try { Marshal.Copy(copy, 0, memory, copy.Length); Value = new(copy.Length, memory); }
            catch { Marshal.FreeHGlobal(memory); throw; }
            finally { CryptographicOperations.ZeroMemory(copy); }
        }
        public void Dispose()
        {
            Marshal.Copy(new byte[Value.Size], 0, Value.Data, Value.Size);
            Marshal.FreeHGlobal(Value.Data);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blob(int size, nint data)
    {
        public int Size = size;
        public nint Data = data;
    }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, out nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
