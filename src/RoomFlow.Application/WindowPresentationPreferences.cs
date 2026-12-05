using System.Security.Cryptography;
using System.Text.Json;
namespace RoomFlow.Application;
public interface IWindowPresentationStore
{
 Task<bool> LoadAsync();
 Task SaveAsync(bool maximized);
}
// Two presentation states only. Minimized/tray is never persisted. All caller
// waits are bounded; failed/late IO cannot overwrite the current visible mode.
public sealed class WindowPresentationPreferences(IWindowPresentationStore store,TimeSpan? ioDeadline=null)
{
 private readonly object _gate=new();private bool _maximized,_initialized,_canSave;private long _revision,_saved;private Task? _writer;private string? _notice;
 private TimeSpan Deadline=>ioDeadline??TimeSpan.FromSeconds(1);
 public bool Maximized{get{lock(_gate)return _maximized;}}
 public string? Notice{get{lock(_gate)return _notice;}}
 public async Task InitializeAsync()
 {
  Task<bool>? read=null;bool mode=false,loaded=false;
  try{read=store.LoadAsync();mode=await read.WaitAsync(Deadline).ConfigureAwait(false);loaded=true;}catch(Exception){if(read is not null)_=read.ContinueWith(task=>{_=task.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);}
  lock(_gate){if(_initialized)throw new InvalidOperationException("Window presentation already loaded.");_initialized=true;_canSave=loaded;_maximized=mode;if(!loaded)_notice="Window mode could not be loaded. Normal mode is used for this run.";}
 }
 public void RecordVisibleMode(bool maximized)
 {
  lock(_gate){if(!_initialized)throw new InvalidOperationException("Load window presentation first.");if(_maximized==maximized)return;_maximized=maximized;_revision++;if(_canSave)_writer??=Task.Run(WriteLoopAsync);}
 }
 private async Task WriteLoopAsync()
 {
  while(true){bool mode;long revision;lock(_gate){mode=_maximized;revision=_revision;}
   try{await store.SaveAsync(mode).ConfigureAwait(false);}catch(Exception){lock(_gate){_notice="Window mode could not be saved. This window remains usable.";_writer=null;}return;}
   lock(_gate){_saved=revision;_notice=null;if(_saved==_revision){_writer=null;return;}}
  }
 }
 public async Task FlushAsync()
 {
  Task wait;lock(_gate){if(_canSave&&_revision>_saved)_writer??=Task.Run(WriteLoopAsync);wait=_writer??Task.CompletedTask;}
  try{await wait.WaitAsync(Deadline).ConfigureAwait(false);}catch(Exception){lock(_gate)_notice="Window mode could not finish saving before exit.";}
 }
}
public sealed class JsonWindowPresentationStore(string directory):IWindowPresentationStore
{
 private string PathName=>Path.Combine(directory,"window-mode-v1.json");private string? _expectedHash;private bool _loaded;
 public Task<bool> LoadAsync()=>Task.Run(()=>{Check();if(!File.Exists(PathName)){_loaded=true;return false;}byte[] bytes=Read();using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=2});var root=doc.RootElement;
  if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();var fields=root.EnumerateObject().Select(value=>value.Name).ToArray();if(fields.Length!=2||fields.Distinct(StringComparer.Ordinal).Count()!=2||!fields.Contains("schema")||!fields.Contains("maximized")||root.GetProperty("schema").GetInt32()!=1)throw new InvalidDataException();bool mode=root.GetProperty("maximized").GetBoolean();_expectedHash=Convert.ToHexString(SHA256.HashData(bytes));_loaded=true;return mode;});
 public Task SaveAsync(bool maximized)=>Task.Run(()=>{
  Check();if(!_loaded)throw new IOException("Window state was not established.");Directory.CreateDirectory(directory);string owner=Path.Combine(directory,"window-mode-v1.owner");Ordinary(owner);using var lease=new FileStream(owner,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
  string? current=File.Exists(PathName)?Convert.ToHexString(SHA256.HashData(Read())):null;if(current!=_expectedHash)throw new IOException("Window mode changed outside this owner.");byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,maximized});string temp=PathName+"."+Guid.NewGuid().ToString("N")+".writing";
  try{using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}Ordinary(PathName);File.Move(temp,PathName,true);_expectedHash=Convert.ToHexString(SHA256.HashData(bytes));}finally{if(File.Exists(temp))File.Delete(temp);}
 });
 private byte[] Read(){Ordinary(PathName);using var file=new FileStream(PathName,FileMode.Open,FileAccess.Read,FileShare.Read);if(file.Length is <=0 or >1024)throw new InvalidDataException();byte[] bytes=new byte[(int)file.Length];file.ReadExactly(bytes);return bytes;}
 private void Check(){if(!Path.IsPathFullyQualified(directory)||directory.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Window state requires local storage.");for(string? part=directory;part is not null;part=Path.GetDirectoryName(part))if(Directory.Exists(part)&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("Window state cannot use reparse paths.");Ordinary(PathName);}
 private static void Ordinary(string path){if(File.Exists(path)&&(File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException("Window state requires ordinary files.");}
}
