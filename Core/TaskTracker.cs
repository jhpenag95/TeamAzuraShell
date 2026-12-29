using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Una ventana abierta de una app.</summary>
internal sealed record AppWindow(IntPtr Handle, string Title, bool Minimized = false);

/// <summary>Grupo de ventanas de una misma app (por AppUserModelID o, si no tiene, por ejecutable).</summary>
internal sealed class AppGroup
{
    public string Key = "";          // AUMID o ruta del .exe (en minúsculas)
    public string? Aumid;
    public string? ExePath;
    public string Name = "";
    public List<AppWindow> Windows = new();
    public bool HasForeground;
    /// <summary>Todas sus ventanas están minimizadas.</summary>
    public bool AllMinimized => Windows.Count > 0 && Windows.All(w => w.Minimized);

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
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly Dictionary<uint, string?> _exeByPid = new();
    readonly HashSet<IntPtr> _ignore = new();

    public List<AppGroup> Groups { get; private set; } = new();
    public event Action? Changed;
    string _signature = "";

    /// <summary>Ventana raíz de la app que está al frente y desde cuándo (para no deshacer un clic recién hecho).</summary>
    public IntPtr Foreground { get; private set; }
    public DateTime ForegroundSince { get; private set; }

    /// <summary>
    /// La ventana que representa a la app al frente: el foco puede estar en un cuadro de diálogo o una ventana
    /// emergente de la app; cuenta la ventana principal que la posee.
    /// </summary>
    public static IntPtr RootOwner(IntPtr h) => h == IntPtr.Zero ? h : Native.GetAncestor(h, 3 /* GA_ROOTOWNER */) is var r && r != IntPtr.Zero ? r : h;

    /// <summary>Grupo actual con esa clave (tras <see cref="Refresh"/>), o null si la app ya no tiene ventanas.</summary>
    public AppGroup? Find(string key) => Groups.FirstOrDefault(g => g.Key == key);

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
        if (ev == Native.EVENT_SYSTEM_FOREGROUND) NoteForeground(Native.GetForegroundWindow());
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

    void NoteForeground(IntPtr fg)
    {
        var root = RootOwner(fg);
        if (root == Foreground) return;
        Foreground = root;
        ForegroundSince = DateTime.Now;
    }

    /// <summary>
    /// Vuelve a leer las ventanas reales. <paramref name="deferNotify"/>: el aviso de cambio se da después (cuando
    /// lo pide un clic del dock, que no debe reconstruirse en medio de su propio evento).
    /// </summary>
    public void Refresh() => Refresh(false);

    public void Refresh(bool deferNotify)
    {
        var fg = RootOwner(Native.GetForegroundWindow());
        NoteForeground(Native.GetForegroundWindow());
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
            g.Windows.Add(new AppWindow(h, Native.Title(h), Native.IsIconic(h)));
            if (h == fg) g.HasForeground = true;
            return true;
        }, IntPtr.Zero);

        // orden estable: los grupos que ya existían conservan su posición
        var old = Groups.Select(g => g.Key).ToList();
        order.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
        int Rank(AppGroup g) { int i = old.IndexOf(g.Key); return i < 0 ? int.MaxValue : i; }

        // firma del estado real: qué ventanas (por identificador, no solo cuántas), cuál está al frente y cuáles
        // minimizadas. Antes solo se comparaba la cantidad: si una app cambiaba una ventana por otra (pantalla de
        // carga → ventana principal), el dock seguía apuntando a la ventana ya destruida y el clic no hacía nada.
        var sig = new System.Text.StringBuilder();
        foreach (var g in order)
        {
            sig.Append(g.Key).Append(g.HasForeground ? '*' : '|');
            foreach (var w in g.Windows) sig.Append(w.Handle.ToInt64()).Append(w.Minimized ? 'm' : ',');
            sig.Append(';');
        }
        var now = sig.ToString();
        bool same = now == _signature;
        _signature = now;
        Groups = order;
        if (same) return;
        if (deferNotify) Dispatcher.CurrentDispatcher.BeginInvoke(() => Changed?.Invoke());
        else Changed?.Invoke();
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
