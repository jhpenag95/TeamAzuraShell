using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using global::Windows.Devices.Bluetooth;
using global::Windows.Devices.Enumeration;
using global::Windows.Devices.Radios;

namespace AzuraShell.Core;

/// <summary>
/// Fuentes de eventos reales para la isla. Solo existen mientras la isla está encendida (se crean al mostrarla
/// y se liberan al cerrarla). Usan avisos del sistema cuando Windows los ofrece (energía, red, Bluetooth,
/// archivos) y lecturas espaciadas y baratas cuando no (notificaciones, micrófono y cámara, CPU).
/// </summary>
internal sealed class IslandSources : IDisposable
{
    readonly List<IDisposable> _parts = new();

    public IslandSources(Settings s)
    {
        // cada función apagada en la configuración no crea su fuente (ni sus avisos del sistema ni sus lecturas)
        if (s.IslandNotifications) Try(() => _parts.Add(new NotificationSource()));
        if (s.IslandDownloads) Try(() => _parts.Add(new DownloadSource()));
        Try(() => _parts.Add(new PowerSource(s.IslandBattery))); // la batería baja se avisa siempre
        if (s.IslandNetwork) Try(() => _parts.Add(new NetworkSource()));
        if (s.IslandDevices) Try(() => _parts.Add(new BluetoothSource()));
        if (s.IslandDevices) Try(() => _parts.Add(new UsbSource()));
        if (s.IslandVolume) Try(() => _parts.Add(new VolumeSource()));
        Try(() => _parts.Add(new PrivacySource()));
        Try(() => _parts.Add(new SystemSource()));
    }

    static void Try(Action a) { try { a(); } catch (Exception ex) { App.Log(ex); } }

    public void Dispose() => Stop(clear: true);

    /// <summary>Suelta todas las fuentes; con <paramref name="clear"/> borra también las actividades (al cerrar la isla).</summary>
    public void Stop(bool clear)
    {
        foreach (var p in _parts) { try { p.Dispose(); } catch { } }
        _parts.Clear();
        if (clear) IslandHub.Clear();
    }

    internal static Color Green => Color.FromRgb(0x30, 0xD1, 0x58);
    internal static Color Orange => Color.FromRgb(0xFF, 0x9F, 0x0A);
    internal static Color Red => Color.FromRgb(0xFF, 0x45, 0x3A);
    internal static Color Blue => Color.FromRgb(0x0A, 0x84, 0xFF);
}

// =====================================================================================================
/// <summary>
/// Notificaciones nuevas de Windows. Windows no avisa a apps sin paquete, pero cada notificación se escribe en su
/// base de datos (wpndatabase). Cada segundo se mira solo la fecha de escritura de ese archivo (leída del propio
/// archivo: la del directorio se actualiza tarde y los avisos de cambios de carpeta no llegan) y, si cambió, se leen
/// las notificaciones; además, una lectura de respaldo cada 30 s. Mientras existe, la isla está a cargo y Windows no
/// muestra sus banners (ver NativeBanners).
/// </summary>
sealed class NotificationSource : IDisposable
{
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer _check = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(120) }; // agrupa las escrituras de un aviso
    readonly string _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications");
    long _stamp;
    HashSet<uint>? _seen;
    bool _busy, _again;

    public NotificationSource()
    {
        _t.Tick += async (_, _) => await Poll();
        _soon.Tick += async (_, _) => { _soon.Stop(); await Poll(); };
        _check.Tick += (_, _) => { long st = Stamp(); if (st != _stamp) { _stamp = st; _soon.Stop(); _soon.Start(); } };
        _t.Start();
        _stamp = Stamp();
        _check.Start();
        _ = Poll();
    }

    /// <summary>Fecha de escritura y tamaño de la base de datos de notificaciones (abrir, consultar y cerrar: microsegundos).</summary>
    long Stamp()
    {
        long st = 0;
        foreach (var f in new[] { "wpndatabase.db-wal", "wpndatabase.db" })
        {
            try
            {
                using var h = File.OpenHandle(Path.Combine(_dir, f), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                st = st * 31 + File.GetLastWriteTimeUtc(h).Ticks + RandomAccess.GetLength(h);
            }
            catch { }
        }
        return st;
    }

    async Task Poll()
    {
        if (_busy) { _again = true; return; } // llegó otra mientras se leía: se vuelve a leer al terminar
        _busy = true;
        try
        {
            var notes = await Notifications.GetAsync();
            IslandHub.NotesAccess = notes != null;
            // sin permiso: la isla no puede mostrarlas, así que Windows sigue con sus banners; se reintenta cada minuto
            _t.Interval = TimeSpan.FromSeconds(notes == null ? 60 : 30);
            if (notes == null) { NativeBanners.Release(); return; }
            if (!NativeBanners.Active) NativeBanners.Take();
            var ids = notes.Select(n => n.Id).ToHashSet();
            if (_seen != null)
                foreach (var n in notes.Where(n => !_seen.Contains(n.Id) && (DateTimeOffset.Now - n.Time).TotalMinutes < 2).Take(4).Reverse())
                {
                    // solo las que Windows no mostró: la primera de una app nueva, las de seguridad, llamadas y alarmas
                    // y las de apps sin banner por decisión del usuario las muestra (o no) Windows, nunca las dos
                    if (!NativeBanners.OwnedByIsland(n.Aumid))
                    {
                        if (n.Aumid != null) NativeBanners.Adopt(n.Aumid);
                        continue;
                    }
                    var note = n;
                    IslandHub.Post(new Activity
                    {
                        Kind = ActivityKind.Notification, Glyph = "\uEA8F", Image = n.Logo,
                        Title = n.Title != "" ? n.Title : n.App, Detail = n.Title != "" ? (n.Body != "" ? n.Body.Replace('\n', ' ') : n.App) : n.Body,
                        Short = n.App, Duration = TimeSpan.FromSeconds(5.5),
                        Click = () =>
                        {
                            if (note.Aumid != null)
                                try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + note.Aumid) { UseShellExecute = true }); } catch { }
                            _ = Notifications.Remove(note.Id);
                        },
                    });
                }
            else
                foreach (var n in notes) if (n.Aumid != null && !NativeBanners.OwnedByIsland(n.Aumid)) NativeBanners.Adopt(n.Aumid);
            _seen = ids;
        }
        catch (Exception ex) { App.Log(ex); }
        finally
        {
            _busy = false;
            if (_again) { _again = false; _soon.Stop(); _soon.Start(); }
        }
    }

    public void Dispose()
    {
        _t.Stop(); _soon.Stop(); _check.Stop();
        NativeBanners.Release(); // sin isla a cargo, Windows vuelve a mostrar sus banners
    }
}

