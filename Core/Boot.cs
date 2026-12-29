using System.Diagnostics;
using System.IO;

namespace AzuraShell.Core;

/// <summary>
/// Línea de tiempo del arranque (ms desde que Windows creó el proceso), en %APPDATA%\AzuraShell\arranque.log.
/// Se sobrescribe en cada inicio: sirve para ver qué tarda al iniciar sesión sin depurador.
/// </summary>
internal static class Boot
{
    static readonly List<string> _lines = new();
    static readonly DateTime _start = Process.GetCurrentProcess().StartTime;
    static bool _done;

    public static void Mark(string step)
    {
        if (_done) return;
        lock (_lines) _lines.Add($"{(DateTime.Now - _start).TotalMilliseconds,7:0} ms  {step}");
    }

    /// <summary>Escribe la línea de tiempo (una vez, ya arrancado todo).</summary>
    public static void Flush(string args)
    {
        if (_done) return;
        Mark("listo");
        _done = true;
        try
        {
            var head = $"Arranque {_start:yyyy-MM-dd HH:mm:ss.fff} ({args}); sesión iniciada hace {UptimeSinceLogon()}";
            lock (_lines) File.WriteAllLines(Path.Combine(Settings.Dir, "arranque.log"), new[] { head }.Concat(_lines));
        }
        catch { }
    }

    /// <summary>Cuánto pasó desde que arrancó el Explorador de esta sesión (≈ inicio de sesión) hasta este proceso.</summary>
    static string UptimeSinceLogon()
    {
        try
        {
            var ex = Process.GetProcessesByName("explorer").Select(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).Min();
            return ex == DateTime.MaxValue ? "?" : $"{(_start - ex).TotalSeconds:0.0} s (Explorador {ex:HH:mm:ss})";
        }
        catch { return "?"; }
    }
}
