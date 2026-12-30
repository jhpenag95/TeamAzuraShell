using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Ocultación automática del dock, como el Dock de macOS.
///
/// Cuándo se oculta:
///  · una ventana de otra app ocupa o se acerca al área del dock (maximizada, arrastrada encima, redimensionada…);
///  · la ventana activa está en pantalla completa (juegos, videos), si esa opción está activa.
/// Cuándo aparece: al llevar el cursor al borde inferior de la pantalla, a la altura del dock, aunque otra app esté
/// en primer plano. Vuelve a ocultarse cuando el cursor sale del dock y de su zona (con el retraso configurado) y
/// reaparece sola cuando ya ninguna ventana lo tapa.
///
/// Arquitectura (sin sondeos):
///  · Ventanas: eventos nativos de Windows (SetWinEventHook) de foco, mostrar/ocultar/destruir, minimizar/restaurar,
///    mover/redimensionar y cloak (escritorios virtuales). Cada ráfaga de eventos se agrupa (40 ms) y solo entonces
///    se recorren las ventanas visibles una vez para ver si alguna invade la zona del dock. Sin eventos, costo cero.
///  · Cursor: gancho de ratón de bajo nivel en un hilo propio, instalado solo mientras el dock está oculto o mostrado
///    por el cursor; solo avisa a la interfaz cuando el cursor entra o sale de la zona (no en cada movimiento) y
///    devuelve cada evento a Windows al instante: no toca los clics ni añade latencia apreciable.
///  · Animación: las dos ventanas del dock (vidrio e íconos) se deslizan juntas con DeferWindowPos, un paso por
///    fotograma de pantalla (CompositionTarget.Rendering), en píxeles enteros: sin re-render del contenido (nitidez
///    intacta) y sin desfase entre píldora e íconos. Al terminar de ocultarse, las ventanas se ocultan de verdad
///    (no quedan capas invisibles que puedan recibir clics).
///  · Contra el parpadeo: histéresis (una ventana debe alejarse más para que el dock vuelva que para que se oculte)
///    y una espera corta antes de volver a mostrarse.
///
/// Limitación: el dock de Azura solo se coloca abajo, en el monitor principal; la ocultación sigue esa posición.
/// </summary>
internal sealed class DockAutoHide : IDisposable
{
    readonly DockController _c;
    readonly Dispatcher _ui;
    readonly Native.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    readonly DispatcherTimer _eval = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer _showSoon = new() { Interval = TimeSpan.FromMilliseconds(260) };
    readonly DispatcherTimer _leave = new();
    readonly DispatcherTimer _holdEnd = new();   // uno solo (antes se creaba uno por cada minimizar)
    readonly EdgeWatcher _edge;
    readonly uint _myPid = (uint)Environment.ProcessId;

    double _pos, _from, _to;          // 0 = visible, 1 = oculto
    DateTime _animStart;
    double _animMs;
    bool _animating;
    bool _hover;                       // el cursor mostró el dock (o está sobre él)
    bool _obstructed;                  // una ventana ocupa la zona del dock
    DateTime _holdUntil;               // mostrado un momento (p. ej. para la animación de minimizar)
    int _slidePx;                      // desplazamiento aplicado a las ventanas, en píxeles

    public DockAutoHide(DockController c, Dispatcher ui)
    {
        _c = c;
        _ui = ui;
        _proc = OnWinEvent;
        _eval.Tick += (_, _) => { _eval.Stop(); Evaluate(); };
        _showSoon.Tick += (_, _) => { _showSoon.Stop(); Evaluate(showNow: true); };
        _leave.Tick += (_, _) => { _leave.Stop(); OnLeaveTimeout(); };
        _holdEnd.Tick += (_, _) => { _holdEnd.Stop(); Evaluate(); };
        _edge = new EdgeWatcher((inside, mode) => _ui.BeginInvoke(() => OnEdge(inside, mode)));
    }

