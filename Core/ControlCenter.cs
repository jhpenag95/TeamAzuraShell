using System.Runtime.InteropServices;
using global::Windows.Devices.Bluetooth;
using global::Windows.Devices.Enumeration;
using global::Windows.Devices.Radios;
using global::Windows.Devices.WiFi;
using global::Windows.Networking.Connectivity;
using global::Windows.Networking.NetworkOperators;
using global::Windows.Security.Credentials;
using global::Windows.System.Power;

namespace AzuraShell.Core;

/// <summary>
/// Controles reales del Centro de control, con las API de Windows:
///  · Wi-Fi: radio (Windows.Devices.Radios), redes y conexión (Windows.Devices.WiFi), perfiles guardados (wlanapi);
///  · Bluetooth: radio y dispositivos vinculados con su estado de conexión (Windows.Devices.Bluetooth);
///  · modo avión: el interruptor del sistema (gestor de radios de Windows, el mismo que usa su panel);
///  · zona con cobertura inalámbrica: Windows.Networking.NetworkOperators (tethering);
///  · salidas de audio: Core Audio (lista) y la directiva de audio de Windows (salida predeterminada);
///  · batería y ahorro de energía: Windows.System.Power.
/// Ninguna función inventa estados: si Windows no da un dato o no permite una acción, se devuelve el motivo.
/// </summary>
internal static class ControlCenter
{
    /// <summary>Tiempo máximo que se espera a Windows en cada orden.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    public static async Task<T> WithTimeout<T>(Task<T> t, T onTimeout)
    {
        var done = await Task.WhenAny(t, Task.Delay(Timeout));
        return done == t ? await t : onTimeout;
    }

    // ================================================================ radios
    static bool _asked;
    public static RadioAccessStatus Access { get; private set; } = RadioAccessStatus.Unspecified;

    public static async Task<IReadOnlyList<Radio>> Radios()
    {
        try
        {
            if (!_asked) { _asked = true; Access = await Radio.RequestAccessAsync(); }
            return await Radio.GetRadiosAsync();
        }
        catch { return Array.Empty<Radio>(); }
    }

    public static async Task<Radio?> RadioOf(RadioKind kind) => (await Radios()).FirstOrDefault(r => r.Kind == kind);

    /// <summary>Enciende o apaga una radio. Devuelve null si salió bien, o el motivo comprensible si no.</summary>
    public static async Task<string?> SetRadio(RadioKind kind, bool on)
    {
        var r = await RadioOf(kind);
        if (r == null) return "Este equipo no tiene esa radio.";
        RadioAccessStatus st;
        try { st = await WithTimeout(r.SetStateAsync(on ? RadioState.On : RadioState.Off).AsTask(), RadioAccessStatus.Unspecified); }
        catch { st = RadioAccessStatus.Unspecified; }
        if (st == RadioAccessStatus.Allowed) return null;
        return st switch
        {
            RadioAccessStatus.DeniedByUser => "Windows no deja que las apps cambien las radios. Actívalo en Privacidad › Radios.",
            RadioAccessStatus.DeniedBySystem => AirplaneOn() == true
                ? "Está activado el modo avión."
                : "Windows o el hardware lo impiden (interruptor físico o directiva).",
            _ => "Windows no respondió. Inténtalo de nuevo.",
        };
    }

    // ---------------------------------------------------------------- modo avión (interruptor del sistema)
    [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioManager
    {
        [PreserveSig] int IsRMSupported(out uint state);
        [PreserveSig] int GetUIRadioInstances([MarshalAs(UnmanagedType.IUnknown)] out object instances);
        [PreserveSig] int GetSystemRadioState(out int enabled, out int policy, out int reason);
        [PreserveSig] int SetSystemRadioState(int enabled);
        [PreserveSig] int Refresh();
        [PreserveSig] int OnHardwareRadioStateChange(int a, int b);
    }

    static IRadioManager? RadioManager()
    {
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6"));
            return t == null ? null : Activator.CreateInstance(t) as IRadioManager;
        }
        catch { return null; }
    }

