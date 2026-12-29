using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Marco luminoso alrededor de la ventana activa, con el color de énfasis. Es una ventana propia,
/// transparente al mouse, colocada justo encima de la ventana activa: funciona con cualquier app
/// (también las que dibujan su propia barra de título, donde el borde nativo de 1 px casi no se ve).
/// Moverla no cuesta nada; solo se redibuja cuando cambia de tamaño.
/// </summary>
internal sealed class AccentFrameController : IDisposable
{
    const double Glow = 14;      // espacio para el resplandor alrededor (DIP)
    const double Radius = 8;     // esquinas de Windows 11

    readonly App _app;
    readonly FrameWindow _win = new();
    readonly Native.WinEventProc _proc;
    IntPtr _h, _target, _fgHook, _locHook, _stateHook, _moveHook;
    volatile bool _dragging;
    volatile int _gPx;              // margen del resplandor en píxeles (para el hilo de arrastre)
    Thread? _dragThread;
    byte _alpha = 255;              // opacidad actual (aparición suave)
    readonly DispatcherTimer _fade = new() { Interval = TimeSpan.FromMilliseconds(15) };
    // mientras se arrastra: seguir la ventana a ~60 fps; fuera del arrastre: vigilancia de respaldo lenta
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    uint _targetPid;
    Native.RECT _lastBounds;
    int _renderedW, _renderedH;
    double _renderedK;
    bool _visible;
    Color _color;
    bool _dark;
    IntPtr _retryFor;
    readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromMilliseconds(250) };
    int _retries;
    readonly DispatcherTimer _resizeDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };

    /// <summary>Ventana Win32 en capas, transparente al mouse, sin foco y fuera de Alt+Tab.</summary>
    sealed class FrameWindow : System.Windows.Forms.NativeWindow
    {
        public FrameWindow() => CreateHandle(new System.Windows.Forms.CreateParams
        {
            Caption = "Azura Marco",
            Style = unchecked((int)0x80000000), // WS_POPUP
            ExStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000, // LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE
        });
    }
    static readonly HashSet<string> SkipClasses = new()
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "#32768", "ForegroundStaging",
        "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow", "MultitaskingViewFrame", "TaskListThumbnailWnd",
    };

    public AccentFrameController(App app)
    {
        _app = app;
        _proc = OnEvent;
        _h = _win.Handle;
        _resizeDebounce.Tick += (_, _) => { _resizeDebounce.Stop(); Place(force: true); };
        _retry.Tick += (_, _) =>
        {
            // reintentar unas pocas veces mientras la ventana sigue en primer plano
            if (Native.GetForegroundWindow() != _retryFor || ++_retries > 8) { _retry.Stop(); _retries = 0; return; }
            if (Native.IsWindowVisible(_retryFor)) { _retry.Stop(); _retries = 0; Follow(_retryFor); }
        };
        ApplyColors();
        _fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        // inicio / fin de arrastre o redimensionado (llegan siempre, aunque la app no avise de su posición)
        _moveHook = Native.SetWinEventHook(0x000A, 0x000B, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        _fade.Tick += (_, _) =>
        {
            int a = Math.Min(255, _alpha + 40);
            SetAlpha((byte)a);
            if (a >= 255) _fade.Stop();
        };
        _watch.Tick += (_, _) => Watch();
        // minimizar / restaurar
        _stateHook = Native.SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        Follow(Native.GetForegroundWindow());
    }

    /// <summary>Volver a ponerse encima (p. ej. después de que los botones propios se colocaron sobre la ventana).</summary>
    public void Raise()
    {
        if (_visible) SetWindowPos(_h, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    /// <summary>Color de énfasis y modo actuales (redibuja si cambiaron).</summary>
    public void ApplyColors()
    {
        var c = ThemeService.ParseColor(_app.Settings.Accent);
        _color = Color.FromArgb(c.R, c.G, c.B);
        _dark = _app.Settings.IsDarkNow();
        _renderedW = 0; // forzar redibujo
        if (_visible) Place(force: true);
    }
    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0) return;
        if (ev == Native.EVENT_SYSTEM_FOREGROUND) { Follow(hwnd); return; }
        if (ev == 0x000A /* MOVESIZESTART */)
        {
            if (hwnd != _target) Follow(hwnd);
            if (hwnd == _target && _visible) StartDrag();
            return;
        }
        if (ev == 0x000B /* MOVESIZEEND */)
        {
            _dragging = false;
            if (hwnd == _target) Place(force: true);
            return;
        }
        if (hwnd != _target) return;
        if (ev == 0x800B /* LOCATIONCHANGE */) { if (!_dragging) Place(force: false); }
        else Place(force: true); // minimizar / restaurar
    }

    void Follow(IntPtr h)
    {
        if (h == _h) return;
        var root = Native.GetAncestor(h, Native.GA_ROOT);
        if (root != IntPtr.Zero) h = root;
        if (!Eligible(h))
        {
            if (h != IntPtr.Zero && !Native.IsWindowVisible(h) && Native.GetForegroundWindow() == h)
            {
                _retryFor = h;
                _retry.Stop();
                _retry.Start();
            }
            // menús, la bandeja o el dock no cambian la ventana "activa" visible: se oculta el marco
            // solo si la ventana anterior ya no está a la vista
            if (_target != IntPtr.Zero && Native.IsWindow(_target) && h != IntPtr.Zero && Native.ClassName(h) is "#32768") return;
            _target = IntPtr.Zero;
            Hide();
            return;
        }
        _target = h;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid != _targetPid || _locHook == IntPtr.Zero)
        {
            // movimiento/tamaño: solo del proceso de la ventana activa (menos eventos, menos CPU)
            if (_locHook != IntPtr.Zero) Native.UnhookWinEvent(_locHook);
            _locHook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _proc, pid, 0, Native.WINEVENT_OUTOFCONTEXT);
            _targetPid = pid;
        }
        Place(force: true);
    }

    internal static bool Eligible(IntPtr h)
    {
        if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long st = Native.Style(h), ex = Native.ExStyle(h);
        if ((st & Native.WS_CHILD) != 0 || (st & 0x00040000 /* THICKFRAME */) == 0 && (st & Native.WS_CAPTION) != Native.WS_CAPTION) return false;
        if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
        if (SkipClasses.Contains(Native.ClassName(h))) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        return pid != Environment.ProcessId;
    }

    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);

    void Place(bool force)
    {
        var h = _target;
        if (h == IntPtr.Zero || !Native.IsWindow(h) || Native.IsIconic(h) || Native.IsZoomed(h) || !Native.IsWindowVisible(h) || Native.IsCloaked(h))
        {
            Hide();
            return;
        }
        // límites visibles (sin los bordes invisibles de redimensionado)
        if (DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out var b, Marshal.SizeOf<Native.RECT>()) != 0 && !Native.GetWindowRect(h, out b)) { Hide(); return; }
        if (IsFullscreen(h, b)) { Hide(); return; }

        var mon = Native.MonitorFromWindow(h, 2);
        double k = GetDpiForMonitor(mon, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        int g = (int)Math.Round(Glow * k);
        _gPx = g;
        int w = b.W + 2 * g, hh = b.H + 2 * g;
        bool resized = w != _renderedW || hh != _renderedH || k != _renderedK;
        if (_dragging && !force && (b.W != _lastBounds.W || b.H != _lastBounds.H || !_visible && resized))
        {
            // redimensionando con el mouse: oculto hasta soltar (MOVESIZEEND lo vuelve a dibujar una vez)
            Hide();
            _lastBounds = b;
            return;
        }
        if (resized && !force && _visible && (b.W != _lastBounds.W || b.H != _lastBounds.H))
        {
            // mientras se redimensiona: ocultar y dibujar una sola vez al terminar (ahorra CPU)
            Hide();
            _lastBounds = b;
            _resizeDebounce.Stop();
            _resizeDebounce.Start();
            return;
        }
        _lastBounds = b;
        if (resized) Render(b.Left - g, b.Top - g, w, hh, g, k);
        // justo encima de la ventana activa (las ventanas "siempre visibles" quedan por encima)
        bool appearing = !_visible;
        if (appearing) SetAlpha(0); // aparece con un fundido corto en vez de golpe
        SetWindowPos(_h, IntPtr.Zero /* HWND_TOP */, b.Left - g, b.Top - g, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */ | 0x0040 /* SHOWWINDOW */);
        _visible = true;
        if (appearing) _fade.Start();
        if (!_watch.IsEnabled) _watch.Start();
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pt, ref SIZE size, IntPtr src, ref POINT srcPt, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] static extern bool UpdateLayeredAlpha(IntPtr h, IntPtr dst, IntPtr pt, IntPtr size, IntPtr src, IntPtr srcPt, int key, ref BLENDFUNCTION blend, int flags);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    /// <summary>Cambia solo la opacidad de todo el marco (sin redibujar).</summary>
    void SetAlpha(byte a)
    {
        _alpha = a;
        var blend = new BLENDFUNCTION { Op = 0, Alpha = a, Format = 1 };
        UpdateLayeredAlpha(_h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
    }

    /// <summary>
    /// Arrastre: un hilo aparte espera cada refresco de pantalla (DwmFlush) y recoloca el marco en ese
    /// instante; así se mueve cuadro a cuadro junto con la ventana, sin los saltos de un temporizador.
    /// </summary>
    void StartDrag()
    {
        if (_dragging) return;
        _dragging = true;
        var target = _target;
        var start = _lastBounds;
        var disp = Dispatcher.CurrentDispatcher;
        _dragThread = new Thread(() =>
        {
            int lastX = int.MinValue, lastY = int.MinValue;
            bool hidden = false;
            while (_dragging)
            {
                DwmFlush();
                if (!_dragging || !Native.IsWindow(target)) break;
                if (DwmGetWindowAttribute(target, 9, out var b, Marshal.SizeOf<Native.RECT>()) != 0) continue;
                if (b.W != start.W || b.H != start.H)
                {
                    // es un redimensionado: ocultar hasta soltar (al soltar se dibuja una vez)
                    if (!hidden) { hidden = true; disp.BeginInvoke(Hide); }
                    continue;
                }
                if (b.Left == lastX && b.Top == lastY) continue;
                lastX = b.Left; lastY = b.Top;
                int g = _gPx;
                SetWindowPos(_h, IntPtr.Zero, b.Left - g, b.Top - g, 0, 0, 0x0001 | 0x0004 /* NOZORDER */ | 0x0010 | 0x0200 /* NOOWNERZORDER */);
            }
        }) { IsBackground = true, Name = "Azura marco (arrastre)", Priority = ThreadPriority.AboveNormal };
        _dragThread.Start();
    }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, rad * 2);
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>Dibuja el aro y su resplandor en un mapa de bits y se lo entrega a Windows (en píxeles reales).</summary>
    void Render(int x, int y, int w, int h, int g, double k)
    {
        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var gr = Graphics.FromImage(bmp))
        {
            gr.SmoothingMode = SmoothingMode.AntiAlias;
            gr.Clear(Color.Transparent);
            float rad = (float)(Radius * k);
            // resplandor: anillos cada vez más tenues hacia afuera
            int peak = _dark ? 150 : 100;
            for (int i = g; i >= 1; i--)
            {
                float t = 1f - (i - 1) / (float)g;              // 1 junto al borde, 0 afuera
                int a = (int)(peak * t * t);
                using var pen = new Pen(Color.FromArgb(a, _color), 1.6f);
                var r = new RectangleF(g - i + 0.5f, g - i + 0.5f, w - 2 * (g - i) - 1, h - 2 * (g - i) - 1);
                using var path = Rounded(r, rad + i);
                gr.DrawPath(pen, path);
            }
            // aro principal sobre el borde de la ventana
            float th = (float)Math.Max(2, 2.5 * k);
            using var main = new Pen(Color.FromArgb(255, _color), th);
            var rr = new RectangleF(g - th / 2 + 0.5f, g - th / 2 + 0.5f, w - 2 * g + th - 1, h - 2 * g + th - 1);
            using var mp = Rounded(rr, rad + th / 2);
            gr.DrawPath(main, mp);
        }
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var pt = new POINT { X = x, Y = y };
            var size = new SIZE { W = w, H = h };
            var src = new POINT();
            var blend = new BLENDFUNCTION { Op = 0 /* AC_SRC_OVER */, Alpha = _alpha, Format = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(_h, screen, ref pt, ref size, mem, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
        _renderedW = w;
        _renderedH = h;
        _renderedK = k;
    }
    /// <summary>Respaldo: si la ventana se movió sin avisar (p. ej. apps como administrador), recolocar.</summary>
    void Watch()
    {
        if (_dragging) return;
        var h = _target;
        if (h == IntPtr.Zero || !Native.IsWindow(h)) { Hide(); return; }
        if (DwmGetWindowAttribute(h, 9, out var b, Marshal.SizeOf<Native.RECT>()) != 0) return;
        bool shouldShow = !Native.IsIconic(h) && !Native.IsZoomed(h) && Native.IsWindowVisible(h);
        if (b.Left != _lastBounds.Left || b.Top != _lastBounds.Top || b.W != _lastBounds.W || b.H != _lastBounds.H || shouldShow != _visible)
            Place(force: true);
    }

    static bool IsFullscreen(IntPtr h, Native.RECT b)
    {
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromWindow(h, 2), ref mi);
        var m = mi.rcMonitor;
        return b.Left <= m.Left && b.Top <= m.Top && b.Right >= m.Right && b.Bottom >= m.Bottom;
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    void Hide()
    {
        if (!_visible) return;
        ShowWindow(_h, 0);
        _visible = false;
        // si aún hay ventana objetivo (p. ej. maximizada), seguir vigilando para reaparecer al restaurarla
        if (_target == IntPtr.Zero) _watch.Stop();
    }

    public void Dispose()
    {
        foreach (var hk in new[] { _fgHook, _locHook, _stateHook, _moveHook }) if (hk != IntPtr.Zero) Native.UnhookWinEvent(hk);
        _fgHook = _locHook = _stateHook = _moveHook = IntPtr.Zero;
        _dragging = false;
        _fade.Stop();
        _watch.Stop();
        _resizeDebounce.Stop();
        _retry.Stop();
        try { _win.DestroyHandle(); } catch { }
    }
}