    Settings S => _c.Settings;
    bool Enabled => S.DockAutoHide || S.DockHideOnFullscreen;
    /// <summary>Desplazamiento actual de las ventanas del dock (las posiciones base lo suman).</summary>
    public int SlidePx => _slidePx;
    public bool Hidden => _pos >= 1 && !_animating;

    // ---------------------------------------------------------------- ciclo de vida
    public void Start()
    {
        Stop();
        if (!Enabled) return;
        uint f = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        foreach (var (a, b) in new (uint, uint)[]
                 {
                     (0x0003, 0x0003),   // FOREGROUND
                     (0x000A, 0x000B),   // MOVESIZESTART/END
                     (0x0016, 0x0017),   // MINIMIZESTART/END
                     (0x8001, 0x8003),   // DESTROY/SHOW/HIDE
                     (0x800B, 0x800B),   // LOCATIONCHANGE
                     (0x8017, 0x8018),   // CLOAKED/UNCLOAKED
                 })
            _hooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, _proc, 0, 0, f));
        Evaluate(showNow: true);
    }

    public void Stop()
    {
        foreach (var h in _hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        _hooks.Clear();
        _eval.Stop(); _showSoon.Stop(); _leave.Stop(); _holdEnd.Stop();
        _edge.Disarm();
        _hover = false; _obstructed = false;
        if (_pos != 0 || _animating) { StopAnim(); SetPos(0); ShowWindows(true); }
        // el destino también vuelve a «visible»: si quedaba en «oculto», Evaluate creía que ya se estaba ocultando y no
        // volvía a ocultarlo, así que tras cambiar de tema, un ajuste del dock o la pantalla, el dock se quedaba a la
        // vista hasta que el cursor pasara por el borde
        _from = _to = 0;
    }

    /// <summary>Cambió la configuración: se reinician los eventos y se reevalúa.</summary>
    public void Apply() => Start();

    public void Dispose() { Stop(); _edge.Dispose(); }

    // ---------------------------------------------------------------- eventos de ventanas
    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev != 0x0003 && (idObject != 0 || idChild != 0)) return; // solo la ventana (no cursor, cursor de texto…)
        if (hwnd == IntPtr.Zero) return;
        // mover/redimensionar llega también de controles internos (listas, pestañas): solo cuentan las ventanas raíz
        if (ev == 0x800B && Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return;
        if (!_eval.IsEnabled) _eval.Start(); // agrupa ráfagas (arrastres: un cálculo cada 40 ms como mucho)
    }

    /// <summary>Decide si el dock debe verse y anima el cambio.</summary>
    void Evaluate(bool showNow = false)
    {
        if (!_c.Running) return;
        bool full = S.DockHideOnFullscreen && ForegroundFullscreen();
        bool prevObstructed = _obstructed;
        // antes: «S.DockAutoHide && !S.DockReserveSpace»: «Reservar espacio» viene activado de fábrica y la página Dock lo
        // bloquea mientras la ocultación está activa, así que el dock nunca se ocultaba. La regla es una sola y está en
        // DockController (la ocultación manda sobre la reserva), para todos los temas
        _obstructed = DockController.HidesForWindows(S) && Obstructed(margin: prevObstructed ? 18 : 6);
        bool overDock = CursorIn(KeepZone());
        if ((_obstructed || full) && overDock && !_hover && _pos < 1) { _hover = true; ArmEdge(); } // el cursor ya está en el dock
        bool wantHidden = (_obstructed || full) && !_hover && !_c.MenuOpen && DateTime.Now >= _holdUntil;

        if (wantHidden)
        {
            _showSoon.Stop();
            if (_to != 1) Animate(1);
            ArmEdge();
        }
        else if (_to != 0 || _pos != 0)
        {
            // volver a mostrarse: al instante si lo pide el cursor; si no, tras una pausa corta (sin parpadeo)
            if (showNow || _hover || DateTime.Now < _holdUntil) { _showSoon.Stop(); Animate(0); }
            else if (!_showSoon.IsEnabled) _showSoon.Start();
        }
        if (!wantHidden && !_hover && _pos == 0 && !_animating) _edge.Disarm();
    }

    // ---------------------------------------------------------------- cursor
    void ArmEdge()
    {
        var (trigger, keep) = (TriggerZone(), KeepZone());
        _edge.Arm(trigger, keep, _hover ? EdgeWatcher.Mode.Keep : EdgeWatcher.Mode.Trigger);
    }

    void OnEdge(bool inside, EdgeWatcher.Mode mode)
    {
        if (!_c.Running) return;
        if (mode == EdgeWatcher.Mode.Trigger && inside)
        {
            // el cursor tocó el borde: el dock aparece y se vigila que no salga de su zona
            _hover = true;
            _leave.Stop();
            Animate(0);
            ArmEdge();
        }
        else if (mode == EdgeWatcher.Mode.Keep)
        {
            if (inside) _leave.Stop();
            else
            {
                _leave.Interval = TimeSpan.FromMilliseconds(Math.Clamp(S.DockAutoHideDelay, 0, 3000) + 1);
                _leave.Start();
            }
        }
    }

    void OnLeaveTimeout()
    {
        if (CursorIn(KeepZone())) return;
        if (_c.MenuOpen) { _leave.Interval = TimeSpan.FromMilliseconds(300); _leave.Start(); return; } // menú abierto
        _hover = false;
        Evaluate();
    }

    /// <summary>Muestra el dock un momento (la animación de minimizar vuela a su ícono).</summary>
    public void Hold(TimeSpan t)
    {
        // la animación de minimizar lo pide desde su propio hilo: el temporizador y la animación van en el de la interfaz
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => Hold(t)); return; }
        if (!Enabled || (_pos == 0 && !_animating)) return;
        _holdUntil = DateTime.Now + t;
        Animate(0);
        _holdEnd.Stop();
        _holdEnd.Interval = t + TimeSpan.FromMilliseconds(50);
        _holdEnd.Start();
    }

