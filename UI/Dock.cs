using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AzuraShell.Core;
using Path = System.IO.Path;

namespace AzuraShell.UI;

/// <summary>
/// Dock flotante estilo Mac. Dos ventanas:
///  - <see cref="DockGlass"/>: la "píldora" de vidrio acrílico (DWM), registrada como AppBar para reservar espacio.
///  - <see cref="DockIcons"/>: capa transparente encima con los íconos, que pueden crecer por encima (efecto lupa).
/// </summary>
internal sealed class DockController : IDisposable
{
    readonly App _app;
    Settings S => _app.Settings;
    readonly TaskTracker _tracker = new();
    DockGlass? _glass;
    DockIcons? _icons;
    bool _guarded;
    readonly DispatcherTimer _peek = new() { Interval = TimeSpan.FromMilliseconds(600) };
    int _peekMisses;
    bool _peeking;
    IntPtr _showHook;
    readonly Native.WinEventProc _showProc;
    DockAutoHide? _auto;
    public bool Running => _glass != null;
    /// <summary>Con ocultación automática no se reserva espacio: las ventanas maximizadas usan toda la pantalla.</summary>
    public bool ReserveSpace => ReservesSpace(S);

    /// <summary>
    /// Regla única (la usan el dock, la ocultación automática y la página Dock; no depende del tema): con «Ocultar
    /// automáticamente» el dock no reserva espacio y se oculta cuando una ventana ocupa su zona; sin ella, reserva el
    /// espacio si esa opción está activa. Nunca las dos a la vez ni ninguna de las dos con la ocultación activada.
    /// </summary>
    internal static bool ReservesSpace(Settings s) => s.DockReserveSpace && !s.DockAutoHide;
    internal static bool HidesForWindows(Settings s) => s.DockAutoHide && !ReservesSpace(s);
    /// <summary>Desplazamiento hacia abajo del dock mientras se oculta (px físicos).</summary>
    public int SlidePx => _auto?.SlidePx ?? 0;
    /// <summary>Un menú del dock está abierto: no se oculta.</summary>
    public bool MenuOpen => _icons?.MenuOpen == true;
    public Native.RECT GlassRect() => _glass != null && Native.GetWindowRect(new WindowInteropHelper(_glass).Handle, out var r) ? r : default;
    public IntPtr[] WindowHandles() => _glass == null || _icons == null ? Array.Empty<IntPtr>()
        : new[] { new WindowInteropHelper(_glass).Handle, new WindowInteropHelper(_icons).Handle };
    public void SetDockVisible(bool show)
    {
        if (_glass == null || _icons == null) return;
        var v = show ? Visibility.Visible : Visibility.Hidden;
        if (_glass.Visibility != v) _glass.Visibility = v;
        if (_icons.Visibility != v) _icons.Visibility = v;
    }

    /// <summary>Cambió la resolución, la escala o los monitores: el dock se vuelve a colocar abajo y centrado.</summary>
    public void OnDisplayChanged()
    {
        if (_icons == null) return;
        _icons.ApplySettings();
        _icons.UpdateLayout();
        _icons.Rebuild(); // ajusta el ancho y la posición
        _icons.ReplacePill(); // la píldora de vidrio, con la escala nueva
        _auto?.Apply();
    }

    /// <summary>Centro del ícono del dock que agrupa esa ventana, en píxeles de pantalla (null si no está en el dock).</summary>
    internal System.Drawing.PointF? IconCenter(IntPtr hwnd)
    {
        if (_icons == null || _auto == null) return _icons?.IconCenter(hwnd);
        // oculto: se muestra un momento para que la ventana vuele a su ícono; el centro es el de la posición visible
        int slide = _auto.SlidePx;
        if (slide != 0) _auto.Hold(TimeSpan.FromMilliseconds(900));
        if (!_icons.IsVisible) SetDockVisible(true);
        return _icons.IconCenter(hwnd) is { } p ? new System.Drawing.PointF(p.X, p.Y - slide) : null;
    }
    /// <summary>Borde superior visible del dock en DIP (null si no hay dock), para que el Inicio no quede debajo.</summary>
    public double? TopDip => _glass is { IsVisible: true } g && !double.IsNaN(g.Top) ? g.Top : null;

    public static string FlagFile => Path.Combine(Settings.Dir, "dock.activo");

    public DockController(App app)
    {
        _app = app;
        _showProc = OnTaskbarShown;
        _burst.Tick += (_, _) => BurstTick();
        _tracker.Changed += () => _icons?.RefreshWindows();
        _peek.Tick += (_, _) =>
        {
            if (Shell.TaskbarIsForeground()) { _peekMisses = 0; return; }
            if (++_peekMisses >= 2) { _peek.Stop(); _peeking = false; Shell.ReHideTaskbar(); }
        };
    }

    public void Start()
    {
        if (Running) return;
        ImportPinsOnce();

        // guardar estado de la barra de Windows y dejar un "testigo" por si la app se cierra de golpe
        if (!File.Exists(FlagFile))
        {
            S.SavedTaskbarState = Shell.GetTaskbarState();
            S.SavedMultiMonitorTaskbar = Shell.GetMultiMonitorTaskbar();
        }
        S.Save();
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(FlagFile, $"{S.SavedTaskbarState};{S.SavedMultiMonitorTaskbar}");
        StartGuardian();
        // sin barra en las pantallas secundarias: el Explorador las anima y no obedecen al ocultarlas
        if (Shell.GetMultiMonitorTaskbar() != 0) Shell.SetMultiMonitorTaskbar(0);
        // ocultar la barra de Windows espera al Explorador (hasta ~0,7 s si cambia a ocultación automática): en
        // segundo plano, mientras se crea el dock, que no depende de ello
        Task.Run(() => { try { Shell.HideTaskbar(); } catch (Exception ex) { App.Log(ex); } });

        TrayService.Start(_app.Dispatcher);
        _glass = new DockGlass(this);
        _icons = new DockIcons(this, _tracker);
        _glass.Show();
        _icons.Owner = _glass;
        _icons.Show();
        _tracker.Ignore(new WindowInteropHelper(_glass).Handle);
        _tracker.Ignore(new WindowInteropHelper(_icons).Handle);
        _tracker.Start();
        _icons.Rebuild();
        WatchTaskbar();
        _auto = new DockAutoHide(this, _app.Dispatcher);
        _auto.Start();
    }

