using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Text;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

// The path is local private application state, never an export/diagnostics path.
// File names contain only a purpose hash; receiver IDs and plaintext secrets are
// absent from persistent envelopes. DPAPI entropy also binds a blob to its ID.
public sealed class WindowsCredentialStore(string directory, IUserSecretProtector protector) : IAtomicCredentialStore
{
    private static ReadOnlySpan<byte> Magic => "RoomFlowCredential1\0"u8;
    private readonly SemaphoreSlim _serial = new(1);
    public async Task SaveAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken)
        => _ = await SaveCoreAsync(receiver, secret, false, cancellationToken).ConfigureAwait(false);
    public Task<bool> SaveIfMissingAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken) =>
        SaveCoreAsync(receiver, secret, true, cancellationToken);
    private async Task<bool> SaveCoreAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, bool createOnly, CancellationToken cancellationToken)
    {
        if (secret.Length is <= 0 or > 16384) throw new ArgumentException("Invalid credential size.", nameof(secret));
        byte[] ownedSecret = secret.ToArray();
        bool written = false;
        try
        {
            await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var owner = AcquireOwner();
                    byte[] purpose = Purpose(receiver);
                    string destination = CredentialPath(purpose);
                    RejectReparseFile(destination);
                    if (createOnly && File.Exists(destination)) return;
                    byte[] clear = EncodeSecret(ownedSecret, purpose);
                    byte[] encrypted;
                    try { encrypted = protector.Protect(clear, purpose); }
                    finally { CryptographicOperations.ZeroMemory(clear); }
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".writing";
                    try
                    {
                        if (encrypted.Length is <= 0 or > 60000) throw new CryptographicException("Invalid protected credential size.");
                        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            stream.Write(Magic);
                            stream.Write(encrypted);
                            stream.Flush(true);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        RejectReparseFile(destination);
                        File.Move(temporary, destination, !createOnly);
                        written = true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(encrypted);
                        if (File.Exists(temporary)) File.Delete(temporary);
                    }
                }, CancellationToken.None).ConfigureAwait(false);
            }
            finally { _serial.Release(); }
            return written;
        }
        finally { CryptographicOperations.ZeroMemory(ownedSecret); }
    }

    public async Task<byte[]?> LoadAsync(ReceiverId receiver, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var owner = AcquireOwner();
                byte[] purpose = Purpose(receiver);
                string path = CredentialPath(purpose);
                RejectReparseFile(path);
                if (!File.Exists(path)) return null;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length <= Magic.Length || stream.Length > 60000 + Magic.Length) throw new CryptographicException("Invalid credential envelope.");
                byte[] envelope = new byte[(int)stream.Length];
                byte[]? secret = null;
                try
                {
                    stream.ReadExactly(envelope);
                    if (!envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new CryptographicException("Invalid credential envelope.");
                    byte[] clear = protector.Unprotect(envelope.AsSpan(Magic.Length), purpose);
                    try { secret = DecodeSecret(clear, purpose); }
                    finally { CryptographicOperations.ZeroMemory(clear); }
                    if (secret.Length is <= 0 or > 16384) throw new CryptographicException("Invalid credential size.");
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] result = secret;
                    secret = null;
                    return result;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(envelope);
                    if (secret is not null) CryptographicOperations.ZeroMemory(secret);
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    public async Task<bool> IsEmptyAsync(CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var owner = AcquireOwner();
                return !Directory.EnumerateFiles(directory, "*.credential", SearchOption.TopDirectoryOnly).Any();
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    private static ReadOnlySpan<byte> SecretMagic => "RoomFlowSecret1\0"u8;
    private static byte[] EncodeSecret(byte[] secret, byte[] purpose)
    {
        int offset = SecretMagic.Length + 32 + 4;
        byte[] clear = new byte[offset + secret.Length + 32];
        SecretMagic.CopyTo(clear); purpose.CopyTo(clear, SecretMagic.Length);
        BinaryPrimitives.WriteInt32LittleEndian(clear.AsSpan(SecretMagic.Length + 32), secret.Length);
        secret.CopyTo(clear, offset);
        SHA256.HashData(clear.AsSpan(0, clear.Length - 32)).CopyTo(clear, clear.Length - 32);
        return clear;
    }
    private static byte[] DecodeSecret(byte[] clear, byte[] purpose)
    {
        int offset = SecretMagic.Length + 32 + 4;
        if (clear.Length < offset + 33 || !clear.AsSpan(0, SecretMagic.Length).SequenceEqual(SecretMagic) ||
            !CryptographicOperations.FixedTimeEquals(clear.AsSpan(SecretMagic.Length, 32), purpose))
            throw new CryptographicException("Invalid protected credential payload.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(clear.AsSpan(SecretMagic.Length + 32));
        if (length is <= 0 or > 16384 || clear.Length != offset + length + 32 ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(clear.AsSpan(0, clear.Length - 32)), clear.AsSpan(clear.Length - 32)))
            throw new CryptographicException("Invalid protected credential integrity.");
        return clear.AsSpan(offset, length).ToArray();
    }

    public async Task DeleteAsync(ReceiverId receiver, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var owner = AcquireOwner();
                string path = CredentialPath(Purpose(receiver));
                RejectReparseFile(path);
                File.Delete(path);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    private string CredentialPath(byte[] purpose) => Path.Combine(Path.GetFullPath(directory), Convert.ToHexString(purpose) + ".credential");
    private static byte[] Purpose(ReceiverId receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiver.Value.Length > 4096) throw new ArgumentException("Invalid receiver identity size.", nameof(receiver));
        return SHA256.HashData(Encoding.UTF8.GetBytes("RoomFlow.CurrentUser.Credential.v1\0" + receiver.Value));
    }
    private FileStream AcquireOwner()
    {
        string path = Path.GetFullPath(directory);
        if (!Path.IsPathFullyQualified(directory) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Credentials require a local state directory.");
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            if (Directory.Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Credential state cannot use a reparse point.");
        Directory.CreateDirectory(path);
        string owner = Path.Combine(path, "credentials.owner");
        RejectReparseFile(owner);
        return new FileStream(owner, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    private static void RejectReparseFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("Credential state must use ordinary local files.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