#if DEBUG
    /// <summary>Pruebas: estado de la ocultación (sin mover el ratón).</summary>
    internal string TestState() =>
        $"auto={S.DockAutoHide} reserva={S.DockReserveSpace} reservaEfectiva={_c.ReserveSpace} tapado={_obstructed} hover={_hover} " +
        $"pos={_pos:0.##} animando={_animating} oculto={Hidden} ganchos={_hooks.Count} espera={S.DockAutoHideDelay}";
    /// <summary>Pruebas: como si el cursor entrara o saliera del borde (Trigger) o de la zona del dock (Keep).</summary>
    internal void TestEdge(bool inside, bool keep) => OnEdge(inside, keep ? EdgeWatcher.Mode.Keep : EdgeWatcher.Mode.Trigger);
#else
    internal string TestState() => "";
    internal void TestEdge(bool inside, bool keep) { }
#endif

    // ---------------------------------------------------------------- zonas (píxeles físicos)
    /// <summary>Rectángulo de la píldora como si estuviera visible.</summary>
    Native.RECT Pill()
    {
        var r = _c.GlassRect();
        r.Top -= _slidePx; r.Bottom -= _slidePx;
        return r;
    }

    /// <summary>Franja del borde inferior, a lo ancho del dock (con margen), que hace aparecer el dock.</summary>
    Native.RECT TriggerZone()
    {
        var m = _c.Monitor;
        var p = Pill();
        int pad = (int)(90 * _c.Dpi);
        return new Native.RECT { Left = Math.Max(m.Left, p.Left - pad), Right = Math.Min(m.Right, p.Right + pad), Top = m.Bottom - 2, Bottom = m.Bottom };
    }

    /// <summary>Zona del dock y de su efecto lupa: mientras el cursor esté dentro, el dock no se oculta.</summary>
    Native.RECT KeepZone()
    {
        var m = _c.Monitor;
        var p = Pill();
        double k = _c.Dpi;
        double mag = S.DockMagnify ? S.DockMagnifyPercent / 100.0 : 1;
        int above = (int)((_c.IconSize * (mag - 1) + 24) * k);
        int pad = (int)(24 * k);
        return new Native.RECT { Left = Math.Max(m.Left, p.Left - pad), Right = Math.Min(m.Right, p.Right + pad), Top = p.Top - above, Bottom = m.Bottom };
    }

    static bool CursorIn(Native.RECT r) => GetCursorPos(out var pt) && pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom + 1;

    // ---------------------------------------------------------------- qué tapa el dock
    bool Obstructed(int margin)
    {
        var pill = Pill();
        if (pill.W <= 0) return false;
        // zona del dock con margen: una ventana que se acerca ya cuenta (más margen para volver: histéresis)
        var zone = new Native.RECT { Left = pill.Left, Right = pill.Right, Top = pill.Top - (int)(margin * _c.Dpi), Bottom = _c.Monitor.Bottom };
        bool hit = false;
        EnumWindows((h, _) =>
        {
            if (!Candidate(h, out var r)) return true;
            if (r.Right > zone.Left && r.Left < zone.Right && r.Bottom > zone.Top && r.Top < zone.Bottom) { hit = true; return false; }
            return true;
        }, IntPtr.Zero);
        return hit;
    }

    static readonly HashSet<string> SkipClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "#32768", "tooltips_class32",
        "NotifyIconOverflowWindow", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
        "TopLevelWindowForOverflowXamlIsland", "ForegroundStaging", "MultitaskingViewFrame", "SysShadow",
    };

    /// <summary>Ventana normal de una app, visible en este escritorio, no minimizada; devuelve su marco visible.</summary>
    bool Candidate(IntPtr h, out Native.RECT r)
    {
        r = default;
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return false;
        long ex = Native.ExStyle(h);
        if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x20 /* TRANSPARENT */)) != 0) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == _myPid) return false;
        if (SkipClasses.Contains(Native.ClassName(h))) return false;
        // marco visible (sin los bordes invisibles de redimensionar, que miden 7–8 px)
        if (Native.DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf<Native.RECT>()) != 0 &&
            !Native.GetWindowRect(h, out r)) return false;
        return r.W >= 80 && r.H >= 40;
    }

    bool ForegroundFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || !Native.GetWindowRect(fg, out var r)) return false;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _myPid) return false;
        var m = _c.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom &&
               Native.ClassName(fg) is not ("Progman" or "WorkerW");
    }

    // ---------------------------------------------------------------- animación
    void Animate(double to)
    {
        if (_to == to && (_animating || _pos == to)) return;
        _from = _pos; _to = to;
        if (to == 0) ShowWindows(true);
        // aparecer rápido y frenando; ocultarse un poco más despacio, acelerando al final
        double full = to == 0 ? 210 : 250;
        _animMs = full * Math.Abs(to - _from);
        _animStart = DateTime.Now;
        if (_animMs < 1) { SetPos(to); Finish(); return; }
        if (!_animating) { _animating = true; CompositionTarget.Rendering += OnFrame; }
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double t = Math.Clamp((DateTime.Now - _animStart).TotalMilliseconds / _animMs, 0, 1);
        double eased = _to == 0 ? 1 - Math.Pow(1 - t, 3)                                   // ease-out cúbica
                                : t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; // ease-in-out cúbica
        SetPos(_from + (_to - _from) * eased);
        if (t >= 1) { StopAnim(); Finish(); }
    }

    void StopAnim()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void Finish()
    {
        if (_to == 1) ShowWindows(false); // oculto de verdad: sin capas invisibles sobre otras apps
    }

    /// <summary>Distancia que recorre al ocultarse: toda la píldora más su margen inferior.</summary>
    int Travel()
    {
        var p = Pill();
        return p.H + (int)Math.Ceiling(_c.BottomMargin * _c.Dpi) + 2;
    }

    void SetPos(double pos)
    {
        _pos = pos;
        int px = (int)Math.Round(pos * Travel());
        int dy = px - _slidePx;
        if (dy == 0) return;
        var hs = _c.WindowHandles();
        var dwp = BeginDeferWindowPos(hs.Length);
        foreach (var h in hs)
        {
            if (h == IntPtr.Zero || !Native.GetWindowRect(h, out var r)) continue;
            if (dwp != IntPtr.Zero)
                dwp = DeferWindowPos(dwp, h, IntPtr.Zero, r.Left, r.Top + dy, 0, 0, 0x0001 | 0x0004 | 0x0010 /* NOSIZE|NOZORDER|NOACTIVATE */);
        }
        if (dwp != IntPtr.Zero) EndDeferWindowPos(dwp);
        _slidePx = px;
    }

    void ShowWindows(bool show) => _c.SetDockVisible(show);

    // ---------------------------------------------------------------- nativo
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr BeginDeferWindowPos(int n);
    [DllImport("user32.dll")] static extern IntPtr DeferWindowPos(IntPtr dwp, IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool EndDeferWindowPos(IntPtr dwp);
}

