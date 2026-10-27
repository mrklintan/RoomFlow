using System.Security.Cryptography;

namespace RoomFlow.AirPlay.Containment;

// Shared by both proof CLIs. Nonempty content is a durable, default-deny quarantine,
// including after process death. There is deliberately no reopen/reset/recovery operation.
public sealed class ContainmentExecutionLock : IDisposable
{
    private readonly FileStream _file;
    private byte[]? _owner;
    private bool _disposed;
    private ContainmentExecutionLock(FileStream file) => _file = file;

    public static ContainmentExecutionLock Acquire(string path)
    {
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (file.Length != 0) throw new IOException("Previous execution cleanup is unconfirmed; separately reviewed recovery required.");
            return new(file);
        }
        catch { file.Dispose(); throw; }
    }

    // Persist BEFORE any child/native ownership can be created. Dispose never clears it.
    public void QuarantineBeforeCreation()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owner is not null || _file.Length != 0) throw new InvalidOperationException("Execution already armed/quarantined.");
        _owner = RandomNumberGenerator.GetBytes(32);
        _file.Position = 0; _file.Write(_owner); _file.Flush(flushToDisk: true);
    }

    // Only the live owning scope can confirm its own already-proven native cleanup.
    public void ConfirmOwnedCleanup()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owner is null || _file.Length != _owner.Length) throw new InvalidOperationException("No matching execution owner.");
        byte[] actual = new byte[_owner.Length]; _file.Position = 0; _file.ReadExactly(actual);
        if (!CryptographicOperations.FixedTimeEquals(actual, _owner)) throw new IOException("Execution ownership changed.");
        _file.SetLength(0); _file.Flush(flushToDisk: true); _owner = null;
    }

    public void Dispose() { if (_disposed) return; _disposed = true; _file.Dispose(); }
}