    /// <summary>Estado real del modo avión de Windows (null si el equipo no lo admite).</summary>
    public static bool? AirplaneOn()
    {
        var rm = RadioManager();
        if (rm == null) return null;
        try { return rm.GetSystemRadioState(out int enabled, out _, out _) == 0 ? enabled == 0 : null; }
        catch { return null; }
        finally { Marshal.ReleaseComObject(rm); }
    }

    /// <summary>Activa o desactiva el modo avión del sistema (el mismo interruptor del panel de Windows).</summary>
    public static async Task<string?> SetAirplane(bool on)
    {
        var res = await Task.Run(() =>
        {
            var rm = RadioManager();
            if (rm == null) return -1;
            try { return rm.SetSystemRadioState(on ? 0 : 1); }
            catch { return -1; }
            finally { Marshal.ReleaseComObject(rm); }
        });
        if (res != 0) return "Windows no permitió cambiar el modo avión en este equipo.";
        for (int i = 0; i < 20; i++) // Windows lo aplica en segundo plano: se confirma
        {
            if (AirplaneOn() == on) return null;
            await Task.Delay(250);
        }
        return "Windows no confirmó el cambio del modo avión.";
    }

    // ================================================================ Wi-Fi
    public sealed record WifiNet(string Ssid, byte Bars, bool Secured, bool Connected, bool Saved, WiFiAvailableNetwork Raw);

    static WiFiAdapter? _wifi;

    /// <summary>Adaptador Wi-Fi, o el motivo por el que Windows no lo da (permiso de ubicación).</summary>
    public static async Task<(WiFiAdapter? Adapter, string? Error)> WifiAdapter()
    {
        try
        {
            var acc = await WiFiAdapter.RequestAccessAsync();
            if (acc != WiFiAccessStatus.Allowed)
                return (null, acc == WiFiAccessStatus.DeniedByUser
                    ? "Para ver las redes, Windows pide permiso de ubicación para las apps de escritorio."
                    : "Windows no permite consultar las redes Wi-Fi (permiso de ubicación desactivado).");
            if (_wifi == null)
            {
                var all = await WiFiAdapter.FindAllAdaptersAsync();
                _wifi = all.FirstOrDefault();
            }
            return _wifi == null ? (null, "No se encontró un adaptador Wi-Fi.") : (_wifi, null);
        }
        catch { return (null, "Windows no permitió acceder al adaptador Wi-Fi."); }
    }