// =====================================================================================================
/// <summary>
/// Descargas en curso en la carpeta Descargas: los navegadores escriben un archivo parcial (.crdownload, .part…)
/// y lo renombran al terminar. Se muestra el tamaño y la velocidad (el navegador no publica el total).
/// </summary>
sealed class DownloadSource : IDisposable
{
    static readonly string[] Partial = { ".crdownload", ".part", ".partial", ".opdownload", ".download" };
    readonly FileSystemWatcher _w;
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, (long Bytes, DateTime Seen)> _active = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Cuándo creció por última vez cada descarga: si deja de crecer (cancelada o en pausa, con el archivo
    /// parcial abandonado) se deja de mostrar; vuelve sola si crece otra vez.</summary>
    readonly Dictionary<string, DateTime> _grew = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Descargas quitadas a mano o abandonadas: no se vuelven a mostrar mientras no cambien.</summary>
    readonly Dictionary<string, long> _hidden = new(StringComparer.OrdinalIgnoreCase);
    static readonly TimeSpan Stalled = TimeSpan.FromSeconds(60);
    readonly string _dir;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    static string DownloadsDir()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
        {
            try { return Marshal.PtrToStringUni(p)!; } finally { Marshal.FreeCoTaskMem(p); }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    static bool IsPartial(string path) => Partial.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    static string Display(string partial)
    {
        var name = Path.GetFileName(partial);
        foreach (var e in Partial) if (name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) name = name[..^e.Length];
        return name.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Sin confirmar ", StringComparison.OrdinalIgnoreCase) ? "Descarga" : name;
    }

    public DownloadSource()
    {
        _dir = DownloadsDir();
        _w = new FileSystemWatcher(_dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size, InternalBufferSize = 16384 };
        _w.Created += (_, e) => { if (IsPartial(e.FullPath)) IslandHub.Ui.BeginInvoke(() => Track(e.FullPath)); };
        _w.Deleted += (_, e) => { if (IsPartial(e.FullPath)) IslandHub.Ui.BeginInvoke(() => { _hidden.Remove(e.FullPath); Untrack(e.FullPath); }); };
        // una descarga oculta (en pausa o quitada) que vuelve a crecer se muestra otra vez
        _w.Changed += (_, e) => { if (IsPartial(e.FullPath)) IslandHub.Ui.BeginInvoke(() => Resumed(e.FullPath)); };
        _w.Renamed += (_, e) => IslandHub.Ui.BeginInvoke(() => Renamed(e.OldFullPath, e.FullPath));
        _w.EnableRaisingEvents = true;
        _t.Tick += (_, _) => Tick();
    }

    void Resumed(string path)
    {
        if (_active.ContainsKey(path)) return;
        long size;
        try { size = new FileInfo(path).Length; } catch { return; }
        if (_hidden.TryGetValue(path, out var at) && at == size) return;
        _hidden.Remove(path);
        Track(path);
    }

    /// <summary>Deja de mostrar una descarga (botón × o abandonada) hasta que vuelva a crecer.</summary>
    void Hide(string path)
    {
        long size = -1;
        try { size = new FileInfo(path).Length; } catch { }
        _hidden[path] = size;
        Untrack(path);
    }

    void Track(string path)
    {
        if (_active.ContainsKey(path)) return;
        _active[path] = (0, DateTime.Now);
        _grew[path] = DateTime.Now;
        _t.Start();
        Tick();
    }

    void Untrack(string path)
    {
        if (!_active.Remove(path)) return;
        _grew.Remove(path);
        IslandHub.End("dl:" + path);
        if (_active.Count == 0) _t.Stop();
    }

    void Renamed(string from, string to)
    {
        bool wasPartial = IsPartial(from), isPartial = IsPartial(to);
        _hidden.Remove(from);
        if (wasPartial && isPartial) { Untrack(from); Track(to); return; }
        if (isPartial) { Track(to); return; }
        if (!wasPartial) return;
        Untrack(from);
        // terminó: aviso con acceso al archivo
        long size = 0;
        try { size = new FileInfo(to).Length; } catch { }
        string file = to;
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Download, Glyph = "\uE896", Title = "Descarga completada", Detail = $"{Path.GetFileName(to)} · {Size(size)}",
            Tint = IslandSources.Green, Progress = 1,
            Click = () => Open(file),
            Actions = { ("\uE838", "Mostrar en la carpeta", () => Reveal(file)) },
        });
    }