    // ---------------------------------------------------------------- vigilante de la barra de Windows
    /// <summary>
    /// Windows vuelve a mostrar su barra cuando cambia alguna configuración (efectos visuales, tema, pantallas…).
    /// Se escucha cuando el Explorador la muestra y se oculta de nuevo, salvo si la pidió el usuario (bandeja).
    /// </summary>
    void WatchTaskbar()
    {
        if (_showHook != IntPtr.Zero) Native.UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;
        var tray = TrayService.ExplorerTray();
        if (tray == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(tray, out uint pid);
        _showHook = Native.SetWinEventHook(0x8002 /* OBJECT_SHOW */, 0x8002, IntPtr.Zero, _showProc, pid, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    void OnTaskbarShown(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || _peeking || !Running) return;
        if (Native.ClassName(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") ReHideSoon();
    }

    /// <summary>
    /// Ráfaga de vigilancia: el Explorador anima su barra (sobre todo en pantallas secundarias) y la vuelve
    /// a mostrar en cada paso; durante 3 s se revisa cada 30 ms y se oculta la que aparezca. Fuera de eso, cero costo.
    /// </summary>
    public void ReHideSoon()
    {
        if (!Running || _peeking) return;
        _app.Dispatcher.BeginInvoke(() =>
        {
            HideVisibleTaskbars();
            _burstUntil = DateTime.Now.AddSeconds(3);
            if (!_burst.IsEnabled) _burst.Start();
        });
    }

    readonly DispatcherTimer _burst = new() { Interval = TimeSpan.FromMilliseconds(30) };
    DateTime _burstUntil;

    void BurstTick()
    {
        if (!Running || _peeking || DateTime.Now > _burstUntil)
        {
            _burst.Stop();
            if (Running && !_peeking) Shell.HideTaskbar(); // asegura también el modo auto-ocultar
            return;
        }
        HideVisibleTaskbars();
    }

    static void HideVisibleTaskbars()
    {
        foreach (var h in Shell.TaskbarWindows())
            if (Native.IsWindowVisible(h)) Shell.HideWindow(h);
    }
    public void Stop()
    {
        if (!Running) return;
        if (_showHook != IntPtr.Zero) { Native.UnhookWinEvent(_showHook); _showHook = IntPtr.Zero; }
        _auto?.Dispose();
        _auto = null;
        _tracker.Dispose();
        TrayPanel.CloseIfOpen();
        TrayService.Stop();
        _icons?.Close();
        _glass?.Close();
        _icons = null;
        _glass = null;
        RestoreTaskbar();
    }

    public void RestoreTaskbar()
    {
        Shell.ShowTaskbar(S.SavedTaskbarState >= 0 ? S.SavedTaskbarState : Shell.ABS_ALWAYSONTOP);
        if (S.SavedMultiMonitorTaskbar != 0) Shell.SetMultiMonitorTaskbar(S.SavedMultiMonitorTaskbar);
        try { File.Delete(FlagFile); } catch { }
        if (_guarded) { _guarded = false; App.ReleaseGuardian(); }
    }

    /// <summary>Recupera la barra si la sesión anterior terminó mal (flag sin borrar).</summary>
    public static void RecoverIfDirty()
    {
        if (!File.Exists(FlagFile)) return;
        var parts = File.ReadAllText(FlagFile).Split(';');
        int.TryParse(parts[0], out int state);
        Shell.ShowTaskbar(state > 0 ? state : Shell.ABS_ALWAYSONTOP);
        if (parts.Length > 1 && int.TryParse(parts[1], out int mm) && mm != 0) Shell.SetMultiMonitorTaskbar(mm);
        try { File.Delete(FlagFile); } catch { }
    }

    void StartGuardian()
    {
        if (_guarded) return;
        _guarded = true;
        App.AcquireGuardian();
    }

    public void Refresh()
    {
        if (!Running) return;
        _icons!.ApplySettings();
        _glass!.ApplyGlass();
        _auto?.Apply();
    }

    void ImportPinsOnce()
    {
        if (S.PinnedImported) return;
        S.PinnedImported = true;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                               @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (Directory.Exists(dir))
            foreach (var lnk in Directory.GetFiles(dir, "*.lnk"))
            {
                var (aumid, target) = Shell.LinkInfo(lnk);
                S.Pinned.Add(new PinnedApp { Target = lnk, Name = Path.GetFileNameWithoutExtension(lnk), Aumid = aumid, ExePath = target });
            }
        S.Save();
    }

    // ---------------------------------------------------------------- geometría compartida
    public Native.RECT Monitor => Native.PrimaryMonitor();
    public double Dpi => Native.PrimaryScale();
    public int IconSize => Math.Clamp(S.DockIconSize, 28, 80);
    public int Pad => 9;
    /// <summary>
    /// Radio del Dock de Cumbre (≈ 0,30 del alto, como el de Mac). Las esquinas son de curvatura continua, así que
    /// el radio no puede pasar de alto / 3,06 (la curva ocupa 1,53 radios de cada lado).
    /// </summary>
    public double MacRadius => Math.Min(PillHeight * 0.30, PillHeight / 3.06);
    public int BottomMargin => 8;
    public int PillHeight => IconSize + Pad * 2 + 6;

    /// <summary>La capa de íconos informa el ancho de la píldora; el vidrio se ajusta.</summary>
    public void PillChanged(double widthDip)
    {
        if (_glass == null) return;
        _glass.Place(widthDip);
    }

    // ---------------------------------------------------------------- acciones
    /// <summary>Íconos ocultos de la bandeja, junto al botón (abajo desde el dock, arriba desde la barra superior).</summary>
    public void PeekTray(bool below = false)
    {
        // panel propio con el estilo de Azura; si aún no hay íconos recibidos, el de Windows
        if (TrayService.Current is { } t && t.Icons.Count > 0) { t.Collect(); TrayPanel.Toggle(t, below); } // se actualizan mientras se abre
        else Shell.OpenTrayOverflow(below);
    }

    public void OnTaskbarRecreated() => _app.Dispatcher.BeginInvoke(async () =>
    {
        await Task.Delay(1500);
        if (Running) { Shell.HideTaskbar(); WatchTaskbar(); } // el Explorador se reinició: nuevo proceso que vigilar
    });

#if DEBUG
    public void TestClick(string name) => _icons?.TestClick(name);
    public string TestState() => _icons?.TestState() ?? "";
    public string TestAutoHide() => _auto?.TestState() ?? "sin ocultación";
    public void TestEdge(bool inside, bool keep) => _auto?.TestEdge(inside, keep);
#endif
    public void SavePins() => S.Save();
    public Settings Settings => S;

    public void Dispose() => Stop();
}

// =====================================================================================================
/// <summary>Píldora de vidrio acrílico detrás de los íconos.</summary>
internal sealed class DockGlass : Window
{
    readonly DockController _c;
    IntPtr _h;
    uint _appBarMsg, _taskbarCreatedMsg;
    bool _appBar;
    readonly System.Windows.Threading.DispatcherTimer _reserveCheck = new() { Interval = TimeSpan.FromSeconds(10) };

    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO_D { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoD(IntPtr m, ref MONITORINFO_D mi);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);

    /// <summary>Si el Explorador olvidó el espacio reservado (p. ej. al reiniciarse), se vuelve a pedir.</summary>
    void CheckReserved()
    {
        if (_h == IntPtr.Zero || !_appBar || !_c.ReserveSpace || Visibility != Visibility.Visible) return;
        var mi = new MONITORINFO_D { cbSize = Marshal.SizeOf<MONITORINFO_D>() };
        if (!GetMonitorInfoD(MonitorFromWindow(_h, 2), ref mi)) return;
        if (mi.rcWork.Bottom >= mi.rcMonitor.Bottom)
        {
            var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h };
            Shell.SHAppBarMessage(Shell.ABM_REMOVE, ref abd);
            _appBar = false;
            RegisterAppBar();
        }
    }

    readonly Border _shine = new() { BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
    bool Mac => Design.IsCumbre(_c.Settings);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    int _rgnW, _rgnH;
    bool _rgnMac;
    bool _rgnSet;
    BackdropBlur? _blur;   // Cumbre: desenfoque con forma y bordes suavizados (capa de composición)

    public double MacRadius => _c.MacRadius;

    /// <summary>
    /// Cumbre: vidrio líquido. Poco tinte, un canto de luz más brillante arriba a la izquierda, un velo de brillo
    /// y una región redondeada real (DWM solo redondea 8 px) para que el desenfoque siga la forma.
    /// </summary>
    void ApplyLook()
    {
        if (!Mac)
        {
            SetResourceReference(BackgroundProperty, "DockTint");
            _shine.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
            _shine.SetResourceReference(Border.BackgroundProperty, "GlassFrost");
            _shine.SetResourceReference(Border.BorderBrushProperty, "GlassEdge");
            _shine.BorderThickness = new Thickness(1);
            return;
        }
        // Cumbre: esta ventana solo aporta el desenfoque de DWM. Su recorte (región de Windows) no tiene
        // suavizado, así que el tinte, el velo y el canto se dibujan en DockIcons con bordes antialias y esta
        // región queda un poco por dentro de esa silueta, donde no se ve.
        Background = Brushes.Transparent;
        _shine.ClearValue(Border.CornerRadiusProperty);
        _shine.Background = Brushes.Transparent;
        _shine.BorderBrush = null;
        _shine.BorderThickness = new Thickness(0);
    }

    /// <summary>Canto y velo del vidrio líquido de Cumbre (los usa la superficie del Dock).</summary>
    internal static (Brush Rim, Brush Veil) MacGlass(bool dark)
    {
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.35, 1) };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x7A : (byte)0xF0, 0xFF, 0xFF, 0xFF), 0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x24 : (byte)0x78, 0xFF, 0xFF, 0xFF), 0.55));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x3A : (byte)0x9A, 0xFF, 0xFF, 0xFF), 1));
        rim.Freeze();
        var veil = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        veil.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x1C : (byte)0x55, 0xFF, 0xFF, 0xFF), 0));
        veil.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x08 : (byte)0x22, 0xFF, 0xFF, 0xFF), 0.5));
        veil.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x10 : (byte)0x38, 0xFF, 0xFF, 0xFF), 1));
        veil.Freeze();
        return (rim, veil);
    }

    void ApplyRegion(int w, int h)
    {
        bool mac = Mac;
        if (w == _rgnW && h == _rgnH && mac == _rgnMac) return;
        _rgnW = w; _rgnH = h; _rgnMac = mac;
        if (!mac) { SetWindowRgn(_h, IntPtr.Zero, true); _rgnSet = false; return; }
        if (_blur != null)
        {
            // sin región (una sola vez: volver a fijarla en cada cambio de tamaño apaga el desenfoque de DWM);
            // el desenfoque ya tiene la forma, por dentro de la superficie suavizada de DockIcons
            if (_rgnSet) { SetWindowRgn(_h, IntPtr.Zero, true); _rgnSet = false; }
            Native.SetDwm(_h, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, 1); // DWM la olvida al cambiar el tamaño (el desenfoque se ponía negro)
            float k = (float)_c.Dpi;
            _blur.Shape(w, h, 1.5f * k, (float)(MacRadius * 1.15) * k);
            return;
        }
        // desenfoque recortado 2 px por dentro y con un radio algo mayor: así sus escalones (las regiones de
        // Windows no tienen antialias) quedan siempre bajo la superficie suavizada que dibuja DockIcons
        int i = Math.Max(2, (int)Math.Round(2 * _c.Dpi));
        int d = (int)Math.Round(MacRadius * 1.35 * _c.Dpi * 2);
        SetWindowRgn(_h, CreateRoundRectRgn(i, i, w - i + 1, h - i + 1, d, d), true); // Windows se queda con la región
        _rgnSet = true;
    }

    public DockGlass(DockController c)
    {
        _c = c;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Background = Brushes.Transparent;
        SetResourceReference(BackgroundProperty, "DockTint");
        _shine.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        _shine.SetResourceReference(Border.BackgroundProperty, "GlassFrost");
        _shine.SetResourceReference(Border.BorderBrushProperty, "GlassEdge");
        Content = _shine;
        Width = 200;
        Height = 60;
        Title = "Azura Dock";
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        { CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
        SourceInitialized += (_, _) => Init();
        Closed += (_, _) => { RemoveAppBar(); _blur?.Dispose(); _blur = null; };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);

    void Init()
    {
        _h = new WindowInteropHelper(this).Handle;
        Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(_h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        var src = HwndSource.FromHwnd(_h)!;
        src.CompositionTarget!.BackgroundColor = Colors.Transparent;
        _appBarMsg = RegisterWindowMessage("AzuraDockAppBar");
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        Native.ChangeWindowMessageFilterEx(_h, _taskbarCreatedMsg, 1, IntPtr.Zero); // también si Azura corre como administrador
        src.AddHook(WndProc);
        ApplyGlass();
        if (_c.ReserveSpace) RegisterAppBar();
        _reserveCheck.Tick += (_, _) => CheckReserved();
        _reserveCheck.Start();
        Closed += (_, _) => _reserveCheck.Stop();
    }

    public void ApplyGlass()
    {
        if (_h == IntPtr.Zero) return;
        Glass.Apply(_h, _c.Settings, Mac ? 1 : 2);
        if (Mac)
        {
            // sin el borde fino de Windows 11 (se veía como un contorno oscuro en los lados rectos) ni animaciones de DWM
            Native.SetDwmColor(_h, 34 /* DWMWA_BORDER_COLOR */, 0xFFFFFFFEu /* DWMWA_COLOR_NONE */);
            Native.SetDwm(_h, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, 1);
            // el desenfoque por acento ignora la región y oscurece sus bordes (sombra tenue): se usa la capa de composición
            if (_c.Settings.SystemTransparency) _blur ??= BackdropBlur.TryCreate(_h);
            else { _blur?.Dispose(); _blur = null; }
            if (_blur != null) Glass.DisableAccent(_h);
        }
        else { _blur?.Dispose(); _blur = null; }
        ApplyLook();
        _rgnW = -1;
        if (Native.GetWindowRect(_h, out var r)) ApplyRegion(r.Right - r.Left, r.Bottom - r.Top);
        if (_c.ReserveSpace && !_appBar) RegisterAppBar();
        if (!_c.ReserveSpace && _appBar) RemoveAppBar();
        else if (_appBar) SetAppBarPos();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == _taskbarCreatedMsg && (DateTime.Now - TrayService.LastOwnBroadcast).TotalSeconds > 3) // el aviso propio de Azura (recoger íconos) no cuenta
        {
            _c.OnTaskbarRecreated();
            // el Explorador nuevo no conoce la reserva de espacio: se vuelve a pedir
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(1500);
                if (_h != IntPtr.Zero && _c.ReserveSpace) { _appBar = false; RegisterAppBar(); }
            });
        }
        else if (msg == 0x001A /* WM_SETTINGCHANGE */) _c.ReHideSoon();
        else if (msg == _appBarMsg && wp == (IntPtr)1 /* ABN_POSCHANGED */) SetAppBarPos();
        else if (msg == 0x0021 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; /* MA_NOACTIVATE */ }
        return IntPtr.Zero;
    }

    /// <summary>Coloca la píldora centrada abajo (ancho en unidades WPF).</summary>
    public void Place(double widthDip)
    {
        if (_h == IntPtr.Zero) return;
        double k = _c.Dpi;
        var mon = _c.Monitor;
        int w = (int)Math.Round(widthDip * k), h = (int)Math.Round(_c.PillHeight * k);
        int x = mon.Left + (mon.W - w) / 2, y = mon.Bottom - h - (int)(_c.BottomMargin * k) + _c.SlidePx;
        Native.SetWindowPos(_h, (IntPtr)(-1) /* TOPMOST */, x, y, w, h, 0x0010 /* NOACTIVATE */);
        ApplyRegion(w, h);
    }

    // ---- AppBar: reserva el espacio abajo para que las ventanas maximizadas no tapen el dock
    void RegisterAppBar()
    {
        var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h, uCallbackMessage = _appBarMsg };
        Shell.SHAppBarMessage(Shell.ABM_NEW, ref abd);
        _appBar = true;
        SetAppBarPos();
    }

    void SetAppBarPos()
    {
        double k = _c.Dpi;
        var mon = _c.Monitor;
        int reserve = (int)Math.Round((_c.PillHeight + _c.BottomMargin * 2) * k);
        var abd = new Shell.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h, uEdge = 3 /* ABE_BOTTOM */,
            rc = new Native.RECT { Left = mon.Left, Right = mon.Right, Top = mon.Bottom - reserve, Bottom = mon.Bottom },
        };
        Shell.SHAppBarMessage(Shell.ABM_QUERYPOS, ref abd);
        abd.rc.Top = abd.rc.Bottom - reserve;
        Shell.SHAppBarMessage(Shell.ABM_SETPOS, ref abd);
    }

    void RemoveAppBar()
    {
        if (!_appBar) return;
        var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h };
        Shell.SHAppBarMessage(Shell.ABM_REMOVE, ref abd);
        _appBar = false;
    }
}

