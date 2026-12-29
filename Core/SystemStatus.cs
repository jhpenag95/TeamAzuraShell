using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace AzuraShell.Core;

/// <summary>Volumen del dispositivo de salida predeterminado (Core Audio, sin dependencias).</summary>
internal static class Audio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void OpenPropertyStore(int access, out IPropertyStore store);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        void GetCount(out int c);
        void GetAt(int i, out PropKey k);
        void GetValue(ref PropKey k, out PropVariant v);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct PropKey { public Guid Fmt; public int Pid; }
    [StructLayout(LayoutKind.Sequential)] internal struct PropVariant { public ushort Vt; ushort r1, r2, r3; public IntPtr P; public IntPtr P2; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

    /// <summary>Avisos de Windows al cambiar el dispositivo de salida predeterminado (audífonos, HDMI…).</summary>
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropKey key);
    }

    /// <summary>Avisos de Windows al cambiar el volumen o el silencio del dispositivo (teclas, mezclador, apps).</summary>
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr data);
    }

#if DEBUG
    /// <summary>Pruebas: simula un aviso de Windows de cambio de volumen (no toca el volumen real).</summary>
    internal static event Action<float, bool>? TestChanged;
    internal static void TestNotify(float level, bool muted) => TestChanged?.Invoke(level, muted);
#endif

    /// <summary>Contexto con el que Azura cambia el volumen (sus propios cambios no se anuncian en la isla).</summary>
    internal static readonly Guid OwnContext = new("6A2F5B0E-1C3D-4E7A-9B8C-0D1E2F3A4B5C");

    /// <summary>Nombre y si es de cabeza (audífonos o diadema) del dispositivo de salida actual.</summary>
    public static (string Name, bool Headphones)? Output()
    {
        object? en = null, dev = null, store = null;
        try
        {
            en = new MMDeviceEnumerator();
            ((IMMDeviceEnumerator)en).GetDefaultAudioEndpoint(0, 1, out var d);
            dev = d;
            d.OpenPropertyStore(0 /* STGM_READ */, out var ps);
            store = ps;
            var nameKey = new PropKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };   // PKEY_Device_FriendlyName
            var formKey = new PropKey { Fmt = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), Pid = 0 };    // PKEY_AudioEndpoint_FormFactor
            string name = "";
            int form = -1;
            ps.GetValue(ref nameKey, out var v1);
            try { if (v1.Vt == 31 /* VT_LPWSTR */) name = Marshal.PtrToStringUni(v1.P) ?? ""; } finally { PropVariantClear(ref v1); }
            ps.GetValue(ref formKey, out var v2);
            try { if (v2.Vt == 19 /* VT_UI4 */) form = (int)(v2.P.ToInt64() & 0xFFFFFFFF); } finally { PropVariantClear(ref v2); }
            var low = name.ToLowerInvariant();
            bool head = form is 3 /* Headphones */ or 5 /* Headset */ || low.Contains("auricular") || low.Contains("audífono") || low.Contains("headphone") || low.Contains("headset") || low.Contains("buds");
            return (name, head);
        }
        catch { return null; }
        finally
        {
            foreach (var o in new[] { store, dev, en }) if (o != null) Marshal.ReleaseComObject(o);
        }
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr n);
        void UnregisterControlChangeNotify(IntPtr n);
        void GetChannelCount(out uint c);
        void SetMasterVolumeLevel(float db, ref Guid ctx);
        void SetMasterVolumeLevelScalar(float v, ref Guid ctx);
        void GetMasterVolumeLevel(out float db);
        void GetMasterVolumeLevelScalar(out float v);
        void SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        void SetChannelVolumeLevelScalar(uint ch, float v, ref Guid ctx);
        void GetChannelVolumeLevel(uint ch, out float db);
        void GetChannelVolumeLevelScalar(uint ch, out float v);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Ejecuta una acción sobre el volumen del dispositivo actual (que puede cambiar: audífonos, HDMI…).</summary>
    internal static T? With<T>(Func<IAudioEndpointVolume, T> f)
    {
        object? en = null, dev = null, vol = null;
        try
        {
            en = new MMDeviceEnumerator();
            ((IMMDeviceEnumerator)en).GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var d);
            dev = d;
            var iid = typeof(IAudioEndpointVolume).GUID;
            d.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out vol);
            return f((IAudioEndpointVolume)vol);
        }
        catch { return default; }
        finally
        {
            foreach (var o in new[] { vol, dev, en }) if (o != null) Marshal.ReleaseComObject(o);
        }
    }

    /// <summary>(nivel 0–1, silenciado) o null si no hay salida de audio.</summary>
    public static (float Level, bool Muted)? Get() => With<(float, bool)?>(v =>
    {
        v.GetMasterVolumeLevelScalar(out var l);
        v.GetMute(out var m);
        return (l, m);
    });

    public static void Set(float level)
    {
        var g = OwnContext;
        With(v => { v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref g); if (level > 0) v.SetMute(false, ref g); return 0; });
    }

    public static void SetMute(bool mute)
    {
        var g = OwnContext;
        With(v => { v.SetMute(mute, ref g); return 0; });
    }
}

internal enum NetKind { None, Wifi, Ethernet }

/// <summary>Tipo de conexión y, si es wifi, red y calidad de señal (wlanapi).</summary>
internal static class Network
{
    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr res, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr res);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr res, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid iface, int opcode, IntPtr res, out int size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

    public static (NetKind Kind, string? Name, int Quality) Get()
    {
        var wifi = QueryWifi();
        if (wifi != null) return (NetKind.Wifi, wifi.Value.ssid, wifi.Value.quality);
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType != NetworkInterfaceType.Ethernet) continue;
                var d = (n.Description + " " + n.Name).ToLowerInvariant();
                if (d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vmware") || d.Contains("vethernet") ||
                    d.Contains("loopback") || d.Contains("bluetooth") || d.Contains("vpn") || d.Contains("tap-")) continue;
                return (NetKind.Ethernet, n.Name, 100);
            }
        }
        catch { }
        return (NetKind.None, null, 0);
    }

    static (string ssid, int quality)? QueryWifi()
    {
        IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out h) != 0) return null;
            if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return null;
            int count = Marshal.ReadInt32(list);
            // WLAN_INTERFACE_INFO_LIST: dwNumberOfItems, dwIndex, luego cada WLAN_INTERFACE_INFO (16 GUID + 512 descripción + 4 estado = 532)
            for (int i = 0; i < count; i++)
            {
                IntPtr info = list + 8 + i * 532;
                var guid = Marshal.PtrToStructure<Guid>(info);
                int state = Marshal.ReadInt32(info + 528);
                if (state != 1 /* wlan_interface_state_connected */) continue;
                if (WlanQueryInterface(h, ref guid, 7 /* current_connection */, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0) continue;
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: estado(4) modo(4) perfil(512) | asociación: SSID(4+32) tipo(4) BSSID(6+2) phy(4) índice(4) calidad(4)
                    int len = Math.Clamp(Marshal.ReadInt32(data + 520), 0, 32);
                    var bytes = new byte[len];
                    Marshal.Copy(data + 524, bytes, 0, len);
                    int quality = Marshal.ReadInt32(data + 576);
                    return (System.Text.Encoding.UTF8.GetString(bytes), Math.Clamp(quality, 0, 100));
                }
                finally { WlanFreeMemory(data); }
            }
            return null;
        }
        catch { return null; }
        finally
        {
            if (list != IntPtr.Zero) WlanFreeMemory(list);
            if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
        }
    }
}