    void Tick()
    {
        foreach (var path in _active.Keys.ToList())
        {
            long bytes;
            try { var fi = new FileInfo(path); if (!fi.Exists) { Untrack(path); continue; } bytes = fi.Length; }
            catch { continue; }
            var (prev, seen) = _active[path];
            if (bytes != prev) _grew[path] = DateTime.Now;
            else if (_grew.TryGetValue(path, out var g) && DateTime.Now - g > Stalled) { Hide(path); continue; }
            double secs = Math.Max(0.5, (DateTime.Now - seen).TotalSeconds);
            double speed = (bytes - prev) / secs;
            _active[path] = (bytes, DateTime.Now);
            string p = path;
            IslandHub.Set(new Activity
            {
                Id = "dl:" + path, Kind = ActivityKind.Download, Glyph = "\uE896", Title = Display(path),
                Detail = speed > 1024 ? $"{Size(bytes)} · {Size((long)speed)}/s" : Size(bytes), Short = Size(bytes),
                Progress = double.NaN, Tint = IslandSources.Blue,
                Click = () => Process.Start(new ProcessStartInfo(_dir) { UseShellExecute = true }),
                Dismiss = () => Hide(p),
            });
        }
    }

    static void Open(string f) { try { Process.Start(new ProcessStartInfo(f) { UseShellExecute = true }); } catch { Reveal(f); } }
    static void Reveal(string f) { try { Process.Start("explorer.exe", $"/select,\"{f}\""); } catch { } }

    internal static string Size(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.#} MB" : $"{Math.Max(1, b / 1024)} KB";

    public void Dispose()
    {
        _t.Stop();
        _w.EnableRaisingEvents = false;
        _w.Dispose();
        foreach (var path in _active.Keys) IslandHub.End("dl:" + path);
        _active.Clear();
    }
}

// =====================================================================================================
internal enum PowerState { NoBattery, Battery, Charging, Plugged }

/// <summary>
/// Estado de la batería: porcentaje, si está conectada y cargando, y tiempo estimado (para llenarse o restante).
/// Lo lee la isla (reposo y desplegada) y lo actualiza <see cref="PowerSource"/> con los avisos de Windows.
/// </summary>
internal static class BatteryInfo
{
    public record Reading(PowerState State, int Pct, TimeSpan? Left)
    {
        public bool Full => State == PowerState.Plugged && Pct >= 99;
        public bool Online => State is PowerState.Charging or PowerState.Plugged;
    }

    /// <summary>Cambió el estado (en el hilo de la interfaz).</summary>
    public static event Action? Changed;
#if DEBUG
    /// <summary>Pruebas: estado simulado (no toca el sistema).</summary>
    internal static Reading? Fake;
#endif
    internal static void Raise() => Changed?.Invoke();

    static System.Windows.Forms.PowerStatus Ps => System.Windows.Forms.SystemInformation.PowerStatus;

    public static Reading Read()
    {
#if DEBUG
        if (Fake != null) return Fake;
#endif
        try
        {
            var ps = Ps;
            if (ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.NoSystemBattery || ps.BatteryLifePercent > 1)
                return new Reading(PowerState.NoBattery, 0, null);
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            bool online = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            TimeSpan? left = null;
            var state = online ? PowerState.Plugged : PowerState.Battery;
            // informe del sistema: si de verdad está cargando y a qué ritmo (para estimar cuánto falta)
            var rep = global::Windows.Devices.Power.Battery.AggregateBattery.GetReport();
            if (online && rep.Status == global::Windows.System.Power.BatteryStatus.Charging) state = PowerState.Charging;
            else if (online && rep.Status != global::Windows.System.Power.BatteryStatus.Idle && ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging)) state = PowerState.Charging;
            if (state == PowerState.Charging && rep.ChargeRateInMilliwatts is int rate && rate > 0 &&
                rep.FullChargeCapacityInMilliwattHours is int full && rep.RemainingCapacityInMilliwattHours is int rem && full > rem)
                left = TimeSpan.FromHours((full - rem) / (double)rate);
            else if (!online && ps.BatteryLifeRemaining > 0) left = TimeSpan.FromSeconds(ps.BatteryLifeRemaining);
            if (left is { } l && (l.TotalMinutes < 1 || l.TotalHours > 24)) left = null;
            return new Reading(state, pct, left);
        }
        catch { return new Reading(PowerState.NoBattery, 0, null); }
    }

    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Max(1, t.Minutes)} min";

    /// <summary>Texto del estado: «Cargando», «Carga completa», «Conectado, sin cargar» o «Usando la batería».</summary>
    public static string Title(Reading r) => r.State switch
    {
        PowerState.Charging => "Cargando",
        PowerState.Plugged => r.Pct >= 99 ? "Carga completa" : "Conectado, sin cargar",
        _ => "Usando la batería",
    };

    public static string Detail(Reading r) => r.Left is { } l
        ? $"{r.Pct} % · " + (r.State == PowerState.Charging ? $"lleno en {Time(l)}" : $"quedan {Time(l)}")
        : $"{r.Pct} %";
}