// =====================================================================================================
/// <summary>Capa transparente con los íconos del dock, el efecto lupa y los menús.</summary>
internal sealed class DockIcons : Window
{
    internal System.Drawing.PointF? IconCenter(IntPtr hwnd)
    {
        if (!IsVisible) return null;
        foreach (var it in _items)
        {
            if (it.Group == null || !it.Group.Windows.Any(w => w.Handle == hwnd) || !it.View.IsVisible) continue;
            try
            {
                var p = it.View.PointToScreen(new Point(it.View.ActualWidth / 2, it.View.ActualHeight / 2));
                return new System.Drawing.PointF((float)p.X, (float)p.Y);
            }
            catch { return null; }
        }
        return null;
    }

    enum Kind { Start, Pinned, Running, Separator, Trash, System, Tray }

    /// <summary>Último clic en cada ícono (y si fue para abrir la app), para no minimizar por un clic de más.</summary>
    int _menus;
    public bool MenuOpen => _menus > 0;
    /// <summary>Apps fijadas que se abrieron desde el dock y aún no tienen ventana.</summary>
    readonly Dictionary<string, DateTime> _launched = new(StringComparer.OrdinalIgnoreCase);
    static string ClickKey(Item it) => it.Pin?.Target ?? it.Group?.LaunchTarget ?? it.Name;

    sealed class Item
    {
        public Kind Kind;
        public PinnedApp? Pin;
        public AppGroup? Group;
        public string Name = "";
        public FrameworkElement View = null!;
        public double Scale = 1, Target = 1;
        public double BaseCenter;   // centro en reposo, relativo al inicio de la fila
        public Shape? Dot;
        public Border? Badge;
        public Grid? Holder;
    }

