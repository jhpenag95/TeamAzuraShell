using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Animaciones de ventanas de todas las apps (abrir, cerrar, minimizar y restaurar), dibujadas según el tema:
/// Azura = cristal suave (aro luminoso redondeado que se expande, se encoge o vuela al dock);
/// HUD = visor (esquinas de mira que se cierran, línea de barrido y colapso tipo pantalla CRT).
/// Cada animación es una ventana en capas propia, transparente al mouse, que dura menos de medio segundo
/// y se dibuja en un hilo aparte sincronizado con el refresco de pantalla. Sin animaciones en curso no consume nada.
///
/// Minimizar y restaurar mueven la ventana REAL: una miniatura de DWM (el compositor dibuja el contenido vivo
/// de la ventana, escalado por la GPU en el mismo fotograma) viaja entre la ventana y su ícono del dock, con la
/// decoración del tema encima. Una sola animación a la vez por ventana:
///  · si la acción la hace Azura (dock, botones de ventana, menús), la animación empieza ANTES y la orden a
///    Windows se da en el fotograma justo (minimizar: tras el primer fotograma; restaurar: al final), con la
///    animación nativa de Windows suspendida durante esa orden para que no compita;
///  · si la hace la app o el teclado, al minimizar se anima solo cuando Windows no anima (sin barra de tareas,
///    la ventana desaparece sin más); al restaurar se deja la animación nativa, que es la que va sincronizada
///    (el aviso de Windows llega cuando ya terminó: animar después era el desfase de antes).
/// Maximizar y restaurar desde maximizada son siempre nativas (DWM mueve la ventana real, sin duplicados).
/// </summary>
internal sealed class WindowAnimations : IDisposable
{
    enum Kind { Open, Close, Minimize, Restore }

    const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_UNCLOAKED = 0x8018, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const int MaxRunning = 4;

    readonly App _app;
    readonly Native.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    // ventanas ya animadas al abrirse (y su último rectángulo conocido, para cerrar o minimizar)
    readonly Dictionary<IntPtr, Native.RECT> _known = new();
    // dónde empieza la parte visible dentro de la superficie de la ventana (bordes invisibles de Windows 11:
    // 7 px a los lados en una ventana normal, 8 en una maximizada); con la ventana minimizada ya no se puede medir
    readonly Dictionary<IntPtr, System.Drawing.Point> _inset = new();
    // ventanas que Azura está minimizando o restaurando: su aviso de Windows no lanza otra animación
    readonly Dictionary<IntPtr, int> _own = new();
    int _running;

    /// <summary>La instancia activa (null con las animaciones apagadas).</summary>
    internal static WindowAnimations? Current { get; private set; }

