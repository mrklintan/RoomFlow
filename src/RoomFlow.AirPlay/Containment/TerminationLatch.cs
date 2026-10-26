using System.IO.MemoryMappedFiles;

namespace RoomFlow.AirPlay.Containment;

// File-backed monotonic 64-bit latch, not a Job/event owner handle. Parent publishes
// BEFORE every termination API. Observer reads before AND after owner death; never reset.
public sealed class TerminationLatch : IDisposable
{
    private readonly FileStream _file;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly bool _writable;
    private readonly object _sync = new();
    public TerminationLatch(string path, bool create)
    {
        _writable = create;
        _file = new FileStream(path, create ? FileMode.CreateNew : FileMode.Open,
            create ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
        MemoryMappedFile? map = null;
        try
        {
            if (create) _file.SetLength(8);
            if (_file.Length != 8) throw new InvalidDataException("Invalid termination latch length.");
            var access = create ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read;
            map = MemoryMappedFile.CreateFromFile(_file, null, 8, access, HandleInheritability.None, true);
            _view = map.CreateViewAccessor(0, 8, access); _map = map;
        }
        catch { map?.Dispose(); _file.Dispose(); throw; }
    }
    public long Read() { lock (_sync) { Thread.MemoryBarrier(); return _view.ReadInt64(0); } }
    public void Mark(long timestamp)
    {
        if (!_writable || timestamp <= 0) throw new InvalidOperationException("Only the owner marks termination.");
        lock (_sync) { if (_view.ReadInt64(0) == 0) _view.Write(0, timestamp); Thread.MemoryBarrier(); }
    }
    public void Dispose() { _view.Dispose(); _map.Dispose(); _file.Dispose(); }
}