    readonly DockController _c;
    readonly TaskTracker _tracker;
    bool Hud => Design.IsHud(_c.Settings);
    bool Mac => Design.IsCumbre(_c.Settings);
    bool Nexus => Design.IsNexus(_c.Settings);
    bool Mecha => Design.IsMecha(_c.Settings);
    /// <summary>En Cumbre el reloj, la bandeja y el estado van en la barra de menú (si está activa), como en Mac.</summary>
    bool ShowSystem => _c.Settings.DockShowSystem && !(Mac && _c.Settings.TopBarEnabled);
    readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
    readonly Canvas _overlay = new() { IsHitTestVisible = false };
    // Cumbre: superficie del Dock (tinte, velo y canto) con esquinas de curvatura continua y antialias
    readonly Grid _surface = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly System.Windows.Shapes.Path _sTint = new(), _sVeil = new(), _sRim = new() { StrokeThickness = 1 };
    // zona del ratón: toda la píldora (iconos, huecos y borde inferior), con fondo casi invisible
    readonly Border _rowHost = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
    };
    readonly Border _label = new() { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Padding = new Thickness(10, 4, 10, 5), Visibility = Visibility.Collapsed };
    readonly TextBlock _labelText = new() { FontSize = 12.5, Foreground = Brushes.White };
    readonly List<Item> _items = new();
    bool _animating;
    readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(90) };
    TimeSpan _lastFrame;
    double _baseRowW;           // ancho de la fila en reposo (sin lupa)
    double _mouseX = double.NaN;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };
    TextBlock? _clockText, _batteryText;
    IntPtr _h;
    double _lastPill;

    public DockIcons(DockController c, TaskTracker tracker)
    {
        _c = c;
        _tracker = tracker;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Title = "Azura Dock Icons";
        SetResourceReference(FontFamilyProperty, "Ui");

        RenderOptions.SetBitmapScalingMode(_row, BitmapScalingMode.HighQuality);
        _label.Child = _labelText;
        _label.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        _label.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        _label.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        _labelText.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _overlay.Children.Add(_label);
        var root = new Grid();
        _surface.Children.Add(_sTint);
        _surface.Children.Add(_sVeil);
        _surface.Children.Add(_sRim);
        root.Children.Add(_surface);
        _rowHost.Child = _row;
        root.Children.Add(_rowHost);
        root.Children.Add(_overlay);
        Content = root;

        // fondo casi invisible: los píxeles 100 % transparentes dejan pasar el ratón y, entre icono e icono,
        // el Dock creía que el ratón se había ido (los iconos encogían de golpe y volvían a crecer)
        MouseMove += (_, e) => { _leave.Stop(); Magnify(e.GetPosition(this).X); };
        MouseLeave += (_, _) => _leave.Start(); // un instante de gracia antes de encoger
        _leave.Tick += (_, _) =>
        {
            _leave.Stop();
            if (IsMouseOver) return;
            _mouseX = double.NaN;
            foreach (var i in _items) i.Target = 1;
            _label.Visibility = Visibility.Collapsed;
            StartAnim();
        };
        _clock.Tick += (_, _) => UpdateClock();
        _badges.Tick += async (_, _) => await UpdateBadges();
        Loaded += async (_, _) => { _badges.Start(); await UpdateBadges(); };
        Closed += (_, _) => _badges.Stop();
#if DEBUG
        if (Environment.GetEnvironmentVariable("AZURA_PRUEBA_LUPA") == "1") TestSweep();
#endif
        _row.LayoutUpdated += (_, _) => ReportPill();
        SourceInitialized += (_, _) =>
        {
            _h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(_h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            HwndSource.FromHwnd(_h)!.AddHook((IntPtr hw, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x0021) { handled = true; return (IntPtr)3; } // no robar el foco al hacer clic
                return IntPtr.Zero;
            });
        };
        ApplySettings();
    }

    public void ApplySettings()
    {
        var mon = _c.Monitor;
        double k = _c.Dpi;
        double mag = _c.Settings.DockMagnify ? _c.Settings.DockMagnifyPercent / 100.0 : 1;
        double head = _c.IconSize * (mag - 1) + 40;
        Width = mon.W / k; // se ajusta al ancho real del Dock en cuanto se mide la fila (FitWidth)
        Height = _c.PillHeight + _c.BottomMargin + head;
        Left = mon.Left / k;
        Top = (mon.Bottom + _c.SlidePx) / k - Height;
        _row.Margin = new Thickness(0);
        _rowHost.Padding = new Thickness(_c.Pad, 0, _c.Pad, _c.Pad);
        _rowHost.Margin = new Thickness(0, 0, 0, _c.BottomMargin);
        ApplySurface();
        if (ShowSystem) _clock.Start(); else _clock.Stop();
        Rebuild();
    }

    // ---------------------------------------------------------------- construcción
    /// <summary>
    /// Cambiaron las ventanas abiertas (foco, minimizar, abrir, cerrar). Si los íconos siguen siendo los mismos, solo
    /// se actualizan sus ventanas y su indicador, sin recrear nada: antes se reconstruía todo el dock en cada cambio
    /// de foco y los íconos perdían el aumento de la lupa con el puntero encima, se movían bajo el puntero y el clic
    /// siguiente caía en el vecino o en un hueco. Si cambia qué íconos hay, se reconstruye y la lupa se recupera.
    /// </summary>
    public void RefreshWindows()
    {
        var s = _c.Settings;
        var groups = _tracker.Groups.ToList();
        var plan = new List<(Kind Kind, PinnedApp? Pin, AppGroup? Group)>();
        foreach (var pin in s.Pinned.ToList())
        {
            var g = groups.FirstOrDefault(pin.Matches);
            if (g != null) groups.Remove(g);
            plan.Add((Kind.Pinned, pin, g));
        }
        if (s.DockShowRunning) foreach (var g in groups) plan.Add((Kind.Running, null, g));

        var cur = _items.Where(i => i.Kind is Kind.Pinned or Kind.Running).ToList();
        bool same = cur.Count == plan.Count && cur.Zip(plan).All(p =>
            p.First.Kind == p.Second.Kind && p.First.Pin == p.Second.Pin &&
            (p.First.Group == null) == (p.Second.Group == null) && p.First.Group?.Key == p.Second.Group?.Key);
        if (!same)
        {
            bool hovering = IsMouseOver && !double.IsNaN(_mouseX);
            Rebuild();
            // con el puntero encima, la lupa se recupera en cuanto la fila nueva está medida (sin salto bajo el puntero)
            if (hovering)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (IsMouseOver) Magnify(Mouse.GetPosition(this).X); });
            return;
        }
        foreach (var (it, p) in cur.Zip(plan))
        {
            it.Group = p.Group;
            UpdateDot(it);
        }
    }

    /// <summary>Indicador según el estado real: abierta (punto), al frente (pleno; Neo Fluent: píldora larga), todo minimizado (tenue).</summary>
    void UpdateDot(Item it)
    {
        if (it.Dot is not { } dot) return;
        var g = it.Group;
        dot.Opacity = g == null ? 0 : g.AllMinimized ? (Mac ? 0.45 : 0.3) : Mac || g.HasForeground ? 1 : 0.55;
        if (Hud && dot is Rectangle r) r.Width = g?.HasForeground == true ? 16 : 7;
        if (Nexus && dot is Rectangle n) n.Width = g?.HasForeground == true ? 18 : 6;
        if (Mecha && dot is Rectangle m)
        {
            // Mecha: tajo inclinado; la app activa, largo y rojo; las demás, corto y blanco frío
            bool fg = g?.HasForeground == true;
            m.Width = fg ? 18 : 7;
            m.Height = 3;
            m.Fill = new SolidColorBrush(fg ? Design.MechaAmber : Design.WithA(Design.MechaWhite, 0.75));
            m.RenderTransformOrigin = new Point(0.5, 0.5);
            m.RenderTransform = new SkewTransform(-40, 0);
        }
    }

    int _rebuilds;
    public void Rebuild()
    {
        _rebuilds++;
        var s = _c.Settings;
        _items.Clear();
        _row.Children.Clear();
        _baseRowW = 0; // volver a medir la fila nueva

        Add(new Item { Kind = Kind.Start, Name = "Inicio" });
        var groups = _tracker.Groups.ToList();
        foreach (var pin in s.Pinned.ToList())
        {
            var g = groups.FirstOrDefault(pin.Matches);
            if (g != null) groups.Remove(g);
            Add(new Item { Kind = Kind.Pinned, Pin = pin, Group = g, Name = pin.Name });
        }
        if (s.DockShowRunning && groups.Count > 0)
        {
            Add(new Item { Kind = Kind.Separator });
            foreach (var g in groups) Add(new Item { Kind = Kind.Running, Group = g, Name = g.Name });
        }
        Add(new Item { Kind = Kind.Separator });
        Add(new Item { Kind = Kind.Trash, Name = "Papelera" });
        if (ShowSystem)
        {
            Add(new Item { Kind = Kind.System, Name = "Configuración rápida y notificaciones" });
            Add(new Item { Kind = Kind.Tray, Name = "Bandeja del sistema" });
            UpdateClock();
        }
    }

    void Add(Item it)
    {
        int size = _c.IconSize;
        FrameworkElement view;
        if (it.Kind == Kind.Separator)
        {
            var sep = new Border { Width = 1, Height = size * 0.75, Margin = new Thickness(7, 0, 7, 8), VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)) };
            if (Mac)
            {
                // separador de Mac: línea fina y tenue, centrada en la altura de los íconos
                sep.Height = size * 0.82;
                sep.Margin = new Thickness(6, 0, 6, 6 + size * 0.09);
                sep.Background = new SolidColorBrush(_c.Settings.IsDarkNow() ? Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0, 0, 0));
            }
            if (Hud)
            {
                // separador Neo Fluent: línea fina y neutra que se desvanece en los extremos
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                var w = _c.Settings.IsDarkNow() ? Colors.White : Color.FromRgb(0x0A, 0x10, 0x24);
                g.GradientStops.Add(new GradientStop(Design.WithA(w, 0), 0));
                g.GradientStops.Add(new GradientStop(Design.WithA(w, 0.22), 0.5));
                g.GradientStops.Add(new GradientStop(Design.WithA(w, 0), 1));
                sep.Background = g;
                sep.Height = size * 0.7;
                sep.Margin = new Thickness(6, 0, 6, 8 + size * 0.1);
            }
            view = sep;
        }
        else if (it.Kind == Kind.System)
        {
            view = SystemView(size);
        }
        else
        {
            ImageSource? img = it.Kind switch
            {
                Kind.Pinned => Shell.Icon(it.Pin!.Target),
                Kind.Running => it.Group!.LaunchTarget is string t ? Shell.Icon(t) : null,
                Kind.Trash => Shell.Icon("::{645FF040-5081-101B-9F08-00AA002F954E}"),
                _ => null,
            };
            // íconos propios de Azura (apps de Windows) o logo en placa (apps de marca)
            img = it.Kind switch
            {
                Kind.Pinned => IconPack.ForApp(_c.Settings, it.Pin!.Aumid ?? it.Group?.Aumid, it.Pin.ExePath ?? it.Group?.ExePath, it.Pin.Target, img),
                Kind.Running => IconPack.ForApp(_c.Settings, it.Group!.Aumid, it.Group.ExePath, it.Group.LaunchTarget, img),
                Kind.Trash => IconPack.ForApp(_c.Settings, null, null, "::{645FF040-5081-101B-9F08-00AA002F954E}", img),
                _ => img,
            };
            FrameworkElement icon = img != null
                ? new Image { Source = img, Stretch = Stretch.Uniform }
                : it.Kind == Kind.Start
                    // Inicio: ícono «Apps» de Mac en Cumbre, el logo de Azura en Azura y el del paquete del tema en los demás
                    ? new Image { Source = Mac ? AppsIcon() : Hud || Nexus || Mecha || Design.IsIsla(_c.Settings) ? ThemeIcons.Get("\uF0E2", IconState.Normal) : new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/azura.png")) }
                    : it.Kind == Kind.Tray
                        ? Glyph("\uE70E", size * 0.42)   // flecha hacia arriba: mostrar bandeja
                        : Glyph("\uE71D", size * 0.5);
            // la calidad de escalado se hereda de la fila (alta en reposo, rápida al animar)
            if (it.Kind == Kind.Tray)
            {
                var tb = new Border { Child = icon, Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(size * 0.22) };
                if (Hud || Nexus || Mecha) { tb.BorderThickness = new Thickness(1); tb.SetResourceReference(Border.BorderBrushProperty, "CardBorder"); tb.Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)); }
                if (Nexus || Mecha) tb.CornerRadius = new CornerRadius(Mecha ? 2 : 3);
                icon = tb;
            }

            // indicador de app abierta: punto (Azura), píldora de Windows 11 en azul → violeta (Neo Fluent) o
            // segmento recto cian de 2 px (Cyan Nexus), más largo en la app activa
            Shape dot = Nexus || Mecha
                ? new Rectangle { Width = 6, Height = 2, Margin = new Thickness(0, 4, 0, 1), HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = true,
                                  Fill = new SolidColorBrush(Design.AccentColor(_c.Settings)) }
                : Hud
                ? new Rectangle { Width = it.Group?.HasForeground == true ? 16 : 7, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 3, 0, 1), HorizontalAlignment = HorizontalAlignment.Center,
                                  Fill = new LinearGradientBrush(Design.AccentColor(_c.Settings), Design.NeoViolet, 0) }
                : Mac
                    // Mac: punto pequeño y neutro (no del color de énfasis), igual para la app activa y las demás
                    ? new Ellipse { Width = 4, Height = 4, Fill = new SolidColorBrush(_c.Settings.IsDarkNow() ? Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xCC, 0x1D, 0x1D, 0x1F)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) }
                    : Design.IsIsla(_c.Settings)
                        // Isla: pequeña píldora lavanda
                        ? new Rectangle { Width = 10, Height = 4, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) }
                        // Azura: punto blanco con halo del color de énfasis
                        : new Ellipse { Width = 5, Height = 5, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0),
                                        Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Design.AccentColor(_c.Settings), BlurRadius = 8, ShadowDepth = 0, Opacity = 1 } };
            if (Design.IsIsla(_c.Settings)) dot.SetResourceReference(Shape.FillProperty, "Accent");
            it.Dot = dot;
            UpdateDot(it);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = Mac ? new Thickness(2.5, 0, 2.5, 0) : new Thickness(4, 0, 4, 0) };
            icon.Width = icon.Height = it.Kind == Kind.Tray ? size * 0.62 : size;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Bottom;
            // globo de notificaciones (arriba a la derecha) con la forma del tema
            var holder = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new TranslateTransform() };
            holder.Children.Add(icon);
            if (it.Kind is Kind.Pinned or Kind.Running)
            {
                it.Badge = BadgeView(size);
                holder.Children.Add(it.Badge);
            }
            it.Holder = holder;
            stack.Children.Add(holder);
            stack.Children.Add(dot);
            view = stack;
        }
        view.Tag = it;
        view.Cursor = it.Kind == Kind.Separator ? Cursors.Arrow : Cursors.Hand;
        view.Background(Brushes.Transparent);
        view.MouseLeftButtonUp += (s, e) => Click((Item)((FrameworkElement)s).Tag, e);
        view.MouseRightButtonUp += (s, e) => { Menu((Item)((FrameworkElement)s).Tag); e.Handled = true; };
        view.MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.Middle) NewInstance((Item)((FrameworkElement)s).Tag); };
        view.MouseEnter += (s, _) => { var i = (Item)((FrameworkElement)s).Tag; ShowLabel(i); MechaHover(i, true); };
        view.MouseLeave += (s, _) => MechaHover((Item)((FrameworkElement)s).Tag, false);
        it.View = view;
        _items.Add(it);
        _row.Children.Add(view);
    }

    /// <summary>Neo Mecha: al pasar el ratón, la cápsula emite una luz cian suave (no si está animando la apertura).</summary>
    void MechaHover(Item it, bool on)
    {
        if (!Mecha || it.Holder is not { } h || it.Kind == Kind.Separator) return;
        if (on && h.Effect == null)
            h.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Design.MechaCyan, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.55 };
        else if (!on && h.Effect is System.Windows.Media.Effects.DropShadowEffect { BlurRadius: 14 } && !h.Effect.HasAnimatedProperties)
            h.Effect = null;
    }

    // ---------------------------------------------------------------- globos, apertura
    readonly DispatcherTimer _badges = new() { Interval = TimeSpan.FromSeconds(10) };
    bool _badgeBusy, _badgesDenied;

    /// <summary>Globo de notificaciones con el estilo del tema (rojo de Mac, gema en Azura, placa de visor en HUD, lavanda en Isla).</summary>
    Border BadgeView(int size)
    {
        var s = _c.Settings;
        var accent = Design.AccentColor(s);
        var t = new TextBlock { FontSize = Math.Max(10, size * 0.22), FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
        double h = Math.Max(16, size * 0.36);
        var b = new Border
        {
            Child = t, MinWidth = h, Height = h, Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -h * 0.3, -h * 0.3, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.35 },
        };
        switch (s.Design)
        {
            case UiDesign.Hud:
                // Neo Fluent: píldora azul → violeta con borde fino de luz
                b.CornerRadius = new CornerRadius(h / 2);
                b.Background = new LinearGradientBrush(accent, Design.NeoViolet, 0);
                b.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255));
                b.BorderThickness = new Thickness(1);
                break;
            case UiDesign.Azura:
                b.CornerRadius = new CornerRadius(h / 2);
                b.Background = new LinearGradientBrush(Color.FromRgb(0xFF, 0x7A, 0x7A), Color.FromRgb(0xE0, 0x2A, 0x3A), 90);
                b.BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
                b.BorderThickness = new Thickness(1);
                break;
            case UiDesign.Nexus:
                // Cyan Nexus: placa recta de pizarra con borde cian y número en hielo
                b.CornerRadius = new CornerRadius(2);
                b.Background = new SolidColorBrush(Color.FromRgb(0x10, 0x1E, 0x2A));
                b.BorderBrush = new SolidColorBrush(accent);
                b.BorderThickness = new Thickness(1);
                t.Foreground = new SolidColorBrush(Design.NexusIce);
                b.Effect = null;
                break;
            case UiDesign.Mecha:
                // Neo Mecha: placa roja energética con esquinas mínimas (el aviso es el único rojo grande)
                b.CornerRadius = new CornerRadius(2);
                b.Background = new SolidColorBrush(Design.MechaAmber);
                b.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0x0B, 0x11, 0x18));
                b.BorderThickness = new Thickness(1);
                b.Effect = null;
                break;
            case UiDesign.Isla:
                b.CornerRadius = new CornerRadius(h / 2);
                b.Background = new SolidColorBrush(accent);
                t.Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x12, 0x1C));
                break;
            default:
                b.CornerRadius = new CornerRadius(h / 2);
                b.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30));
                break;
        }
        return b;
    }

    /// <summary>Cuenta las notificaciones de Windows de cada app del dock (cada 10 s, solo mientras el dock existe).</summary>
    async Task UpdateBadges()
    {
        if (_badgeBusy || _badgesDenied) return;
        _badgeBusy = true;
        try
        {
            var notes = await Notifications.GetAsync();
            if (notes == null) { _badgesDenied = true; _badges.Stop(); return; }
            var byApp = notes.Where(n => n.Aumid != null).GroupBy(n => n.Aumid!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var it in _items)
            {
                if (it.Badge == null) continue;
                string? id = it.Pin?.Aumid ?? it.Group?.Aumid;
                int n = id != null && byApp.TryGetValue(id, out var c) ? c : 0;
                ((TextBlock)it.Badge.Child).Text = n > 99 ? "99+" : n.ToString();
                it.Badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (Exception ex) { App.Log(ex); }
        finally { _badgeBusy = false; }
    }

    /// <summary>
    /// Al abrir una app: rebote (Cumbre e Isla), latido luminoso (HUD) o pulso de cristal (Azura), mientras arranca.
    /// </summary>
    void Launching(Item it)
    {
        if (it.Holder?.RenderTransform is not TranslateTransform tr) return;
        var s = _c.Settings;
        double hgt = _c.IconSize * (Design.IsIsla(s) ? 0.28 : Hud ? 0.18 : Nexus || Mecha ? 0.12 : 0.4); // Neo Fluent: salto corto, como Windows 11; Nexus: más corto aún
        var bounce = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(1.5) };
        foreach (var t0 in new[] { 0.0, 0.75 })
        {
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-hgt, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t0 + 0.3)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t0 + 0.6)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        }
        tr.BeginAnimation(TranslateTransform.YProperty, bounce);
        if (Design.IsCumbre(s) || Design.IsIsla(s)) return;
        // Azura: además, un pulso de brillo; Neo Fluent: una luz ambiental violeta suave
        it.Holder.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Hud ? Design.NeoViolet : Design.AccentColor(s), BlurRadius = 0, ShadowDepth = 0, Opacity = Hud ? 0.6 : Nexus || Mecha ? 0.45 : 0.9 };
        var glow = new DoubleAnimation(0, Hud ? 16 : Nexus || Mecha ? 10 : 22, TimeSpan.FromSeconds(0.6)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) };
        glow.Completed += (_, _) => it.Holder.Effect = null;
        it.Holder.Effect.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, glow);
    }

    static ImageSource? _appsIcon;

    /// <summary>Ícono "Apps" de Cumbre (abre el Inicio): squircle claro con una cuadrícula de puntos de colores.</summary>
    static ImageSource AppsIcon()
    {
        if (_appsIcon != null) return _appsIcon;
        // ficha de cristal líquido con nueve gotas de color, cada una con su brillo
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            var r = new Rect(6, 5, 88, 88);
            LiquidGlass.Body(dc, r, 24, Color.FromRgb(0x8E, 0x8C, 0xF0), 0.22, true);
            var colors = new[] { "#FF5F57", "#FEBC2E", "#28C840", "#0A84FF", "#BF5AF2", "#FF9F0A", "#64D2FF", "#FF375F", "#30D158" };
            for (int i = 0; i < 9; i++)
            {
                double x = 28 + (i % 3) * 22, y = 27 + (i / 3) * 22;
                var c = (Color)ColorConverter.ConvertFromString(colors[i]);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x50, (byte)(c.R * 0.5), (byte)(c.G * 0.5), (byte)(c.B * 0.5))), null, new Rect(x - 7.5, y - 6, 15, 15), 5, 5);
                dc.DrawRoundedRectangle(new LinearGradientBrush(LiquidGlass.Lighten(c, 0.3), c, 90), null, new Rect(x - 7.5, y - 7.5, 15, 15), 5, 5);
                dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0xA0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(x - 6, y - 6.5, 12, 6), 3, 3);
            }
            LiquidGlass.Finish(dc, r, 24, true);
        }
        var img = new DrawingImage(g);
        img.Freeze();
        return _appsIcon = img;
    }

    static BarSymbol Glyph(string g, double size) => new(g, size) { Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };

    FrameworkElement SystemView(int size)
    {
        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = "qs" };
        foreach (var g in new[] { "\uE701", "\uE767" }) icons.Children.Add(new BarSymbol(g, 15) { Foreground = Brushes.White, Margin = new Thickness(0, 0, 9, 0) });
        _netGlyph = (BarSymbol)icons.Children[0];
        _batSymbol = new BarSymbol { FontSize = 12, Level = 1, Foreground = Brushes.White, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
        icons.Children.Add(_batSymbol);
        _lastNetCheck = DateTime.MinValue;
        _batteryText = new TextBlock { FontSize = 12.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        icons.Children.Add(_batteryText);
        _clockText = new TextBlock { FontSize = 13, Foreground = Brushes.White, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), LineHeight = 16 };
        _clockText.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
        _batteryText.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icons);
        row.Children.Add(_clockText);
        return new Border
        {
            Child = row, Height = size * 0.86, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(4, 0, 4, 7),
            CornerRadius = new CornerRadius(size * 0.22), VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(Hud ? (byte)0x14 : (byte)0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(Hud ? 1 : 0),
        }.WithResource(Border.BorderBrushProperty, "CardBorder");
    }

    BarSymbol? _netGlyph, _batSymbol;
    DateTime _lastNetCheck;

    /// <summary>Ícono real de la conexión: cable, Wi-Fi según la señal, o sin conexión.</summary>
    void UpdateNetwork()
    {
        if (_netGlyph == null || (DateTime.Now - _lastNetCheck).TotalSeconds < 25) return;
        _lastNetCheck = DateTime.Now;
        var glyph = _netGlyph;
        Task.Run(Network.Get).ContinueWith(r =>
        {
            var (kind, name, q) = r.Result;
            glyph.Text = kind switch
            {
                NetKind.Ethernet => "\uE839",
                NetKind.Wifi => q >= 75 ? "\uE701" : q >= 50 ? "\uE874" : q >= 25 ? "\uE873" : "\uE872",
                _ => "\uEB55",
            };
            glyph.Opacity = kind == NetKind.None ? 0.5 : 1;
            glyph.ToolTip = kind switch { NetKind.Wifi => $"Wi-Fi: {name} ({q} %)", NetKind.Ethernet => "Conectado por cable", _ => "Sin conexión" };
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void UpdateClock()
    {
        UpdateNetwork();
        if (_clockText == null) return;
        var now = DateTime.Now;
        _clockText.Text = $"{now:HH:mm}\n{now:ddd d MMM}";
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        if (_batteryText != null)
        {
            bool hasBattery = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;
            _batteryText.Text = hasBattery ? $"{(int)(ps.BatteryLifePercent * 100)} %" : "";
            if (_batSymbol != null)
            {
                _batSymbol.Visibility = hasBattery ? Visibility.Visible : Visibility.Collapsed;
                _batSymbol.Level = ps.BatteryLifePercent;
                _batSymbol.Charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            }
        }
    }

    // ---------------------------------------------------------------- efecto lupa
    /// <summary>
    /// Lupa: se calcula sobre las posiciones en reposo (no sobre las ya ampliadas), así los iconos
    /// no "tiemblan" al crecer. x va en coordenadas de la ventana.
    /// </summary>
    void Magnify(double x)
    {
        if (!_c.Settings.DockMagnify || _baseRowW <= 0) return;
        _mouseX = x;
        double mag = _c.Settings.DockMagnifyPercent / 100.0;
        double range = _c.IconSize * 2.8; // campana ancha: los vecinos crecen de forma gradual
        double rowLeft = (ActualWidth - _baseRowW) / 2;
        foreach (var it in _items)
        {
            if (it.Kind is Kind.Separator or Kind.System) { it.Target = 1; continue; }
            double d = Math.Abs(x - (rowLeft + it.BaseCenter)) / range;
            double c = d >= 1 ? 0 : (Math.Cos(d * Math.PI) + 1) / 2; // campana suave, sin escalones en los extremos
            it.Target = 1 + (mag - 1) * c;
        }
        StartAnim();
    }

#if DEBUG
    /// <summary>Prueba interna: recorre la fila como si pasara el ratón y anota cada cuadro.</summary>
    void TestSweep()
    {
        var log = new System.Text.StringBuilder();
        var sw = Stopwatch.StartNew();
        double last = 0;
        EventHandler rec = (_, _) => { double n = sw.Elapsed.TotalMilliseconds; log.AppendLine($"{n:F1}\t{n - last:F1}"); last = n; };
        var tm = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        int step = 0;
        tm.Tick += (_, _) =>
        {
            if (step == 0) { CompositionTarget.Rendering += rec; sw.Restart(); }
            double rowLeft = (ActualWidth - _baseRowW) / 2;
            if (step < 90) Magnify(rowLeft + _baseRowW * (0.05 + 0.75 * step / 89.0));
            else if (step == 90) { _mouseX = double.NaN; foreach (var i in _items) i.Target = 1; StartAnim(); }
            else if (step > 130)
            {
                tm.Stop(); CompositionTarget.Rendering -= rec;
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "azura_lupa.txt"), log.ToString());
            }
            step++;
        };
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        wait.Tick += (_, _) => { wait.Stop(); tm.Start(); };
        wait.Start();
    }
#endif

    void StartAnim()
    {
        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        // durante la animación, reescalado rápido; en reposo, alta calidad
        RenderOptions.SetBitmapScalingMode(_row, BitmapScalingMode.LowQuality);
        CompositionTarget.Rendering += OnFrame;
    }

    /// <summary>Un paso por cada refresco de pantalla; suavizado según el tiempo real (igual en cualquier equipo).</summary>
    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        double dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;
        double a = 1 - Math.Exp(-dt / 0.11); // ~110 ms de respuesta: suave, sin sentirse lenta
        bool moving = false;
        foreach (var it in _items)
        {
            double diff = it.Target - it.Scale;
            if (Math.Abs(diff) < 0.002) { if (it.Scale != it.Target) { it.Scale = it.Target; SetSize(it); } continue; }
            it.Scale += diff * a;
            SetSize(it);
            moving = true;
        }
        if (!moving)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
            RenderOptions.SetBitmapScalingMode(_row, BitmapScalingMode.HighQuality);
        }
    }

    void SetSize(Item it)
    {
        if (it.View is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is FrameworkElement icon)
        {
            double baseSize = it.Kind == Kind.Tray ? _c.IconSize * 0.62 : _c.IconSize;
            icon.Width = icon.Height = Math.Round(baseSize * it.Scale * 4) / 4;
        }
    }

    /// <summary>En reposo: guarda las posiciones base y ajusta la ventana al ancho del Dock (menos que redibujar).</summary>
    void MeasureBase()
    {
        if (_animating || _items.Any(i => i.Scale != 1)) return;
        double w = _row.ActualWidth;
        if (w <= 0) return;
        foreach (var it in _items)
            it.BaseCenter = it.View.TranslatePoint(new Point(it.View.ActualWidth / 2, 0), _row).X;
        _baseRowW = w;
        double mag = _c.Settings.DockMagnify ? _c.Settings.DockMagnifyPercent / 100.0 : 1;
        double k = _c.Dpi;
        var mon = _c.Monitor;
        double want = Math.Min(mon.W / k, w + _c.IconSize * (mag - 1) * 3 + 260); // espacio para la lupa y la etiqueta
        double left = mon.Left / k + (mon.W / k - want) / 2;
        // siempre centrada bajo la píldora (también tras reconstruir el dock por un cambio de diseño)
        if (Math.Abs(want - Width) > 1) Width = want;
        if (Math.Abs(left - Left) > 1) Left = left;
    }

    void ShowLabel(Item it)
    {
        if (it.Kind is Kind.Separator) return;
        string text = it.Group is { Windows.Count: > 1 } g ? $"{it.Name}  ·  {g.Windows.Count} ventanas" : it.Name;
        if (string.IsNullOrEmpty(text)) return;
        _labelText.Text = text;
        _label.Visibility = Visibility.Visible;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var p = it.View.TranslatePoint(new Point(it.View.ActualWidth / 2, 0), this);
        double mag = _c.Settings.DockMagnify ? _c.Settings.DockMagnifyPercent / 100.0 : 1;
        Canvas.SetLeft(_label, p.X - _label.DesiredSize.Width / 2);
        Canvas.SetTop(_label, Height - _c.BottomMargin - _c.PillHeight - _c.IconSize * (mag - 1) - _label.DesiredSize.Height - 6);
    }

    /// <summary>Vuelve a colocar la píldora de vidrio aunque su ancho no haya cambiado (cambió la escala o la pantalla).</summary>
    public void ReplacePill() { _lastPill = 0; ReportPill(); }

    void ReportPill()
    {
        MeasureBase();
        double w = _row.ActualWidth;
        if (w <= 0) return;
        // con la lupa activa la fila crece: la píldora acompaña ese ancho (como en Mac)
        double pill = Math.Round(Math.Max(w, 80) + _c.Pad * 2);
        if (Math.Abs(pill - _lastPill) < 1) return;
        _lastPill = pill;
        _c.PillChanged(pill);
        ShapeSurface(pill);
    }

    /// <summary>Colores de la superficie de Cumbre según el modo (el tinte sigue el recurso del tema).</summary>
    void ApplySurface()
    {
        if (!Mac) { _surface.Visibility = Visibility.Collapsed; return; }
        bool dark = ((App)Application.Current).DarkNow;
        var (rim, veil) = DockGlass.MacGlass(dark);
        _sTint.SetResourceReference(Shape.FillProperty, "DockTint");
        _sVeil.Fill = veil;
        _sRim.Stroke = rim;
        _surface.Margin = new Thickness(0, 0, 0, _c.BottomMargin);
        _surface.Height = _c.PillHeight;
        _surface.Visibility = Visibility.Visible;
        if (_lastPill > 0) ShapeSurface(_lastPill);
    }

    void ShapeSurface(double w)
    {
        if (!Mac) return;
        double h = _c.PillHeight, r = _c.MacRadius;
        _surface.Width = w;
        var body = Squircle(new Rect(0, 0, w, h), r);
        _sTint.Data = body;
        _sVeil.Data = body;
        _sRim.Data = Squircle(new Rect(0.5, 0.5, w - 1, h - 1), r - 0.5); // trazo de 1 px justo por dentro del borde
    }

    /// <summary>
    /// Rectángulo con esquinas de curvatura continua (la curva entra poco a poco en el lado recto, sin el
    /// "codo" de un arco circular). Tres curvas de Bézier por esquina, simétricas.
    /// </summary>
    internal static Geometry Squircle(Rect b, double r)
    {
        r = Math.Max(0, Math.Min(r, Math.Min(b.Width, b.Height) / 3.06));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            // puntos de una esquina en coordenadas locales (u a lo largo del lado, v hacia dentro), esquina arriba-derecha
            void Corner(Func<double, double, Point> P)
            {
                c.LineTo(P(1.52866483 * r, 0), true, true);
                c.BezierTo(P(1.08849323 * r, 0), P(0.86840689 * r, 0), P(0.63149399 * r, 0.07491100 * r), true, true);
                c.BezierTo(P(0.37282392 * r, 0.16905899 * r), P(0.16905899 * r, 0.37282392 * r), P(0.07491100 * r, 0.63149399 * r), true, true);
                c.BezierTo(P(0, 0.86840689 * r), P(0, 1.08849323 * r), P(0, 1.52866483 * r), true, true);
            }
            c.BeginFigure(new Point(b.Left + 1.52866483 * r, b.Top), true, true);
            Corner((u, v) => new Point(b.Right - u, b.Top + v));      // arriba-derecha
            Corner((u, v) => new Point(b.Right - v, b.Bottom - u));   // abajo-derecha
            Corner((u, v) => new Point(b.Left + u, b.Bottom - v));    // abajo-izquierda
            Corner((u, v) => new Point(b.Left + v, b.Top + u));       // arriba-izquierda
        }
        g.Freeze();
        return g;
    }

    // ---------------------------------------------------------------- clics y menús
    void Click(Item it, MouseButtonEventArgs e)
    {
        switch (it.Kind)
        {
            case Kind.Start: ((App)Application.Current).ToggleStart(); break;
            case Kind.Trash: Shell.Launch("shell:RecycleBinFolder"); break;
            case Kind.Tray: _c.PeekTray(); break;
            case Kind.System:
                var src = e.OriginalSource as DependencyObject;
                bool onClock = src != null && IsDescendant(src, _clockText);
                if (onClock) NotifyPanel.Toggle(below: false); else QuickPanel.Toggle(below: false);
                break;
            case Kind.Pinned or Kind.Running:
                AppClick(it);
                break;
        }
    }

    /// <summary>
    /// Clic en una app. Se decide con el estado REAL de sus ventanas en este instante (se vuelven a leer, no se usa
    /// lo que el dock dibujó hace un momento), y se actúa sobre las ventanas de Windows:
    ///  · cerrada → se abre (y no se vuelve a abrir mientras carga);
    ///  · abierta pero detrás de otra o sin el foco → su ventana más reciente pasa al frente;
    ///  · todas minimizadas → se restaura la más reciente;
    ///  · al frente con una sola ventana a la vista → se minimiza;
    ///  · al frente con varias ventanas → cada clic pasa a la siguiente (también las minimizadas); minimizarlas
    ///    todas está en el menú del ícono.
    /// </summary>