/// <summary>
/// Cargador conectado o desconectado, carga completa (avisos de Windows: informe de la batería y cambio de energía)
/// y batería baja (comprobación por minuto). Con <c>animated</c> apagado solo se avisa de la batería baja.
/// </summary>
sealed class PowerSource : IDisposable
{
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly bool _animated;
    BatteryInfo.Reading _last;
    int _warned = 101;
    bool _hooked;

    public PowerSource(bool animated)
    {
        _animated = animated;
        _last = BatteryInfo.Read();
        if (_last.State == PowerState.NoBattery) return;
        SystemEvents.PowerModeChanged += OnPower;
        try { global::Windows.Devices.Power.Battery.AggregateBattery.ReportUpdated += OnReport; _hooked = true; } catch { }
        _debounce.Tick += (_, _) => { _debounce.Stop(); Check(); };
        _t.Tick += (_, _) => { CheckLow(); Check(); };
        _t.Start();
    }

    void OnPower(object? s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.StatusChange) Kick(); }
    void OnReport(global::Windows.Devices.Power.Battery b, object e) => Kick();
    // los dos avisos llegan juntos y varias veces: se resumen en una lectura
    void Kick() => IslandHub.Ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });

    void Check()
    {
        var r = BatteryInfo.Read();
        var prev = _last;
        _last = r;
        if (r.State == prev.State && r.Pct == prev.Pct) return;
        BatteryInfo.Raise();
        if (!_animated) return;
        bool plugged = r.Online && !prev.Online, unplugged = !r.Online && prev.Online, filled = r.Full && !prev.Full && prev.Online;
        if (r.Online) _warned = 101;
        if (!plugged && !unplugged && !filled) return;
        Post(r, plugged ? prev.Pct : r.Pct);
    }

    internal static void Post(BatteryInfo.Reading r, int fromPct) => IslandHub.Post(new Activity
    {
        Kind = ActivityKind.Battery, Group = "power", Glyph = r.Online ? "\uE83E" : "\uE859",
        Title = BatteryInfo.Title(r), Detail = BatteryInfo.Detail(r), Short = $"{r.Pct} %",
        Progress = r.Pct / 100.0, From = fromPct / 100.0,
        Tint = r.Online ? IslandSources.Green : r.Pct <= 20 ? IslandSources.Red : (Color?)null,
        Duration = TimeSpan.FromSeconds(3.4),
        Click = () => Process.Start(new ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true }),
    });

    void CheckLow()
    {
        var r = BatteryInfo.Read();
        if (r.Online || r.State == PowerState.NoBattery) return;
        int pct = r.Pct;
        int level = pct <= 10 ? 10 : pct <= 20 ? 20 : 101;
        if (level >= _warned) return;
        _warned = level;
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Alert, Glyph = "\uE850", Title = "Batería baja", Detail = $"Queda {pct} %. Conecta el cargador.",
            Progress = pct / 100.0, Tint = IslandSources.Red, Duration = TimeSpan.FromSeconds(8),
            Click = () => Process.Start(new ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true }),
        });
    }

    public void Dispose()
    {
        _t.Stop();
        _debounce.Stop();
        SystemEvents.PowerModeChanged -= OnPower;
        if (_hooked) try { global::Windows.Devices.Power.Battery.AggregateBattery.ReportUpdated -= OnReport; } catch { }
    }
}

