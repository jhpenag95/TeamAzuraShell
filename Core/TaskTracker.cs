using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Una ventana abierta de una app.</summary>
internal sealed record AppWindow(IntPtr Handle, string Title);

/// <summary>Grupo de ventanas de una misma app (por AppUserModelID o, si no tiene, por ejecutable).</summary>
internal sealed class AppGroup
{
    public string Key = "";          // AUMID o ruta del .exe (en minúsculas)
    public string? Aumid;
    public string? ExePath;
    public string Name = "";
    public List<AppWindow> Windows = new();
    public bool HasForeground;

    /// <summary>Lo que se usa para el ícono y para abrir otra instancia.</summary>
    public string? LaunchTarget => Aumid != null && Aumid.Contains('!') ? "shell:AppsFolder\\" + Aumid : ExePath;
}

/// <summary>
/// Sigue las ventanas abiertas (como Alt+Tab) por eventos de Windows, sin sondeo.
/// Avisa con <see cref="Changed"/> cuando algo cambia (agrupa los avisos para no redibujar de más).
/// </summary>
internal sealed class TaskTracker : IDisposable
{
    static readonly HashSet<string> SkipClasses = new()
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "ForegroundStaging", "MultitaskingViewFrame",
    };

    readonly Native.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly Dictionary<uint, string?> _exeByPid = new();
    readonly HashSet<IntPtr> _ignore = new();

    public List<AppGroup> Groups { get; private set; } = new();
    public event Action? Changed;

    public TaskTracker()
    {
        _proc = OnEvent;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    /// <summary>Ventanas propias (el dock) que no deben aparecer.</summary>
    public void Ignore(IntPtr h) => _ignore.Add(h);

    public void Start()
    {
        uint f = Native.WINEVENT_OUTOFCONTEXT;
        foreach (var (a, b) in new[] { (Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND),
                                       (0x0016u, 0x0017u),          // MINIMIZESTART / MINIMIZEEND
                                       (Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_SHOW),
                                       (0x8003u, 0x8003u),          // OBJECT_HIDE
                                       (0x800Cu, 0x800Cu),          // OBJECT_NAMECHANGE
                                       (0x8017u, 0x8018u) })         // OBJECT_CLOAKED / UNCLOAKED
            _hooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, _proc, 0, 0, f));
        Refresh();
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (ev != Native.EVENT_SYSTEM_FOREGROUND && Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return;
        if (!_debounce.IsEnabled) _debounce.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);

    bool IsAppWindow(IntPtr h)
    {
        if (_ignore.Contains(h) || !Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long ex = Native.ExStyle(h);
        bool appWindow = (ex & 0x00040000) != 0; // WS_EX_APPWINDOW
        if (!appWindow && ((ex & Native.WS_EX_TOOLWINDOW) != 0 || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero)) return false;
        if ((ex & Native.WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
        if (Native.GetWindowTextLength(h) == 0) return false;
        return !SkipClasses.Contains(Native.ClassName(h));
    }

    string? ExeOf(IntPtr h)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (_exeByPid.TryGetValue(pid, out var p)) return p;
        p = Native.ProcessPath(pid);
        if (_exeByPid.Count > 300) _exeByPid.Clear();
        return _exeByPid[pid] = p;
    }

    public void Refresh()
    {
        var fg = Native.GetForegroundWindow();
        var map = new Dictionary<string, AppGroup>();
        var order = new List<AppGroup>();
        Native.EnumWindows((h, lp) =>
        {
            if (!IsAppWindow(h)) return true;
            var aumid = Shell.WindowAumid(h);
            var exe = ExeOf(h);
            if (exe != null && Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) && aumid == null)
                return true; // marco UWP vacío
            var key = (aumid ?? exe ?? Native.ClassName(h)).ToLowerInvariant();
            if (!map.TryGetValue(key, out var g))
            {
                g = new AppGroup { Key = key, Aumid = aumid, ExePath = exe, Name = FriendlyName(exe, Native.Title(h)) };
                map[key] = g;
                order.Add(g);
            }
            g.Windows.Add(new AppWindow(h, Native.Title(h)));
            if (h == fg) g.HasForeground = true;
            return true;
        }, IntPtr.Zero);

        // orden estable: los grupos que ya existían conservan su posición
        var old = Groups.Select(g => g.Key).ToList();
        order.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
        int Rank(AppGroup g) { int i = old.IndexOf(g.Key); return i < 0 ? int.MaxValue : i; }

        bool same = order.Count == Groups.Count && order.Zip(Groups).All(p =>
            p.First.Key == p.Second.Key && p.First.HasForeground == p.Second.HasForeground &&
            p.First.Windows.Count == p.Second.Windows.Count);
        Groups = order;
        if (!same) Changed?.Invoke();
    }

    internal static string FriendlyName(string? exe, string title)
    {
        if (exe != null)
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }
        return title;
    }

    public void Dispose()
    {
        foreach (var h in _hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        _hooks.Clear();
        _debounce.Stop();
    }
}
