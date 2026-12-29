using global::Windows.Devices.Radios;

namespace AzuraShell.Core;

/// <summary>Controles de la configuración rápida: radios (Wi-Fi, Bluetooth, modo avión), brillo y ahorro de energía.</summary>
internal static class QuickControls
{
    static bool _asked;

    static async Task<IReadOnlyList<Radio>> Radios()
    {
        try
        {
            if (!_asked) { _asked = true; await Radio.RequestAccessAsync(); }
            return await Radio.GetRadiosAsync();
        }
        catch { return Array.Empty<Radio>(); }
    }

    /// <summary>Estado de la radio (null si el equipo no la tiene).</summary>
    public static async Task<bool?> GetRadio(RadioKind kind)
    {
        var r = (await Radios()).FirstOrDefault(x => x.Kind == kind);
        return r == null ? null : r.State == RadioState.On;
    }

    public static async Task<bool> SetRadio(RadioKind kind, bool on)
    {
        bool ok = false;
        foreach (var r in (await Radios()).Where(x => x.Kind == kind))
        {
            try { ok |= await r.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed; } catch { }
        }
        return ok;
    }

    // modo avión: se apagan todas las radios y se recuerda cuáles estaban encendidas
    static readonly HashSet<RadioKind> _beforeAirplane = new();

    public static async Task<bool> GetAirplane()
    {
        var all = await Radios();
        return all.Count > 0 && all.All(r => r.State != RadioState.On);
    }

    public static async Task SetAirplane(bool on)
    {
        var all = await Radios();
        if (on)
        {
            _beforeAirplane.Clear();
            foreach (var r in all.Where(r => r.State == RadioState.On)) _beforeAirplane.Add(r.Kind);
            foreach (var r in all) { try { await r.SetStateAsync(RadioState.Off); } catch { } }
        }
        else
        {
            foreach (var r in all)
            {
                if (_beforeAirplane.Count > 0 && !_beforeAirplane.Contains(r.Kind)) continue;
                try { await r.SetStateAsync(RadioState.On); } catch { }
            }
        }
    }

    public static bool EnergySaverOn()
    {
        try { return global::Windows.System.Power.PowerManager.EnergySaverStatus == global::Windows.System.Power.EnergySaverStatus.On; }
        catch { return false; }
    }

    // ---------------------------------------------------------------- brillo (pantalla integrada, vía WMI)
    static dynamic? Wmi()
    {
        var t = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (t == null) return null;
        dynamic loc = Activator.CreateInstance(t)!;
        return loc.ConnectServer(".", "root\\WMI");
    }

    /// <summary>Brillo actual 0–100, o null si la pantalla no permite cambiarlo (monitores externos).</summary>
    public static int? GetBrightness()
    {
        try
        {
            var svc = Wmi();
            if (svc == null) return null;
            foreach (dynamic o in svc.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                return Convert.ToInt32(o.CurrentBrightness);
        }
        catch { }
        return null;
    }

    static int _pending = -1;
    static Task? _setter;

    /// <summary>Cambia el brillo sin bloquear: mientras se arrastra el control solo se aplica el último valor.</summary>
    public static void SetBrightness(int value)
    {
        Interlocked.Exchange(ref _pending, Math.Clamp(value, 0, 100));
        if (_setter is { IsCompleted: false }) return;
        _setter = Task.Run(() =>
        {
            int v;
            while ((v = Interlocked.Exchange(ref _pending, -1)) >= 0)
            {
                try
                {
                    var svc = Wmi();
                    if (svc == null) return;
                    foreach (dynamic o in svc.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                        o.WmiSetBrightness(1, (byte)v);
                }
                catch { return; }
            }
        });
    }
}