// =====================================================================================================
/// <summary>Conexión de red: avisos de Windows al cambiar las direcciones; se resume con un pequeño retardo.</summary>
sealed class NetworkSource : IDisposable
{
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromSeconds(2.5) };
    (NetKind Kind, string? Name) _last;
    bool _internet;

    public NetworkSource()
    {
        var n = Network.Get();
        _last = (n.Kind, n.Name);
        _internet = HasInternet();
        NetworkChange.NetworkAddressChanged += OnChange;
        NetworkChange.NetworkAvailabilityChanged += OnAvail;
        // Windows avisa también cuando cambia el acceso a Internet (la prueba de conectividad del sistema)
        try { global::Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnStatus; } catch { }
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await Check(); };
    }

    void OnChange(object? s, EventArgs e) => IslandHub.Ui.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
    void OnAvail(object? s, NetworkAvailabilityEventArgs e) => OnChange(s, e);
    void OnStatus(object s) => OnChange(null, EventArgs.Empty);

    static bool HasInternet()
    {
        try
        {
            var p = global::Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            return p?.GetNetworkConnectivityLevel() == global::Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess;
        }
        catch { return true; } // sin poder saberlo, no se alarma
    }

    async Task Check()
    {
        var (n, internet) = await Task.Run(() => (Network.Get(), HasInternet()));
        var cur = (n.Kind, n.Name);
        bool lostNet = cur != _last, internetChanged = internet != _internet;
        var was = _last;
        _last = cur;
        _internet = internet;
        string name = n.Name ?? (n.Kind == NetKind.Ethernet ? "Ethernet" : "");
        if (lostNet)
        {
            IslandHub.Post(n.Kind switch
            {
                NetKind.Wifi => new Activity { Kind = ActivityKind.Network, Group = "net", Glyph = "\uE701", Title = internet ? "Wi-Fi conectado" : "Wi-Fi sin Internet", Detail = name, Tint = internet ? IslandSources.Blue : IslandSources.Orange, Duration = TimeSpan.FromSeconds(3), Click = () => Settings("ms-settings:network-wifi") },
                NetKind.Ethernet => new Activity { Kind = ActivityKind.Network, Group = "net", Glyph = "\uE839", Title = internet ? "Conectado por cable" : "Cable sin Internet", Detail = name, Tint = internet ? IslandSources.Blue : IslandSources.Orange, Duration = TimeSpan.FromSeconds(3), Click = () => Settings("ms-settings:network-ethernet") },
                _ => new Activity { Kind = ActivityKind.Network, Group = "net", Glyph = "\uEB55", Title = "Sin conexión", Detail = was.Name is { Length: > 0 } old ? $"Se desconectó de {old}" : "Se perdió la conexión de red", Tint = IslandSources.Orange, Duration = TimeSpan.FromSeconds(5), Click = () => Settings("ms-settings:network") },
            });
            return;
        }
        if (internetChanged && n.Kind != NetKind.None)
            IslandHub.Post(internet
                ? new Activity { Kind = ActivityKind.Network, Group = "net", Glyph = n.Kind == NetKind.Wifi ? "\uE701" : "\uE839", Title = "Internet recuperado", Detail = name, Tint = IslandSources.Green, Duration = TimeSpan.FromSeconds(3), Click = () => Settings("ms-settings:network") }
                : new Activity { Kind = ActivityKind.Network, Group = "net", Glyph = "\uE871", Title = "Sin acceso a Internet", Detail = name != "" ? $"Conectado a {name}, pero sin Internet" : "La red no tiene salida a Internet", Tint = IslandSources.Orange, Duration = TimeSpan.FromSeconds(5), Click = () => Settings("ms-settings:network") });
    }

    static void Settings(string uri) { try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } }

    public void Dispose()
    {
        _debounce.Stop();
        NetworkChange.NetworkAddressChanged -= OnChange;
        NetworkChange.NetworkAvailabilityChanged -= OnAvail;
        try { global::Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnStatus; } catch { }
    }
}

// =====================================================================================================
/// <summary>Bluetooth: radio encendida o apagada y dispositivos que se conectan o desconectan (auriculares, mouse…).</summary>
sealed class BluetoothSource : IDisposable
{
    Radio? _radio;
    RadioState _state;
    DeviceWatcher? _watch;
    readonly Dictionary<string, string> _names = new();
    bool _ready;

    public BluetoothSource() => _ = Init();

    async Task Init()
    {
        try
        {
            _radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (_radio == null) return;
            _state = _radio.State;
            _radio.StateChanged += OnRadio;
            _watch = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
            _watch.Added += (_, d) =>
            {
                _names[d.Id] = d.Name;
                if (_ready) Post(d.Name, true);
            };
            _watch.Removed += (_, d) =>
            {
                if (_names.Remove(d.Id, out var name) && _ready) Post(name, false);
            };
            _watch.Updated += (_, _) => { };
            _watch.EnumerationCompleted += (_, _) => _ready = true; // los ya conectados no avisan
            _watch.Start();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void OnRadio(Radio r, object e)
    {
        var st = r.State;
        if (st == _state) return;
        _state = st;
        bool on = st == RadioState.On;
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Bluetooth, Glyph = "\uE702", Title = on ? "Bluetooth activado" : "Bluetooth desactivado",
            Tint = on ? IslandSources.Blue : null, Duration = TimeSpan.FromSeconds(2.5),
            Click = () => Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }),
        });
    }

    static void Post(string name, bool connected) => IslandHub.Post(new Activity
    {
        Kind = ActivityKind.Bluetooth, Glyph = connected ? "\uE702" : "\uF140", Title = name == "" ? "Dispositivo Bluetooth" : name,
        Detail = connected ? "Conectado" : "Desconectado", Tint = connected ? IslandSources.Blue : null, Duration = TimeSpan.FromSeconds(3),
        Click = () => Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }),
    });

    public void Dispose()
    {
        if (_radio != null) _radio.StateChanged -= OnRadio;
        try { if (_watch?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _watch.Stop(); } catch { }
    }
}

// =====================================================================================================
/// <summary>
/// Volumen: aviso de Windows (Core Audio) al cambiar el nivel o el silencio, y al cambiar la salida predeterminada
/// (audífonos, altavoces, HDMI). Sin lecturas periódicas. Los cambios hechos desde Azura no se anuncian.
/// </summary>
sealed class VolumeSource : IDisposable, Audio.IAudioEndpointVolumeCallback, Audio.IMMNotificationClient
{
    Audio.IMMDeviceEnumerator? _en;
    Audio.IMMDevice? _dev;
    Audio.IAudioEndpointVolume? _vol;
    IntPtr _cb;
    readonly DateTime _born = DateTime.Now;
    (float Level, bool Muted) _last = (-1, false);
    (string Name, bool Headphones)? _out;
    double _shown = -1;
    bool _disposed;
    readonly DispatcherTimer _devDebounce = new() { Interval = TimeSpan.FromSeconds(1) };

    public VolumeSource()
    {
        _en = (Audio.IMMDeviceEnumerator)new Audio.MMDeviceEnumerator();
        _en.RegisterEndpointNotificationCallback(this);
        _devDebounce.Tick += (_, _) => { _devDebounce.Stop(); Reattach(announce: true); };
        Reattach(announce: false);
#if DEBUG
        Audio.TestChanged += OnTest;
#endif
    }

#if DEBUG
    void OnTest(float level, bool muted) { if ((DateTime.Now - _born).TotalSeconds < 2) return; Changed(level, muted); }
#endif

