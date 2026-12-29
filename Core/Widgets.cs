using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AzuraShell.Core;

/// <summary>Tipos de widget de escritorio.</summary>
/// <remarks>Se guardan por número: los nuevos van siempre al final.</remarks>
public enum WidgetKind { Reloj, RelojDigital, Calendario, Clima, Sistema, Bateria, Info, Accesos, RelojProfundo }

/// <summary>Tamaños normalizados de los widgets (ver <see cref="AzuraShell.UI.WidgetMetrics"/>).</summary>
public enum WidgetSize { Pequeño, Mediano, Grande }

/// <summary>Un widget colocado en el escritorio (posición en píxeles DIP de pantalla virtual).</summary>
public class WidgetConfig
{
    public WidgetKind Kind { get; set; }
    public WidgetSize? Size { get; set; }   // null = el tamaño predeterminado de ese widget
    public double? X { get; set; }   // null = aún sin colocar (se ubica solo la primera vez)
    public double? Y { get; set; }
    public double Scale { get; set; } = 1.0;
    public bool Hour12 { get; set; }            // relojes: formato de 12 horas (a. m. / p. m.)
    public bool ShowDate { get; set; } = true;  // relojes: la fecha (en el reloj ambiental, la fecha completa)
    public bool ShowDay { get; set; } = true;   // reloj ambiental: el día de la semana
    public double Opacity { get; set; } = 1.0;  // reloj ambiental: transparencia elegida (30–100 %)
}

/// <summary>Mediciones del sistema baratas (sin WMI ni contadores de rendimiento).</summary>
internal static class SysMetrics
{
    [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Low, High; public ulong V => ((ulong)High << 32) | Low; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    static ulong _idle, _total;

    /// <summary>Uso de CPU (0–100) desde la llamada anterior.</summary>
    public static double Cpu()
    {
        if (!GetSystemTimes(out var i, out var k, out var u)) return 0;
        ulong idle = i.V, total = k.V + u.V; // kernel incluye idle
        ulong di = idle - _idle, dt = total - _total;
        _idle = idle; _total = total;
        return dt == 0 ? 0 : Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    /// <summary>(porcentaje usado, GB usados, GB totales).</summary>
    public static (double Pct, double UsedGb, double TotalGb) Ram()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        double t = m.ullTotalPhys / 1073741824.0, a = m.ullAvailPhys / 1073741824.0;
        return (m.dwMemoryLoad, t - a, t);
    }

    /// <summary>Disco del sistema: (porcentaje usado, GB libres, GB totales).</summary>
    public static (double Pct, double FreeGb, double TotalGb) Disk()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            double t = d.TotalSize / 1073741824.0, f = d.AvailableFreeSpace / 1073741824.0;
            return (t <= 0 ? 0 : 100 * (t - f) / t, f, t);
        }
        catch { return (0, 0, 0); }
    }

    /// <summary>(porcentaje 0–100 o -1 sin batería, enchufado, minutos restantes o -1).</summary>
    public static (int Pct, bool Plugged, int Minutes) Battery()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        bool has = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1;
        return (has ? (int)Math.Round(ps.BatteryLifePercent * 100) : -1,
                ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online,
                ps.BatteryLifeRemaining > 0 ? ps.BatteryLifeRemaining / 60 : -1);
    }

    static string? _cpuName;
    public static string CpuName()
    {
        if (_cpuName != null) return _cpuName;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            _cpuName = (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Procesador";
        }
        catch { _cpuName = "Procesador"; }
        return _cpuName;
    }

    public static string WindowsName()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string name = k?.GetValue("ProductName") as string ?? "Windows";
            int build = Environment.OSVersion.Version.Build;
            if (build >= 22000) name = name.Replace("Windows 10", "Windows 11"); // ProductName no se actualizó en 11
            string disp = k?.GetValue("DisplayVersion") as string ?? "";
            return $"{name} {disp}".Trim();
        }
        catch { return "Windows"; }
    }
}
