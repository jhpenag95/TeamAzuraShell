using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Botones propios de minimizar / maximizar / cerrar para las ventanas con barra de título clásica de Windows.
/// A la ventana se le quita el menú de sistema (WS_SYSMENU: con él desaparecen el ícono y los botones nativos)
/// y encima de su barra se coloca una pequeña ventana en capas con nuestros botones. Al hacer clic se le envía
/// la orden normal de Windows (WM_SYSCOMMAND). Todo se restaura al salir, o lo hace el guardián si la app se cae.
/// Las apps que dibujan sus propios botones (navegadores, VS Code, Explorador...) se dejan como están.
/// </summary>
internal sealed class CaptionButtonsController : IDisposable
{
    const long WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000, WS_EX_TOPMOST = 0x00000008;
    const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const uint EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;

    public static string RecoveryFile => Path.Combine(Settings.Dir, "botones.txt");

    internal readonly App _app;
    readonly Dictionary<IntPtr, Overlay> _overlays = new();
    readonly HashSet<IntPtr> _rejected = new();
    readonly Native.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    IntPtr _fg;
    bool _guarded;
    // ventanas que aún no estaban listas al mostrarse (el Explorador construye su barra después): reintentar
    readonly Dictionary<IntPtr, int> _pending = new();
    System.Windows.Threading.DispatcherTimer _retry = null!;
    // todo el controlador vive en un hilo propio: los parches van dentro de ventanas de otras apps y,
    // si una de ellas se cuelga, solo se detiene este hilo, nunca el dock, la barra ni los ajustes
    readonly System.Windows.Threading.Dispatcher _disp;