    /// <summary>Busca redes (una por nombre, la de mejor señal), con la conectada primero.</summary>
    public static async Task<(List<WifiNet> Nets, string? Error)> ScanWifi(bool rescan)
    {
        var (ad, err) = await WifiAdapter();
        if (ad == null) return (new(), err);
        try
        {
            if (rescan) await WithTimeout(ad.ScanAsync().AsTask().ContinueWith(_ => true), false);
            string? connected = null;
            try
            {
                var prof = await ad.NetworkAdapter.GetConnectedProfileAsync();
                connected = prof?.WlanConnectionProfileDetails?.GetConnectedSsid();
            }
            catch { }
            var saved = SavedProfiles();
            var list = ad.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                .GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.SignalBars).First())
                .Select(n => new WifiNet(n.Ssid, n.SignalBars,
                    n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None),
                    n.Ssid == connected, saved.Contains(n.Ssid), n))
                .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Saved).ThenByDescending(n => n.Bars)
                .ToList();
            return (list, null);
        }
        catch { return (new(), "No se pudieron leer las redes."); }
    }

    /// <summary>Conecta a una red: con su perfil guardado, o con la contraseña indicada. null = conectado.</summary>
    public static async Task<string?> ConnectWifi(WifiNet net, string? password)
    {
        var (ad, err) = await WifiAdapter();
        if (ad == null) return err;
        try
        {
            var op = password == null
                ? ad.ConnectAsync(net.Raw, WiFiReconnectionKind.Automatic)
                : ad.ConnectAsync(net.Raw, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            var res = await WithTimeout(op.AsTask(), null!);
            if (res == null) return "La red no respondió a tiempo.";
            return res.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => null,
                WiFiConnectionStatus.InvalidCredential => "Contraseña incorrecta.",
                WiFiConnectionStatus.NetworkNotAvailable => "La red ya no está disponible.",
                WiFiConnectionStatus.Timeout => "La red no respondió a tiempo.",
                WiFiConnectionStatus.AccessRevoked => "Windows retiró el permiso de conexión.",
                WiFiConnectionStatus.UnsupportedAuthenticationProtocol => "Esta red usa un método de acceso que solo admite la configuración de Windows.",
                _ => "No se pudo conectar.",
            };
        }
        catch { return "No se pudo conectar."; }
    }

    public static async Task<string?> DisconnectWifi()
    {
        var (ad, err) = await WifiAdapter();
        if (ad == null) return err;
        try { ad.Disconnect(); return null; } catch { return "No se pudo desconectar."; }
    }

    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr res, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr res);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr res, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanGetProfileList(IntPtr h, ref Guid iface, IntPtr res, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

    /// <summary>Nombres de las redes que Windows ya tiene guardadas (se conectan sin pedir la contraseña).</summary>
    static HashSet<string> SavedProfiles()
    {
        var set = new HashSet<string>();
        IntPtr h = IntPtr.Zero, ifs = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out h) != 0 || WlanEnumInterfaces(h, IntPtr.Zero, out ifs) != 0) return set;
            int n = Marshal.ReadInt32(ifs);
            for (int i = 0; i < n; i++)
            {
                var guid = Marshal.PtrToStructure<Guid>(ifs + 8 + i * 532);
                if (WlanGetProfileList(h, ref guid, IntPtr.Zero, out var pl) != 0) continue;
                try
                {
                    // WLAN_PROFILE_INFO_LIST: dwNumberOfItems, dwIndex, luego WLAN_PROFILE_INFO (nombre 256 WCHAR + flags 4 = 516)
                    int c = Marshal.ReadInt32(pl);
                    for (int j = 0; j < c; j++)
                        if (Marshal.PtrToStringUni(pl + 8 + j * 516) is { Length: > 0 } name) set.Add(name);
                }
                finally { WlanFreeMemory(pl); }
            }
        }
        catch { }
        finally
        {
            if (ifs != IntPtr.Zero) WlanFreeMemory(ifs);
            if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
        }
        return set;
    }

    // ================================================================ Bluetooth
    public sealed record BtDevice(string Id, string Name, string Glyph, bool Connected, bool LowEnergy);

    /// <summary>Dispositivos vinculados con su estado de conexión real.</summary>
    public static async Task<List<BtDevice>> PairedBluetooth()
    {
        var list = new List<BtDevice>();
        try
        {
            foreach (var d in await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)))
            {
                try
                {
                    using var dev = await BluetoothDevice.FromIdAsync(d.Id);
                    if (dev == null) continue;
                    list.Add(new BtDevice(d.Id, Clean(dev.Name, d.Name), GlyphOf(dev.ClassOfDevice.MajorClass), dev.ConnectionStatus == BluetoothConnectionStatus.Connected, false));
                }
                catch { }
            }
            foreach (var d in await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)))
            {
                try
                {
                    using var dev = await BluetoothLEDevice.FromIdAsync(d.Id);
                    if (dev == null) continue;
                    var name = Clean(dev.Name, d.Name);
                    if (list.Any(x => x.Name == name)) continue; // el mismo aparato por clásico y por LE
                    list.Add(new BtDevice(d.Id, name, "\uE702", dev.ConnectionStatus == BluetoothConnectionStatus.Connected, true));
                }
                catch { }
            }
        }
        catch { }
        return list.OrderByDescending(x => x.Connected).ThenBy(x => x.Name).ToList();
    }

    static string Clean(string a, string b) => string.IsNullOrWhiteSpace(a) ? (string.IsNullOrWhiteSpace(b) ? "Dispositivo" : b) : a;

    static string GlyphOf(BluetoothMajorClass c) => c switch
    {
        BluetoothMajorClass.AudioVideo => "\uE7F6",
        BluetoothMajorClass.Peripheral => "\uE962",
        BluetoothMajorClass.Phone => "\uE8EA",
        BluetoothMajorClass.Computer => "\uE7F8",
        _ => "\uE702",
    };

    /// <summary>Vigila altas, bajas y cambios de los dispositivos vinculados (sin sondeo).</summary>
    public static DeviceWatcher? WatchBluetooth(Action changed)
    {
        try
        {
            var w = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                new[] { "System.Devices.Aep.IsConnected" }, DeviceInformationKind.AssociationEndpoint);
            bool ready = false;
            w.EnumerationCompleted += (_, _) => ready = true;
            w.Added += (_, _) => { if (ready) changed(); };
            w.Removed += (_, _) => { if (ready) changed(); };
            w.Updated += (_, _) => { if (ready) changed(); };
            w.Start();
            return w;
        }
        catch { return null; }
    }

    // ================================================================ zona con cobertura inalámbrica
    public enum HotspotState { Unavailable, Off, On, Busy }

    static NetworkOperatorTetheringManager? Tethering(out string? why)
    {
        why = null;
        try
        {
            var prof = NetworkInformation.GetInternetConnectionProfile();
            if (prof == null) { why = "Necesita una conexión a Internet para compartirla."; return null; }
            var cap = NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(prof);
            if (cap != TetheringCapability.Enabled)
            {
                why = cap switch
                {
                    TetheringCapability.DisabledByGroupPolicy => "Lo impide una directiva del equipo.",
                    TetheringCapability.DisabledByHardwareLimitation => "El adaptador Wi-Fi no lo admite.",
                    TetheringCapability.DisabledBySystemCapability => "Windows no deja que esta app lo controle.",
                    _ => "No está disponible con esta conexión.",
                };
                return null;
            }
            return NetworkOperatorTetheringManager.CreateFromConnectionProfile(prof);
        }
        catch { why = "No está disponible en este equipo."; return null; }
    }

    public static (HotspotState State, string Detail) Hotspot()
    {
        var m = Tethering(out var why);
        if (m == null) return (HotspotState.Unavailable, why ?? "");
        return m.TetheringOperationalState switch
        {
            TetheringOperationalState.On => (HotspotState.On, $"{m.ClientCount} conectado{(m.ClientCount == 1 ? "" : "s")}"),
            TetheringOperationalState.InTransition => (HotspotState.Busy, "Cambiando…"),
            _ => (HotspotState.Off, "Desactivada"),
        };
    }

    public static async Task<string?> SetHotspot(bool on)
    {
        var m = Tethering(out var why);
        if (m == null) return why;
        try
        {
            var op = on ? m.StartTetheringAsync() : m.StopTetheringAsync();
            var r = await WithTimeout(op.AsTask(), null!);
            if (r == null) return "Windows no respondió a tiempo.";
            if (r.Status == TetheringOperationStatus.Success) return null;
            return string.IsNullOrWhiteSpace(r.AdditionalErrorMessage) ? r.Status switch
            {
                TetheringOperationStatus.WiFiDeviceOff => "El Wi-Fi está apagado.",
                TetheringOperationStatus.BluetoothDeviceOff => "El Bluetooth está apagado.",
                TetheringOperationStatus.EntitlementCheckFailure or TetheringOperationStatus.EntitlementCheckTimeout => "El proveedor de la conexión no lo permite.",
                _ => "Windows no pudo cambiar la zona con cobertura.",
            } : r.AdditionalErrorMessage;
        }
        catch (UnauthorizedAccessException) { return "Windows no deja que esta app la controle: ábrela en Configuración."; }
        catch { return "Windows no pudo cambiar la zona con cobertura."; }
    }

    // ================================================================ salidas de audio
    public sealed record AudioOut(string Id, string Name, bool Default);

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out uint n);
        void Item(uint i, out IMMDeviceFull d);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceFull
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        void OpenPropertyStore(int access, out Audio.IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumeratorFull
    {
        void EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDeviceFull device);
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Audio.PropVariant v);

    /// <summary>Salidas de audio activas, con la predeterminada marcada.</summary>
    public static List<AudioOut> AudioOutputs()
    {
        var list = new List<AudioOut>();
        object? en = null;
        try
        {
            en = new Audio.MMDeviceEnumerator();
            var e = (IMMDeviceEnumeratorFull)en;
            string? def = null;
            try { e.GetDefaultAudioEndpoint(0, 1, out var d); d.GetId(out def); Marshal.ReleaseComObject(d); } catch { }
            e.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out var col);
            col.GetCount(out uint n);
            var nameKey = new Audio.PropKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
            for (uint i = 0; i < n; i++)
            {
                col.Item(i, out var dev);
                try
                {
                    dev.GetId(out var id);
                    dev.OpenPropertyStore(0, out var ps);
                    string name = "";
                    ps.GetValue(ref nameKey, out var v);
                    try { if (v.Vt == 31) name = Marshal.PtrToStringUni(v.P) ?? ""; } finally { PropVariantClear(ref v); }
                    Marshal.ReleaseComObject(ps);
                    list.Add(new AudioOut(id, name == "" ? "Salida de audio" : name, id == def));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(col);
        }
        catch { }
        finally { if (en != null) Marshal.ReleaseComObject(en); }
        return list.OrderByDescending(x => x.Default).ThenBy(x => x.Name).ToList();
    }

    // directiva de audio de Windows: la misma interfaz que usa su configuración de sonido para elegir la salida
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    /// <summary>Elige la salida de audio predeterminada (para consola, multimedia y comunicaciones) y lo comprueba.</summary>
    public static string? SetDefaultOutput(string id)
    {
        object? pc = null;
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"));
            pc = t == null ? null : Activator.CreateInstance(t);
            if (pc is not IPolicyConfig p) return "Windows no permitió cambiar la salida de audio.";
            for (int role = 0; role < 3; role++) p.SetDefaultEndpoint(id, role);
        }
        catch { return "Windows no permitió cambiar la salida de audio."; }
        finally { if (pc != null) Marshal.ReleaseComObject(pc); }
        return AudioOutputs().FirstOrDefault(o => o.Default)?.Id == id ? null : "Windows no confirmó el cambio de salida.";
    }

    // ================================================================ batería y energía
    public sealed record Battery(bool Present, int Percent, bool Charging, bool PluggedIn, TimeSpan? Remaining, EnergySaverStatus Saver);

    public static Battery BatteryNow()
    {
        try
        {
            var st = PowerManager.BatteryStatus;
            bool present = st != BatteryStatus.NotPresent;
            var rem = PowerManager.RemainingDischargeTime;
            bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
            return new Battery(present, PowerManager.RemainingChargePercent, st == BatteryStatus.Charging, plugged,
                !plugged && rem > TimeSpan.Zero && rem < TimeSpan.FromDays(2) ? rem : null, PowerManager.EnergySaverStatus);
        }
        catch { return new Battery(false, 0, false, true, null, EnergySaverStatus.Disabled); }
    }

    /// <summary>Avisos de Windows de batería, carga y ahorro de energía (sin sondeo).</summary>
    public static IDisposable WatchPower(Action changed)
    {
        EventHandler<object> h = (_, _) => changed();
        try
        {
            PowerManager.BatteryStatusChanged += h;
            PowerManager.RemainingChargePercentChanged += h;
            PowerManager.PowerSupplyStatusChanged += h;
            PowerManager.EnergySaverStatusChanged += h;
        }
        catch { }
        return new Unsub(() =>
        {
            try
            {
                PowerManager.BatteryStatusChanged -= h;
                PowerManager.RemainingChargePercentChanged -= h;
                PowerManager.PowerSupplyStatusChanged -= h;
                PowerManager.EnergySaverStatusChanged -= h;
            }
            catch { }
        });
    }

    sealed class Unsub : IDisposable
    {
        Action? _a;
        public Unsub(Action a) => _a = a;
        public void Dispose() { _a?.Invoke(); _a = null; }
    }
}