    void Reattach(bool announce)
    {
        if (_disposed || _en == null) return;
        Detach();
        try
        {
            _en.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var d);
            _dev = d;
            var iid = typeof(Audio.IAudioEndpointVolume).GUID;
            d.Activate(ref iid, 23, IntPtr.Zero, out var o);
            _vol = (Audio.IAudioEndpointVolume)o;
            _cb = Marshal.GetComInterfaceForObject(this, typeof(Audio.IAudioEndpointVolumeCallback));
            _vol.RegisterControlChangeNotify(_cb);
            _vol.GetMasterVolumeLevelScalar(out var l);
            _vol.GetMute(out var m);
            _last = (l, m);
        }
        catch { Detach(); }
        var prev = _out;
        _out = Audio.Output();
        if (announce && _out is { } now && now.Name != prev?.Name)
            IslandHub.Post(new Activity
            {
                Kind = ActivityKind.Volume, Group = "vol", Transient = true, Glyph = now.Headphones ? "\uE7F6" : "\uE7F5",
                Title = now.Headphones ? "Audífonos" : "Salida de audio", Detail = now.Name,
                Progress = _last.Level, Tint = IslandSources.Blue, Duration = TimeSpan.FromSeconds(2.6),
                Click = () => Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }),
            });
    }

    void Detach()
    {
        try { if (_vol != null && _cb != IntPtr.Zero) _vol.UnregisterControlChangeNotify(_cb); } catch { }
        if (_cb != IntPtr.Zero) { Marshal.Release(_cb); _cb = IntPtr.Zero; }
        foreach (var o in new object?[] { _vol, _dev }) if (o != null) try { Marshal.ReleaseComObject(o); } catch { }
        _vol = null; _dev = null;
    }

    // llega en un hilo de audio: solo se copian los datos y se pasa a la interfaz
    int Audio.IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
    {
        try
        {
            var ctx = Marshal.PtrToStructure<Guid>(data);
            bool muted = Marshal.ReadInt32(data + 16) != 0;
            float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data + 20));
            if (ctx == Audio.OwnContext) { _last = (level, muted); return 0; } // lo cambió Azura (barra, configuración rápida)
            IslandHub.Ui.BeginInvoke(() => Changed(level, muted));
        }
        catch { }
        return 0;
    }

    void Changed(float level, bool muted)
    {
        if (_disposed || (DateTime.Now - _born).TotalSeconds < 2) { _last = (level, muted); return; }
        if (Math.Abs(level - _last.Level) < 0.004 && muted == _last.Muted) return; // el controlador repite el aviso
        _last = (level, muted);
        int pct = (int)Math.Round(level * 100);
        bool head = _out?.Headphones == true;
        string glyph = muted || pct == 0 ? "\uE74F" : head ? "\uE7F6" : pct < 34 ? "\uE993" : pct < 67 ? "\uE994" : "\uE995";
        double from = _shown < 0 ? level : _shown;
        _shown = muted ? 0 : level;
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Volume, Group = "vol", Transient = true, Glyph = glyph,
            Title = muted ? "Silenciado" : "Volumen", Detail = _out?.Name ?? "", Short = muted ? "" : $"{pct} %",
            Progress = muted ? 0 : level, From = from, Duration = TimeSpan.FromSeconds(1.8),
            Click = () => Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }),
        });
    }

    void Audio.IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id)
    {
        if (flow != 0 || role != 1) return;
        IslandHub.Ui.BeginInvoke(() => { _devDebounce.Stop(); _devDebounce.Start(); });
    }
    void Audio.IMMNotificationClient.OnDeviceStateChanged(string id, int state) { }
    void Audio.IMMNotificationClient.OnDeviceAdded(string id) { }
    void Audio.IMMNotificationClient.OnDeviceRemoved(string id) { }
    void Audio.IMMNotificationClient.OnPropertyValueChanged(string id, Audio.PropKey key) { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
#if DEBUG
        Audio.TestChanged -= OnTest;
#endif
        _devDebounce.Stop();
        Detach();
        try { _en?.UnregisterEndpointNotificationCallback(this); } catch { }
        if (_en != null) try { Marshal.ReleaseComObject(_en); } catch { }
        _en = null;
    }
}

// =====================================================================================================
/// <summary>
/// Dispositivos USB que se conectan o desconectan (memorias, teléfonos, ratones, cámaras…), con el nombre que
/// Windows muestra en «Dispositivos». Aviso del sistema (DeviceWatcher); los que ya estaban conectados no avisan.
/// </summary>
sealed class UsbSource : IDisposable
{
    // GUID_DEVINTERFACE_USB_DEVICE: una interfaz por cada dispositivo USB (los compuestos comparten contenedor)
    const string Selector = "System.Devices.InterfaceClassGuid:=\"{A5DCBF10-6530-11D2-901F-00C04FB951ED}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
    static readonly string[] Props = { "System.Devices.ContainerId" };
    readonly DeviceWatcher _watch;
    readonly Dictionary<string, Guid> _ids = new();             // interfaz → contenedor
    readonly Dictionary<Guid, string> _names = new();           // contenedor → nombre
    bool _ready;