    public WindowAnimations(App app)
    {
        _app = app;
        _proc = OnEvent;
        uint f = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        foreach (var (a, b) in new[] { (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND), (Native.EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),
                                       (EVENT_OBJECT_UNCLOAKED, EVENT_OBJECT_UNCLOAKED), (Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND),
                                       (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE) })
            _hooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, _proc, 0, 0, f));
        // las ventanas que ya estaban abiertas no se animan, pero sí al cerrarlas o minimizarlas
        Native.EnumWindows((h, _) => { if (AccentFrameController.Eligible(h) && Bounds(h) is { } r) _known[h] = r; return true; }, IntPtr.Zero);
        Current = this;
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return;
        try
        {
            switch (ev)
            {
                case EVENT_OBJECT_SHOW:
                case EVENT_OBJECT_UNCLOAKED:
                    if (_known.ContainsKey(hwnd) || !AccentFrameController.Eligible(hwnd)) return;
                    if (Bounds(hwnd) is not { } ro) return;
                    _known[hwnd] = ro;
                    if (!Native.IsIconic(hwnd)) Play(Kind.Open, hwnd, ro);
                    break;
                case Native.EVENT_SYSTEM_FOREGROUND:
                case EVENT_OBJECT_LOCATIONCHANGE:
                    // último rectángulo visible conocido (al minimizar, la ventana ya no está en su sitio)
                    if (_known.ContainsKey(hwnd) && !Native.IsIconic(hwnd) && Bounds(hwnd) is { } rf) Remember(hwnd, rf);
                    break;
                case EVENT_SYSTEM_MINIMIZESTART:
                    if (_own.ContainsKey(hwnd) || !_known.TryGetValue(hwnd, out var rm)) return;
                    // con la barra de tareas visible Windows ya anima hacia su botón: no se duplica
                    if (NativeMinimizeVisible()) return;
                    PlayLive(Kind.Minimize, hwnd, rm, null);
                    break;
                case EVENT_SYSTEM_MINIMIZEEND:
                    // restaurar desde la app o el teclado: la animación nativa ya terminó cuando llega este aviso
                    if (!_own.ContainsKey(hwnd) && Bounds(hwnd) is { } re) Remember(hwnd, re);
                    break;
                case Native.EVENT_OBJECT_DESTROY:
                    _known.Remove(hwnd);
                    break;
                case EVENT_OBJECT_HIDE:
                    if (!_known.TryGetValue(hwnd, out var rc)) return;
                    _known.Remove(hwnd);
                    if (!Native.IsIconic(hwnd)) Play(Kind.Close, hwnd, Bounds(hwnd) ?? rc);
                    break;
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ------------------------------------------------------------------ acciones de Azura (dock, botones, menús)

    /// <summary>
    /// Minimiza la ventana con la animación del tema: primero aparece la ventana viva encima (idéntica), luego se
    /// le pide a Windows que minimice (como el botón de la ventana, para que la app lo gestione) y la animación
    /// sigue sin que Windows añada la suya. false = no se anima (la acción la hace quien llama).
    /// </summary>
    public bool Minimize(IntPtr h)
    {
        if (!CanPlay() || Native.IsIconic(h) || !AccentFrameController.Eligible(h) || Bounds(h) is not { } r) return false;
        Remember(h, r);
        return PlayLive(Kind.Minimize, h, r, () => { SuppressNative(true); PostMessage(h, 0x0112, (IntPtr)0xF020 /* SC_MINIMIZE */, IntPtr.Zero); });
    }

    /// <summary>
    /// Restaura una ventana minimizada: la ventana viva sale de su ícono del dock y, en el último fotograma, Windows
    /// la restaura justo debajo (sin su animación nativa). <paramref name="focus"/> la trae al frente al terminar.
    /// </summary>
    public bool Restore(IntPtr h, Action focus)
    {
        if (!CanPlay() || !Native.IsIconic(h) || !AccentFrameController.Eligible(h)) return false;
        if (RestoredBounds(h) is not { } r) return false;
        return PlayLive(Kind.Restore, h, r, () => { SuppressNative(true); ShowWindowAsync(h, 9 /* SW_RESTORE */); }, focus);
    }

    void Remember(IntPtr h, Native.RECT visible)
    {
        _known[h] = visible;
        if (Native.GetWindowRect(h, out var w)) _inset[h] = new System.Drawing.Point(visible.Left - w.Left, visible.Top - w.Top);
    }

    /// <summary>Hay una orden de Azura (minimizar o restaurar) animándose sobre esa ventana.</summary>
    public bool Busy(IntPtr h) => _inFlight.Contains(h);
    readonly HashSet<IntPtr> _inFlight = new();

    bool CanPlay() { var s = _app.Settings; return s.WindowAnimations && s.ThemeActive && _running < MaxRunning; }

    /// <summary>Dónde quedará la ventana al restaurarla: maximizada (área de trabajo) o su último rectángulo.</summary>
    Native.RECT? RestoredBounds(IntPtr h)
    {
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (GetWindowPlacement(h, ref wp) && (wp.flags & 2 /* WPF_RESTORETOMAXIMIZED */) != 0)
        {
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi);
            return mi.rcWork;
        }
        return _known.TryGetValue(h, out var r) ? r : null;
    }

    /// <summary>¿Windows anima por su cuenta al minimizar? Solo si su animación está activa y hay barra de tareas.</summary>
    static bool NativeMinimizeVisible()
    {
        var a = new ANIMATIONINFO { cbSize = 8 };
        SystemParametersInfo(0x0048 /* SPI_GETANIMATION */, 8, ref a, 0);
        if (a.iMinAnimate == 0) return false;
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        return tray != IntPtr.Zero && Native.IsWindowVisible(tray);
    }

    // Suspende la animación nativa de minimizar/restaurar SOLO mientras Windows procesa la orden de Azura (sin
    // guardarlo en el perfil: si algo fallara, el valor del usuario vuelve con la sesión). Se cuenta por orden.
    static readonly object _nativeLock = new();
    static int _nativeHold;
    static bool _nativeWasOn;

    static void SuppressNative(bool on)
    {
        lock (_nativeLock)
        {
            if (on)
            {
                if (_nativeHold++ > 0) return;
                var a = new ANIMATIONINFO { cbSize = 8 };
                SystemParametersInfo(0x0048, 8, ref a, 0);
                _nativeWasOn = a.iMinAnimate != 0;
                if (_nativeWasOn) { a.iMinAnimate = 0; SystemParametersInfo(0x0049 /* SPI_SETANIMATION */, 8, ref a, 0); }
            }
            else
            {
                if (_nativeHold == 0 || --_nativeHold > 0) return;
                if (_nativeWasOn) { var a = new ANIMATIONINFO { cbSize = 8, iMinAnimate = 1 }; SystemParametersInfo(0x0049, 8, ref a, 0); }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint ui, ref ANIMATIONINFO pv, uint winIni);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT min, max; public Native.RECT normal; }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);

    /// <summary>Límites visibles de la ventana (sin bordes invisibles); null si es muy pequeña o a pantalla completa.</summary>
    static Native.RECT? Bounds(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, 9, out var b, Marshal.SizeOf<Native.RECT>()) != 0 && !Native.GetWindowRect(h, out b)) return null;
        if (b.W < 160 || b.H < 110) return null;
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi);
        var m = mi.rcMonitor;
        if (b.Left <= m.Left && b.Top <= m.Top && b.Right >= m.Right && b.Bottom >= m.Bottom) return null; // juegos y videos
        return b;
    }

    void Play(Kind kind, IntPtr target, Native.RECT win)
    {
        if (MakeJob(kind, target, win) is not { } job) return;
        _running++;
        var overlay = new Overlay();
        var th = new Thread(() =>
        {
            try { Run(job, overlay.Handle); }
            catch (Exception ex) { App.Log(ex); }
            finally
            {
                _app.Dispatcher.BeginInvoke(() => { try { overlay.DestroyHandle(); } catch { } _running--; });
            }
        }) { IsBackground = true, Name = "Azura animación", Priority = ThreadPriority.AboveNormal };
        th.Start();
    }

    /// <summary>
    /// Minimizar / restaurar con la ventana viva (miniatura de DWM) y la decoración del tema encima.
    /// <paramref name="action"/>: la orden a Windows que da Azura (null = la dio la app; solo se anima).
    /// </summary>
    bool PlayLive(Kind kind, IntPtr target, Native.RECT win, Action? action, Action? focus = null)
    {
        if (MakeJob(kind, target, win) is not { } job) return false;
        job.Target = target;
        job.Action = action;
        if (_inset.TryGetValue(target, out var ins)) job.Inset = ins;
        if (action != null) { _own[target] = _own.GetValueOrDefault(target) + 1; _inFlight.Add(target); }
        _running++;
        var host = new ThumbHost(job.X, job.Y, job.W, job.H);
        var deco = job.Cumbre ? null : new Overlay();
        IntPtr hostH = host.Handle, decoH = deco?.Handle ?? IntPtr.Zero;
        // primer fotograma aquí mismo, sin esperar al hilo: la ventana viva aparece en cuanto llega el aviso
        Live? live = null;
        try { live = LiveStart(job, hostH, decoH); } catch (Exception ex) { App.Log(ex); }
        var th = new Thread(() =>
        {
            bool restored = false;
            try { restored = live != null ? RunLive(job, live) : FallBack(job); }
            catch (Exception ex) { App.Log(ex); }
            finally
            {
                if (job.Suppressing) SuppressNative(false);
                _app.Dispatcher.BeginInvoke(async () =>
                {
                    try { host.DestroyHandle(); deco?.DestroyHandle(); } catch { }
                    _running--;
                    _inFlight.Remove(target);
                    if (focus != null)
                    {
                        // si la animación no llegó a dar la orden (falló a medias), la ventana no puede quedarse
                        // minimizada: se restaura directamente
                        if (!restored && Native.IsIconic(target)) ShowWindow(target, 9 /* SW_RESTORE */);
                        focus();
                    }
                    // los avisos de Windows de esta orden llegan algo después: hasta entonces no se reanima
                    await Task.Delay(400);
                    if (kind == Kind.Minimize && action != null) Shell.EnsureMinimized(target);
                    if (action != null && _own.TryGetValue(target, out var n)) { if (n <= 1) _own.Remove(target); else _own[target] = n - 1; }
                    if (!Native.IsIconic(target) && Bounds(target) is { } rb) Remember(target, rb);
                });
            }
        }) { IsBackground = true, Name = "Azura animación", Priority = ThreadPriority.AboveNormal };
        th.Start();
        return true;
    }

    Job? MakeJob(Kind kind, IntPtr target, Native.RECT win)
    {
        var s = _app.Settings;
        if (!s.WindowAnimations || !s.ThemeActive || _running >= MaxRunning) return null;
        bool hud = Design.IsHud(s), isla = Design.IsIsla(s), cumbre = Design.IsCumbre(s), nexus = Design.IsNexus(s), mecha = Design.IsMecha(s);
        var c = ThemeService.ParseColor(s.Accent);
#if DEBUG
        // pruebas: forzar el diseño de la animación sin cambiar el tema del usuario
        var force = Path.Combine(Path.GetTempPath(), "azura_anim_design.txt");
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "azura") { hud = isla = false; c = ThemeService.ParseColor(Design.AzuraAccent); }
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "isla") { hud = false; isla = true; c = ThemeService.ParseColor(Design.IslaAccent); }
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "hud") { hud = true; isla = false; c = ThemeService.ParseColor(Design.HudAccent); }
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "azura" or "isla" or "hud") cumbre = nexus = mecha = false;
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "nexus") mecha = false;
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "mecha") { hud = isla = cumbre = nexus = false; mecha = true; c = ThemeService.ParseColor(Design.MechaAccent); }
        if (File.Exists(force) && File.ReadAllText(force).Trim() is "nexus") { hud = isla = cumbre = false; nexus = true; c = ThemeService.ParseColor(Design.NexusAccent); }