/// <summary>
/// Vigila el cursor con un gancho de ratón de bajo nivel en un hilo propio (con su bucle de mensajes), instalado
/// solo cuando hace falta. Avisa únicamente cuando el cursor entra o sale de la zona vigilada.
/// </summary>
internal sealed class EdgeWatcher : IDisposable
{
    public enum Mode { Off, Trigger, Keep }

    readonly Action<bool, Mode> _changed;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    uint _threadId;
    IntPtr _hook;
    readonly HookProc _proc;
    // zona y modo (escritos por la interfaz, leídos por el gancho)
    int _tl, _tt, _tr, _tb, _kl, _kt, _kr, _kb;
    volatile int _mode;
    volatile int _inside = -1;

    const int WM_APP_ARM = 0x8001, WM_APP_DISARM = 0x8002;

    public EdgeWatcher(Action<bool, Mode> changed)
    {
        _changed = changed;
        _proc = HookCallback;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Azura dock borde", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(2000);
    }

    public void Arm(Native.RECT trigger, Native.RECT keep, Mode mode)
    {
        Interlocked.Exchange(ref _tl, trigger.Left); Interlocked.Exchange(ref _tt, trigger.Top);
        Interlocked.Exchange(ref _tr, trigger.Right); Interlocked.Exchange(ref _tb, trigger.Bottom);
        Interlocked.Exchange(ref _kl, keep.Left); Interlocked.Exchange(ref _kt, keep.Top);
        Interlocked.Exchange(ref _kr, keep.Right); Interlocked.Exchange(ref _kb, keep.Bottom);
        if (_mode != (int)mode) { _mode = (int)mode; _inside = -1; }
        PostThreadMessage(_threadId, WM_APP_ARM, IntPtr.Zero, IntPtr.Zero);
    }