    public UsbSource()
    {
        _watch = DeviceInformation.CreateWatcher(Selector, Props, DeviceInformationKind.DeviceInterface);
        _watch.Added += (w, d) => { _ = Added(d); };
        _watch.Removed += (_, u) => IslandHub.Ui.BeginInvoke(() => Removed(u.Id));
        _watch.Updated += (_, _) => { };
        _watch.EnumerationCompleted += (_, _) => _ready = true;
        _watch.Start();
    }

    // contenedor del propio equipo: concentradores, cámara y lector internos (se llama como el PC)
    static readonly Guid ThisPc = new("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    async Task Added(DeviceInformation d)
    {
        bool live = _ready; // se decide al llegar el aviso: los que ya estaban conectados al empezar no se anuncian
        try
        {
            if (d.Properties.TryGetValue("System.Devices.ContainerId", out var c) && c is Guid container && container != ThisPc)
            {
                string name = d.Name;
                try
                {
                    var box = await DeviceInformation.CreateFromIdAsync("{" + container + "}", null, DeviceInformationKind.DeviceContainer);
                    if (!string.IsNullOrWhiteSpace(box?.Name)) name = box.Name;
                }
                catch { }
                await IslandHub.Ui.InvokeAsync(() =>
                {
                    bool known = _ids.ContainsValue(container);
                    _ids[d.Id] = container;
                    _names[container] = name;
                    if (live && !known && Useful(name)) Post(name, true);
                });
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void Removed(string id)
    {
        if (!_ids.Remove(id, out var container)) return;
        if (_ids.ContainsValue(container)) return; // aún quedan partes del mismo dispositivo
        if (_names.Remove(container, out var name) && _ready && Useful(name)) Post(name, false);
    }

    // concentradores internos y controladores genéricos no interesan
    static bool Useful(string name) => name.Length > 0 && !name.Contains("Hub", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("concentrador", StringComparison.OrdinalIgnoreCase) && !name.Contains("Root", StringComparison.OrdinalIgnoreCase);

    static void Post(string name, bool connected) => IslandHub.Post(new Activity
    {
        Kind = ActivityKind.Device, Glyph = connected ? "\uE88E" : "\uE8AB", Title = name,
        Detail = connected ? "Dispositivo USB conectado" : "Dispositivo USB desconectado",
        Tint = connected ? IslandSources.Blue : null, Duration = TimeSpan.FromSeconds(3),
        Click = () => Process.Start(new ProcessStartInfo("ms-settings:usb") { UseShellExecute = true }),
    });

    public void Dispose()
    {
        try { if (_watch.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _watch.Stop(); } catch { }
    }
}

// =====================================================================================================
/// <summary>
/// Micrófono y cámara en uso (como los puntos naranja y verde del iPhone). Windows anota en el registro del usuario
/// qué app los usa y desde cuándo; se lee cada 3 s y solo esas claves.
/// </summary>
sealed class PrivacySource : IDisposable
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(3) };
    string? _mic, _cam;

    public PrivacySource()
    {
        _t.Tick += (_, _) => Check();
        _t.Start();
        Check();
    }

    void Check()
    {
        Update("priv:mic", ref _mic, InUse("microphone"), "\uE720", "Micrófono en uso", IslandSources.Orange);
        Update("priv:cam", ref _cam, InUse("webcam"), "\uE714", "Cámara en uso", IslandSources.Green);
    }

    static void Update(string id, ref string? last, string? app, string glyph, string title, Color tint)
    {
        if (app == last) return;
        last = app;
        if (app == null) { IslandHub.End(id); return; }
        IslandHub.Set(new Activity { Id = id, Kind = ActivityKind.Privacy, Glyph = glyph, Title = title, Detail = app, Tint = tint });
    }

    /// <summary>Nombre de la app que lo está usando ahora, o null.</summary>
    static string? InUse(string cap)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Root + cap);
            if (k == null) return null;
            var hit = Scan(k, false);
            if (hit != null) return hit;
            using var np = k.OpenSubKey("NonPackaged");
            return np == null ? null : Scan(np, true);
        }
        catch { return null; }
    }

    static string? Scan(RegistryKey parent, bool exePaths)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            if (name == "NonPackaged") continue;
            using var sk = parent.OpenSubKey(name);
            if (sk?.GetValue("LastUsedTimeStop") is long stop && stop == 0 && sk.GetValue("LastUsedTimeStart") is long start && start != 0)
            {
                if (exePaths) return Path.GetFileNameWithoutExtension(name.Replace('#', '\\'));
                var n = name.Split('_')[0];
                int dot = n.LastIndexOf('.');
                return dot >= 0 ? n[(dot + 1)..] : n;
            }
        }
        return null;
    }

    public void Dispose()
    {
        _t.Stop();
        IslandHub.End("priv:mic");
        IslandHub.End("priv:cam");
    }
}