#endif
        var color = Color.FromArgb(c.R, c.G, c.B);
        bool dark = s.IsDarkNow();
        var mon = Native.MonitorFromWindow(target, 2);
        double k = GetDpiForMonitor(mon, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;

        // a dónde va (o de dónde viene) al minimizar: el dock o el centro inferior de la pantalla
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(mon, ref mi);
        var dockPt = new PointF((mi.rcWork.Left + mi.rcWork.Right) / 2f, mi.rcMonitor.Bottom - (float)(40 * k));
        // al minimizar o restaurar: su propio ícono del dock, si está en esta pantalla
        if (kind is Kind.Minimize or Kind.Restore && _app.Dock?.IconCenter(target) is { } ic
            && ic.X >= mi.rcMonitor.Left && ic.X <= mi.rcMonitor.Right && ic.Y >= mi.rcMonitor.Top && ic.Y <= mi.rcMonitor.Bottom)
            dockPt = ic;

        int pad = (int)(28 * k);
        int x0 = win.Left - pad, y0 = win.Top - pad, x1 = win.Right + pad, y1 = win.Bottom + pad;
        if (kind is Kind.Minimize or Kind.Restore)
        {
            x0 = Math.Min(x0, (int)dockPt.X - pad); x1 = Math.Max(x1, (int)dockPt.X + pad);
            y0 = Math.Min(y0, (int)dockPt.Y - pad); y1 = Math.Max(y1, (int)dockPt.Y + pad);
        }
        // Isla: las ventanas nacen de la isla (arriba al centro) y vuelven a ella al cerrarse
        var islandPx = new RectangleF((mi.rcMonitor.Left + mi.rcMonitor.Right) / 2f - (float)(100 * k), mi.rcMonitor.Top, (float)(200 * k), (float)(32 * k));
        if (isla && kind is Kind.Open or Kind.Close)
        {
            x0 = Math.Min(x0, (int)islandPx.Left - pad); x1 = Math.Max(x1, (int)islandPx.Right + pad);
            y0 = Math.Min(y0, (int)islandPx.Top); y1 = Math.Max(y1, (int)islandPx.Bottom + pad);
        }
        var job = new Job
        {
            Kind = kind, Hud = hud, Isla = isla, Cumbre = cumbre, Nexus = nexus, Mecha = mecha, Color = color, Dark = dark, K = k,
            IslandRect = new RectangleF(islandPx.X - x0, islandPx.Y - y0, islandPx.Width, islandPx.Height),
            X = x0, Y = y0, W = x1 - x0, H = y1 - y0,
            Win = new RectangleF(win.Left - x0, win.Top - y0, win.W, win.H),
            Dock = new PointF(dockPt.X - x0, dockPt.Y - y0),
            // minimizar/restaurar: 260–320 ms, en la línea de Windows 11 (~250 ms); abrir/cerrar sin cambios
            Duration = cumbre ? kind switch { Kind.Open => 300, Kind.Close => 240, Kind.Minimize => 320, _ => 300 }
                     : isla ? kind switch { Kind.Open => 480, Kind.Close => 400, Kind.Minimize => 300, _ => 300 }
                            : kind switch { Kind.Open => hud ? 520 : 420, Kind.Close => hud ? 420 : 320, Kind.Minimize => 280, _ => 280 },
        };
        return job;
    }

    sealed class Overlay : System.Windows.Forms.NativeWindow
    {
        public Overlay() => CreateHandle(new System.Windows.Forms.CreateParams
        {
            Caption = "Azura Animación",
            Style = unchecked((int)0x80000000), // WS_POPUP
            ExStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | 0x00000008, // LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE | TOPMOST
        });
    }

    sealed class Job
    {
        public Kind Kind; public bool Hud, Isla, Cumbre, Nexus, Mecha, Dark; public Color Color; public double K; public RectangleF IslandRect;
        public int X, Y, W, H; public RectangleF Win; public PointF Dock; public int Duration;
        public IntPtr Target; public Action? Action; public bool Suppressing; public System.Drawing.Point Inset;
    }

    /// <summary>
    /// Ventana anfitriona de las miniaturas de DWM: en capas con color clave negro (todo lo que no es miniatura es
    /// transparente) y transparente al mouse.
    /// </summary>
    sealed class ThumbHost : System.Windows.Forms.NativeWindow
    {
        public ThumbHost(int x, int y, int w, int h)
        {
            CreateHandle(new System.Windows.Forms.CreateParams
            {
                Caption = "Azura Animación",
                X = x, Y = y, Width = w, Height = h,
                Style = unchecked((int)0x80000000), // WS_POPUP
                ExStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | 0x00000008, // LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE | TOPMOST
            });
            SetLayeredWindowAttributes(Handle, 0, 255, 1 /* LWA_COLORKEY: negro = transparente */);
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x0014 /* WM_ERASEBKGND */) { FillBlack(m.WParam); m.Result = (IntPtr)1; return; }
            if (m.Msg == 0x000F /* WM_PAINT */)
            {
                var ps = new byte[72];
                var dc = BeginPaint(m.HWnd, ps);
                FillBlack(dc);
                EndPaint(m.HWnd, ps);
                return;
            }
            base.WndProc(ref m);
        }

        void FillBlack(IntPtr dc)
        {
            Native.GetWindowRect(Handle, out var r);
            var rc = new Native.RECT { Left = 0, Top = 0, Right = r.W, Bottom = r.H };
            FillRect(dc, ref rc, GetStockObject(4 /* BLACK_BRUSH */));
        }

        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h, byte[] ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h, byte[] ps);
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref Native.RECT r, IntPtr brush);
        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct THUMBPROPS { public uint Flags; public Native.RECT Dst, Src; public byte Opacity; public int Visible, SourceClientAreaOnly; }
    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS p);

    /// <summary>
    /// Anima la ventana viva. Devuelve true si terminó con la ventana restaurada (para traerla al frente).
    /// Ritmo: un fotograma por cada composición de DWM (DwmFlush), con el tiempo medido en cada fotograma, así el
    /// movimiento no depende de cuánto tarde un fotograma en dibujarse.
    /// </summary>
    sealed class Live
    {
        public IntPtr[] Thumbs = Array.Empty<IntPtr>();
        public IntPtr Host, Deco;
        public RectangleF Vis;
        public DecoSurface? Paint;
    }

    /// <summary>Registra las miniaturas y muestra el primer fotograma (la ventana idéntica, en su sitio).</summary>
    static Live? LiveStart(Job j, IntPtr host, IntPtr deco)
    {
        // una sola miniatura: DWM escala la superficie original de la ventana en la GPU (filtrado bilineal, sin
        // pérdida de resolución). Partirla en franjas para curvarla dejaba el texto escalonado: se descartó.
        const int n = 1;
        var live = new Live { Thumbs = new IntPtr[n], Host = host, Deco = deco };
        // primero una sola miniatura (la ventana entera, idéntica): mientras Windows está minimizando, cada registro
        // tarda más; las franjas del genio se registran después, en el hilo de la animación
        if (DwmRegisterThumbnail(host, j.Target, out live.Thumbs[0]) != 0) { Release(live); return null; }
        // la superficie mide lo visible (no hace falta preguntarlo a DWM, que en pleno minimizado tarda), pero el
        // origen se cuenta desde la esquina con los bordes invisibles: el desplazamiento medido en pantalla
        live.Vis = new RectangleF(j.Inset.X, j.Inset.Y, j.Win.Width, j.Win.Height);
        live.Paint = deco != IntPtr.Zero ? new DecoSurface(j, deco) : null;
        SetThumb(live.Thumbs[0], j.Win, live.Vis, 1);
        ShowWindow(host, 4);
        live.Paint?.Show();
        return live;
    }

    static void Frame(Job j, Live l, double t)
    {
        Single(j, l.Thumbs[0], l.Vis, t);
        l.Paint?.Draw(t);
    }

    static void Release(Live l)
    {
        foreach (var t in l.Thumbs) if (t != IntPtr.Zero) DwmUnregisterThumbnail(t);
        l.Paint?.Dispose();
        ShowWindow(l.Host, 0);
        if (l.Deco != IntPtr.Zero) ShowWindow(l.Deco, 0);
    }

    /// <summary>Sin miniatura posible: la orden se da igual, sin animación.</summary>
    static bool FallBack(Job j)
    {
        if (j.Action == null) return false;
        j.Action(); j.Suppressing = true;
        WaitDone(j);
        return j.Kind == Kind.Restore;
    }

    /// <summary>
    /// Anima la ventana viva. Devuelve true si terminó con la ventana restaurada (para traerla al frente).
    /// Ritmo: un fotograma por cada composición de DWM (DwmFlush), con el tiempo medido en cada fotograma, así el
    /// movimiento no depende de cuánto tarde un fotograma en dibujarse.
    /// </summary>
    static bool RunLive(Job j, Live l)
    {
        try
        {
            bool own = j.Action != null;
            DwmFlush(); // el primer fotograma ya está en pantalla
            if (own && j.Kind == Kind.Minimize)
            {
                // la ventana viva ya está encima, idéntica: ahora Windows la minimiza (sin su animación)
                j.Action!(); j.Suppressing = true;
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (!Native.IsIconic(j.Target) && wait.ElapsedMilliseconds < 120) DwmFlush();
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / j.Duration);
                Frame(j, l, t);
                DwmFlush();
                if (j.Suppressing && j.Kind == Kind.Minimize && Native.IsIconic(j.Target)) { SuppressNative(false); j.Suppressing = false; }
                if (t >= 1) break;
            }
            if (own && j.Kind == Kind.Restore)
            {
                // último fotograma en su sitio exacto: Windows restaura la ventana justo debajo
                j.Action!(); j.Suppressing = true;
                WaitDone(j);
                DwmFlush(); DwmFlush(); // la ventana ya compuesta antes de quitar la copia
                return true;
            }
            return false;
        }
        finally { Release(l); }
    }

    static void WaitDone(Job j)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 500 && (j.Kind == Kind.Restore ? Native.IsIconic(j.Target) : !Native.IsIconic(j.Target))) DwmFlush();
    }

    static void SetThumb(IntPtr th, RectangleF dst, RectangleF src, double opacity)
    {
        var p = new THUMBPROPS
        {
            Flags = 0x1 | 0x2 | 0x4 | 0x8,
            Dst = new Native.RECT { Left = (int)Math.Round(dst.Left), Top = (int)Math.Round(dst.Top), Right = (int)Math.Round(dst.Right), Bottom = (int)Math.Round(dst.Bottom) },
            Src = new Native.RECT { Left = (int)Math.Round(src.Left), Top = (int)Math.Round(src.Top), Right = (int)Math.Round(src.Right), Bottom = (int)Math.Round(src.Bottom) },
            Opacity = (byte)Math.Clamp(opacity * 255, 0, 255),
            Visible = dst.Width >= 1 && dst.Height >= 1 && opacity > 0.004 ? 1 : 0,
        };
        DwmUpdateThumbnailProperties(th, ref p);
    }

    /// <summary>Rectángulo de la ventana viva en el instante t (el mismo recorrido que dibuja la decoración).</summary>
    static RectangleF LiveRect(Job j, double t, out double opacity)
    {
        float k = (float)j.K;
        bool min = j.Kind == Kind.Minimize;
        if (j.Isla)
        {
            var pill = new RectangleF(j.Dock.X - 30 * k, j.Dock.Y - 14 * k, 60 * k, 28 * k);
            opacity = min ? (t < 0.75 ? 1 : (1 - t) / 0.25) : Math.Min(1, t / 0.3);
            return min ? LerpRect(j.Win, pill, MinEase(t)) : LerpRect(pill, j.Win, Math.Min(1, Spring(t)));
        }
        if (j.Cumbre)
        {
            // genio en un solo rectángulo: la ventana se estrecha antes de lo que baja y su borde inferior se adelanta
            // hacia el ícono, como si el dock la absorbiera; el contenido sigue nítido porque no se recorta
            double p = min ? MinEase(t) : 1 - RestoreEase(t);
            float icon = 46 * k;
            float w = Lerp(j.Win.Width, icon, Math.Min(1, p * 1.25));
            float h = Lerp(j.Win.Height, icon * j.Win.Height / Math.Max(1, j.Win.Width), p);
            float bottom = Lerp(j.Win.Bottom, j.Dock.Y + icon / 2, Math.Min(1, p * 1.15));
            float cx = Lerp(j.Win.X + j.Win.Width / 2, j.Dock.X, Math.Min(1, p * 1.25));
            opacity = min ? (t < 0.82 ? 1 : (1 - t) / 0.18) : Math.Min(1, t / 0.12);
            return new RectangleF(cx - w / 2, bottom - h, w, h);
        }
        if (min)
        {
            double e = MinEase(t);
            opacity = t < 0.8 ? 1 : (1 - t) / 0.2;
            return Scale(j.Win, Lerp(1.0, 0.06, e), j.Dock, e);
        }
        double eo = RestoreEase(t);
        opacity = Math.Min(1, t / 0.12);
        return Scale(j.Win, Lerp(0.1, 1.0, eo), j.Dock, 1 - eo);
    }

    static void Single(Job j, IntPtr th, RectangleF vis, double t) => SetThumb(th, LiveRect(j, t, out var a), vis, a);

    /// <summary>
    /// Decoración del tema encima de la ventana viva (aro, velo, luz). Solo se borra y se envía a Windows la parte
    /// que cambia en cada fotograma (UpdateLayeredWindowIndirect con rectángulo sucio), no toda la superficie.
    /// </summary>
    sealed class DecoSurface : IDisposable
    {
        readonly Job _j; readonly IntPtr _hwnd, _screen, _mem, _dib, _old;
        readonly Bitmap _bmp; readonly Graphics _g;
        readonly IntPtr _ptDst, _size, _ptSrc, _blend, _dirty;
        Rectangle _prev;
        bool _first = true;

        public DecoSurface(Job j, IntPtr hwnd)
        {
            _j = j; _hwnd = hwnd;
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = j.W, biHeight = -j.H, biPlanes = 1, biBitCount = 32 };
            _screen = GetDC(IntPtr.Zero); _mem = CreateCompatibleDC(_screen);
            _dib = CreateDIBSection(_screen, ref bi, 0, out var bits, IntPtr.Zero, 0);
            _old = SelectObject(_mem, _dib);
            _bmp = new Bitmap(j.W, j.H, j.W * 4, PixelFormat.Format32bppPArgb, bits);
            _g = Graphics.FromImage(_bmp);
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            _g.CompositingQuality = CompositingQuality.HighSpeed;
            _ptDst = Alloc(new POINT { X = j.X, Y = j.Y }); _size = Alloc(new SIZE { W = j.W, H = j.H });
            _ptSrc = Alloc(new POINT()); _blend = Alloc(new BLENDFUNCTION { Op = 0, Alpha = 255, Format = 1 });
            _dirty = Marshal.AllocHGlobal(Marshal.SizeOf<Native.RECT>());
        }

        static IntPtr Alloc<T>(T v) where T : struct { var p = Marshal.AllocHGlobal(Marshal.SizeOf<T>()); Marshal.StructureToPtr(v, p, false); return p; }

        public void Draw(double t)
        {
            var r = LiveRect(_j, t, out _);
            int pad = (int)(30 * _j.K);
            var cur = Rectangle.Intersect(Rectangle.Inflate(Rectangle.Round(r), pad, pad), new Rectangle(0, 0, _j.W, _j.H));
            var dirty = _first ? new Rectangle(0, 0, _j.W, _j.H) : Rectangle.Union(_prev, cur);
            _g.SetClip(dirty);
            _g.Clear(Color.Transparent);
            if (_j.Mecha) DrawMecha(_g, _j, t); else if (_j.Nexus) DrawNexus(_g, _j, t); else if (_j.Isla) DrawIsla(_g, _j, t); else if (_j.Hud) DrawHud(_g, _j, t); else DrawAzura(_g, _j, t);
            _g.Flush(FlushIntention.Sync);
            Marshal.StructureToPtr(new Native.RECT { Left = dirty.Left, Top = dirty.Top, Right = dirty.Right, Bottom = dirty.Bottom }, _dirty, false);
            var info = new UPDATELAYEREDWINDOWINFO
            {
                cbSize = (uint)Marshal.SizeOf<UPDATELAYEREDWINDOWINFO>(), hdcDst = _screen, pptDst = _ptDst, psize = _size,
                hdcSrc = _mem, pptSrc = _ptSrc, pblend = _blend, dwFlags = 2 /* ULW_ALPHA */, prcDirty = _first ? IntPtr.Zero : _dirty,
            };
            UpdateLayeredWindowIndirect(_hwnd, ref info);
            _prev = cur; _first = false;
        }

        public void Show() => ShowWindow(_hwnd, 4);

        public void Dispose()
        {
            _g.Dispose(); _bmp.Dispose();
            SelectObject(_mem, _old); DeleteObject(_dib); DeleteDC(_mem); ReleaseDC(IntPtr.Zero, _screen);
            foreach (var p in new[] { _ptDst, _size, _ptSrc, _blend, _dirty }) Marshal.FreeHGlobal(p);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UPDATELAYEREDWINDOWINFO { public uint cbSize; public IntPtr hdcDst, pptDst, psize, hdcSrc, pptSrc; public uint crKey; public IntPtr pblend; public uint dwFlags; public IntPtr prcDirty; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindowIndirect(IntPtr h, ref UPDATELAYEREDWINDOWINFO info);

    // ------------------------------------------------------------------ dibujo
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pt, ref SIZE size, IntPtr src, ref POINT srcPt, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    /// <summary>Un mapa de bits compartido con Windows: se dibuja con GDI+ y se entrega cuadro a cuadro sin copias.</summary>
    static void Run(Job j, IntPtr hwnd)
    {
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = j.W, biHeight = -j.H, biPlanes = 1, biBitCount = 32 };
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr dib = CreateDIBSection(screen, ref bi, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) { DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); return; }
        IntPtr old = SelectObject(mem, dib);
        try
        {
            using var bmp = new Bitmap(j.W, j.H, j.W * 4, PixelFormat.Format32bppPArgb, bits);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighSpeed;
            var pt = new POINT { X = j.X, Y = j.Y };
            var size = new SIZE { W = j.W, H = j.H };
            var src = new POINT();
            var blend = new BLENDFUNCTION { Op = 0, Alpha = 255, Format = 1 };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool shown = false;
            while (true)
            {
                double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / j.Duration);
                g.Clear(Color.Transparent);
                if (j.Cumbre) DrawCumbre(g, j, t); else if (j.Mecha) DrawMecha(g, j, t); else if (j.Nexus) DrawNexus(g, j, t); else if (j.Isla) DrawIsla(g, j, t); else if (j.Hud) DrawHud(g, j, t); else DrawAzura(g, j, t);
                g.Flush(FlushIntention.Sync);
                UpdateLayeredWindow(hwnd, screen, ref pt, ref size, mem, ref src, 0, ref blend, 2);
                if (!shown) { ShowWindow(hwnd, 4 /* SHOWNOACTIVATE */); shown = true; }
                if (t >= 1) break;
                DwmFlush();
            }
            ShowWindow(hwnd, 0);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>Curva de Bézier cúbica (como en CSS): x = tiempo, y = avance.</summary>
    static double Bezier(double x1, double y1, double x2, double y2, double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double lo = 0, hi = 1, m = t;
        for (int i = 0; i < 24; i++)
        {
            m = (lo + hi) / 2;
            double x = 3 * (1 - m) * (1 - m) * m * x1 + 3 * (1 - m) * m * m * x2 + m * m * m;
            if (x < t) lo = m; else hi = m;
        }
        return 3 * (1 - m) * (1 - m) * m * y1 + 3 * (1 - m) * m * m * y2 + m * m * m;
    }
    // minimizar: arranca en el primer fotograma y frena suave al entrar en el ícono (la cúbica simétrica de antes
    // apenas avanzaba un 3 % en los primeros 90 ms y parecía que la ventana se quedaba quieta)
    static double MinEase(double t) => Bezier(0.3, 0, 0.15, 1, t);
    // restaurar: desaceleración del estilo de Windows 11 (llega y se asienta)
    static double RestoreEase(double t) => Bezier(0.2, 0, 0, 1, t);
    static double EaseIn(double t) => t * t * t;
    static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    static float Lerp(double a, double b, double t) => (float)(a + (b - a) * t);
    static Color A(Color c, double a) => Color.FromArgb(Math.Clamp((int)(a * 255), 0, 255), c);

    static RectangleF Scale(RectangleF r, double s, PointF? toward = null, double move = 0)
    {
        float w = (float)(r.Width * s), h = (float)(r.Height * s);
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        if (toward is { } p) { cx = Lerp(cx, p.X, move); cy = Lerp(cy, p.Y, move); }
        return new RectangleF(cx - w / 2, cy - h / 2, w, h);
    }

    static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Azura: aro de cristal con resplandor y un velo tenue del color de énfasis.</summary>
    static void DrawAzura(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        RectangleF r; double alpha, veil;
        switch (j.Kind)
        {
            case Kind.Open:
            {
                double e = EaseOut(t);
                r = Scale(j.Win, Lerp(0.93, 1.0, e));
                alpha = t < 0.25 ? t / 0.25 : 1 - (t - 0.25) / 0.75;     // aparece rápido y se desvanece
                veil = 0.22 * (1 - e);
                // brillo que recorre el borde superior
                DrawSheen(g, r, j.Color, k, t, alpha);
                break;
            }
            case Kind.Close:
            {
                double e = EaseIn(t);
                r = Scale(j.Win, Lerp(1.0, 0.92, e));
                alpha = 1 - t;
                veil = 0.16 * (1 - t);
                break;
            }
            case Kind.Minimize:
            {
                double e = MinEase(t);
                r = Scale(j.Win, Lerp(1.0, 0.06, e), j.Dock, e);
                alpha = t < 0.85 ? 1 : (1 - t) / 0.15;
                veil = 0.18 * (1 - e);
                break;
            }
            default: // restaurar: sale del dock y crece hasta la ventana
            {
                double e = RestoreEase(t);
                r = Scale(j.Win, Lerp(0.06, 1.0, e), j.Dock, 1 - e);
                alpha = t < 0.7 ? 1 : (1 - t) / 0.3;
                veil = 0.14 * (1 - e);
                break;
            }
        }
        float rad = 8 * k * Math.Max(0.4f, r.Width / j.Win.Width);
        if (veil > 0.005)
        {
            using var path = Rounded(r, rad);
            using var fill = new LinearGradientBrush(new PointF(r.Left, r.Top), new PointF(r.Right, r.Bottom),
                A(j.Color, veil * alpha), A(j.Dark ? Color.FromArgb(10, 20, 50) : Color.White, veil * alpha * 0.6));
            g.FillPath(fill, path);
        }
        // resplandor: anillos cada vez más tenues hacia afuera
        int glow = (int)(12 * k);
        for (int i = glow; i >= 2; i -= 2)
        {
            double f = 1 - i / (double)glow;
            using var pen = new Pen(A(j.Color, alpha * 0.5 * f * f), 2f);
            using var path = Rounded(RectangleF.Inflate(r, i, i), rad + i);
            g.DrawPath(pen, path);
        }
        using (var pen = new Pen(A(j.Color, alpha), Math.Max(1.5f, 2f * k)))
        using (var path = Rounded(r, rad))
            g.DrawPath(pen, path);
        using (var pen = new Pen(A(Color.White, alpha * 0.35), Math.Max(1f, k)))
        using (var path = Rounded(RectangleF.Inflate(r, -2 * k, -2 * k), Math.Max(1, rad - 2 * k)))
            g.DrawPath(pen, path);
    }

    static void DrawSheen(Graphics g, RectangleF r, Color c, float k, double t, double alpha)
    {
        float x = Lerp(r.Left - r.Width * 0.3, r.Right, EaseOut(t));
        float w = r.Width * 0.3f;
        var band = new RectangleF(x, r.Top - 3 * k, w, 6 * k);
        if (band.Width < 1) return;
        using var br = new LinearGradientBrush(band, Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = new[] { Color.Transparent, A(Color.White, alpha * 0.9), Color.Transparent },
                Positions = new[] { 0f, 0.5f, 1f },
            },
        };
        g.FillEllipse(br, band);
    }

    /// <summary>
    /// Cumbre: aparición y cierre sobrios (vidrio neutro que se asienta o se aleja, como en un Mac) y, al
    /// minimizar, efecto "genio": la ventana se estrecha por abajo y se desliza dentro del dock.
    /// </summary>
    static void DrawCumbre(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        if (j.Kind is Kind.Open or Kind.Close)
        {
            bool open = j.Kind == Kind.Open;
            double e = open ? EaseOut(t) : EaseIn(t);
            var r = Scale(j.Win, open ? Lerp(0.94, 1.0, e) : Lerp(1.0, 0.95, e));
            double fa = open ? 1 - t : 1 - t * 0.9;
            using var path = Rounded(r, 9 * k);
            using (var fill = new SolidBrush(A(j.Dark ? Color.FromArgb(40, 40, 46) : Color.White, 0.55 * fa))) g.FillPath(fill, path);
            for (int i = 4; i >= 1; i--)
            {
                using var sh = Rounded(RectangleF.Inflate(new RectangleF(r.X, r.Y + 6 * k, r.Width, r.Height), i * 3 * k, i * 3 * k), 9 * k + i * 3 * k);
                using var sp = new Pen(A(Color.Black, 0.05 * fa), 3 * k);
                g.DrawPath(sp, sh);
            }
            using var edge = new Pen(A(Color.White, 0.6 * fa), Math.Max(1f, k));
            g.DrawPath(edge, path);
            return;
        }
        // genio: progreso p (0 = ventana, 1 = dentro del dock)
        double p = j.Kind == Kind.Minimize ? MinEase(t) : 1 - RestoreEase(t);
        float dockW = 48 * k;
        float top = Lerp(j.Win.Top, j.Dock.Y - 22 * k, Math.Pow(p, 1.6));
        float bottom = Lerp(j.Win.Bottom, j.Dock.Y, Math.Min(1, p * 1.7));
        if (bottom - top < 2) return;
        float wTop = Lerp(j.Win.Width, dockW, Math.Min(1, p * 1.25));
        float wBot = Lerp(j.Win.Width, dockW, Math.Min(1, p * 2.2));
        float cxTop = Lerp(j.Win.X + j.Win.Width / 2, j.Dock.X, Math.Min(1, p * 1.25));
        float cxBot = Lerp(j.Win.X + j.Win.Width / 2, j.Dock.X, Math.Min(1, p * 2.2));
        const int n = 28;
        var left = new PointF[n + 1];
        var right = new PointF[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double v = i / (double)n;
            double s = v * v * (3 - 2 * v); // curva en S de los costados
            float w = Lerp(wTop, wBot, s), cx = Lerp(cxTop, cxBot, s), y = Lerp(top, bottom, v);
            left[i] = new PointF(cx - w / 2, y);
            right[i] = new PointF(cx + w / 2, y);
        }
        using var gp = new GraphicsPath();
        gp.AddLines(left);
        gp.AddLines(right.Reverse().ToArray());
        gp.CloseFigure();
        double a = j.Kind == Kind.Minimize ? (t < 0.85 ? 1 : (1 - t) / 0.15) : (t < 0.7 ? 1 : (1 - t) / 0.3);
        var body = new RectangleF(Math.Min(left[0].X, left[n].X), top, Math.Max(right[0].X, right[n].X) - Math.Min(left[0].X, left[n].X), bottom - top);
        using (var fill = new LinearGradientBrush(new PointF(0, top), new PointF(0, bottom + 1),
                   A(j.Dark ? Color.FromArgb(52, 52, 60) : Color.FromArgb(250, 250, 252), 0.85 * a),
                   A(j.Dark ? Color.FromArgb(34, 34, 40) : Color.FromArgb(226, 228, 236), 0.85 * a)))
            g.FillPath(fill, gp);
        // barra de título sugerida arriba, que se deforma con el resto
        float bar = Math.Min(28 * k, (bottom - top) * 0.12f);
        using (var clip = new Region(gp))
        {
            g.SetClip(clip, CombineMode.Replace);
            using var tb = new SolidBrush(A(j.Dark ? Color.FromArgb(64, 64, 72) : Color.FromArgb(236, 236, 240), 0.9 * a));
            g.FillRectangle(tb, body.X, top, body.Width, bar);
            g.ResetClip();
        }
        using var rim = new Pen(A(j.Dark ? Color.White : Color.Black, 0.18 * a), Math.Max(1f, k));
        g.DrawPath(rim, gp);
    }

    static RectangleF LerpRect(RectangleF a, RectangleF b, double t) =>
        new(Lerp(a.X, b.X, t), Lerp(a.Y, b.Y, t), Lerp(a.Width, b.Width, t), Lerp(a.Height, b.Height, t));

    /// <summary>Retroceso suave al final (como un resorte), para que la forma "aterrice".</summary>
    static double Spring(double t) { const double s = 1.25; t -= 1; return t * t * ((s + 1) * t + s) + 1; }

    /// <summary>
    /// Isla: una píldora negra con canto de luz que se transforma. Al abrir, sale de la isla y se estira
    /// hasta la ventana; al cerrar, la ventana se encoge y vuelve a la isla; al minimizar, se va al dock.
    /// </summary>
    static void DrawIsla(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        var dockPill = new RectangleF(j.Dock.X - 30 * k, j.Dock.Y - 14 * k, 60 * k, 28 * k);
        RectangleF r; double fill, rim, morph;
        switch (j.Kind)
        {
            case Kind.Open:
                morph = Math.Min(1, Spring(Math.Min(1, t / 0.8)));
                r = LerpRect(j.IslandRect, j.Win, morph);
                fill = 0.95 * (1 - EaseIn(t));                 // empieza negra (la isla) y se vuelve transparente: aparece la ventana
                rim = t < 0.75 ? 1 : (1 - t) / 0.25;
                break;
            case Kind.Close:
                morph = EaseInOut(t);
                r = LerpRect(j.Win, j.IslandRect, morph);
                fill = 0.95 * Math.Min(1, t * 2.2);
                rim = t < 0.85 ? 1 : (1 - t) / 0.15;
                break;
            case Kind.Minimize:
                morph = MinEase(t);
                r = LerpRect(j.Win, dockPill, morph);
                fill = 0.92 * Math.Min(1, t * 2.5);
                rim = t < 0.85 ? 1 : (1 - t) / 0.15;
                break;
            default:
                morph = Math.Min(1, Spring(t));
                r = LerpRect(dockPill, j.Win, morph);
                fill = 0.92 * (1 - EaseIn(t));
                rim = t < 0.75 ? 1 : (1 - t) / 0.25;
                break;
        }
        if (r.Width < 2 || r.Height < 2) return;
        // esquinas: de píldora (radio = media altura) cuando es pequeña a las de Windows 11 cuando es ventana
        double win = j.Kind is Kind.Open or Kind.Restore ? morph : 1 - morph; // 0 = píldora, 1 = ventana
        float rad = Math.Min(r.Height / 2, Lerp(Math.Min(r.Height, 32 * k) / 2, 8 * k, Math.Clamp(win, 0, 1)));
        using (var path = Rounded(r, rad))
        {
            // sombra suave
            for (int i = 3; i >= 1; i--)
            {
                // solo el anillo exterior: la sombra no debe oscurecer el contenido (y no se rellena toda la superficie)
                using var sh = Rounded(new RectangleF(r.X - i * 2 * k, r.Y - i * k, r.Width + i * 4 * k, r.Height + i * 4 * k), rad + i * 2 * k);
                sh.FillMode = FillMode.Alternate; sh.AddPath(path, false);
                using var sb = new SolidBrush(Color.FromArgb((int)(18 * rim * fill / 0.95 + 6 * rim), 0, 0, 0));
                g.FillPath(sb, sh);
            }
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * fill), 0, 0, 0))) g.FillPath(b, path);
            // canto de luz: más brillante arriba
            using var rimBrush = new LinearGradientBrush(new PointF(r.X, r.Y - 1), new PointF(r.X, r.Bottom + 1), A(Color.White, 0.55 * rim), A(Color.White, 0.10 * rim));
            using var pen = new Pen(rimBrush, Math.Max(1f, 1.2f * k));
            g.DrawPath(pen, path);
            // un toque del color de énfasis en la base, como un reflejo
            using var glow = new Pen(A(j.Color, 0.55 * rim * (1 - Math.Abs(morph - 0.5) * 1.2)), 2f * k);
            float inset = r.Width * 0.3f;
            if (r.Width > 4 * inset / 3) g.DrawLine(glow, r.X + inset, r.Bottom, r.Right - inset, r.Bottom);
        }
    }

    /// <summary>
    /// Neo Fluent: movimiento de Windows 11 (la ventana sube unos píxeles y se asienta con un leve zoom) con una
    /// luz ambiental azul → violeta muy suave alrededor y un borde fino de luz; sin líneas ni retículas.
    /// </summary>
    static void DrawHud(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        var blue = j.Color;
        var violet = Color.FromArgb(0x8B, 0x5C, 0xF6);
        RectangleF r; double alpha;
        switch (j.Kind)
        {
            case Kind.Open:
            {
                double e = EaseOut(t);
                r = Scale(j.Win, Lerp(0.96, 1.0, e));
                r.Offset(0, Lerp(18 * k, 0, e));
                alpha = t < 0.2 ? t / 0.2 : 1 - (t - 0.2) / 0.8;
                break;
            }
            case Kind.Close:
            {
                double e = EaseIn(t);
                r = Scale(j.Win, Lerp(1.0, 0.95, e));
                r.Offset(0, Lerp(0, 14 * k, e));
                alpha = 1 - t;
                break;
            }
            case Kind.Minimize:
            {
                double e = MinEase(t);
                r = Scale(j.Win, Lerp(1.0, 0.06, e), j.Dock, e);
                alpha = t < 0.85 ? 1 : (1 - t) / 0.15;
                break;
            }
            default:
            {
                double e = RestoreEase(t);
                r = Scale(j.Win, Lerp(0.06, 1.0, e), j.Dock, 1 - e);
                alpha = t < 0.7 ? 1 : (1 - t) / 0.3;
                break;
            }
        }
        float rad = 8 * k * Math.Max(0.4f, r.Width / j.Win.Width);
        // velo acrílico
        using (var path = Rounded(r, rad))
        using (var fill = new LinearGradientBrush(new PointF(r.Left, r.Top), new PointF(r.Right, r.Bottom),
            A(j.Dark ? Color.FromArgb(0x1A, 0x20, 0x34) : Color.White, 0.22 * alpha), A(violet, 0.10 * alpha)))
            g.FillPath(fill, path);
        // luz ambiental: halo amplio y muy tenue (azul arriba a la izquierda, violeta abajo a la derecha)
        int glow = (int)(18 * k);
        for (int i = glow; i >= 2; i -= 2)
        {
            double f = 1 - i / (double)glow;
            using var path = Rounded(RectangleF.Inflate(r, i, i), rad + i);
            using var br = new LinearGradientBrush(new PointF(r.Left - i, r.Top - i), new PointF(r.Right + i, r.Bottom + i), A(blue, alpha * 0.22 * f * f), A(violet, alpha * 0.22 * f * f));
            using var pen = new Pen(br, 2f);
            g.DrawPath(pen, path);
        }
        // borde fino de Fluent: luz arriba
        using (var path = Rounded(r, rad))
        using (var br = new LinearGradientBrush(new PointF(r.Left, r.Top), new PointF(r.Left, r.Bottom), A(Color.White, alpha * 0.55), A(Color.White, alpha * 0.12)))
        using (var pen = new Pen(br, Math.Max(1f, k)))
            g.DrawPath(pen, path);
    }

    /// <summary>
    /// Cyan Nexus: marco biselado de línea fina en azul hielo con marcas cian en las esquinas y, al abrir, un barrido
    /// de luz horizontal que recorre la ventana de arriba abajo. Movimiento corto y preciso, sin rebote ni halo amplio.
    /// </summary>
    static void DrawNexus(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        var cyan = j.Color;
        var ice = Color.FromArgb(0x7D, 0xD3, 0xFC);
        RectangleF r; double alpha; double scan = -1;
        switch (j.Kind)
        {
            case Kind.Open:
            {
                double e = EaseOut(t);
                r = Scale(j.Win, Lerp(0.975, 1.0, e));
                r.Offset(0, Lerp(10 * k, 0, e));
                alpha = t < 0.15 ? t / 0.15 : 1 - (t - 0.15) / 0.85;
                scan = EaseOut(Math.Min(1, t / 0.8));
                break;
            }
            case Kind.Close:
            {
                double e = EaseIn(t);
                r = Scale(j.Win, Lerp(1.0, 0.965, e));
                alpha = 1 - t;
                break;
            }
            case Kind.Minimize:
            {
                double e = MinEase(t);
                r = Scale(j.Win, Lerp(1.0, 0.06, e), j.Dock, e);
                alpha = t < 0.85 ? 1 : (1 - t) / 0.15;
                break;
            }
            default:
            {
                double e = RestoreEase(t);
                r = Scale(j.Win, Lerp(0.06, 1.0, e), j.Dock, 1 - e);
                alpha = t < 0.7 ? 1 : (1 - t) / 0.3;
                break;
            }
        }
        float c = 12 * k * Math.Max(0.35f, r.Width / j.Win.Width);
        using var bevel = new GraphicsPath();
        bevel.AddPolygon(new[]
        {
            new PointF(r.Left + c, r.Top), new PointF(r.Right - c, r.Top), new PointF(r.Right, r.Top + c), new PointF(r.Right, r.Bottom - c),
            new PointF(r.Right - c, r.Bottom), new PointF(r.Left + c, r.Bottom), new PointF(r.Left, r.Bottom - c), new PointF(r.Left, r.Top + c),
        });
        // cristal ahumado muy leve
        using (var fill = new SolidBrush(A(Color.FromArgb(0x12, 0x22, 0x2F), 0.28 * alpha))) g.FillPath(fill, bevel);
        // barrido de luz (solo al abrir): una línea cian que se apaga hacia los lados
        if (scan >= 0 && scan < 1)
        {
            float y = r.Top + (float)(r.Height * scan);
            using var lb = new LinearGradientBrush(new PointF(r.Left, y), new PointF(r.Right, y), Color.Transparent, Color.Transparent);
            lb.InterpolationColors = new ColorBlend { Colors = new[] { A(cyan, 0), A(cyan, 0.55 * alpha), A(cyan, 0) }, Positions = new[] { 0f, 0.5f, 1f } };
            g.SetClip(bevel, CombineMode.Intersect);
            using (var p = new Pen(lb, Math.Max(1f, 1.5f * k))) g.DrawLine(p, r.Left, y, r.Right, y);
            using (var soft = new LinearGradientBrush(new PointF(0, y - 24 * k), new PointF(0, y), A(cyan, 0), A(cyan, 0.08 * alpha)))
                g.FillRectangle(soft, r.Left, y - 24 * k, r.Width, 24 * k);
            g.ResetClip();
        }
        // canto biselado en hielo y marcas cian en las esquinas
        using (var pen = new Pen(A(ice, 0.5 * alpha), Math.Max(1f, k))) g.DrawPath(pen, bevel);
        float len = Math.Min(26 * k, Math.Min(r.Width, r.Height) / 4);
        using var mark = new Pen(A(cyan, 0.95 * alpha), Math.Max(1.5f, 2 * k)) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
        g.DrawLine(mark, r.Left, r.Top + c + len, r.Left, r.Top + c);
        g.DrawLine(mark, r.Left, r.Top + c, r.Left + c, r.Top);
        g.DrawLine(mark, r.Left + c, r.Top, r.Left + c + len, r.Top);
        g.DrawLine(mark, r.Right, r.Bottom - c - len, r.Right, r.Bottom - c);
        g.DrawLine(mark, r.Right, r.Bottom - c, r.Right - c, r.Bottom);
        g.DrawLine(mark, r.Right - c, r.Bottom, r.Right - c - len, r.Bottom);
    }

    /// <summary>
    /// Neo Mecha (anime de acción). Abrir: un tajo rojo cruza la ventana en diagonal con líneas de velocidad y la
    /// viñeta (contorno negro grueso y sombra roja dura desplazada) entra de golpe con un rebote corto. Cerrar: la
    /// ventana se parte por la diagonal y las dos mitades salen despedidas. Minimizar y restaurar: la viñeta inclinada
    /// viaja al dock dejando líneas de velocidad. Todo con formas planas (sin desenfoques): barato de dibujar.
    /// </summary>
    static void DrawMecha(Graphics g, Job j, double t)
    {
        float k = (float)j.K;
        var red = j.Color;
        var white = Color.FromArgb(0xDC, 0xE7, 0xEF);
        var cyan = Color.FromArgb(0x55, 0xC7, 0xE8);
        var ink = Color.FromArgb(0x03, 0x05, 0x08);
        var w = j.Win;
        switch (j.Kind)
        {
            case Kind.Open:
            {
                // viñeta: escala 1.06 → 1 con un rebote corto, y se apaga en la segunda mitad
                double e = Math.Min(1, t / 0.32);
                double back = 1 + 2.2 * Math.Pow(e - 1, 3) + 1.2 * Math.Pow(e - 1, 2);   // easeOutBack suave
                var r = Scale(w, Lerp(1.06, 1.0, back));
                double alpha = t < 0.45 ? 1 : 1 - (t - 0.45) / 0.55;
                float off = 9 * k;
                // sombra dura: solo el borde que asoma a la derecha y abajo (la ventana no se tiñe de rojo)
                g.SetClip(r, CombineMode.Exclude);
                using (var sh = new SolidBrush(A(red, 0.9 * alpha))) g.FillRectangle(sh, r.X + off, r.Y + off, r.Width, r.Height);
                g.ResetClip();
                using (var veil = new SolidBrush(A(Color.FromArgb(0x0B, 0x11, 0x18), 0.30 * alpha))) g.FillRectangle(veil, r);
                using (var pen = new Pen(A(ink, alpha), 4 * k)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                // tajo: banda diagonal que cruza de arriba a la izquierda hacia abajo a la derecha
                double s = Math.Min(1, t / 0.42);
                if (s < 1)
                {
                    double ss = EaseOut(s);
                    float span = w.Width + w.Height;
                    float cx = w.Left - w.Height * 0.6f + (float)(span * 1.2 * ss);
                    float band = 26 * k, slant = w.Height * 0.6f;
                    double ba = s < 0.75 ? 1 : 1 - (s - 0.75) / 0.25;
                    g.SetClip(new RectangleF(w.X - 4, w.Y - 4, w.Width + 8, w.Height + 8));
                    var poly = new[] { new PointF(cx, w.Top), new PointF(cx + band, w.Top), new PointF(cx + band - slant, w.Bottom), new PointF(cx - slant, w.Bottom) };
                    using (var rb = new SolidBrush(A(red, 0.9 * ba))) g.FillPolygon(rb, poly);
                    using (var edge = new Pen(A(white, 0.95 * ba), Math.Max(1.5f, 2.5f * k))) g.DrawLine(edge, cx + band, w.Top, cx + band - slant, w.Bottom);
                    // líneas de velocidad detrás del tajo
                    using var sp = new Pen(A(white, 0.45 * ba), Math.Max(1f, 1.2f * k));
                    for (int i = 1; i <= 4; i++)
                    {
                        float d = i * 22 * k;
                        float y0 = w.Top + w.Height * (0.15f + 0.18f * i), x0 = cx - d - slant * (y0 - w.Top) / w.Height;
                        g.DrawLine(sp, x0 - 60 * k, y0, x0, y0);
                    }
                    using (var cl = new Pen(A(cyan, 0.8 * ba), Math.Max(1f, 1.5f * k))) g.DrawLine(cl, cx - 10 * k, w.Top, cx - 10 * k - slant, w.Bottom);
                    g.ResetClip();
                }
                break;
            }
            case Kind.Close:
            {
                // la ventana se parte por la diagonal; las mitades se separan y se apagan
                double e = EaseIn(t);
                double alpha = 1 - t;
                float d = (float)(46 * k * e);
                var tl = new[] { new PointF(w.Left, w.Top), new PointF(w.Right, w.Top), new PointF(w.Left, w.Bottom) };
                var br = new[] { new PointF(w.Right, w.Top), new PointF(w.Right, w.Bottom), new PointF(w.Left, w.Bottom) };
                PointF[] Move(PointF[] p, float dx, float dy) => p.Select(q => new PointF(q.X + dx, q.Y + dy)).ToArray();
                using var fill = new SolidBrush(A(Color.FromArgb(0x15, 0x1F, 0x29), 0.55 * alpha));
                using var pen = new Pen(A(ink, alpha), 3 * k);
                var a1 = Move(tl, -d, -d * 0.6f); var a2 = Move(br, d, d * 0.6f);
                g.FillPolygon(fill, a1); g.DrawPolygon(pen, a1);
                g.FillPolygon(fill, a2); g.DrawPolygon(pen, a2);
                double flash = t < 0.35 ? 1 - t / 0.35 : 0;
                if (flash > 0)
                    using (var cut = new Pen(A(red, flash), Math.Max(2f, 4 * k))) g.DrawLine(cut, w.Right + 20 * k, w.Top - 20 * k, w.Left - 20 * k, w.Bottom + 20 * k);
                break;
            }
            default:
            {
                bool min = j.Kind == Kind.Minimize;
                double e = min ? MinEase(t) : RestoreEase(t);
                var r = min ? Scale(w, Lerp(1.0, 0.06, e), j.Dock, e) : Scale(w, Lerp(0.06, 1.0, e), j.Dock, 1 - e);
                double alpha = min ? (t < 0.85 ? 1 : (1 - t) / 0.15) : (t < 0.7 ? 1 : (1 - t) / 0.3);
                float sl = Math.Min(r.Height * 0.25f, 40 * k);
                var poly = new[] { new PointF(r.Left + sl, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right - sl, r.Bottom), new PointF(r.Left, r.Bottom) };
                float off = 6 * k * Math.Max(0.3f, r.Width / w.Width);
                using (var clip = new GraphicsPath()) { clip.AddPolygon(poly); g.SetClip(clip, CombineMode.Exclude); }
                using (var sh = new SolidBrush(A(red, 0.8 * alpha))) g.FillPolygon(sh, poly.Select(p => new PointF(p.X + off, p.Y + off)).ToArray());
                g.ResetClip();
                using (var f = new SolidBrush(A(Color.FromArgb(0x15, 0x1F, 0x29), 0.6 * alpha))) g.FillPolygon(f, poly);
                using (var pen = new Pen(A(ink, alpha), 3 * k)) g.DrawPolygon(pen, poly);
                // líneas de velocidad hacia el lado de donde viene
                using var sp = new Pen(A(white, 0.4 * alpha), Math.Max(1f, k));
                float dir = min ? -1 : 1;
                for (int i = 0; i < 3; i++)
                {
                    float y = r.Top + r.Height * (0.25f + 0.25f * i);
                    float x = r.Left + r.Width / 2;
                    g.DrawLine(sp, x, y + dir * 30 * k, x, y + dir * 90 * k);
                }
                break;
            }
        }
    }

    static void Brackets(Graphics g, RectangleF r, Color c, double a, float k, float len)
    {
        using var glow = new Pen(A(c, a * 0.3), 5 * k) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        using var pen = new Pen(A(c, a), 2 * k) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        foreach (var p in new[] { glow, pen })
        {
            g.DrawLines(p, new[] { new PointF(r.Left, r.Top + len), new PointF(r.Left, r.Top), new PointF(r.Left + len, r.Top) });
            g.DrawLines(p, new[] { new PointF(r.Right - len, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Top + len) });
            g.DrawLines(p, new[] { new PointF(r.Right, r.Bottom - len), new PointF(r.Right, r.Bottom), new PointF(r.Right - len, r.Bottom) });
            g.DrawLines(p, new[] { new PointF(r.Left + len, r.Bottom), new PointF(r.Left, r.Bottom), new PointF(r.Left, r.Bottom - len) });
        }
    }

    /// <summary>Contorno que se dibuja desde la esquina superior izquierda en ambos sentidos.</summary>
    static void TraceOutline(Graphics g, RectangleF r, Color c, float k, double p)
    {
        using var pen = new Pen(c, k);
        float w = r.Width * (float)p, h = r.Height * (float)p;
        g.DrawLine(pen, r.Left, r.Top, r.Left + w, r.Top);
        g.DrawLine(pen, r.Left, r.Top, r.Left, r.Top + h);
        g.DrawLine(pen, r.Right, r.Bottom, r.Right - w, r.Bottom);
        g.DrawLine(pen, r.Right, r.Bottom, r.Right, r.Bottom - h);
    }

    static void ScanLine(Graphics g, RectangleF win, Color c, double a, float k, float y)
    {
        var band = new RectangleF(win.Left, y - 18 * k, win.Width, 18 * k);
        using (var br = new LinearGradientBrush(band, Color.Transparent, A(c, a * 0.28), LinearGradientMode.Vertical))
            g.FillRectangle(br, band);
        using var pen = new Pen(A(c, a * 0.95), 1.5f * k);
        g.DrawLine(pen, win.Left, y, win.Right, y);
    }

    /// <summary>Marcas de medida a lo largo de los bordes superior e inferior.</summary>
    static void Ticks(Graphics g, RectangleF r, Color c, double a, float k)
    {
        using var pen = new Pen(A(c, a * 0.6), k);
        float step = 24 * k;
        for (float x = r.Left + step * 2; x < r.Right - step * 2; x += step)
        {
            float len = ((int)((x - r.Left) / step) % 4 == 0 ? 6 : 3) * k;
            g.DrawLine(pen, x, r.Top - 2 * k, x, r.Top - 2 * k - len);
            g.DrawLine(pen, x, r.Bottom + 2 * k, x, r.Bottom + 2 * k + len);
        }
    }

    public void Dispose()
    {
        foreach (var h in _hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        _hooks.Clear();
        if (Current == this) Current = null;
    }
}
