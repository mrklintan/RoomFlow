using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using RoomFlow.Core;
namespace RoomFlow.Application;

// Private local controls only; no selected/connected flags, names, addresses,
// credentials or journal data. Hash keys preserve stable identity across renames.
public sealed class JsonControlPreferencesStore(string directory):IControlPreferencesStore
{
    private const int MaximumBytes=131072;
    private readonly SemaphoreSlim _serial=new(1);
    private string? _expectedHash;
    private bool _loaded,_backup;
    private InvalidSizeStamp? _invalidSize;
    private sealed record InvalidSizeStamp(long Length,long CreatedTicks,long ModifiedTicks);
    private string PathName=>Path.Combine(directory,"controls-v1.json");
    public async Task<ControlPreferencesLoad> LoadAsync(CancellationToken token)
    {
        await _serial.WaitAsync(token).ConfigureAwait(false);
        try{return await Task.Run(()=>
        {
            try
            {
                using var owner=Acquire();_loaded=true;
                if(!File.Exists(PathName)){_expectedHash=null;return new ControlPreferencesLoad(ControlPreferences.Default);}
                byte[] bytes;
                try{bytes=Read();}
                catch(InvalidDataException)
                {
                    // Empty/truncated/oversized state is not a startup failure.
                    // Keep only metadata for an unreadable-size original; never
                    // hash/copy unbounded bytes. Explicit new controls may move
                    // that exact ordinary original aside atomically before save.
                    _invalidSize=ReadInvalidSizeStamp();_expectedHash=null;_backup=true;
                    return new ControlPreferencesLoad(ControlPreferences.Default,"Saved controls had an invalid size. Defaults are shown; the original file is preserved until you save new controls.");
                }
                _invalidSize=null;_expectedHash=Convert.ToHexString(SHA256.HashData(bytes));
                try{return new ControlPreferencesLoad(Parse(bytes));}
                catch(Exception error)when(error is JsonException or ArgumentException or InvalidDataException or InvalidOperationException or FormatException or OverflowException)
                {_backup=true;return new ControlPreferencesLoad(ControlPreferences.Default,"Saved controls were invalid. Defaults are shown; the original file will be preserved when you save new controls.");}
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {return new ControlPreferencesLoad(ControlPreferences.Default,"Saved controls could not be read. Defaults are shown for this run.");}
        },token).ConfigureAwait(false);}
        finally{_serial.Release();}
    }
    public async Task SaveAsync(ControlPreferences preferences,CancellationToken token)
    {
        await _serial.WaitAsync(token).ConfigureAwait(false);
        try{await Task.Run(()=>
        {
            token.ThrowIfCancellationRequested();using var owner=Acquire();
            if(!_loaded)throw new IOException("Load the original control state before saving.");
            if(_invalidSize is not null)
            {
                if(ReadInvalidSizeStamp()!=_invalidSize)throw new IOException("Control state changed outside this owner.");
            }
            else
            {
                string? actual=File.Exists(PathName)?Convert.ToHexString(SHA256.HashData(Read())):null;
                if(actual!=_expectedHash)throw new IOException("Control state changed outside this owner.");
            }
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,masterVolume=preferences.MasterVolume,rooms=preferences.Rooms.OrderBy(pair=>pair.Key,StringComparer.Ordinal).Select(pair=>new{key=pair.Key,individualVolume=pair.Value.IndividualVolume,delayMilliseconds=pair.Value.DelayMilliseconds})});
            if(bytes.Length>MaximumBytes)throw new InvalidDataException("Control state capacity exceeded.");
            string temporary=PathName+"."+Guid.NewGuid().ToString("N")+".writing";
            try
            {
                using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}
                token.ThrowIfCancellationRequested();RejectFile(PathName);
                bool overwrite=true;
                if(_backup&&File.Exists(PathName))
                {
                    string backup=Path.Combine(directory,"controls-invalid-"+Guid.NewGuid().ToString("N")+".json");
                    if(_invalidSize is not null)
                    {
                        if(ReadInvalidSizeStamp()!=_invalidSize)throw new IOException("Control state changed outside this owner.");
                        File.Move(PathName,backup,false);_invalidSize=null;_expectedHash=null;
                        overwrite=false; // Never overwrite an external replacement after the move.
                    }
                    else File.Copy(PathName,backup,false);
                    _backup=false;
                }
                File.Move(temporary,PathName,overwrite);_expectedHash=Convert.ToHexString(SHA256.HashData(bytes));
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        },CancellationToken.None).ConfigureAwait(false);}
        finally{_serial.Release();}
    }
    private InvalidSizeStamp ReadInvalidSizeStamp()
    {
        RejectFile(PathName);var file=new FileInfo(PathName);
        if(!file.Exists||file.Length is >0 and <=MaximumBytes)throw new IOException("Control state changed while invalid-size recovery was pending.");
        return new(file.Length,file.CreationTimeUtc.Ticks,file.LastWriteTimeUtc.Ticks);
    }
    private byte[] Read()
    {
        RejectFile(PathName);using var file=new FileStream(PathName,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <=0 or >MaximumBytes)throw new InvalidDataException("Control state size is invalid.");
        byte[] bytes=new byte[(int)file.Length];file.ReadExactly(bytes);return bytes;
    }
    private FileStream Acquire()
    {
        if(!Path.IsPathFullyQualified(directory)||directory.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Controls require local application state.");
        for(string? part=directory;part is not null;part=Path.GetDirectoryName(part))if(Directory.Exists(part)&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("Control state cannot use reparse paths.");
        Directory.CreateDirectory(directory);string path=Path.Combine(directory,"controls-v1.owner");RejectFile(path);return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    private static void RejectFile(string path){if(File.Exists(path)&&(File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException("Control state requires ordinary files.");}
    private static ControlPreferences Parse(byte[] bytes)
    {
        using var document=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=5});var root=document.RootElement;Fields(root,["schema","masterVolume","rooms"]);
        if(root.GetProperty("schema").GetInt32()!=1||root.GetProperty("rooms").ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
        var rooms=ImmutableDictionary.CreateBuilder<string,RoomControlPreference>(StringComparer.Ordinal);
        foreach(var room in root.GetProperty("rooms").EnumerateArray())
        {
            Fields(room,["key","individualVolume","delayMilliseconds"]);string key=room.GetProperty("key").GetString()??throw new InvalidDataException();
            if(rooms.Count>=512||!rooms.TryAdd(key,new(room.GetProperty("individualVolume").GetInt32(),room.GetProperty("delayMilliseconds").GetInt32())))throw new InvalidDataException();
        }
        return new(root.GetProperty("masterVolume").GetInt32(),rooms.ToImmutable());
    }
    private static void Fields(JsonElement value,string[] expected)
    {
        if(value.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();var keys=value.EnumerateObject().Select(property=>property.Name).ToArray();
        if(keys.Length!=expected.Length||keys.Distinct(StringComparer.Ordinal).Count()!=keys.Length||!keys.ToHashSet(StringComparer.Ordinal).SetEquals(expected))throw new InvalidDataException();
    }
}