// =====================================================================================================
/// <summary>
/// Tareas del sistema: CPU o memoria saturadas (sostenido), app que no responde, uso alto del límite de Claude
/// y reinicio pendiente por actualizaciones. Una muestra cada 5 s, sin WMI.
/// </summary>
sealed class SystemSource : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Low, High; public ulong V => ((ulong)High << 32) | Low; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(5) };
    ulong _idle, _total;
    int _hot, _memHot, _ticks;
    DateTime _cpuWarned = DateTime.MinValue, _memWarned = DateTime.MinValue;
    IntPtr _hung;
    double _claudeWarned;

    public SystemSource()
    {
        Cpu();
        _t.Tick += (_, _) => Tick();
        _t.Start();
        AiUsage.Changed += CheckClaude;
        CheckReboot();
    }

    double Cpu()
    {
        if (!GetSystemTimes(out var i, out var k, out var u)) return 0;
        ulong idle = i.V, total = k.V + u.V, di = idle - _idle, dt = total - _total;
        _idle = idle; _total = total;
        return dt == 0 ? 0 : Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    void Tick()
    {
        _ticks++;
        double cpu = Cpu();
        _hot = cpu >= 92 ? _hot + 1 : 0;
        if (_hot >= 4 && (DateTime.Now - _cpuWarned).TotalMinutes > 15) // unos 20 s seguidos
        {
            _cpuWarned = DateTime.Now;
            _ = WarnCpu(cpu);
        }
        var ram = SysMetrics.Ram();
        _memHot = ram.Pct >= 93 ? _memHot + 1 : 0;
        if (_memHot >= 3 && (DateTime.Now - _memWarned).TotalMinutes > 15)
        {
            _memWarned = DateTime.Now;
            IslandHub.Post(new Activity
            {
                Kind = ActivityKind.Alert, Glyph = "\uE964", Title = "Memoria casi llena", Detail = $"{ram.Pct:0} % en uso ({ram.UsedGb:0.0} de {ram.TotalGb:0} GB)",
                Progress = ram.Pct / 100, Tint = IslandSources.Orange, Duration = TimeSpan.FromSeconds(7), Click = TaskManager,
            });
        }
        CheckHung();
        if (_ticks % 120 == 0) CheckReboot(); // cada 10 min
    }

    async Task WarnCpu(double cpu)
    {
        // proceso que más consume: dos lecturas separadas por un segundo, fuera de la interfaz
        string? top = await Task.Run(() =>
        {
            try
            {
                var a = new Dictionary<int, (string Name, TimeSpan T)>();
                foreach (var p in Process.GetProcesses()) { try { a[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { } finally { p.Dispose(); } }
                Thread.Sleep(1000);
                string? best = null; double max = 0;
                foreach (var p in Process.GetProcesses())
                {
                    try { if (p.Id != 0 && a.TryGetValue(p.Id, out var x)) { var d = (p.TotalProcessorTime - x.T).TotalMilliseconds; if (d > max) { max = d; best = x.Name; } } }
                    catch { }
                    finally { p.Dispose(); }
                }
                return best;
            }
            catch { return null; }
        });
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Alert, Glyph = "\uE9D9", Title = "Uso de CPU alto", Detail = top != null ? $"{cpu:0} % · sobre todo {top}" : $"{cpu:0} %",
            Progress = cpu / 100, Tint = IslandSources.Orange, Duration = TimeSpan.FromSeconds(7), Click = TaskManager,
        });
    }

    void CheckHung()
    {
        var fg = Native.GetForegroundWindow();
        bool hung = fg != IntPtr.Zero && IsHungAppWindow(fg);
        if (!hung) { if (_hung != IntPtr.Zero) { _hung = IntPtr.Zero; IslandHub.End("hung"); } return; }
        if (fg == _hung) return;
        _hung = fg;
        string name = "La app";
        try { GetWindowThreadProcessId(fg, out int pid); using var p = Process.GetProcessById(pid); name = p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } d ? d : p.ProcessName; } catch { }
        IslandHub.Set(new Activity
        {
            Id = "hung", Kind = ActivityKind.Alert, Glyph = "\uE7BA", Title = $"{name} no responde", Detail = "Espera un momento o ciérrala desde el Administrador de tareas",
            Short = "No responde", Tint = IslandSources.Red, Click = TaskManager,
        });
    }

    void CheckClaude()
    {
        var w = ClaudeLimits.Last?.Windows.FirstOrDefault();
        if (w == null) return;
        double level = w.Pct >= 95 ? 95 : w.Pct >= 80 ? 80 : 0;
        if (level == 0) { _claudeWarned = 0; return; }
        if (level <= _claudeWarned) return;
        _claudeWarned = level;
        string reset = w.ResetsAt is { } r ? $" · se renueva a las {r.LocalDateTime:HH:mm}" : "";
        IslandHub.Post(new Activity
        {
            Kind = ActivityKind.Alert, Glyph = "\uE8F2", Title = $"Claude: {w.Pct:0} % del límite", Detail = w.Name + reset,
            Progress = w.Pct / 100, Tint = level >= 95 ? IslandSources.Red : IslandSources.Orange, Duration = TimeSpan.FromSeconds(7),
        });
    }

    void CheckReboot()
    {
        bool pending = false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            pending = k != null;
        }
        catch { }
        if (!pending) { IslandHub.End("reboot"); return; }
        if (IslandHub.Get("reboot") != null) return;
        IslandHub.Set(new Activity
        {
            Id = "reboot", Kind = ActivityKind.Task, Glyph = "\uE895", Title = "Reinicio pendiente", Detail = "Windows Update necesita reiniciar para terminar",
            Click = () => Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }),
        });
    }

    static void TaskManager() { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } }

    public void Dispose()
    {
        _t.Stop();
        AiUsage.Changed -= CheckClaude;
    }
}
