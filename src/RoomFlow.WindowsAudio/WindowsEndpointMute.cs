using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace RoomFlow.WindowsAudio;

public interface IWindowsEndpointMute : IDisposable
{
    event Action<string, bool, Guid>? Changed;
    IReadOnlyList<string> ListActiveOutputs();
    bool GetMute(string endpoint);
    bool SupportsHardwareMute(string endpoint);
    void SetMute(string endpoint, bool muted, Guid context);
}

// Owned by the short-lived routing guardian. The callback never invokes COM,
// waits for another thread or writes files. No identifiers enter diagnostics.
public sealed class WindowsEndpointMute : IWindowsEndpointMute
{
    private readonly Dictionary<string, Subscription> _subscriptions = new(StringComparer.Ordinal);
    private readonly BlockingCollection<Action> _commands = new();
    private readonly object _dispatch = new();
    private readonly Thread _worker;
    private bool _disposed;
    public event Action<string, bool, Guid>? Changed;

    public WindowsEndpointMute()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker = new Thread(() =>
        {
            try
            {
                using var apartment = new WindowsAudioEndpoints.ComApartment();
                ready.SetResult();
                foreach (var command in _commands.GetConsumingEnumerable()) command();
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true, Name = "RoomFlow endpoint mute owner" };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
        try { ready.Task.GetAwaiter().GetResult(); }
        catch { _worker.Join(); _commands.Dispose(); throw; }
    }

    public IReadOnlyList<string> ListActiveOutputs() => Invoke(ListActiveOutputsCore);

    private IReadOnlyList<string> ListActiveOutputsCore()
    {
        var enumerator = (WindowsAudioEndpoints.IMMDeviceEnumerator)new WindowsAudioEndpoints.MMDeviceEnumerator();
        WindowsAudioEndpoints.IMMDeviceCollection? collection = null;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out collection));
            Marshal.ThrowExceptionForHR(collection.GetCount(out uint count));
            if (count > 256) throw new InvalidDataException("Audio endpoint capacity exceeded.");
            List<string> ids = [];
            for (uint index = 0; index < count; index++)
            {
                Marshal.ThrowExceptionForHR(collection.Item(index, out var device));
                try { Marshal.ThrowExceptionForHR(device.GetId(out string id)); ids.Add(id); }
                finally { Marshal.FinalReleaseComObject(device); }
            }
            return ids;
        }
        finally
        {
            if (collection is not null) Marshal.FinalReleaseComObject(collection);
            Marshal.FinalReleaseComObject(enumerator);
        }
    }

    public bool GetMute(string endpoint) => Invoke(() =>
    {
        Marshal.ThrowExceptionForHR(Get(endpoint).Volume.GetMute(out bool muted));
        return muted;
    });

    public bool SupportsHardwareMute(string endpoint) => Invoke(() =>
    {
        Marshal.ThrowExceptionForHR(Get(endpoint).Volume.QueryHardwareSupport(out uint support));
        return (support & 2) != 0; // ENDPOINT_HARDWARE_SUPPORT_MUTE
    });

    public void SetMute(string endpoint, bool muted, Guid context) => Invoke(() =>
    {
        Marshal.ThrowExceptionForHR(Get(endpoint).Volume.SetMute(muted, in context));
        return true;
    });

    private Subscription Get(string endpoint)
    {
        if (_subscriptions.TryGetValue(endpoint, out var existing)) return existing;
        var enumerator = (WindowsAudioEndpoints.IMMDeviceEnumerator)new WindowsAudioEndpoints.MMDeviceEnumerator();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(endpoint, out var device));
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(in iid, 23, 0, out object value));
                var volume = (IAudioEndpointVolume)value;
                var callback = new Callback((muted, context) => Changed?.Invoke(endpoint, muted, context));
                try { Marshal.ThrowExceptionForHR(volume.RegisterControlChangeNotify(callback)); }
                catch { Marshal.FinalReleaseComObject(volume); throw; }
                var subscription = new Subscription(volume, callback);
                _subscriptions.Add(endpoint, subscription);
                return subscription;
            }
            finally { Marshal.FinalReleaseComObject(device); }
        }
        finally { Marshal.FinalReleaseComObject(enumerator); }
    }

    public void Dispose()
    {
        Task cleanup;
        lock (_dispatch)
        {
            if (_disposed) return;
            _disposed = true;
            cleanup = Enqueue(() => { ReleaseSubscriptions(); return true; });
            _commands.CompleteAdding();
        }
        try { cleanup.GetAwaiter().GetResult(); }
        finally { _worker.Join(); _commands.Dispose(); }
    }

    private T Invoke<T>(Func<T> operation)
    {
        Task<T> result;
        lock (_dispatch)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            result = Enqueue(operation);
        }
        return result.GetAwaiter().GetResult();
    }

    private Task<T> Enqueue<T>(Func<T> operation)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Add(() =>
        {
            try { result.SetResult(operation()); }
            catch (Exception error) { result.SetException(error); }
        });
        return result.Task;
    }

    private void ReleaseSubscriptions()
    {
        List<Exception> failures = [];
        foreach (var subscription in _subscriptions.Values)
        {
            // Keep callbacks rooted until unregistration and RCW release finish.
            try { Marshal.ThrowExceptionForHR(subscription.Volume.UnregisterControlChangeNotify(subscription.Callback)); }
            catch (Exception error) { failures.Add(error); }
            try { Marshal.FinalReleaseComObject(subscription.Volume); }
            catch (Exception error) { failures.Add(error); }
        }
        _subscriptions.Clear();
        if (failures.Count != 0) throw new AggregateException("Audio endpoint subscriptions could not all be released.", failures);
    }

    private sealed record Subscription(IAudioEndpointVolume Volume, Callback Callback);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Callback(Action<bool, Guid> notify) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint data)
        {
            try { if (data != 0) notify(Marshal.ReadInt32(data, 16) != 0, Marshal.PtrToStructure<Guid>(data)); }
            catch { return unchecked((int)0x80004005); }
            return 0;
        }
    }

    [ComVisible(true), Guid("657804fa-d6ad-4496-8a60-352752af4f89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint data);
    }

    // endpointvolume.h order, including unused slots preceding SetMute/GetMute.
    [ComImport, Guid("5cdf2c82-841e-4546-9722-0cf74078229a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float value, in Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float value, in Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float value);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float value);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float value, in Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float value, in Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float value);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float value);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint count);
        [PreserveSig] int VolumeStepUp(in Guid context);
        [PreserveSig] int VolumeStepDown(in Guid context);
        [PreserveSig] int QueryHardwareSupport(out uint support);
        [PreserveSig] int GetVolumeRange(out float minimum, out float maximum, out float increment);
    }
}