    static readonly HashSet<string> SkipClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "#32768", "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow", "MultitaskingViewFrame", "TaskManagerWindow",
    };

    public CaptionStyle Style => _app.Settings.CaptionButtons;
    internal bool Dark => _app.Settings.IsDarkNow();

    public CaptionButtonsController(App app)
    {
        _app = app;
        _proc = OnEvent;
        System.Windows.Threading.Dispatcher? d = null;
        using var ready = new ManualResetEventSlim();
        var th = new Thread(() =>
        {
            d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true, Name = "Azura botones de ventana" };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        ready.Wait();
        _disp = d!;
        _disp.Invoke(Init);
    }

    void Init()
    {
        _retry = new() { Interval = TimeSpan.FromMilliseconds(350) };
        foreach (var (a, b) in new (uint, uint)[]
                 {
                     (Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND),
                     (0x000A, 0x000B),                                          // inicio y fin de mover/redimensionar
                     (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
                     (Native.EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),          // destruir, mostrar, ocultar
                     (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
                     (0x8004, 0x8004),                                          // EVENT_OBJECT_REORDER (capas internas)
                     (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),           // escritorios virtuales
                 })
            _hooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS));
        StartGuardian();
        var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        guard.Tick += (_, _) => { foreach (var o in _overlays.Values) o.EnsureOnTop(); };
        guard.Start();
        _retry.Tick += (_, _) =>
        {
            foreach (var h in _pending.Keys.ToList())
            {
                if (!Native.IsWindow(h) || Track(h) != null || ++_pending[h] > 6) _pending.Remove(h);
            }
            if (_pending.Count == 0) _retry.Stop();
        };
        _fg = Native.GetForegroundWindow();
        // ventanas ya abiertas, de abajo hacia arriba para respetar el orden en pantalla
        var all = new List<IntPtr>();
        Native.EnumWindows((h, _) => { all.Add(h); return true; }, IntPtr.Zero);
        for (int i = all.Count - 1; i >= 0; i--) Track(all[i]);
    }

    void StartGuardian()
    {
        if (_guarded) return;
        _guarded = true;
        App.AcquireGuardian();
    }

    // ---------------------------------------------------------------- eventos
    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        try
        {
            _overlays.TryGetValue(hwnd, out var o);
            switch (ev)
            {
                case Native.EVENT_SYSTEM_FOREGROUND:
                    var prev = _fg;
                    _fg = hwnd;
                    if (prev != hwnd && _overlays.TryGetValue(prev, out var po)) po.SetActive(false);
                    if (o == null) o = Track(hwnd);
                    if (o != null) { o.SetActive(true); o.Place(raise: true); }
                    else Retry(hwnd);
                    break;
                case Native.EVENT_OBJECT_SHOW:
                case EVENT_OBJECT_UNCLOAKED:
                case EVENT_SYSTEM_MINIMIZEEND:
                    if (o == null) o = Track(hwnd);
                    if (o != null) o.Place(raise: true);
                    else Retry(hwnd);
                    break;
                case EVENT_OBJECT_LOCATIONCHANGE:
                    o?.Place(raise: false);
                    break;
                case 0x8004: // el Explorador reordenó sus capas: los botones deben seguir encima de todo
                    o?.EnsureOnTop();
                    break;
                case 0x000A: // EVENT_SYSTEM_MOVESIZESTART
                    o?.StartDrag();
                    break;
                case 0x000B: // EVENT_SYSTEM_MOVESIZEEND
                    if (o != null) { o.StopDrag(); o.Place(raise: false); }
                    break;
                case EVENT_SYSTEM_MINIMIZESTART:
                case EVENT_OBJECT_HIDE:
                case EVENT_OBJECT_CLOAKED:
                    o?.Hide();
                    break;
                case Native.EVENT_OBJECT_DESTROY:
                    if (o != null) { o.Dispose(); _overlays.Remove(hwnd); SaveRecovery(); }
                    _rejected.Remove(hwnd);
                    break;
            }
        }
        catch { /* una ventana que desaparece a mitad de camino no debe tumbar la app */ }
    }

    void Retry(IntPtr h)
    {
        if (!_app.Settings.CaptionPatchApps || _pending.ContainsKey(h)) return;
        if (Native.GetAncestor(h, Native.GA_ROOT) != h) return;
        string cls = Native.ClassName(h);
        if (cls != "CabinetWClass" && cls != "Chrome_WidgetWin_1") return;
        _pending[h] = 0;
        _retry.Start();
    }

    // ---------------------------------------------------------------- qué ventanas
    Overlay? Track(IntPtr h)
    {
        if (_overlays.TryGetValue(h, out var existing)) return existing;
        if (_rejected.Contains(h)) return null;
        if (!Eligible(h, out bool patch)) return null;
        long st = Native.Style(h);
        if (patch)
        {
            // barra dibujada por la app: no se toca su estilo, se tapan sus botones con un parche
            var po = new Overlay(this, h, true, true, patch: true);
            if (!po.Child) Native.SetDwm(h, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, 1); // la animación mostraría los botones de la app
            _overlays[h] = po;
            po.SetActive(h == Native.GetForegroundWindow());
            po.Place(raise: true);
            return po;
        }
        // quitar el menú de sistema: con él se van el ícono y los botones nativos
        Native.SetWindowLongPtr(h, Native.GWL_STYLE, (IntPtr)(st & ~WS_SYSMENU));
        if ((Native.Style(h) & WS_SYSMENU) != 0) { _rejected.Add(h); return null; } // app como administrador: no se puede
        Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0020 /* FRAMECHANGED */ | 0x0001 | 0x0002 | 0x0004 | 0x0010);
        var o = new Overlay(this, h, (st & WS_MINIMIZEBOX) != 0, (st & WS_MAXIMIZEBOX) != 0);
        _overlays[h] = o;
        o.SetActive(h == Native.GetForegroundWindow());
        o.Place(raise: true);
        SaveRecovery();
        return o;
    }

    /// <summary>Apps con barra propia que el modo experimental sabe cubrir (botones de 46 px al borde derecho).</summary>
    static readonly HashSet<string> PatchApps = new(StringComparer.OrdinalIgnoreCase) { "brave", "chrome", "msedge", "opera", "vivaldi", "Code" };

    bool Eligible(IntPtr h, out bool patch)
    {
        patch = false;
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return false;
        if (Native.GetAncestor(h, Native.GA_ROOT) != h) return false;
        long st = Native.Style(h), ex = Native.ExStyle(h);
        if ((st & Native.WS_CAPTION) != Native.WS_CAPTION || (st & Native.WS_CHILD) != 0) return false;
        bool sysMenu = (st & WS_SYSMENU) != 0;
        if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
        if (SkipClasses.Contains(Native.ClassName(h))) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == Environment.ProcessId) return false;
        var proc = Path.GetFileNameWithoutExtension(Native.ProcessPath(pid) ?? "");
        // apps excluidas en las reglas de la página Ventanas
        if (_app.Settings.Rules.Any(r => r.Excluded && string.Equals(r.Process, proc, StringComparison.OrdinalIgnoreCase))) return false;
        if (!CaptionArea(h, out _, out int capH, out _)) return false;
        double k = Overlay.Scale(h);
        string cls = Native.ClassName(h);
        if (cls == "CabinetWClass" && capH > 2 * k) return false; // el Explorador aún se está construyendo: se reintenta
        // barra dibujada por Windows: hay un área de título real por encima del contenido
        if (capH >= 20 * k && capH <= 64 * k) return sysMenu;
        // barra propia (contenido desde el borde superior): solo en modo experimental y en apps conocidas
        bool known = (cls == "Chrome_WidgetWin_1" && PatchApps.Contains(proc))
                  || (cls == "CabinetWClass" && string.Equals(proc, "explorer", StringComparison.OrdinalIgnoreCase)); // Explorador con pestañas
        if (capH <= 2 * k && _app.Settings.CaptionPatchApps && known)
        {
            patch = true;
            return true;
        }
        return false;
    }

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);

    /// <summary>Marco visible de la ventana y alto de su barra de título (espacio entre el borde y el contenido).</summary>
    internal static bool CaptionArea(IntPtr h, out Native.RECT frame, out int captionH, out int clientTop)
    {
        captionH = clientTop = 0;
        if (DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out frame, Marshal.SizeOf<Native.RECT>()) != 0) return false;
        var p = new POINT();
        if (!ClientToScreen(h, ref p)) return false;
        clientTop = p.Y;
        captionH = p.Y - frame.Top;
        return true;
    }

    internal static bool IsTopmost(IntPtr h) => (Native.ExStyle(h) & WS_EX_TOPMOST) != 0;

    // ---------------------------------------------------------------- recuperación
    void SaveRecovery()
    {
        try { File.WriteAllLines(RecoveryFile, _overlays.Where(p => !p.Value.Patch).Select(p => p.Key.ToInt64().ToString())); } catch { }
    }

    /// <summary>Devuelve el menú de sistema a las ventanas que lo perdieron (cierre inesperado de la app).</summary>
    public static void RecoverFromFile()
    {
        try
        {
            if (!File.Exists(RecoveryFile)) return;
            foreach (var line in File.ReadAllLines(RecoveryFile))
                if (long.TryParse(line, out long v)) RestoreWindow((IntPtr)v);
            File.Delete(RecoveryFile);
        }
        catch { }
    }

    static void RestoreWindow(IntPtr h)
    {
        if (!Native.IsWindow(h)) return;
        long st = Native.Style(h);
        if ((st & WS_SYSMENU) != 0 || (st & Native.WS_CAPTION) != Native.WS_CAPTION) return;
        Native.SetWindowLongPtr(h, Native.GWL_STYLE, (IntPtr)(st | WS_SYSMENU));
        Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010);
    }

    /// <summary>Estilo o tema cambiados: redibujar todos.</summary>
    public void Refresh() => _disp.BeginInvoke(() => { foreach (var o in _overlays.Values) o.Redraw(); });

    public void Dispose()
    {
        try { _disp.Invoke(Cleanup, TimeSpan.FromSeconds(3)); } catch { }
        try { _disp.InvokeShutdown(); } catch { }
    }

    void Cleanup()
    {
        _retry.Stop();
        foreach (var hk in _hooks) if (hk != IntPtr.Zero) Native.UnhookWinEvent(hk);
        _hooks.Clear();
        foreach (var (h, o) in _overlays)
        {
            if (!o.Patch) RestoreWindow(h);
            else if (Native.IsWindow(h)) Native.SetDwm(h, 3, 0); // por si una versión anterior las desactivó
            o.StopDrag();
            o.Dispose();
        }
        _overlays.Clear();
        try { File.Delete(RecoveryFile); } catch { }
        if (_guarded) { _guarded = false; App.ReleaseGuardian(); }
    }

    // ================================================================ una ventana de botones
    internal sealed class Overlay : System.Windows.Forms.NativeWindow, IDisposable
    {
        const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_MOUSELEAVE = 0x02A3, WM_MOUSEACTIVATE = 0x0021;
        enum Btn { Min, Max, Close }

        readonly CaptionButtonsController _c;
        readonly IntPtr _target;
        public readonly bool Patch;           // tapa los botones que dibuja la propia app
        public readonly bool Child;           // parche dentro de la ventana (Explorador): se mueve y anima con ella
        Color _patchBg = Color.FromArgb(0x1B, 0x1B, 0x1B);
        int _patchH;                          // alto medido de la barra de la app
        int _offset;                          // los botones van alineados a la derecha dentro del parche
        readonly System.Windows.Threading.DispatcherTimer _remeasure = new() { Interval = TimeSpan.FromMilliseconds(260) };
        int _remeasureCount;
        readonly bool _explorer;
        readonly List<Btn> _buttons = new();
        bool _active, _visible, _tracking, _zoomed;
        bool _dark = true;   // la barra de título real es oscura (se mide en pantalla)
        int _hover = -1, _pressed = -1;
        int _w, _h;
        double _k = 1;
        Native.RECT _lastFrame;
        int _dx, _dy;
        volatile bool _dragging;

        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        /// <summary>
        /// Arrastre de una ventana con parche flotante: un hilo espera cada refresco de pantalla y
        /// recoloca el parche en ese mismo cuadro, para que no se asomen los botones de la app.
        /// </summary>
        public void StartDrag()
        {
            if (Child || _dragging || !_visible) return;
            _dragging = true;
            IntPtr me = Handle, target = _target;
            int dx = _dx, dy = _dy;
            new Thread(() =>
            {
                var last = new Native.RECT();
                while (_dragging && Native.IsWindow(target))
                {
                    DwmFlush();
                    if (Native.DwmGetWindowAttribute(target, 9, out Native.RECT f, Marshal.SizeOf<Native.RECT>()) != 0) continue;
                    if (f.Right == last.Right && f.Top == last.Top) continue;
                    last = f;
                    Native.SetWindowPos(me, IntPtr.Zero, f.Right + dx, f.Top + dy, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0200);
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Azura botones arrastre" }.Start();
        }

        public void StopDrag() { _dragging = false; }

        /// <summary>
        /// El Explorador pone encima su propia capa de barra de título (invisible, pero recibe el ratón):
        /// sin esto, el clic en "minimizar" llegaba a su maximizar y el de "maximizar" a su cerrar.
        /// </summary>
        public void EnsureOnTop()
        {
            if (!Child || !_visible) return;
            if (GetWindow(_target, 5 /* GW_CHILD */) != Handle)
                Native.SetWindowPos(Handle, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        public Overlay(CaptionButtonsController c, IntPtr target, bool hasMin, bool hasMax, bool patch = false)
        {
            _c = c;
            _target = target;
            Patch = patch;
            _explorer = patch && Native.ClassName(target) == "CabinetWClass";
            Child = _explorer;
            // dos relecturas (a los ~0,26 s y ~0,8 s): las apps animan el cambio de color activa/inactiva
            _remeasure.Tick += (_, _) =>
            {
                ++_remeasureCount;
                if (_remeasureCount >= 3) { _remeasure.Stop(); _remeasureCount = 0; }
                else _remeasure.Interval = TimeSpan.FromMilliseconds(_remeasureCount == 1 ? 550 : 1000);
                _patchH = 0;
                if (_visible) { _w = 0; Place(raise: false); }
            };
            if (hasMin) _buttons.Add(Btn.Min);
            if (hasMax) _buttons.Add(Btn.Max);
            _buttons.Add(Btn.Close);
            CreateHandle(Child
                ? new System.Windows.Forms.CreateParams
                {
                    // dentro de la ventana de la app: Windows la mueve, oculta y anima junto con ella
                    Caption = "Azura Botones",
                    Parent = target,
                    Style = 0x40000000 | 0x04000000, // WS_CHILD | WS_CLIPSIBLINGS
                    ExStyle = 0x00080000,            // LAYERED
                }
                : new System.Windows.Forms.CreateParams
                {
                    Caption = "Azura Botones",
                    Style = unchecked((int)0x80000000), // WS_POPUP
                    ExStyle = 0x00080000 | 0x00000080 | 0x08000000, // LAYERED | TOOLWINDOW | NOACTIVATE
                });
        }

        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
        internal static double Scale(IntPtr h) =>
            GetDpiForMonitor(Native.MonitorFromWindow(h, 2), 0, out var d, out _) == 0 ? d / 96.0 : 1;

        void StartRemeasure()
        {
            _remeasure.Stop();
            _remeasureCount = 0;
            _remeasure.Interval = TimeSpan.FromMilliseconds(260);
            _remeasure.Start();
        }

        public void SetActive(bool a)
        {
            if (_active == a) return;
            _active = a;
            if (_visible) Redraw();
            // la app repinta su barra (activa/inactiva) un instante después: volver a leer su color
            if (Patch) StartRemeasure();
        }

        // ---------------------------------------------------------------- tamaño y posición
        (int slot, int pad) Metrics() => _c.Style switch
        {
            CaptionStyle.Semaforo => ((int)Math.Round(22 * _k), (int)Math.Round(10 * _k)),
            CaptionStyle.Cristal => ((int)Math.Round(34 * _k), (int)Math.Round(8 * _k)),
            CaptionStyle.Hud => ((int)Math.Round(40 * _k), (int)Math.Round(4 * _k)),   // Neo Fluent: proporciones de Windows 11
            _ => ((int)Math.Round(44 * _k), (int)Math.Round(2 * _k)),
        };

        public void Place(bool raise)
        {
            var h = _target;
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) { Hide(); return; }
            if (!CaptionArea(h, out var f, out int capH, out int clientTop)) { Hide(); return; }
            double k = Scale(h);
            bool zoomed = Native.IsZoomed(h);
            int clip = 0; // píxeles de la barra que quedan fuera de la pantalla al maximizar
            if (zoomed)
            {
                // maximizada: Windows la extiende unos píxeles fuera de la pantalla; usar el borde visible
                var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
                Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi);
                if (f.Top < mi.rcWork.Top) { clip = mi.rcWork.Top - f.Top; f.Top = mi.rcWork.Top; if (!Patch) capH = clientTop - f.Top; }
                if (f.Right > mi.rcWork.Right) f.Right = mi.rcWork.Right;
            }
            int border = zoomed ? 0 : 1;
            var (slot, pad) = MetricsFor(k);
            int w = slot * _buttons.Count + pad, hh = capH - border;
            if (Patch)
            {
                if (IsFullscreen(h, f)) { Hide(); return; }
                bool sizeChanged = f.W != _lastFrame.W || f.H != _lastFrame.H;
                if (sizeChanged && _visible) StartRemeasure(); // al maximizar/restaurar la app redibuja su barra
                if (_patchH == 0) _patchH = _explorer ? MeasureBar(f, k, 26, 34, 32) : MeasureBar(f, k, 26, 50, 34);
                int native = (int)Math.Round(46 * k) * 3;
                w = Math.Max(native, w);
                hh = _patchH;
                _offset = w - (slot * _buttons.Count + pad);
                // separado del borde para que el marco de la ventana activa se vea entero
                border = zoomed ? 0 : (int)Math.Ceiling(2 * k);
                hh = _patchH - border;
                if (_w == 0 || !_visible || sizeChanged) SampleBg(f, k); // no leer la pantalla en cada movimiento
            }
            else
            {
                if (capH < 16 * k) { Hide(); return; } // p. ej. pantalla completa
                _offset = 0;
            }
            if (w != _w || hh != _h || k != _k || zoomed != _zoomed || !_visible)
            {
                _w = w; _h = hh; _k = k; _zoomed = zoomed;
                Render(f.Right - border - w, f.Top + border);
            }
            if (Child)
            {
                var o = new POINT();
                ClientToScreen(h, ref o);
                // encima de las demás hijas de la app (su contenido), en coordenadas de la ventana
                bool first = GetWindow(h, 5 /* GW_CHILD */) == Handle;
                Native.SetWindowPos(Handle, IntPtr.Zero, f.Right - border - w - o.X, f.Top + border - o.Y, 0, 0,
                                    0x0001 | 0x0010 | 0x0040 | (raise || !_visible || !first ? 0u : 0x0004u));
                _lastFrame = f;
                _visible = true;
                return;
            }
            uint flags = 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */;
            IntPtr after = IntPtr.Zero;
            if (!raise && _visible && !DirectlyAbove(h)) raise = true; // p. ej. al maximizar la app se reacomoda encima
            if (raise || !_visible)
            {
                // justo encima de su ventana: detrás de todo lo que la tape
                var prev = GetWindow(h, 3 /* GW_HWNDPREV */);
                while (prev != IntPtr.Zero && prev == Handle) prev = GetWindow(prev, 3);
                after = prev == IntPtr.Zero || (IsTopmost(prev) && !IsTopmost(h)) ? IntPtr.Zero /* HWND_TOP */ : prev;
            }
            else flags |= 0x0004; // NOZORDER
            Native.SetWindowPos(Handle, after, f.Right - border - w, f.Top + border, 0, 0, flags);
            _dx = f.Right - border - w - f.Right; _dy = border;
            if ((flags & 0x0004) == 0) _c._app.Dispatcher.BeginInvoke(_c._app.RaiseAccentFrame); // el marco de énfasis siempre por encima
            _lastFrame = f;
            _visible = true;
        }

        (int slot, int pad) MetricsFor(double k)
        {
            var old = _k; _k = k;
            var m = Metrics();
            _k = old;
            return m;
        }

        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);

        /// <summary>¿Lo siguiente debajo de nosotros (sin contar ventanas de Azura) es nuestra ventana?</summary>
        bool DirectlyAbove(IntPtr target)
        {
            var next = GetWindow(Handle, 2 /* GW_HWNDNEXT */);
            for (int i = 0; i < 8 && next != IntPtr.Zero; i++)
            {
                Native.GetWindowThreadProcessId(next, out uint pid);
                if (pid != Environment.ProcessId) return next == target;
                next = GetWindow(next, 2);
            }
            return next == target;
        }
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        public void Hide()
        {
            if (!_visible) return;
            ShowWindow(Handle, 0);
            _visible = false;
        }

        public void Redraw()
        {
            if (!_visible) return;
            if (Patch) { if (CaptionArea(_target, out var pf, out _, out _)) SampleBg(pf, _k); _w = 0; Place(raise: false); return; }
            if (CaptionArea(_target, out var f, out _, out _))
            {
                int border = _zoomed ? 0 : 1;
                var (slot, pad) = Metrics();
                _w = slot * _buttons.Count + pad;
                Render(f.Right - border - _w, f.Top + border);
                Native.SetWindowPos(Handle, IntPtr.Zero, f.Right - border - _w, f.Top + border, 0, 0, 0x0001 | 0x0004 | 0x0010);
            }
        }

        // ---------------------------------------------------------------- ratón
        int HitIndex(int x)
        {
            x -= _offset;
            var (slot, pad) = Metrics();
            int i = x / Math.Max(1, slot);
            return x >= 0 && i < _buttons.Count && x < slot * _buttons.Count ? i : -1;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwnd; public uint dwHoverTime; }
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
        [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)3; // MA_NOACTIVATE
                    return;
                case WM_MOUSEMOVE:
                {
                    int x = (short)(m.LParam.ToInt64() & 0xFFFF);
                    if (!_tracking)
                    {
                        var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 0x2 /* TME_LEAVE */, hwnd = Handle };
                        _tracking = TrackMouseEvent(ref t);
                    }
                    int i = HitIndex(x);
                    if (i != _hover) { _hover = i; Redraw(); }
                    return;
                }
                case WM_MOUSELEAVE:
                    _tracking = false;
                    if (_hover != -1 || _pressed != -1) { _hover = -1; _pressed = -1; Redraw(); }
                    return;
                case WM_LBUTTONDOWN:
                    _pressed = HitIndex((short)(m.LParam.ToInt64() & 0xFFFF));
                    SetCapture(Handle);
                    Redraw();
                    return;
                case WM_LBUTTONUP:
                {
                    ReleaseCapture();
                    int i = HitIndex((short)(m.LParam.ToInt64() & 0xFFFF));
                    int pressed = _pressed;
                    _pressed = -1;
                    Redraw();
                    if (i >= 0 && i == pressed) Execute(_buttons[i]);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        void Execute(Btn b)
        {
            int cmd = b switch
            {
                Btn.Min => 0xF020,                                         // SC_MINIMIZE
                Btn.Max => Native.IsZoomed(_target) ? 0xF120 : 0xF030,     // SC_RESTORE / SC_MAXIMIZE
                _ => 0xF060,                                               // SC_CLOSE
            };
            _hover = -1;
            if (b == Btn.Min && WindowAnimations.Current?.Minimize(_target) == true) return; // con la animación del tema
            PostMessage(_target, 0x0112 /* WM_SYSCOMMAND */, (IntPtr)cmd, IntPtr.Zero);
        }

        // ---------------------------------------------------------------- dibujo
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref PT pt, ref SZ size, IntPtr src, ref PT srcPt, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] static extern bool UpdateLayeredChild(IntPtr h, IntPtr dst, IntPtr pt, ref SZ size, IntPtr src, ref PT srcPt, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

        static bool IsFullscreen(IntPtr h, Native.RECT f)
        {
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi);
            var m = mi.rcMonitor;
            return !Native.IsZoomed(h) && f.Left <= m.Left && f.Top <= m.Top && f.Right >= m.Right && f.Bottom >= m.Bottom;
        }

        static double Lum(uint c) => 0.2126 * (c & 0xFF) + 0.7152 * ((c >> 8) & 0xFF) + 0.0722 * ((c >> 16) & 0xFF);

        /// <summary>Color de la barra de la app, justo a la izquierda de sus botones (fuera de nuestro parche).</summary>
        void SampleBg(Native.RECT f, double k)
        {
            int x = f.Right - (int)Math.Round(46 * k) * 3 - (int)Math.Round(3 * k);
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                int y = f.Top + Math.Max((int)Math.Round(6 * k), (_patchH > 0 ? _patchH : (int)Math.Round(34 * k)) / 2);
                uint c = GetPixel(dc, x, y);
                if (c != 0xFFFFFFFF) _patchBg = Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            _dark = Lum((uint)(_patchBg.R | (_patchBg.G << 8) | (_patchBg.B << 16))) < 140;
        }

        /// <summary>Alto de la barra de la app: baja por una columna libre hasta que cambia el color.</summary>
        int MeasureBar(Native.RECT f, double k, int minDip, int maxDip, int defDip)
        {
            int x = f.Right - (int)Math.Round(46 * k) * 3 - (int)Math.Round(3 * k);
            int min = (int)Math.Round(minDip * k), max = (int)Math.Round(maxDip * k), def = (int)Math.Round(defDip * k);
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                uint bg = GetPixel(dc, x, f.Top + (int)Math.Round(4 * k));
                if (bg == 0xFFFFFFFF) return def;
                double lb = Lum(bg);
                for (int y = min; y <= max; y++)
                {
                    uint a = GetPixel(dc, x, f.Top + y), b = GetPixel(dc, x, f.Top + y + 1);
                    if (Math.Abs(Lum(a) - lb) > 6 && Math.Abs(Lum(b) - lb) > 6) return y;
                }
                return def;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }

        /// <summary>Mide el brillo de la barra de título justo a la izquierda de los botones.</summary>
        void SampleCaption(int x, int y)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                double sum = 0; int n = 0;
                foreach (int dx in new[] { 8, 20, 34 })
                foreach (int dy in new[] { _h / 4, _h * 3 / 4 })
                {
                    uint c = GetPixel(dc, x - dx, y + dy);
                    if (c == 0xFFFFFFFF) continue; // fuera de pantalla
                    sum += 0.2126 * (c & 0xFF) + 0.7152 * ((c >> 8) & 0xFF) + 0.0722 * ((c >> 16) & 0xFF);
                    n++;
                }
                if (n > 0) _dark = sum / n < 140;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }

        void Render(int x, int y)
        {
            if (_w <= 0 || _h <= 0) return;
            if (!Patch) SampleCaption(x, y);
            using var bmp = new Bitmap(_w, _h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // casi invisible pero "sólido" para el ratón en toda la zona
                if (Patch && !_zoomed)
                {
                    // esquina superior derecha redondeada como la de la ventana (Windows 11: 8 px)
                    g.Clear(Color.Transparent);
                    float rad = Math.Max(1f, S(8) - S(2));
                    using var path = new GraphicsPath();
                    path.AddLine(0, 0, _w - rad, 0);
                    path.AddArc(_w - rad * 2, 0, rad * 2, rad * 2, 270, 90);
                    path.AddLine(_w, rad, _w, _h);
                    path.AddLine(_w, _h, 0, _h);
                    path.CloseFigure();
                    using var bgb = new SolidBrush(_patchBg);
                    g.FillPath(bgb, path);
                }
                else g.Clear(Patch ? _patchBg : Color.FromArgb(1, 0, 0, 0));
                var (slot, _) = Metrics();
                for (int i = 0; i < _buttons.Count; i++)
                {
                    var r = new RectangleF(_offset + i * slot, 0, slot, _h);
                    switch (_c.Style)
                    {
                        case CaptionStyle.Semaforo: DrawSemaforo(g, r, _buttons[i], i); break;
                        case CaptionStyle.Cristal: DrawCristal(g, r, _buttons[i], i); break;
                        case CaptionStyle.Hud: DrawHud(g, r, _buttons[i], i); break;
                        default: DrawAzura(g, r, _buttons[i], i); break;
                    }
                }
            }
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
            IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hb);
            try
            {
                var sz = new SZ { W = _w, H = _h };
                var src = new PT();
                var bl = new BLEND { Alpha = 255, Format = 1 };
                if (Child) UpdateLayeredChild(Handle, screen, IntPtr.Zero, ref sz, mem, ref src, 0, ref bl, 2);
                else
                {
                    var pt = new PT { X = x, Y = y };
                    UpdateLayeredWindow(Handle, screen, ref pt, ref sz, mem, ref src, 0, ref bl, 2);
                }
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hb);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        float S(double v) => (float)(v * _k);

        Color Fg(int alpha = 255)
        {
            bool d = _dark;
            var c = _active ? (d ? Color.FromArgb(0xE8, 0xEC, 0xF4) : Color.FromArgb(0x1E, 0x24, 0x33))
                            : (d ? Color.FromArgb(0x7D, 0x87, 0x9B) : Color.FromArgb(0x9A, 0xA1, 0xAE));
            return Color.FromArgb(alpha, c);
        }

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(0.5f, rad * 2);
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Símbolo del botón centrado en (cx, cy) con medio tamaño s.</summary>
        void Glyph(Graphics g, Btn b, float cx, float cy, float s, Color col, float width)
        {
            using var pen = new Pen(col, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (b)
            {
                case Btn.Min:
                    g.DrawLine(pen, cx - s, cy, cx + s, cy);
                    break;
                case Btn.Max when _zoomed:
                    using (var p1 = Round(new RectangleF(cx - s, cy - s + s * 0.45f, s * 1.55f, s * 1.55f), s * 0.3f)) g.DrawPath(pen, p1);
                    g.DrawLines(pen, new[] { new PointF(cx - s + s * 0.45f, cy - s + s * 0.45f), new PointF(cx - s + s * 0.45f, cy - s), new PointF(cx + s, cy - s), new PointF(cx + s, cy + s * 0.55f), new PointF(cx + s * 0.55f, cy + s * 0.55f) });
                    break;
                case Btn.Max:
                    using (var p2 = Round(new RectangleF(cx - s, cy - s, s * 2, s * 2), s * 0.3f)) g.DrawPath(pen, p2);
                    break;
                default:
                    g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
                    g.DrawLine(pen, cx + s, cy - s, cx - s, cy + s);
                    break;
            }
        }

        // Azura: trazos finos, píldora suave al pasar y cierre en rojo
        void DrawAzura(Graphics g, RectangleF r, Btn b, int i)
        {
            bool hover = _hover == i, press = _pressed == i;
            float cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            var col = Fg();
            if (hover || press)
            {
                var pill = new RectangleF(r.Left + S(4), r.Top + S(4), r.Width - S(8), r.Height - S(8));
                using var path = Round(pill, S(7));
                Color fill = b == Btn.Close ? Color.FromArgb(press ? 0xC8 : 0xFF, 0xE5, 0x48, 0x4D) : Fg(press ? 0x40 : 0x24);
                using var br = new SolidBrush(fill);
                g.FillPath(br, path);
                if (b == Btn.Close) col = Color.White;
            }
            Glyph(g, b, cx, cy, S(5), col, S(1.45));
        }

        // Cristal: botones circulares de vidrio esmerilado con filo de luz
        void DrawCristal(Graphics g, RectangleF r, Btn b, int i)
        {
            bool hover = _hover == i, press = _pressed == i, d = _dark;
            float cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2, rad = S(9.5);
            var circle = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
            Color baseC = d ? Color.White : Color.FromArgb(0x1E, 0x2A, 0x48);
            int a = press ? 0x60 : hover ? 0x48 : _active ? 0x26 : 0x12;
            using (var br = new LinearGradientBrush(circle, Color.FromArgb(a + 0x18, baseC), Color.FromArgb(Math.Max(0, a - 0x10), baseC), 90f))
                g.FillEllipse(br, circle);
            if (hover && b == Btn.Close)
                using (var rb = new SolidBrush(Color.FromArgb(press ? 0xD8 : 0xB8, 0xFF, 0x5A, 0x5F))) g.FillEllipse(rb, circle);
            using (var edge = new LinearGradientBrush(circle, Color.FromArgb(_active ? 0xB0 : 0x50, d ? Color.White : Color.FromArgb(0x60, 0x70, 0x90)), Color.FromArgb(0x18, d ? Color.White : Color.FromArgb(0x1E, 0x2A, 0x48)), 90f))
            using (var pen = new Pen(edge, S(1)))
                g.DrawEllipse(pen, circle);
            var gc = hover && b == Btn.Close ? Color.White : d ? Color.FromArgb(_active ? 0xF0 : 0x90, Color.White) : Fg(_active ? 0xE6 : 0x99);
            Glyph(g, b, cx, cy, S(3.6), gc, S(1.3));
        }

        // Neo Fluent: los botones de Windows 11 (símbolos finos, fondo redondeado al pasar el ratón) con un toque
        // de luz: maximizar se ilumina en azul → violeta y cerrar en rojo de Fluent.
        void DrawHud(Graphics g, RectangleF r, Btn b, int i)
        {
            bool hover = _hover == i, press = _pressed == i, d = _dark;
            var m = Core.ThemeService.ParseColor(_c._app.Settings.Accent);
            var ac = Color.FromArgb(m.R, m.G, m.B);
            var violet = Color.FromArgb(0x8B, 0x5C, 0xF6);
            bool danger = b == Btn.Close && hover;
            var box = RectangleF.Inflate(r, -S(3), -S(4));
            using (var path = RoundRect(box, S(5)))
            {
                if (danger)
                    using (var br = new SolidBrush(press ? Color.FromArgb(0xA8, 0x23, 0x1A) : Color.FromArgb(0xC4, 0x2B, 0x1C))) g.FillPath(br, path);
                else if (hover && b == Btn.Max)
                    using (var br = new LinearGradientBrush(box, Color.FromArgb(press ? 0x50 : 0x38, ac), Color.FromArgb(press ? 0x50 : 0x38, violet), 0f)) g.FillPath(br, path);
                else if (hover)
                    using (var br = new SolidBrush(d ? Color.FromArgb(press ? 0x0F : 0x17, Color.White) : Color.FromArgb(press ? 0x0C : 0x12, Color.Black))) g.FillPath(br, path);
                if (hover && !danger)
                    using (var pen = new Pen(d ? Color.FromArgb(0x1C, Color.White) : Color.FromArgb(0x14, Color.Black), S(1))) g.DrawPath(pen, path);
            }
            var gc = danger ? Color.White
                   : d ? Color.FromArgb(_active || hover ? 0xF0 : 0x8C, Color.White)
                       : Color.FromArgb(_active || hover ? 0xE6 : 0x80, 0x10, 0x14, 0x22);
            Glyph(g, b, r.Left + r.Width / 2, r.Top + r.Height / 2, S(4.4), gc, S(1.0));
        }

        static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d2 = rad * 2;
            p.AddArc(r.Left, r.Top, d2, d2, 180, 90);
            p.AddArc(r.Right - d2, r.Top, d2, d2, 270, 90);
            p.AddArc(r.Right - d2, r.Bottom - d2, d2, d2, 0, 90);
            p.AddArc(r.Left, r.Bottom - d2, d2, d2, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Semáforo: círculos de color; los símbolos aparecen al pasar el ratón por el grupo
        void DrawSemaforo(Graphics g, RectangleF r, Btn b, int i)
        {
            bool groupHover = _hover >= 0, press = _pressed == i, d = _dark;
            float cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2, rad = S(6.5);
            var circle = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);
            Color c = b switch
            {
                Btn.Min => Color.FromArgb(0xFE, 0xBC, 0x2E),
                Btn.Max => Color.FromArgb(0x28, 0xC8, 0x40),
                _ => Color.FromArgb(0xFF, 0x5F, 0x57),
            };
            if (!_active && !groupHover) c = d ? Color.FromArgb(0x4A, 0x51, 0x63) : Color.FromArgb(0xCD, 0xD1, 0xD9);
            if (press) c = Color.FromArgb(Math.Max(0, c.R - 40), Math.Max(0, c.G - 40), Math.Max(0, c.B - 40));
            using (var br = new SolidBrush(c)) g.FillEllipse(br, circle);
            using (var pen = new Pen(Color.FromArgb(0x33, 0, 0, 0), S(0.8))) g.DrawEllipse(pen, circle);
            if (!groupHover) return;
            var gc = Color.FromArgb(0x99, 0x3A, 0x10, 0x08);
            if (b == Btn.Max)
            {
                // "+" en vez de cuadro: ampliar / reducir
                using var pen = new Pen(gc, S(1.3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float s = S(3.4);
                g.DrawLine(pen, cx - s, cy, cx + s, cy);
                if (!_zoomed) g.DrawLine(pen, cx, cy - s, cx, cy + s);
            }
            else Glyph(g, b, cx, cy, S(b == Btn.Close ? 2.9 : 3.4), gc, S(1.3));
        }

        public void Dispose()
        {
            _remeasure.Stop();
            try { DestroyHandle(); } catch { }
        }
    }
}
