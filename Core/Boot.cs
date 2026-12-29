using System.Diagnostics;
using System.IO;

namespace AzuraShell.Core;

/// <summary>
/// Línea de tiempo del arranque (ms desde que Windows creó el proceso), en %APPDATA%\AzuraShell\arranque.log.
/// Guarda los últimos arranques (el más reciente arriba): sirve para ver qué tarda al iniciar sesión, qué tema se
/// cargó y si hubo que volver a aplicar algo que Windows cambió, sin depurador.
/// </summary>
internal static class Boot
{
    static readonly List<string> _lines = new();
    static readonly DateTime _start = Process.GetCurrentProcess().StartTime;
    static bool _done;
    const int Keep = 12;
    static string LogPath => Path.Combine(Settings.Dir, "arranque.log");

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
            List<string> entry;
            lock (_lines) entry = new[] { head }.Concat(_lines).ToList();
            Write(entry);
        }
        catch { }
    }

    /// <summary>Añade una línea al arranque actual (también después de «listo», p. ej. la guardia del tema).</summary>
    public static void Note(string line)
    {
        if (!_done) { Mark(line); return; }
        try
        {
            var all = Read();
            if (all.Count == 0) return;
            all[0].Add($"{(DateTime.Now - _start).TotalMilliseconds,7:0} ms  {line}");
            Save(all);
        }
        catch { }
    }

    static readonly object _file = new();

    static void Write(List<string> entry)
    {
        var all = Read();
        all.Insert(0, entry);
        Save(all.Take(Keep).ToList());
    }

    /// <summary>Arranques guardados, cada uno empieza con una línea «Arranque …».</summary>
    static List<List<string>> Read()
    {
        lock (_file)
        {
            var list = new List<List<string>>();
            if (!File.Exists(LogPath)) return list;
            foreach (var l in File.ReadAllLines(LogPath))
            {
                if (l.StartsWith("Arranque ")) list.Add(new List<string>());
                if (list.Count > 0 && l.Length > 0) list[^1].Add(l);
            }
            return list;
        }
    }

    static void Save(List<List<string>> all)
    {
        lock (_file) File.WriteAllLines(LogPath, all.SelectMany(e => e.Append("")));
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
