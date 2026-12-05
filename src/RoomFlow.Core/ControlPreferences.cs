using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
namespace RoomFlow.Core;

public sealed record RoomControlPreference
{
    public int IndividualVolume { get; }
    public int DelayMilliseconds { get; }
    public RoomControlPreference(int individualVolume, int delayMilliseconds)
    { _ = new VolumeState(individualVolume,100); _ = new ReceiverDelay(delayMilliseconds); IndividualVolume=individualVolume; DelayMilliseconds=delayMilliseconds; }
    public static RoomControlPreference Default { get; } = new(20,0);
}
public sealed record ControlPreferences
{
    public int MasterVolume { get; }
    public ImmutableDictionary<string,RoomControlPreference> Rooms { get; }
    public static ControlPreferences Default { get; } = new(25,ImmutableDictionary<string,RoomControlPreference>.Empty);
    public ControlPreferences(int masterVolume,ImmutableDictionary<string,RoomControlPreference> rooms)
    {
        _ = new VolumeState(100,masterVolume);
        if(rooms.Count>512 || rooms.Any(pair=>pair.Key.Length!=64 || pair.Key!=pair.Key.ToUpperInvariant() || pair.Key.Any(c=>!Uri.IsHexDigit(c)) || pair.Value is null)) throw new ArgumentException("Invalid saved room controls.");
        MasterVolume=masterVolume;Rooms=rooms;
    }
    public static string Key(ReceiverId receiver)
    {
        if(receiver.Value.Length>4096)throw new ArgumentException("Invalid receiver identity size.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("RoomFlow.Controls.v1\0"+receiver.Value)));
    }
    public RoomControlPreference For(ReceiverId receiver)=>Rooms.GetValueOrDefault(Key(receiver))??RoomControlPreference.Default;
}
public sealed record ControlPreferencesLoad(ControlPreferences Preferences,string? Notice=null);
public interface IControlPreferencesStore
{
    Task<ControlPreferencesLoad> LoadAsync(CancellationToken token);
    Task SaveAsync(ControlPreferences preferences,CancellationToken token);
}