    public void Disarm()
    {
        _mode = (int)Mode.Off;
        _inside = -1;
        PostThreadMessage(_threadId, WM_APP_DISARM, IntPtr.Zero, IntPtr.Zero);
    }

    void Loop()
    {
        _threadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // crea la cola de mensajes del hilo
        _ready.Set();
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_APP_ARM && _hook == IntPtr.Zero)
                _hook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _proc, GetModuleHandle(null), 0);
            else if (msg.message == WM_APP_DISARM && _hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            else { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        }
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
    }

    IntPtr HookCallback(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && wp == (IntPtr)0x0200 /* WM_MOUSEMOVE */)
        {
            int mode = _mode;
            if (mode != (int)Mode.Off)
            {
                int x = Marshal.ReadInt32(lp), y = Marshal.ReadInt32(lp, 4);
                bool inside = mode == (int)Mode.Trigger
                    ? x >= _tl && x < _tr && y >= _tt && y <= _tb
                    : x >= _kl && x < _kr && y >= _kt && y <= _kb;
                int v = inside ? 1 : 0;
                if (_inside != v) { _inside = v; _changed(inside, (Mode)mode); }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
    }

    delegate IntPtr HookProc(int code, IntPtr wp, IntPtr lp);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr wp, IntPtr lp);
}