#if DEBUG
    Item? TestFind(string name) => _items.FirstOrDefault(i => i.Kind is Kind.Pinned or Kind.Running &&
        ((i.Group?.ExePath ?? i.Pin?.Target ?? "").Contains(name, StringComparison.OrdinalIgnoreCase) || i.Name.Contains(name, StringComparison.OrdinalIgnoreCase)));
    public void TestClick(string name) { if (TestFind(name) is { } it) AppClick(it); }
    public string TestState() => $"reconstrucciones={_rebuilds}\n" + string.Join("\n", _items.Where(i => i.Kind is Kind.Pinned or Kind.Running).Select(i =>
        $"{i.Name}|{(i.Group == null ? "cerrada" : string.Join(",", i.Group.Windows.Select(w => $"{w.Handle.ToInt64():x}{(w.Minimized ? "m" : "")}")))}|fg={i.Group?.HasForeground}|punto={i.Dot?.Opacity:0.##}"));
#endif

    void AppClick(Item it)
    {
        var key = ClickKey(it);
        var now = DateTime.Now;
        _tracker.Refresh(deferNotify: true);
        var g = it.Pin != null ? _tracker.Groups.FirstOrDefault(it.Pin.Matches)
                               : it.Group != null ? _tracker.Find(it.Group.Key) : null;
        if (g == null || g.Windows.Count == 0)
        {
            if (it.Pin == null) return; // app sin fijar que ya se cerró: el ícono se va con la reconstrucción
            // recién lanzada y aún sin ventana: no se abre otra copia; solo se repite el salto
            if (_launched.TryGetValue(key, out var at) && now - at < TimeSpan.FromSeconds(8)) { Launching(it); return; }
            _launched[key] = now;
            Shell.Launch(it.Pin.Target);
            Launching(it);
            return;
        }
        _launched.Remove(key);

        var wins = g.Windows; // en orden de pila de Windows: la primera es la más reciente
        var fg = TaskTracker.RootOwner(Native.GetForegroundWindow());
        int idx = wins.FindIndex(w => w.Handle == fg);
        // una orden anterior sobre esta app todavía se está animando (restaurar o minimizar): este clic no la duplica
        if (wins.Any(w => WindowAnimations.Current?.Busy(w.Handle) == true)) return;

        if (idx >= 0 && !wins[idx].Minimized)
        {
            // al frente. Un clic justo después de que la app pasara al frente (doble clic, o la app terminó de
            // abrirse bajo el puntero) no la esconde: el usuario aún no la vio.
            if (now - _tracker.ForegroundSince < TimeSpan.FromMilliseconds(450)) return;
            if (wins.Count == 1) Shell.Minimize(wins[0].Handle);
            else Shell.Activate(wins[^1].Handle); // la del fondo de la pila: recorre todas sin repetir
        }
        else
        {
            var visible = wins.FirstOrDefault(w => !w.Minimized);
            Shell.Activate((visible ?? wins[0]).Handle);
        }
    }

    static bool IsDescendant(DependencyObject child, DependencyObject? parent)
    {
        for (var d = child; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == parent) return true;
        return false;
    }

    void NewInstance(Item it)
    {
        var t = it.Pin?.Target ?? it.Group?.LaunchTarget;
        if (t != null) Shell.Launch(t);
    }

    void Menu(Item it)
    {
        if (it.Kind is Kind.Separator) return;
        var m = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Top, PlacementTarget = it.View };
        MenuItem Mi(string text, Action a, string? glyph = null)
        {
            var mi = new MenuItem { Header = text };
            if (glyph != null) mi.Icon = new ThemeIcon(glyph, 18);
            mi.Click += (_, _) => a();
            return mi;
        }

        // ventanas reales en este momento (no las de la última vez que se dibujó el dock)
        _tracker.Refresh(deferNotify: true);
        var grp = it.Pin != null ? _tracker.Groups.FirstOrDefault(it.Pin.Matches) : it.Group != null ? _tracker.Find(it.Group.Key) : null;
        if (grp != null)
        {
            foreach (var w in grp.Windows)
            {
                var title = w.Title.Length > 60 ? w.Title[..57] + "…" : w.Title;
                m.Items.Add(Mi(title, () => Shell.Activate(w.Handle)));
            }
            var open = grp.Windows.Where(w => !w.Minimized).Select(w => w.Handle).ToList();
            if (open.Count > 0)
                m.Items.Add(Mi(open.Count > 1 ? "Minimizar todas" : "Minimizar", () => { foreach (var h in open) Shell.Minimize(h); }, "\uE921"));
            m.Items.Add(new Separator());
        }

        var target = it.Pin?.Target ?? it.Group?.LaunchTarget;
        if (it.Kind is Kind.Pinned or Kind.Running && target != null)
            m.Items.Add(Mi("Abrir nueva ventana", () => Shell.Launch(target), "\uE8A7"));

        var s = _c.Settings;
        if (it.Kind == Kind.Pinned)
        {
            int i = s.Pinned.IndexOf(it.Pin!);
            if (i > 0) m.Items.Add(Mi("Mover a la izquierda", () => { s.Pinned.RemoveAt(i); s.Pinned.Insert(i - 1, it.Pin!); _c.SavePins(); Rebuild(); }, "\uE76B"));
            if (i < s.Pinned.Count - 1) m.Items.Add(Mi("Mover a la derecha", () => { s.Pinned.RemoveAt(i); s.Pinned.Insert(i + 1, it.Pin!); _c.SavePins(); Rebuild(); }, "\uE76C"));
            m.Items.Add(Mi("Quitar del dock", () => { s.Pinned.Remove(it.Pin!); _c.SavePins(); Rebuild(); }, "\uE77A"));
        }
        else if (it.Kind == Kind.Running && it.Group?.LaunchTarget is string lt)
        {
            m.Items.Add(Mi("Fijar en el dock", () =>
            {
                s.Pinned.Add(new PinnedApp { Target = lt, Name = it.Group.Name, Aumid = it.Group.Aumid, ExePath = it.Group.ExePath });
                _c.SavePins();
                Rebuild();
            }, "\uE718"));
        }
        if (it.Group != null)
            m.Items.Add(Mi(it.Group.Windows.Count > 1 ? "Cerrar todas las ventanas" : "Cerrar ventana",
                           () => { foreach (var w in it.Group.Windows) Shell.Close(w.Handle); }, "\uE8BB"));
        if (it.Kind == Kind.Start)
            m.Items.Add(Mi("Ajustes de Azura Shell", () => ((App)Application.Current).OpenSettings("Dock"), "\uE713"));
        if (m.Items.Count == 0) return;
        if (m.Items[^1] is Separator) m.Items.RemoveAt(m.Items.Count - 1);
        _menus++;
        m.Closed += (_, _) => _menus--;
        m.IsOpen = true;
    }
}

internal static class FrameworkElementExt
{
    /// <summary>Da fondo transparente (no nulo) para que toda el área del ícono reciba clics.</summary>
    public static void Background(this FrameworkElement e, Brush b)
    {
        switch (e)
        {
            case Panel p: p.Background = b; break;
            case Border bd when bd.Background == null: bd.Background = b; break;
        }
    }

    /// <summary>Asigna una propiedad desde un recurso dinámico y devuelve el mismo elemento.</summary>
    public static T WithResource<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement
    {
        e.SetResourceReference(p, key);
        return e;
    }
}
