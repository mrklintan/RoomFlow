using System.Runtime.InteropServices;

namespace RoomFlow.WindowsAudio;

public enum AudioEndpointRole { Console, Multimedia, Communications }
public sealed record WindowsOutputEndpoint(string Id, string Name);

public interface IWindowsAudioEndpoints
{
    IReadOnlyList<WindowsOutputEndpoint> ListActiveOutputs();
    string GetDefault(AudioEndpointRole role);
    void SetDefault(AudioEndpointRole role, string endpointId);
}

// Each call owns its COM apartment/references. No endpoint identifiers enter diagnostics.
public sealed class WindowsAudioEndpoints : IWindowsAudioEndpoints
{
    public IReadOnlyList<WindowsOutputEndpoint> ListActiveOutputs()
    {
        using var apartment = new ComApartment();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDeviceCollection? devices = null;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out devices));
            Marshal.ThrowExceptionForHR(devices.GetCount(out uint count));
            if (count > 256) throw new InvalidOperationException("The Windows audio endpoint inventory exceeds its capacity.");
            var result = new List<WindowsOutputEndpoint>();
            for (uint i = 0; i < count; i++)
            {
                Marshal.ThrowExceptionForHR(devices.Item(i, out var device));
                try
                {
                    Marshal.ThrowExceptionForHR(device.GetId(out string id));
                    Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out var properties));
                    try
                    {
                        var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
                        Marshal.ThrowExceptionForHR(properties.GetValue(ref key, out var value));
                        try
                        {
                            if (value.Type == 31 && value.Pointer != 0)
                                result.Add(new(id, Marshal.PtrToStringUni(value.Pointer) ?? "Windows output"));
                        }
                        finally { Marshal.ThrowExceptionForHR(PropVariantClear(ref value)); }
                    }
                    finally { Marshal.FinalReleaseComObject(properties); }
                }
                finally { Marshal.FinalReleaseComObject(device); }
            }
            return result;
        }
        finally
        {
            if (devices is not null) Marshal.FinalReleaseComObject(devices);
            Marshal.FinalReleaseComObject(enumerator);
        }
    }

    public string GetDefault(AudioEndpointRole role)
    {
        using var apartment = new ComApartment();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, (int)role, out var device));
            try { Marshal.ThrowExceptionForHR(device.GetId(out string id)); return id; }
            finally { Marshal.FinalReleaseComObject(device); }
        }
        finally { Marshal.FinalReleaseComObject(enumerator); }
    }

    public void SetDefault(AudioEndpointRole role, string endpointId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        using var apartment = new ComApartment();
        // Windows has no documented default-output setter. This is the same pinned
        // IPolicyConfig ABI used by the selected engine's Windows handoff implementation.
        var type = Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"), true)!;
        var policy = (IPolicyConfig)Activator.CreateInstance(type)!;
        try { Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(endpointId, (int)role)); }
        finally { Marshal.FinalReleaseComObject(policy); }
    }

    internal sealed class ComApartment : IDisposable
    {
        private readonly bool _owned;
        public ComApartment()
        {
            int result = CoInitializeEx(0, 0);
            // An existing STA is usable; do not balance an apartment owned by someone else.
            if (result == unchecked((int)0x80010106)) return;
            Marshal.ThrowExceptionForHR(result);
            _owned = true;
        }
        public void Dispose() { if (_owned) CoUninitialize(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey(Guid format, uint id)
    {
        internal Guid Format = format;
        internal uint Id = id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal nint Pointer;
    }

    [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")]
    internal class MMDeviceEnumerator;

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(nint callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(nint callback);
    }

    [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid interfaceId, uint context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object value);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(nint device, out nint format);
        [PreserveSig] int GetDeviceFormat(nint device, int defaults, out nint format);
        [PreserveSig] int ResetDeviceFormat(nint device);
        [PreserveSig] int SetDeviceFormat(nint device, nint endpointFormat, nint mixFormat);
        [PreserveSig] int GetProcessingPeriod(nint device, int defaults, out long period, out long minimum);
        [PreserveSig] int SetProcessingPeriod(nint device, nint period);
        [PreserveSig] int GetShareMode(nint device, nint mode);
        [PreserveSig] int SetShareMode(nint device, nint mode);
        [PreserveSig] int GetPropertyValue(nint device, nint key, nint value);
        [PreserveSig] int SetPropertyValue(nint device, nint key, nint value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string device, int role);
        [PreserveSig] int SetEndpointVisibility(nint device, int visible);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}
