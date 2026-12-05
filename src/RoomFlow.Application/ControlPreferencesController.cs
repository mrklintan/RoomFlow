using RoomFlow.Core;
namespace RoomFlow.Application;

// One immutable current snapshot and one writer: rapid sliders coalesce to the
// latest settings, never an unbounded queue. This service has no session API.
public sealed class ControlPreferencesController(IControlPreferencesStore store)
{
    private readonly object _gate=new();
    private ControlPreferences _current=ControlPreferences.Default;
    private long _revision,_savedRevision;
    private Task? _writer;
    private bool _initialized;
    private string? _notice;
    public bool HasUnwrittenChanges {get{lock(_gate)return _revision>_savedRevision;}}
    public string? Notice {get{lock(_gate)return _notice;}}
    public int MasterVolume {get{lock(_gate)return _current.MasterVolume;}}
    public RoomControlPreference For(ReceiverId receiver){lock(_gate)return _current.For(receiver);}
    public async Task InitializeAsync(CancellationToken token=default)
    {
        var loaded=await store.LoadAsync(token).ConfigureAwait(false);
        lock(_gate){if(_initialized)throw new InvalidOperationException("Preferences are already initialized.");_current=loaded.Preferences;_notice=loaded.Notice;_initialized=true;}
    }
    public void SetMaster(int volume)
    {
        lock(_gate){RequireInitialized();if(volume==_current.MasterVolume)return;_current=new(volume,_current.Rooms);Changed();}
    }
    public void SetRoom(ReceiverId receiver,RoomControlPreference preference)
    {
        lock(_gate)
        {
            RequireInitialized();if(_current.For(receiver)==preference)return;
            string key=ControlPreferences.Key(receiver);
            if(!_current.Rooms.ContainsKey(key)&&_current.Rooms.Count>=512){_notice="The saved-room capacity is full. These controls remain active for this run.";return;}
            _current=new(_current.MasterVolume,preference==RoomControlPreference.Default?_current.Rooms.Remove(key):_current.Rooms.SetItem(key,preference));Changed();
        }
    }
    private void RequireInitialized(){if(!_initialized)throw new InvalidOperationException("Load controls before editing them.");}
    private void Changed(){_revision++;_writer??=Task.Run(WriteLoopAsync);}
    private async Task WriteLoopAsync()
    {
        while(true)
        {
            ControlPreferences snapshot;long revision;
            lock(_gate){snapshot=_current;revision=_revision;}
            try{await store.SaveAsync(snapshot,CancellationToken.None).ConfigureAwait(false);}
            catch(Exception)
            {lock(_gate){_notice="Room controls could not be saved. Current changes remain active for this run.";_writer=null;}return;}
            lock(_gate){_savedRevision=revision;_notice=null;if(_revision==revision){_writer=null;return;}}
        }
    }
    public Task FlushAsync(CancellationToken token=default)
    {
        lock(_gate){RequireInitialized();if(_revision>_savedRevision)_writer??=Task.Run(WriteLoopAsync);return (_writer??Task.CompletedTask).WaitAsync(token);}
    }
}
