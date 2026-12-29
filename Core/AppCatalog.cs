using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Una app o archivo que se puede abrir desde el Inicio. El ícono se carga solo cuando se muestra.</summary>
internal sealed class LaunchItem : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string Target { get; init; } = "";   // "shell:AppsFolder\…" o ruta de archivo
    public string? Aumid { get; init; }
    public string? ExePath { get; init; }
    public string? Detail { get; init; }         // texto secundario (p. ej. "Hace 2 h")
    public int IconSize { get; init; } = 48;
    public string? IconFrom { get; init; }       // de dónde sacar el ícono si no es el propio destino
    public string? Glyph { get; init; }          // ícono del tema activo en vez del del destino

    ImageSource? _icon;
    bool _requested;
    public event PropertyChangedEventHandler? PropertyChanged;

    public ImageSource? Icon
    {
        get
        {
            if (!_requested)
            {
                _requested = true;
                Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (Glyph != null) _icon = ThemeIcons.Get(Glyph, IconState.Normal); // páginas de Configuración
                    else
                    {
                        _icon = Shell.Icon(IconFrom ?? Target, IconSize);
                        // apps (no archivos recientes): íconos propios de Azura si están activados (96 px: nítidos también en el Launchpad)
                        if (Aumid != null || (ExePath?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?? false))
                            _icon = IconPack.ForApp(((App)Application.Current).Settings, Aumid, ExePath, Target, _icon, 96);
                    }
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                });
            }
            return _icon;
        }
    }

    /// <summary>Volver a pedir el ícono (cambió el diseño o los íconos propios).</summary>
    public void ResetIcon()
    {
        _requested = false;
        _icon = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
    }

    public PinnedApp ToPin() => new() { Target = Target, Name = Name, Aumid = Aumid, ExePath = ExePath };
}

/// <summary>Lista de apps instaladas (la misma que usa el Inicio de Windows: shell:AppsFolder).</summary>
internal static class AppCatalog
{
    static List<LaunchItem>? _apps;
    static DateTime _loaded;
    static Task<List<LaunchItem>>? _loading;

    public static void ResetIcons()
    {
        if (_apps == null) return;
        foreach (var a in _apps) a.ResetIcon();
    }

    /// <summary>Apps que se fijan en el Inicio la primera vez, si están instaladas.</summary>
    public static readonly string[] DefaultPins =
    {
        "Microsoft.Windows.Explorer", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        "MSEdge", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
        "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
        "Microsoft.WindowsStore_8wekyb3d8bbwe!App", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "Microsoft.Paint_8wekyb3d8bbwe!App",
    };

    public static List<LaunchItem>? Cached => _apps;

    /// <summary>Carga (o recarga si pasaron más de 3 minutos) en un hilo aparte.</summary>
    public static Task<List<LaunchItem>> LoadAsync(bool force = false)
    {
        if (!force && _apps != null && DateTime.Now - _loaded < TimeSpan.FromMinutes(3)) return Task.FromResult(_apps);
        if (_loading is { IsCompleted: false }) return _loading;
        var tcs = new TaskCompletionSource<List<LaunchItem>>();
        var t = new Thread(() =>
        {
            List<LaunchItem> list;
            try { list = Enumerate(); }
            catch { list = FromStartMenu(); }
            if (list.Count == 0) list = FromStartMenu();
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            _apps = list;
            _loaded = DateTime.Now;
            tcs.SetResult(list);
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return _loading = tcs.Task;
    }

    static List<LaunchItem> Enumerate()
    {
        var list = new List<LaunchItem>();
        var type = Type.GetTypeFromProgID("Shell.Application")!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic it in folder.Items())
            {
                string name = ((string)it.Name).Trim(), path = it.Path;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                string? exe = null, aumid = null;
                if (path.Contains('\\')) exe = ResolveKnownFolder(path);
                else aumid = path;
                if (exe != null && IsNoise(name, exe)) continue;
                list.Add(new LaunchItem { Name = name, Target = "shell:AppsFolder\\" + path, Aumid = aumid, ExePath = exe });
            }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
        return list;
    }

    static bool IsNoise(string name, string exe)
    {
        var n = name.ToLowerInvariant();
        var f = Path.GetFileName(exe).ToLowerInvariant();
        return n.StartsWith("uninstall") || n.StartsWith("desinstalar") || f.StartsWith("unins") || f.EndsWith(".url") ||
               f.EndsWith(".txt") || f.EndsWith(".chm") || f.EndsWith(".html") || f.EndsWith(".pdf");
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>"{GUID-de-carpeta}\sub\app.exe" → ruta real.</summary>
    static string? ResolveKnownFolder(string path)
    {
        if (path.StartsWith('{') && path.IndexOf('}') is int end and > 0 && Guid.TryParse(path[1..end], out var g))
        {
            if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out var p) != 0) return null;
            var root = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return root + path[(end + 1)..];
        }
        return path;
    }

    /// <summary>Plan B: accesos directos del menú Inicio.</summary>
    static List<LaunchItem> FromStartMenu()
    {
        var list = new List<LaunchItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(lnk);
                if (!seen.Add(name)) continue;
                var (aumid, target) = Shell.LinkInfo(lnk);
                if (target != null && IsNoise(name, target)) continue;
                list.Add(new LaunchItem { Name = name, Target = lnk, Aumid = aumid, ExePath = target });
            }
        }
        return list;
    }

    /// <summary>Archivos abiertos recientemente (los mismos que muestra "Recomendado" en Windows).</summary>
    public static List<LaunchItem> Recent(int count)
    {
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        var result = new List<LaunchItem>();
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime))
            {
                var (_, target) = Shell.LinkInfo(f.FullName);
                // sin rutas de red (si el equipo remoto está apagado, comprobarlas tarda mucho) y solo archivos que existen
                if (target == null || target.StartsWith(@"\\") || !File.Exists(target)) continue;
                result.Add(new LaunchItem { Name = Path.GetFileName(target), Target = target, Detail = Ago(f.LastWriteTime), IconSize = 32 });
                if (result.Count >= count) break;
            }
        }
        catch { }
        return result;
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 60) return $"Hace {Math.Max(1, (int)d.TotalMinutes)} min";
        if (d.TotalHours < 24) return $"Hace {(int)d.TotalHours} h";
        if (d.TotalDays < 2) return "Ayer";
        return t.ToString("d MMM");
    }

    /// <summary>Búsqueda: primero los que empiezan igual, luego por palabra, luego los que contienen.</summary>
    public static List<LaunchItem> Search(string q, int max = 12)
    {
        if (_apps == null) return new();
        q = q.Trim();
        var cmp = StringComparison.CurrentCultureIgnoreCase;
        return _apps
            .Select(a => (a, rank: a.Name.StartsWith(q, cmp) ? 0
                                 : a.Name.Split(' ', '-', '.').Any(w => w.StartsWith(q, cmp)) ? 1
                                 : a.Name.Contains(q, cmp) ? 2
                                 : a.ExePath != null && Path.GetFileNameWithoutExtension(a.ExePath).StartsWith(q, cmp) ? 3 : 9))
            .Where(x => x.rank < 9)
            .OrderBy(x => x.rank).ThenBy(x => x.a.Name.Length)
            .Take(max).Select(x => x.a).ToList();
    }
}
