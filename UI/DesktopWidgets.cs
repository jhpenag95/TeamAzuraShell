using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AzuraShell.Core;
using Path = System.Windows.Shapes.Path;

namespace AzuraShell.UI;

/// <summary>
/// Sistema de medidas de los widgets. Una rejilla común (módulo de 158 + separación de 14 DIP) da tres tamaños:
/// pequeño 158×158, mediano 330×158 y grande 330×330, con el mismo margen interior (16) y tipografía
/// proporcional al tamaño. Al ser DIP, Windows los escala igual en cualquier resolución y escala de pantalla.
/// </summary>
internal static class WidgetMetrics
{
    public const double Unit = 158, Gap = 14, Pad = 16, Margin = 20, Grid = 8;

    public static Size Of(WidgetSize s) => s switch
    {
        WidgetSize.Pequeño => new Size(Unit, Unit),
        WidgetSize.Mediano => new Size(Unit * 2 + Gap, Unit),
        _ => new Size(Unit * 2 + Gap, Unit * 2 + Gap),
    };

    public static Size Inner(WidgetSize s) { var o = Of(s); return new Size(o.Width - Pad * 2, o.Height - Pad * 2); }

    /// <summary>Tamaños que tienen sentido para cada contenido.</summary>
    public static WidgetSize[] Supported(WidgetKind k) => k switch
    {
        WidgetKind.RelojDigital or WidgetKind.Bateria => new[] { WidgetSize.Pequeño, WidgetSize.Mediano },
        WidgetKind.Info => new[] { WidgetSize.Mediano, WidgetSize.Grande },
        _ => new[] { WidgetSize.Pequeño, WidgetSize.Mediano, WidgetSize.Grande },
    };

    public static WidgetSize Default(WidgetKind k) => k switch
    {
        WidgetKind.Reloj or WidgetKind.Bateria => WidgetSize.Pequeño,
        _ => WidgetSize.Mediano,
    };

    public static WidgetSize Get(WidgetConfig c)
    {
        var s = c.Size ?? Default(c.Kind);
        return Supported(c.Kind).Contains(s) ? s : Default(c.Kind);
    }

    public static string Name(WidgetSize s) => s switch { WidgetSize.Pequeño => "Pequeño", WidgetSize.Mediano => "Mediano", _ => "Grande" };

    /// <summary>Cifra principal según el tamaño.</summary>
    public static double Hero(WidgetSize s) => s switch { WidgetSize.Pequeño => 36, WidgetSize.Mediano => 40, _ => 46 };
}

/// <summary>
/// Widgets de escritorio: ventanas transparentes, sin barra de tareas ni Alt+Tab, siempre en la capa más baja
/// (detrás de todas las ventanas, sobre el fondo). Arrastrables con alineación opcional, tamaño normalizado y
/// posición guardada. Un solo temporizador de 1 s para todos; las mediciones lentas se hacen cada varios ticks.
/// </summary>
internal sealed class DesktopWidgets
{
    readonly App _app;
    readonly List<WidgetWindow> _windows = new();
    readonly DispatcherTimer _timer;
    readonly DispatcherTimer _saveSoon;
    int _tick;
    internal readonly Queue<double> CpuHistory = new();
    internal (Brush Bg, Brush Edge, double Radius, bool Dark) Look;

    public DesktopWidgets(App app)
    {
        _app = app;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _saveSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveSoon.Tick += (_, _) => { _saveSoon.Stop(); _app.Settings.Save(); };
        Weather.Changed += () => _app.Dispatcher.BeginInvoke(() => { foreach (var w in _windows) w.Refresh(WidgetTick.Weather); });
        // otra resolución, escala o pantalla: los widgets que queden fuera vuelven al área visible
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => _app.Dispatcher.BeginInvoke(() => { foreach (var w in _windows) w.KeepOnScreen(); }, DispatcherPriority.Background);
        // la barra superior o el dock reservan espacio después de crear los widgets: ninguno debe quedar debajo
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea))
                _app.Dispatcher.BeginInvoke(OnWorkArea, DispatcherPriority.Background);
        };
        // otro fondo de pantalla: los widgets que se adaptan a él vuelven a medirlo (con una pausa: Windows termina de
        // escribir la imagen después de avisar)
        _wallSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _wallSoon.Tick += (_, _) => { _wallSoon.Stop(); foreach (var w in _windows) if (w.Frameless) w.Refresh(WidgetTick.Wallpaper); };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop)
                _app.Dispatcher.BeginInvoke(() => { _wallSoon.Stop(); _wallSoon.Start(); });
        };
    }

    readonly DispatcherTimer _wallSoon;

    internal Settings S => _app.Settings;

    /// <summary>
    /// Cambió el área de trabajo. Los widgets que se colocaron solos hace poco (al arrancar, antes de que la barra
    /// superior o el dock reservaran su espacio) se vuelven a ordenar; los que movió el usuario solo se meten dentro.
    /// </summary>
    void OnWorkArea()
    {
        var fresh = _windows.Where(w => w.AutoPlacedAt is DateTime t && DateTime.Now - t < TimeSpan.FromMinutes(1)).ToList();
        foreach (var w in fresh) w.Left = -32000;
        foreach (var w in fresh) w.PlaceDefault();
        foreach (var w in _windows.Except(fresh)) w.KeepInWorkArea(save: true);
    }
    public bool Running => _windows.Count > 0;

    /// <summary>Sincroniza las ventanas con la configuración (crea, cierra y reestiliza).</summary>
    public void Apply()
    {
        bool want = S.ThemeActive && S.WidgetsEnabled;
        if (!S.WidgetsGrid2)
        {
            // una sola vez: las posiciones antiguas eran para otros tamaños; se ordenan de nuevo en la rejilla
            foreach (var c in S.Widgets) { c.X = c.Y = null; c.Scale = 1; }
            S.WidgetsGrid2 = true;
            S.Save();
        }
        var cfgs = want ? S.Widgets : new List<WidgetConfig>();
        if (want && cfgs.Any(c => c.Kind == WidgetKind.Clima)) _ = Weather.Refresh(S); // la caché se lee antes de dibujar
        foreach (var w in _windows.Where(w => !cfgs.Contains(w.Config)).ToList()) { _windows.Remove(w); w.Close(); }
        foreach (var c in cfgs.Where(c => _windows.All(w => w.Config != c)).ToList())
        {
            var w = new WidgetWindow(this, c);
            _windows.Add(w);
            w.Show();
        }
        Restyle();
        if (_windows.Count > 0)
        {
            if (!_timer.IsEnabled) { _timer.Start(); SysMetrics.Cpu(); }
        }
        else _timer.Stop();
    }

    /// <summary>Vidrio del tema y del modo actuales (paleta, borde y radio centralizados en los recursos del tema).</summary>
    public void Restyle()
    {
        var app = Application.Current.Resources;
        var menu = (app["MenuBg"] as SolidColorBrush)?.Color ?? Color.FromRgb(0x1C, 0x1C, 0x1E);
        var text = (app["Text"] as SolidColorBrush)?.Color ?? Colors.White;
        bool dark = text.R + text.G + text.B > 384;
        byte a = (byte)Math.Round(255 * Math.Clamp(S.WidgetOpacity, 0.15, 1.0));
        var top = Color.FromArgb(a, menu.R, menu.G, menu.B);
        var bottom = Color.FromArgb(a, (byte)(menu.R * 0.9), (byte)(menu.G * 0.9), (byte)(menu.B * 0.9));
        if (Design.IsMecha(S))
        {
            // Neo Mecha: panel de control de grafito que baja a obsidiana
            top = Color.FromArgb(a, Design.MechaGraphite.R, Design.MechaGraphite.G, Design.MechaGraphite.B);
            bottom = Color.FromArgb(a, Design.MechaObsidian.R, Design.MechaObsidian.G, Design.MechaObsidian.B);
        }
        else if (Design.IsNexus(S))
        {
            // Cyan Nexus: cristal ahumado de pizarra que baja a obsidiana
            top = Color.FromArgb(a, Design.NexusSlate.R, Design.NexusSlate.G, Design.NexusSlate.B);
            bottom = Color.FromArgb(a, Design.NexusAbyss.R, Design.NexusAbyss.G, Design.NexusAbyss.B);
        }
        var bg = new LinearGradientBrush(top, bottom, 90);
        bg.Freeze();
        var edge = app["GlassEdge"] as Brush ?? Brushes.Transparent;
        double radius = Design.IsMecha(S) ? 0 : Design.IsNexus(S) ? 6 : Design.IsHud(S) ? 12 : Design.IsIsla(S) ? 26 : Design.IsCumbre(S) ? 22 : 18;
        Look = (bg, edge, radius, dark);
        foreach (var w in _windows) w.Restyle();
    }

    void Tick()
    {
        _tick++;
        var what = WidgetTick.Second;
        if (_tick % 2 == 0) what |= WidgetTick.Metrics;
        if (_tick % 10 == 0) what |= WidgetTick.Battery;
        if (_tick % 60 == 0) what |= WidgetTick.Minute;
        if (_tick % 60 == 0 && S.Widgets.Any(c => c.Kind == WidgetKind.Clima)) Weather.Tick(S);
        if (what.HasFlag(WidgetTick.Metrics) && _windows.Any(w => w.Config.Kind == WidgetKind.Sistema))
        {
            Metrics = (SysMetrics.Cpu(), SysMetrics.Ram().Pct);
            CpuHistory.Enqueue(Metrics.Cpu);
            while (CpuHistory.Count > 45) CpuHistory.Dequeue();
        }
        foreach (var w in _windows) w.Refresh(what);
    }

    public (double Cpu, double Ram) Metrics { get; private set; }

    public void Changed() { _saveSoon.Stop(); _saveSoon.Start(); }

    public void Remove(WidgetConfig c)
    {
        S.Widgets.Remove(c);
        _app.Settings.Save();
        Apply();
        _app.RefreshPanelWidgets();
    }

    public void OpenSettings() => _app.ShowPanel("widgets");

    public bool Locked => S.WidgetsLocked;

    public void SetLocked(bool v) { S.WidgetsLocked = v; _app.Settings.Save(); _app.RefreshPanelWidgets(); }
    public void SetSnap(bool v) { S.WidgetsSnap = v; _app.Settings.Save(); _app.RefreshPanelWidgets(); }

    /// <summary>Tamaños originales y colocación inicial para todos.</summary>
    public void ResetPositions()
    {
        foreach (var c in S.Widgets) { c.X = c.Y = null; c.Scale = 1; c.Size = null; }
        S.Save();
        foreach (var w in _windows.ToList()) { _windows.Remove(w); w.Close(); }
        Apply();
    }

    /// <summary>Rectángulos de las tarjetas de los demás widgets (para alinear y no encimar).</summary>
    public List<Rect> Cards(WidgetWindow? except) =>
        _windows.Where(w => w != except && w.IsLoaded && w.Left > -30000).Select(w => w.CardRect).ToList();

    /// <summary>Posición inicial libre: columnas desde la derecha del área de trabajo, sobre la rejilla.</summary>
    public Point DefaultSpot(WidgetWindow me, Size card)
    {
        var wa = SystemParameters.WorkArea;
        var placed = Cards(me);
        double colW = WidgetMetrics.Of(WidgetSize.Grande).Width;
        for (double right = wa.Right - WidgetMetrics.Margin; right - card.Width > wa.Left; right -= colW + WidgetMetrics.Gap)
        {
            double x = right - card.Width, y = wa.Top + WidgetMetrics.Margin;
            bool moved = true;
            while (moved)
            {
                moved = false;
                foreach (var r in placed)
                    if (r.IntersectsWith(new Rect(x, y, card.Width, card.Height))) { y = r.Bottom + WidgetMetrics.Gap; moved = true; }
            }
            if (y + card.Height <= wa.Bottom - WidgetMetrics.Margin) return new Point(x, y);
        }
        return new Point(wa.Left + 40, wa.Top + 40);
    }

#if DEBUG
    /// <summary>Pruebas: guarda cada widget como PNG (aunque esté tapado por otras ventanas).</summary>
    public void CaptureForTests(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        foreach (var w in _windows)
        {
            if (w.Content is not FrameworkElement fe || fe.ActualWidth < 1) continue;
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth + 1, (int)w.ActualHeight + 1, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(fe);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var f = System.IO.File.Create(System.IO.Path.Combine(dir, $"{w.Config.Kind}-{WidgetMetrics.Get(w.Config)}.png"));
            enc.Save(f);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "pos.txt"), $"{w.Config.Kind} {w.Left:0},{w.Top:0} {w.CardRect.Width:0}x{w.CardRect.Height:0}\n");
        }
    }

    /// <summary>Pruebas: pone todos los widgets en un tamaño (si lo admiten) sin tocar el ratón.</summary>
    public void TestSize(WidgetSize s) { foreach (var w in _windows) if (WidgetMetrics.Supported(w.Config.Kind).Contains(s)) w.SetSize(s); }
#else
    public void CaptureForTests(string dir) { }
#endif

    public void CloseAll()
    {
        _timer.Stop();
        foreach (var w in _windows) w.Close();
        _windows.Clear();
    }
}

[Flags]
internal enum WidgetTick { Second = 1, Metrics = 2, Battery = 4, Minute = 8, Weather = 16, Style = 32, Wallpaper = 64 }

/// <summary>Ventana de un widget.</summary>
internal sealed class WidgetWindow : Window
{
    public readonly WidgetConfig Config;
    readonly DesktopWidgets _host;
    readonly Border _card;
    readonly Border _grip;
    WidgetContent _content = null!;
    static readonly CultureInfo Es = new("es-ES");
    const double ShadowL = 14, ShadowT = 10; // margen de la sombra alrededor de la tarjeta
    readonly System.Windows.Media.Effects.DropShadowEffect _cardShadow = new() { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.28, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
    /// <summary>Fondo invisible (alfa 1/255) de los widgets sin tarjeta: no se ve, pero se puede arrastrar desde cualquier punto.</summary>
    static readonly Brush HitBrush = MakeHit();
    static Brush MakeHit() { var b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); b.Freeze(); return b; }
    internal bool Frameless => _content?.Frameless == true;

    public WidgetWindow(DesktopWidgets host, WidgetConfig cfg)
    {
        _host = host;
        Config = cfg;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Azura · widget";
        SetResourceReference(FontFamilyProperty, "Ui");
        SetResourceReference(ForegroundProperty, "Text");

        _card = new Border { Padding = new Thickness(WidgetMetrics.Pad), BorderThickness = new Thickness(1) };
        _card.Effect = _cardShadow;
        _grip = new Border
        {
            Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3), Background = Brushes.Transparent, Cursor = Cursors.SizeNWSE, Opacity = 0,
            Child = new TextBlock { Text = "\uE740", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 },
            ToolTip = "Arrastra para cambiar el tamaño (pequeño, mediano o grande)",
        };
        _grip.Child.SetValue(TextBlock.FontFamilyProperty, Application.Current.FindResource("Icons"));
        var root = new System.Windows.Controls.Grid { Margin = new Thickness(ShadowL, ShadowT, ShadowL, 18) };
        root.Children.Add(_card);
        root.Children.Add(_grip);
        Content = root;
        BuildContent();

        _card.MouseLeftButtonDown += Card_Down;
        MouseEnter += (_, _) => _grip.Opacity = _host.Locked ? 0 : 1;
        MouseLeave += (_, _) => _grip.Opacity = 0;
        _grip.MouseLeftButtonDown += Grip_Down;
        _grip.MouseLeftButtonUp += Grip_Up;
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || _host.Locked) return;
            if (Frameless) SetScale(Config.Scale * (e.Delta > 0 ? 1.08 : 1 / 1.08));
            else StepSize(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        };
        ContextMenu = BuildMenu();
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            if (Config.X is not double x0 || Config.Y is not double y0 || !OnScreen(x0, y0)) PlaceDefault();
            Left = Config.X ?? 0; Top = Config.Y ?? 0;
            KeepInWorkArea(save: true);
            Refresh(WidgetTick.Second | WidgetTick.Metrics | WidgetTick.Battery | WidgetTick.Minute | WidgetTick.Weather);
        };
        Left = cfg.X ?? -32000;
        Top = cfg.Y ?? -32000;
    }

    /// <summary>Cuándo se colocó solo (null = posición elegida por el usuario o guardada).</summary>
    public DateTime? AutoPlacedAt;

    /// <summary>Primer hueco libre de la rejilla, desde la derecha.</summary>
    public void PlaceDefault()
    {
        var p = _host.DefaultSpot(this, WidgetMetrics.Of(WidgetMetrics.Get(Config)));
        Left = p.X - ShadowL;
        Top = p.Y - ShadowT;
        Config.X = Left; Config.Y = Top;
        AutoPlacedAt = DateTime.Now;
        _host.Changed();
    }

    /// <summary>Tarjeta en coordenadas de pantalla (DIP), sin el margen de la sombra.</summary>
    public Rect CardRect
    {
        get
        {
            var s = WidgetMetrics.Of(WidgetMetrics.Get(Config));
            if (Frameless && _card.ActualWidth > 0) s = new Size(_card.ActualWidth, _card.ActualHeight); // mide lo que ocupa
            return new Rect(Left + ShadowL, Top + ShadowT, s.Width, s.Height);
        }
    }

    static bool OnScreen(double x, double y) =>
        x > SystemParameters.VirtualScreenLeft - 60 && y > SystemParameters.VirtualScreenTop - 20 &&
        x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60 &&
        y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;

    /// <summary>Tras cambiar de resolución o desconectar una pantalla: si quedó fuera, vuelve al área visible.</summary>
    public void KeepOnScreen()
    {
        var r = CardRect;
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        if (r.Left >= vl && r.Top >= vt && r.Right <= vr && r.Bottom <= vb) return;
        var wa = SystemParameters.WorkArea;
        double x = Math.Clamp(r.Left, wa.Left + WidgetMetrics.Margin, Math.Max(wa.Left + WidgetMetrics.Margin, wa.Right - WidgetMetrics.Margin - r.Width));
        double y = Math.Clamp(r.Top, wa.Top + WidgetMetrics.Margin, Math.Max(wa.Top + WidgetMetrics.Margin, wa.Bottom - WidgetMetrics.Margin - r.Height));
        Left = x - ShadowL; Top = y - ShadowT;
        Config.X = Left; Config.Y = Top;
        _host.Changed();
    }

    /// <summary>Opción del propio widget cambiada: se rehace su contenido en el sitio y se guarda.</summary>
    void Rebuild()
    {
        BuildContent();
        Restyle();
        _host.Changed();
    }

    void BuildContent()
    {
        var size = WidgetMetrics.Get(Config);
        var dim = WidgetMetrics.Of(size);
        _card.Width = dim.Width;
        _card.Height = dim.Height;
        _content = WidgetContent.Create(Config, size, _host);
        _card.Child = _content.Root;
        if (_content.Frameless)
        {
            // sin tarjeta: el tamaño lo da el contenido, sin borde, sin sombra de tarjeta ni relleno de rejilla
            _card.Width = _card.Height = double.NaN;
            _card.Padding = new Thickness(6, 4, 10, 6);
            _card.BorderThickness = new Thickness(0);
            _card.Effect = null;
        }
        else
        {
            _card.Padding = new Thickness(WidgetMetrics.Pad);
            _card.BorderThickness = new Thickness(1);
            _card.Effect = _cardShadow;
        }
    }

    public void Restyle()
    {
        var (bg, edge, radius, dark) = _host.Look;
        if (bg == null) return;
        _card.Background = Frameless ? HitBrush : bg;
        _card.BorderBrush = Frameless ? null : edge;
        _card.CornerRadius = new CornerRadius(Frameless ? 0 : radius);
        _content.Restyle(dark, radius);
        Refresh(WidgetTick.Style | WidgetTick.Second | WidgetTick.Minute | WidgetTick.Weather | WidgetTick.Metrics | WidgetTick.Battery);
    }

    public void Refresh(WidgetTick what)
    {
        if (!IsLoaded && !what.HasFlag(WidgetTick.Style)) return;
        try { _content.Refresh(what); } catch (Exception ex) { App.Log(ex); }
    }

    // ---------------------------------------------------------------- capa del escritorio
    void OnSourceInitialized(object? sender, EventArgs e)
    {
        var h = new WindowInteropHelper(this).Handle;
        long ex = Native.ExStyle(h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
        HwndSource.FromHwnd(h)?.AddHook(WndProc);
        Native.SetWindowPos(h, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE|NOMOVE|NOACTIVATE */);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0046) // WM_WINDOWPOSCHANGING: siempre al fondo, detrás de las ventanas normales
        {
            var p = Marshal.PtrToStructure<WINDOWPOS>(l);
            if ((p.flags & 0x0004) == 0) // si cambia el orden Z, forzamos el fondo
            {
                p.hwndInsertAfter = new IntPtr(1);
                Marshal.StructureToPtr(p, l, false);
            }
        }
        else if (msg == 0x0021) { handled = true; return new IntPtr(3); } // WM_MOUSEACTIVATE → MA_NOACTIVATE
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- mover (con alineación) y tamaño
    void Card_Down(object sender, MouseButtonEventArgs e)
    {
        if (_host.Locked || e.Handled) return;
        try { DragMove(); } catch { return; }
        Snap();
        AutoPlacedAt = null;
        Config.X = Left; Config.Y = Top;
        _host.Changed();
        _content.OnMoved();
    }

    /// <summary>
    /// Alineación al soltar: a los bordes del área de trabajo (margen 20), a los bordes de los demás widgets
    /// (o a su lado con la separación de la rejilla) si están a menos de 24 DIP; si no, a una cuadrícula de 8.
    /// </summary>
    void Snap()
    {
        if (!_host.S.WidgetsSnap) return;
        var r = CardRect;
        var wa = SystemParameters.WorkArea;
        bool inPrimary = wa.Contains(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        var xs = new List<double>();
        var ys = new List<double>();
        if (inPrimary)
        {
            xs.Add(wa.Left + WidgetMetrics.Margin); xs.Add(wa.Right - WidgetMetrics.Margin - r.Width);
            ys.Add(wa.Top + WidgetMetrics.Margin); ys.Add(wa.Bottom - WidgetMetrics.Margin - r.Height);
        }
        foreach (var o in _host.Cards(this))
        {
            xs.AddRange(new[] { o.Left, o.Right - r.Width, o.Right + WidgetMetrics.Gap, o.Left - WidgetMetrics.Gap - r.Width });
            ys.AddRange(new[] { o.Top, o.Bottom - r.Height, o.Bottom + WidgetMetrics.Gap, o.Top - WidgetMetrics.Gap - r.Height });
        }
        double Pick(double v, List<double> c, double origin)
        {
            var best = c.OrderBy(x => Math.Abs(x - v)).FirstOrDefault(double.NaN);
            if (!double.IsNaN(best) && Math.Abs(best - v) <= 24) return best;
            return origin + Math.Round((v - origin) / WidgetMetrics.Grid) * WidgetMetrics.Grid;
        }
        double nx = Pick(r.Left, xs, wa.Left), ny = Pick(r.Top, ys, wa.Top);
        if (Math.Abs(nx - r.Left) < 0.5 && Math.Abs(ny - r.Top) < 0.5) return;
        Left = nx - ShadowL;
        Top = ny - ShadowT;
    }

    Point _gripStart; bool _gripDrag;
    void Grip_Down(object sender, MouseButtonEventArgs e)
    {
        if (_host.Locked) return;
        _gripDrag = true; _gripStart = PointToScreen(e.GetPosition(this));
        _grip.CaptureMouse(); e.Handled = true;
    }

    /// <summary>Al soltar la esquina: el tamaño admitido más cercano a donde se arrastró.</summary>
    void Grip_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_gripDrag) return;
        _gripDrag = false; _grip.ReleaseMouseCapture(); e.Handled = true;
        var p = PointToScreen(e.GetPosition(this));
        double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var cur = WidgetMetrics.Of(WidgetMetrics.Get(Config));
        if (Frameless)
        {
            // sin tarjeta, tamaño libre: la escala sigue al arrastre, con las proporciones del diseño
            var now = CardRect;
            double f = (now.Width + (p.X - _gripStart.X) / k) / Math.Max(1, now.Width);
            SetScale(Config.Scale * f);
            return;
        }
        double w = cur.Width + (p.X - _gripStart.X) / k, h = cur.Height + (p.Y - _gripStart.Y) / k;
        var best = WidgetMetrics.Supported(Config.Kind).OrderBy(s => { var d = WidgetMetrics.Of(s); return Math.Abs(d.Width - w) + Math.Abs(d.Height - h); }).First();
        SetSize(best);
    }

    /// <summary>Escala libre (widgets sin tarjeta): 50–250 % del tamaño elegido.</summary>
    public void SetScale(double v)
    {
        v = Math.Round(Math.Clamp(v, 0.5, 2.5), 2);
        if (Math.Abs(v - Config.Scale) < 0.005) return;
        Config.Scale = v;
        Rebuild();
        Dispatcher.BeginInvoke(() => KeepInWorkArea(save: true), DispatcherPriority.Loaded);
    }

    void StepSize(int d)
    {
        var list = WidgetMetrics.Supported(Config.Kind);
        int i = Array.IndexOf(list, WidgetMetrics.Get(Config));
        SetSize(list[Math.Clamp(i + d, 0, list.Length - 1)]);
    }

    public void SetSize(WidgetSize s)
    {
        if (WidgetMetrics.Get(Config) == s && Config.Size == s) return;
        var before = CardRect;
        Config.Size = s;
        BuildContent();
        Restyle();
        // en la mitad derecha de la pantalla crece hacia la izquierda (el borde derecho se queda donde estaba)
        var wa = SystemParameters.WorkArea;
        if (before.Left + before.Width / 2 > wa.Left + wa.Width / 2) Left += before.Width - WidgetMetrics.Of(s).Width;
        KeepInWorkArea(save: false);
        Config.X = Left; Config.Y = Top;
        _host.Changed();
    }

    /// <summary>
    /// En la pantalla principal, la tarjeta queda dentro del área de trabajo (no debajo de la barra superior,
    /// del dock ni fuera del borde). En otras pantallas no se toca.
    /// </summary>
    public void KeepInWorkArea(bool save)
    {
        var r = CardRect;
        var wa = SystemParameters.WorkArea;
        double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
        if (r.Left + r.Width / 2 < 0 || r.Left + r.Width / 2 > sw || r.Top + r.Height / 2 < 0 || r.Top + r.Height / 2 > sh) return;
        double m = WidgetMetrics.Margin / 2; // tolerancia: se puede acercar al borde, no pasarlo
        double x = Math.Clamp(r.Left, wa.Left + m, Math.Max(wa.Left + m, wa.Right - m - r.Width));
        double y = Math.Clamp(r.Top, wa.Top + m, Math.Max(wa.Top + m, wa.Bottom - m - r.Height));
        if (Math.Abs(x - r.Left) < 0.5 && Math.Abs(y - r.Top) < 0.5) return;
        Left += x - r.Left;
        Top += y - r.Top;
        if (save) { Config.X = Left; Config.Y = Top; _host.Changed(); }
    }

    ContextMenu BuildMenu()
    {
        var m = new ContextMenu();
        MenuItem Item(string text, Action a) { var i = new MenuItem { Header = text }; i.Click += (_, _) => a(); return i; }
        var sizes = new List<(MenuItem Item, WidgetSize Size)>();
        foreach (var s in WidgetMetrics.Supported(Config.Kind))
        {
            var ss = s;
            var mi = new MenuItem { Header = WidgetMetrics.Name(s), IsCheckable = true };
            mi.Click += (_, _) => { if (Frameless && Config.Scale != 1) { Config.Scale = 1; Config.Size = null; } SetSize(ss); };
            sizes.Add((mi, s));
            m.Items.Add(mi);
        }
        m.Items.Add(Item("Tamaño original", () =>
        {
            if (Frameless && Config.Scale != 1) { Config.Scale = 1; Config.Size = WidgetMetrics.Default(Config.Kind); Rebuild(); return; }
            SetSize(WidgetMetrics.Default(Config.Kind));
        }));
        m.Items.Add(new Separator());
        var snapItem = new MenuItem { Header = "Alinear a la cuadrícula", IsCheckable = true };
        snapItem.Click += (_, _) => _host.SetSnap(snapItem.IsChecked);
        m.Items.Add(snapItem);
        var lockItem = new MenuItem { Header = "Bloquear posición", IsCheckable = true };
        lockItem.Click += (_, _) => _host.SetLocked(lockItem.IsChecked);
        m.Items.Add(lockItem);
        m.Opened += (_, _) =>
        {
            lockItem.IsChecked = _host.Locked;
            snapItem.IsChecked = _host.S.WidgetsSnap;
            foreach (var (mi, s) in sizes) mi.IsChecked = WidgetMetrics.Get(Config) == s;
        };
        if (Config.Kind == WidgetKind.Clima) m.Items.Add(Item("Actualizar el clima", () => _ = Weather.Refresh(_host.S, true)));
        if (Config.Kind == WidgetKind.RelojProfundo)
        {
            // controles deslizantes: se aplican al soltar (rehacer las capas desenfocadas en cada paso no hace falta)
            MenuItem SliderItem(string label, double min, double max, Func<double> get, Action<double> set)
            {
                var slider = new Slider { Minimum = min, Maximum = max, Width = 150, TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
                var pct = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += (_, e) => pct.Text = $"{e.NewValue:0} %";
                slider.PreviewMouseUp += (_, _) => set(slider.Value / 100);
                slider.KeyUp += (_, _) => set(slider.Value / 100);
                m.Opened += (_, _) => { slider.Value = Math.Round(get() * 100 / 5) * 5; pct.Text = $"{slider.Value:0} %"; };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = label, Width = 96, VerticalAlignment = VerticalAlignment.Center }, slider, pct } };
                return new MenuItem { Header = row, StaysOpenOnClick = true };
            }
            var sizeItem = SliderItem("Personalizado", 50, 250, () => Config.Scale, SetScale);
            m.Items.Insert(m.Items.IndexOf(m.Items.OfType<MenuItem>().First(i => (i.Header as string) == "Tamaño original")) + 1, sizeItem);
            var opacity = SliderItem("Transparencia", 30, 100, () => Config.Opacity <= 0 ? 1 : Config.Opacity, v =>
            {
                Config.Opacity = Math.Round(Math.Clamp(v, 0.3, 1), 2);
                if (_content.Root is FrameworkElement r) r.Opacity = Config.Opacity; // sin rehacer nada
                _host.Changed();
            });
            var h12 = new MenuItem { Header = "Formato de 12 horas", IsCheckable = true };
            h12.Click += (_, _) => { Config.Hour12 = h12.IsChecked; Rebuild(); };
            var day = new MenuItem { Header = "Mostrar el día", IsCheckable = true };
            day.Click += (_, _) => { Config.ShowDay = day.IsChecked; Rebuild(); };
            var date = new MenuItem { Header = "Mostrar la fecha", IsCheckable = true };
            date.Click += (_, _) => { Config.ShowDate = date.IsChecked; Rebuild(); };
            m.Opened += (_, _) => { h12.IsChecked = Config.Hour12; day.IsChecked = Config.ShowDay; date.IsChecked = Config.ShowDate; };
            m.Items.Add(new Separator());
            m.Items.Add(opacity);
            m.Items.Add(h12);
            m.Items.Add(day);
            m.Items.Add(date);
        }
        m.Items.Add(Item("Configurar widgets…", _host.OpenSettings));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Quitar este widget", () => _host.Remove(Config)));
        return m;
    }

    internal static CultureInfo Culture => Es;
}

/// <summary>Contenido de cada tipo de widget, en el tamaño pedido.</summary>
internal abstract class WidgetContent
{
    public FrameworkElement Root = null!;
    protected bool Dark;
    protected readonly WidgetSize Size;
    protected Size Inner => WidgetMetrics.Inner(Size);
    protected static CultureInfo Es => WidgetWindow.Culture;

    protected WidgetContent(WidgetSize size) { Size = size; }

    public static WidgetContent Create(WidgetConfig c, WidgetSize s, DesktopWidgets host) => c.Kind switch
    {
        WidgetKind.RelojProfundo => new AmbientClock(s, c, host),
        WidgetKind.Reloj => new AnalogClock(s),
        WidgetKind.RelojDigital => new DigitalClock(s),
        WidgetKind.Calendario => new CalendarWidget(s),
        WidgetKind.Clima => new WeatherWidget(s, host),
        WidgetKind.Sistema => new SystemWidget(s, host),
        WidgetKind.Bateria => new BatteryWidget(s),
        WidgetKind.Info => new InfoWidget(s),
        _ => new QuickAccessWidget(s),
    };

    public virtual void Restyle(bool dark, double radius) => Dark = dark;
    /// <summary>Sin tarjeta (el contenido flota sobre el fondo de pantalla y fija su propio tamaño).</summary>
    public virtual bool Frameless => false;
    /// <summary>El usuario soltó el widget en otro sitio.</summary>
    public virtual void OnMoved() { }
    public abstract void Refresh(WidgetTick what);

    protected static TextBlock T(string text, double size, FontWeight? w = null, string fg = "Text", string font = "Ui")
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = w ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        t.SetResourceReference(TextBlock.FontFamilyProperty, font);
        return t;
    }

    /// <summary>Ícono del paquete del tema activo (Azura, Neo Fluent, Isla o Cumbre).</summary>
    protected static ThemeIcon Icon(string glyph, double size, Color? hue = null) => new(glyph, size, hue) { VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Encabezado común: ícono del tema + título (+ dato a la derecha).</summary>
    protected static DockPanel Header(string glyph, string title, FrameworkElement? right = null)
    {
        var d = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        if (right != null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        var ic = Icon(glyph, 16);
        DockPanel.SetDock(ic, Dock.Left);
        d.Children.Add(ic);
        var t = T(title, 12.5, FontWeights.SemiBold, "SubText");
        t.Margin = new Thickness(7, 0, 0, 0);
        t.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(t);
        return d;
    }

    protected static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Es) + s[1..];

    /// <summary>Barra de progreso redondeada que ocupa todo el ancho disponible.</summary>
    protected sealed class Bar
    {
        public readonly System.Windows.Controls.Grid Root;
        readonly Border _fill;
        readonly ColumnDefinition _a = new(), _b = new();
        public Bar(double height = 6)
        {
            Root = new System.Windows.Controls.Grid { Height = height };
            Root.ColumnDefinitions.Add(_a);
            Root.ColumnDefinitions.Add(_b);
            var track = new Border { CornerRadius = new CornerRadius(height / 2) };
            track.SetResourceReference(Border.BackgroundProperty, "TrackOff");
            System.Windows.Controls.Grid.SetColumnSpan(track, 2);
            _fill = new Border { CornerRadius = new CornerRadius(height / 2) };
            _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
            Root.Children.Add(track);
            Root.Children.Add(_fill);
        }
        public void Set(double pct, Brush? color = null)
        {
            pct = Math.Clamp(pct, 0, 100);
            _a.Width = new GridLength(Math.Max(pct, 0.01), GridUnitType.Star);
            _b.Width = new GridLength(Math.Max(100 - pct, 0.01), GridUnitType.Star);
            if (color != null) _fill.Background = color; else _fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        }
    }

    /// <summary>Anillo de progreso con su cifra en el centro.</summary>
    protected sealed class Ring
    {
        public readonly System.Windows.Controls.Grid Root;
        public readonly TextBlock Value;
        readonly Path _arc;
        readonly double _r, _c;
        public Ring(double d, double stroke, double font)
        {
            _r = (d - stroke) / 2; _c = d / 2;
            var track = new Ellipse { Width = d - stroke, Height = d - stroke, StrokeThickness = stroke, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            track.SetResourceReference(Shape.StrokeProperty, "TrackOff");
            _arc = new Path { StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            Value = T("", font, FontWeights.SemiBold, font: "UiNum");
            Value.HorizontalAlignment = HorizontalAlignment.Center; Value.VerticalAlignment = VerticalAlignment.Center;
            Root = new System.Windows.Controls.Grid { Width = d, Height = d, Children = { track, _arc, Value } };
        }
        public void Set(double pct, Brush? color = null)
        {
            pct = Math.Clamp(pct, 0, 100);
            double a = Math.Min(359.99, pct * 3.6) * Math.PI / 180;
            var end = new Point(_c + _r * Math.Sin(a), _c - _r * Math.Cos(a));
            _arc.Data = pct <= 0 ? null : new PathGeometry(new[] { new PathFigure(new Point(_c, _c - _r), new[] { new ArcSegment(end, new Size(_r, _r), 0, pct > 50, SweepDirection.Clockwise, true) }, false) });
            if (color != null) _arc.Stroke = color; else _arc.SetResourceReference(Shape.StrokeProperty, "Accent");
        }
    }

    protected static Brush? Level(double pct) => pct >= 90 ? Frozen(Color.FromRgb(0xFF, 0x45, 0x3A)) : pct >= 75 ? Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A)) : null;
    protected static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Botón dentro de un widget (sin arrastrar el widget al pulsarlo).</summary>
    protected static Border Button(string text, Action click)
    {
        var t = T(text, 12, FontWeights.SemiBold);
        var b = new Border { Child = t, Padding = new Thickness(12, 5, 12, 5), CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        b.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }
}

// ==================================================================== reloj analógico
/// <summary>Esfera dibujada a cualquier diámetro (las medidas son proporcionales).</summary>
internal sealed class Dial
{
    readonly double D, C;
    readonly RotateTransform _h, _m, _s;
    readonly Ellipse _face;
    readonly Canvas _ticks;
    public readonly Canvas Root;

    public Dial(double d)
    {
        D = d; C = d / 2;
        _h = new(0); _m = new(0); _s = new(0);
        _face = new Ellipse { Width = D, Height = D };
        _ticks = new Canvas { Width = D, Height = D };
        Root = new Canvas { Width = D, Height = D };
        Root.Children.Add(_face);
        Root.Children.Add(_ticks);
        Root.Children.Add(Hand(D * 0.028, D * 0.26, _h, "Text"));
        Root.Children.Add(Hand(D * 0.02, D * 0.37, _m, "Text"));
        Root.Children.Add(Hand(Math.Max(1.2, D * 0.009), D * 0.41, _s, "Accent", tail: D * 0.09));
        var hub = new Ellipse { Width = D * 0.055, Height = D * 0.055 };
        hub.SetResourceReference(Shape.FillProperty, "Accent");
        Canvas.SetLeft(hub, C - D * 0.0275); Canvas.SetTop(hub, C - D * 0.0275);
        Root.Children.Add(hub);
    }

    Rectangle Hand(double w, double len, RotateTransform rt, string brush, double tail = 0)
    {
        var r = new Rectangle { Width = w, Height = len + tail, RadiusX = w / 2, RadiusY = w / 2, RenderTransform = rt };
        r.SetResourceReference(Shape.FillProperty, brush);
        Canvas.SetLeft(r, C - w / 2); Canvas.SetTop(r, C - len);
        rt.CenterX = w / 2; rt.CenterY = len;
        return r;
    }

    public void Restyle(bool dark)
    {
        _face.Fill = new SolidColorBrush(dark ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x99, 255, 255, 255));
        _face.Stroke = new SolidColorBrush(dark ? Color.FromArgb(0x26, 255, 255, 255) : Color.FromArgb(0x1A, 0, 0, 0));
        _ticks.Children.Clear();
        var txt = (Brush)Application.Current.Resources["Text"];
        for (int i = 0; i < 60; i++)
        {
            bool hour = i % 5 == 0;
            double a = i * Math.PI / 30, r1 = C - D * 0.047, r0 = hour ? C - D * 0.1 : C - D * 0.067;
            _ticks.Children.Add(new Line
            {
                X1 = C + r0 * Math.Sin(a), Y1 = C - r0 * Math.Cos(a), X2 = C + r1 * Math.Sin(a), Y2 = C - r1 * Math.Cos(a),
                Stroke = txt, StrokeThickness = hour ? Math.Max(1.6, D * 0.015) : 1, Opacity = hour ? 0.9 : 0.35,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        if (D < 110) return; // en esferas pequeñas, solo marcas
        foreach (var (n, ang) in new[] { ("12", 0.0), ("3", 90.0), ("6", 180.0), ("9", 270.0) })
        {
            var t = new TextBlock { Text = n, FontSize = D * 0.088, FontWeight = FontWeights.SemiBold, Foreground = txt };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplay");
            t.Measure(new Size(200, 200));
            double a = ang * Math.PI / 180, r = C - D * 0.18;
            Canvas.SetLeft(t, C + r * Math.Sin(a) - t.DesiredSize.Width / 2);
            Canvas.SetTop(t, C - r * Math.Cos(a) - t.DesiredSize.Height / 2);
            _ticks.Children.Add(t);
        }
    }

    public void Set(DateTime n)
    {
        _s.Angle = n.Second * 6;
        _m.Angle = n.Minute * 6 + n.Second * 0.1;
        _h.Angle = (n.Hour % 12) * 30 + n.Minute * 0.5;
    }
}

internal sealed class AnalogClock : WidgetContent
{
    readonly Dial _dial;
    readonly TextBlock _day = T("", 12, FontWeights.SemiBold, "Accent");
    readonly TextBlock _date = T("", 22, FontWeights.SemiBold, font: "UiDisplay");
    readonly TextBlock _time = T("", 30, FontWeights.Light, font: "UiDisplay");
    readonly TextBlock _foot = T("", 12.5, FontWeights.Medium, "SubText");

    public AnalogClock(WidgetSize s) : base(s)
    {
        _dial = new Dial(s == WidgetSize.Grande ? 252 : Inner.Height);
        var dial = new Border { Child = _dial.Root, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (s == WidgetSize.Pequeño) { Root = dial; return; }
        if (s == WidgetSize.Mediano)
        {
            var g = new System.Windows.Controls.Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(dial);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Children = { _day, _date, _time } };
            _time.Margin = new Thickness(-1, 2, 0, -4);
            System.Windows.Controls.Grid.SetColumn(text, 1);
            g.Children.Add(text);
            Root = g;
            return;
        }
        _foot.HorizontalAlignment = HorizontalAlignment.Center;
        _foot.Margin = new Thickness(0, 12, 0, 0);
        Root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { dial, _foot } };
    }

    public override void Restyle(bool dark, double radius) { base.Restyle(dark, radius); _dial.Restyle(dark); }

    public override void Refresh(WidgetTick what)
    {
        var n = DateTime.Now;
        _dial.Set(n);
        if (what.HasFlag(WidgetTick.Minute) || what.HasFlag(WidgetTick.Style) || _day.Text.Length == 0)
        {
            _day.Text = n.ToString("dddd", Es).ToUpper(Es);
            _date.Text = n.ToString("d MMM", Es).TrimEnd('.');
            _foot.Text = Cap(n.ToString("dddd, d 'de' MMMM", Es));
        }
        _time.Text = n.ToString("HH:mm");
    }
}

// ==================================================================== reloj digital
internal sealed class DigitalClock : WidgetContent
{
    readonly TextBlock _time, _sec, _day, _date, _foot;

    public DigitalClock(WidgetSize s) : base(s)
    {
        bool small = s == WidgetSize.Pequeño;
        _time = T("", small ? 44 : 62, FontWeights.Light, font: "UiDisplay");
        _sec = T("", 20, FontWeights.Normal, "SubText", "UiNum");
        _day = T("", small ? 13 : 15, FontWeights.SemiBold, "Accent");
        _date = T("", small ? 12.5 : 14.5, FontWeights.Medium, "SubText");
        _foot = T("", 11.5, FontWeights.Normal, "SubText");
        _time.Margin = new Thickness(-2, -8, 0, -6);
        if (small)
        {
            Root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _day, _time, _date } };
            return;
        }
        _sec.VerticalAlignment = VerticalAlignment.Bottom;
        _sec.Margin = new Thickness(6, 0, 0, 14);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { _time, _sec } };
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { line, _day, _date } };
        _day.Margin = new Thickness(0, 2, 0, 0);
        var g = new System.Windows.Controls.Grid();
        g.Children.Add(left);
        _foot.HorizontalAlignment = HorizontalAlignment.Right;
        _foot.VerticalAlignment = VerticalAlignment.Bottom;
        g.Children.Add(_foot);
        Root = g;
    }

    public override void Refresh(WidgetTick what)
    {
        var n = DateTime.Now;
        _time.Text = n.ToString("HH:mm");
        _sec.Text = n.ToString("ss");
        _day.Text = Cap(n.ToString("dddd", Es));
        _date.Text = n.ToString("d 'de' MMMM", Es);
        _foot.Text = $"Semana {ISOWeek.GetWeekOfYear(n)}";
    }
}

// ==================================================================== calendario
internal sealed class CalendarWidget : WidgetContent
{
    DateTime _built;

    public CalendarWidget(WidgetSize s) : base(s) { Root = new Border(); }

    public override void Restyle(bool dark, double radius) { base.Restyle(dark, radius); _built = default; }

    public override void Refresh(WidgetTick what)
    {
        var today = DateTime.Today;
        if (_built == today) return;
        _built = today;
        var host = (Border)Root;
        if (Size == WidgetSize.Pequeño) { host.Child = DayBlock(today, 58); return; }
        if (Size == WidgetSize.Mediano)
        {
            var g = new System.Windows.Controls.Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(DayBlock(today, 46));
            var month = Month(today, 26, 17, 10.5, 9.5, showHeader: false);
            month.HorizontalAlignment = HorizontalAlignment.Right;
            month.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Controls.Grid.SetColumn(month, 1);
            g.Children.Add(month);
            host.Child = g;
            return;
        }
        // la altura de fila se reparte según las semanas del mes (5 o 6), sin hueco abajo
        var first = new DateTime(today.Year, today.Month, 1);
        int weeks = (((int)first.DayOfWeek + 6) % 7 + DateTime.DaysInMonth(today.Year, today.Month) + 6) / 7;
        double ch = Math.Min(44, Math.Floor((Inner.Height - 52) / weeks));
        var big = Month(today, 41, ch, 13.5, 11.5, showHeader: true);
        host.Child = big;
    }

    static FrameworkElement DayBlock(DateTime d, double size)
    {
        var day = T(d.ToString("dddd", Es).ToUpper(Es), 12, FontWeights.SemiBold, "Accent");
        var num = T(d.Day.ToString(), size, FontWeights.Light, font: "UiDisplay");
        num.Margin = new Thickness(-2, -6, 0, -4);
        var month = T(Cap(d.ToString("MMMM yyyy", Es)), 12.5, FontWeights.Medium, "SubText");
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { day, num, month } };
    }

    static FrameworkElement Month(DateTime today, double cw, double ch, double font, double headFont, bool showHeader)
    {
        var sp = new StackPanel();
        if (showHeader)
        {
            var m = T(Cap(today.ToString("MMMM", Es)), 17, FontWeights.SemiBold, "Accent", "UiDisplay");
            var y = T(today.Year.ToString(), 17, FontWeights.SemiBold, "SubText", "UiDisplay");
            y.Margin = new Thickness(6, 0, 0, 0);
            var wk = T($"Semana {ISOWeek.GetWeekOfYear(today)}", 11.5, FontWeights.Medium, "SubText");
            wk.VerticalAlignment = VerticalAlignment.Center;
            var head = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
            DockPanel.SetDock(wk, Dock.Right);
            head.Children.Add(wk);
            head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { m, y } });
            sp.Children.Add(head);
        }
        var days = new UniformGrid { Columns = 7 };
        foreach (var d in new[] { "L", "M", "X", "J", "V", "S", "D" })
        {
            var t = T(d, headFont, FontWeights.SemiBold, "SubText");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            days.Children.Add(new Border { Width = cw, Child = t, Margin = new Thickness(0, 0, 0, 2) });
        }
        sp.Children.Add(days);
        var grid = new UniformGrid { Columns = 7 };
        var first = new DateTime(today.Year, today.Month, 1);
        int offset = ((int)first.DayOfWeek + 6) % 7; // lunes primero
        var start = first.AddDays(-offset);
        int weeks = (offset + DateTime.DaysInMonth(today.Year, today.Month) + 6) / 7;
        for (int i = 0; i < weeks * 7; i++)
        {
            var d = start.AddDays(i);
            bool isToday = d == today, other = d.Month != today.Month;
            var t = T(d.Day.ToString(), font, isToday ? FontWeights.Bold : FontWeights.Normal, isToday ? "Text" : other ? "SubText" : "Text", "UiNum");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            if (other) t.Opacity = 0.45;
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && !isToday) t.Opacity *= 0.75;
            var cell = new System.Windows.Controls.Grid { Width = cw, Height = ch };
            if (isToday)
            {
                double dd = Math.Min(cw, ch) - 1;
                var dot = new Ellipse { Width = dd, Height = dd };
                dot.SetResourceReference(Shape.FillProperty, "Accent");
                cell.Children.Add(dot);
                t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent"); // oscuro sobre énfasis claros (cian)
            }
            cell.Children.Add(t);
            grid.Children.Add(cell);
        }
        sp.Children.Add(grid);
        return sp;
    }
}

// ==================================================================== clima
internal sealed class WeatherWidget : WidgetContent
{
    readonly DesktopWidgets _host;
    DateTime _drawn;

    public WeatherWidget(WidgetSize s, DesktopWidgets host) : base(s) { _host = host; Root = new Border(); }

    public override void Refresh(WidgetTick what)
    {
        // se redibuja al llegar datos, al cambiar el tema y cada minuto (la hora de la última actualización)
        if (!what.HasFlag(WidgetTick.Weather) && !what.HasFlag(WidgetTick.Style) && !what.HasFlag(WidgetTick.Minute) && _drawn != default) return;
        _drawn = DateTime.Now;
        var d = Weather.Usable;
        ((Border)Root).Child = d == null ? StateView() : Size switch
        {
            WidgetSize.Pequeño => Small(d),
            WidgetSize.Mediano => Medium(d),
            _ => Large(d),
        };
    }

    // ---------------------------------------------------------------- estados sin datos
    FrameworkElement StateView()
    {
        var (glyph, title, action, run) = Weather.State switch
        {
            WeatherState.NoLocation => ("\uE707", "Falta la ubicación", "Configurar", (Action)_host.OpenSettings),
            WeatherState.Offline => ("\uEB55", "Sin conexión", "Reintentar", () => _ = Weather.Refresh(_host.S, true)),
            WeatherState.Error => ("\uE783", "Clima no disponible", "Reintentar", () => _ = Weather.Refresh(_host.S, true)),
            _ => ("\uE753", "Clima", (string?)null, (Action?)null),
        };
        var msg = T(Weather.State == WeatherState.Loading ? "Cargando el clima…" : Weather.Message, 11.5, FontWeights.Normal, "SubText");
        msg.TextWrapping = TextWrapping.Wrap;
        msg.TextTrimming = TextTrimming.CharacterEllipsis;
        msg.MaxHeight = Size == WidgetSize.Pequeño ? 46 : 64;
        msg.Margin = new Thickness(0, 4, 0, 0);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Header(glyph, title), msg } };
        ((FrameworkElement)sp.Children[0]).Margin = new Thickness(0);
        if (action != null && run != null) sp.Children.Add(Button(action, run));
        return sp;
    }

    // ---------------------------------------------------------------- piezas
    static FrameworkElement Place(WeatherData d)
    {
        var t = T(d.Place, 12.5, FontWeights.SemiBold);
        t.Margin = new Thickness(5, 0, 0, 0);
        var g = T("\uE707", 10.5, null, "SubText", "Icons");
        g.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { g, t } };
    }

    /// <summary>Estado de la lectura: hora de actualización, o aviso si es antigua o no hay conexión.</summary>
    static TextBlock Status(WeatherData d, double size, bool withSource)
    {
        bool trouble = Weather.State is WeatherState.Offline or WeatherState.Error;
        string ago = Weather.Ago(d.Fetched);
        string text = trouble ? $"Sin actualizar · datos de {ago}" : Weather.IsOld ? $"Datos de {ago}" : $"Actualizado {ago}";
        if (withSource) text += " · Open-Meteo";
        var t = T(text, size, FontWeights.Normal, "SubText");
        if (trouble || Weather.IsOld) t.Foreground = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));
        t.ToolTip = $"Última lectura: {d.Fetched:HH:mm} · Datos meteorológicos de Open-Meteo.com (CC BY 4.0)";
        return t;
    }

    static string Deg(double v) => $"{Math.Round(v):0}°";

    FrameworkElement TempRow(WeatherData d, double font, double icon)
    {
        var temp = T(Deg(d.Temp), font, FontWeights.Light, font: "UiDisplay");
        temp.Margin = new Thickness(-2, -4, 0, -4);
        var ic = WeatherIcon.Make(d.Code, d.Day, icon);
        ic.Margin = new Thickness(10, 0, 0, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { temp, ic } };
    }

    FrameworkElement Small(WeatherData d)
    {
        var desc = T(Weather.Describe(d.Code), 11.5, FontWeights.Medium);
        var range = T($"Máx. {Deg(d.Max)}  Mín. {Deg(d.Min)}", 11.5, FontWeights.Normal, "SubText", "UiNum");
        var st = Status(d, 10.5, false);
        st.Margin = new Thickness(0, 3, 0, 0);
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Place(d), TempRow(d, 38, 34), desc, range, st } };
    }

    FrameworkElement Medium(WeatherData d)
    {
        var g = new System.Windows.Controls.Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var desc = T(Weather.Describe(d.Code), 11.5, FontWeights.Medium);
        var range = T($"{Deg(d.Max)} / {Deg(d.Min)}", 11.5, FontWeights.Normal, "SubText", "UiNum");
        g.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Place(d), TempRow(d, 38, 30), desc, range } });
        var right = new DockPanel { Margin = new Thickness(8, 0, 0, 0) };
        var st = Status(d, 10.5, false);
        st.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(st, Dock.Top);
        right.Children.Add(st);
        var hours = Hours(d, 5, 24);
        hours.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(hours);
        System.Windows.Controls.Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    FrameworkElement Large(WeatherData d)
    {
        var sp = new StackPanel();
        // cabecera: lugar, temperatura, estado y máx./mín.
        var top = new System.Windows.Controls.Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new StackPanel { Children = { Place(d), TempRow(d, 44, 40) } });
        var rt = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        var desc = T(Weather.Describe(d.Code), 13, FontWeights.SemiBold);
        desc.HorizontalAlignment = HorizontalAlignment.Right;
        var range = T($"Máx. {Deg(d.Max)}  Mín. {Deg(d.Min)}", 12, FontWeights.Normal, "SubText", "UiNum");
        range.HorizontalAlignment = HorizontalAlignment.Right;
        rt.Children.Add(desc);
        rt.Children.Add(range);
        System.Windows.Controls.Grid.SetColumn(rt, 1);
        top.Children.Add(rt);
        sp.Children.Add(top);

        // detalles
        var det = new UniformGrid { Columns = 4, Margin = new Thickness(0, 6, 0, 0) };
        det.Children.Add(Stat("\uE9CA", Deg(d.Feels), "Sensación"));
        det.Children.Add(Stat("\uE945", d.Humidity >= 0 ? $"{d.Humidity} %" : "—", "Humedad"));
        det.Children.Add(Stat("\uEBE6", d.Wind >= 0 ? $"{Math.Round(d.Wind)} km/h" : "—", "Viento"));
        det.Children.Add(Stat("\uE9C4", d.Rain >= 0 ? $"{d.Rain} %" : "—", "Lluvia"));
        sp.Children.Add(det);

        sp.Children.Add(Sep());
        sp.Children.Add(Hours(d, 6, 22));
        sp.Children.Add(Sep());

        // próximos días
        var all = d.Days.Take(4).ToList();
        double lo = all.Min(x => x.Min), hi = all.Max(x => x.Max);
        foreach (var day in all) sp.Children.Add(DayRow(day, lo, hi));
        var st = Status(d, 10.5, true);
        st.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(st);
        return sp;
    }

    static FrameworkElement Sep()
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBorder");
        return b;
    }

    static FrameworkElement Stat(string glyph, string value, string label)
    {
        var v = T(value, 12.5, FontWeights.SemiBold, font: "UiNum");
        var l = T(label, 10.5, FontWeights.Normal, "SubText");
        return new StackPanel { Children = { v, l } };
    }

    /// <summary>Pronóstico por horas: hora, ícono, temperatura y probabilidad de lluvia (si es relevante).</summary>
    static FrameworkElement Hours(WeatherData d, int n, double icon)
    {
        // primera columna: la lectura actual (la misma cifra que arriba); luego, las horas siguientes
        var cols = new List<(string Label, double Temp, int Code, bool Day, int Rain)> { ("Ahora", d.Temp, d.Code, d.Day, d.Rain) };
        var now = DateTime.Now;
        cols.AddRange(d.Hours.Where(h => h.Time > now).Take(n - 1).Select(h => (h.Time.ToString("HH") + " h", h.Temp, h.Code, h.Day, h.Rain)));
        bool anyRain = cols.Any(c => c.Rain >= 20);
        var g = new UniformGrid { Columns = n };
        foreach (var c in cols)
        {
            var hour = T(c.Label, 10.5, FontWeights.Medium, "SubText");
            var ic = WeatherIcon.Make(c.Code, c.Day, icon);
            ic.Margin = new Thickness(0, 3, 0, 3);
            var temp = T(Deg(c.Temp), 12.5, FontWeights.SemiBold, font: "UiNum");
            var sp = new StackPanel { Children = { hour, ic, temp } };
            if (anyRain)
            {
                var rain = T(c.Rain >= 20 ? $"{c.Rain} %" : " ", 10, FontWeights.SemiBold);
                rain.Foreground = Frozen(Color.FromRgb(0x4F, 0xB3, 0xFF));
                sp.Children.Add(rain);
            }
            foreach (FrameworkElement t in sp.Children) t.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(sp);
        }
        return g;
    }

    static FrameworkElement DayRow(WeatherDay day, double lo, double hi)
    {
        var g = new System.Windows.Controls.Grid { Height = 20 };
        foreach (var w in new[] { 46.0, 28, 40, 32, -1, 32 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        string name = day.Date.Date == DateTime.Today ? "Hoy" : Cap(day.Date.ToString("ddd", Es).TrimEnd('.'));
        var n = T(name, 12, FontWeights.Medium);
        var ic = WeatherIcon.Make(day.Code, true, 18);
        var rain = T(day.Rain >= 20 ? $"{day.Rain} %" : "", 10.5, FontWeights.SemiBold);
        rain.Foreground = Frozen(Color.FromRgb(0x4F, 0xB3, 0xFF));
        var mn = T(Deg(day.Min), 12, FontWeights.Normal, "SubText", "UiNum");
        mn.HorizontalAlignment = HorizontalAlignment.Right;
        var mx = T(Deg(day.Max), 12, FontWeights.SemiBold, font: "UiNum");
        mx.HorizontalAlignment = HorizontalAlignment.Right;
        // barra del rango del día dentro del rango de la semana
        var track = new System.Windows.Controls.Grid { Height = 4, Margin = new Thickness(8, 0, 6, 0) };
        double span = Math.Max(1, hi - lo);
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, day.Min - lo), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.5, day.Max - day.Min), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, hi - day.Max), GridUnitType.Star) });
        var bg = new Border { CornerRadius = new CornerRadius(2) };
        bg.SetResourceReference(Border.BackgroundProperty, "TrackOff");
        System.Windows.Controls.Grid.SetColumnSpan(bg, 3);
        var fill = new Border { CornerRadius = new CornerRadius(2), Background = new LinearGradientBrush(Color.FromRgb(0x4F, 0xB3, 0xFF), Color.FromRgb(0xFF, 0xB0, 0x3A), 0) };
        System.Windows.Controls.Grid.SetColumn(fill, 1);
        track.Children.Add(bg);
        track.Children.Add(fill);
        var cells = new FrameworkElement[] { n, ic, rain, mn, track, mx };
        for (int i = 0; i < cells.Length; i++) { cells[i].VerticalAlignment = VerticalAlignment.Center; System.Windows.Controls.Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
        return g;
    }
}

/// <summary>Íconos del clima dibujados en vector (originales, a todo color, nítidos a cualquier tamaño).</summary>
internal static class WeatherIcon
{
    static readonly Brush Sun = Fill(Color.FromRgb(0xFF, 0xD6, 0x0A), Color.FromRgb(0xFF, 0x9F, 0x0A));
    static readonly Brush Moon = Fill(Color.FromRgb(0xF5, 0xF0, 0xD6), Color.FromRgb(0xC9, 0xC2, 0xA2));
    static readonly Brush CloudB = Fill(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xD6, 0xDE, 0xEA));
    static readonly Brush CloudDark = Fill(Color.FromRgb(0xB8, 0xC2, 0xD1), Color.FromRgb(0x8A, 0x96, 0xA8));
    static readonly Brush Rain = Solid(Color.FromRgb(0x4F, 0xB3, 0xFF));
    static readonly Brush Bolt = Fill(Color.FromRgb(0xFF, 0xE0, 0x66), Color.FromRgb(0xFF, 0xB3, 0x00));

    static Brush Fill(Color a, Color b) { var g = new LinearGradientBrush(a, b, 90); g.Freeze(); return g; }
    static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Ícono del código WMO a un alto dado (el dibujo es de 46×40 y se escala).</summary>
    public static FrameworkElement Make(int code, bool day, double height) =>
        new Viewbox { Height = height, Width = height * 46 / 40, Child = Draw(code, day), VerticalAlignment = VerticalAlignment.Center };

    static Canvas Draw(int code, bool day)
    {
        var c = new Canvas { Width = 46, Height = 40 };
        bool clear = code is 0 or 1, partly = code == 2, fog = code is 45 or 48;
        bool rain = code is >= 51 and <= 67 or >= 80 and <= 82, snow = code is >= 71 and <= 77 or 85 or 86, storm = code >= 95;
        if (clear || partly)
        {
            double cx = partly ? 16 : 23, cy = partly ? 14 : 20, r = partly ? 8 : 10;
            if (day)
            {
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    c.Children.Add(new Line
                    {
                        X1 = cx + (r + 3) * Math.Cos(a), Y1 = cy + (r + 3) * Math.Sin(a), X2 = cx + (r + 6.5) * Math.Cos(a), Y2 = cy + (r + 6.5) * Math.Sin(a),
                        Stroke = Sun, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    });
                }
                Add(c, new EllipseGeometry(new Point(cx, cy), r, r), Sun);
            }
            else
            {
                var moon = Geometry.Combine(new EllipseGeometry(new Point(cx, cy), r + 1, r + 1), new EllipseGeometry(new Point(cx + 6, cy - 4), r, r), GeometryCombineMode.Exclude, null);
                Add(c, moon, Moon);
            }
            if (clear) return c;
        }
        Add(c, CloudGeo(partly ? 10 : 4, partly ? 13 : 6), rain || snow || storm || code == 3 || fog ? CloudDark : CloudB, true);
        if (rain)
            for (int i = 0; i < 3; i++)
                c.Children.Add(new Line { X1 = 15 + i * 8, Y1 = 31, X2 = 12 + i * 8, Y2 = 38, Stroke = Rain, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        if (snow)
            for (int i = 0; i < 3; i++)
                Add(c, new EllipseGeometry(new Point(14 + i * 8, 35 - (i % 2) * 2), 2.2, 2.2), CloudB);
        if (storm)
            Add(c, Geometry.Parse("M24,26 L17,36 L22,36 L19,44 L29,32 L24,32 L27,26 Z"), Bolt);
        if (fog)
            for (int i = 0; i < 2; i++)
                c.Children.Add(new Line { X1 = 8 + i * 4, Y1 = 33 + i * 5, X2 = 38 - i * 4, Y2 = 33 + i * 5, Stroke = CloudB, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0.85 });
        return c;
    }

    static Geometry CloudGeo(double ox, double oy)
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        g.Children.Add(new EllipseGeometry(new Point(ox + 10, oy + 14), 8, 8));
        g.Children.Add(new EllipseGeometry(new Point(ox + 20, oy + 9), 10, 10));
        g.Children.Add(new EllipseGeometry(new Point(ox + 29, oy + 15), 7, 7));
        g.Children.Add(new RectangleGeometry(new Rect(ox + 10, oy + 12, 19, 10), 4, 4));
        return Geometry.Combine(g, Geometry.Empty, GeometryCombineMode.Union, null);
    }

    static void Add(Canvas c, Geometry g, Brush b, bool shadow = false)
    {
        var p = new Path { Data = g, Fill = b };
        if (shadow) p.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1.5, Direction = 270, Opacity = 0.25 };
        c.Children.Add(p);
    }
}

// ==================================================================== sistema
internal sealed class SystemWidget : WidgetContent
{
    readonly DesktopWidgets _host;
    readonly List<(TextBlock Val, TextBlock? Sub, Bar Bar)> _rows = new();
    Ring? _cpuRing, _ramRing;
    Polyline? _spark;
    Polygon? _sparkFill;
    TextBlock? _up;
    const double SparkH = 64;

    public SystemWidget(WidgetSize s, DesktopWidgets host) : base(s)
    {
        _host = host;
        if (s == WidgetSize.Pequeño)
        {
            _cpuRing = new Ring(58, 6, 13);
            _ramRing = new Ring(58, 6, 13);
            FrameworkElement Col(Ring r, string name)
            {
                var l = T(name, 11.5, FontWeights.Medium, "SubText");
                l.HorizontalAlignment = HorizontalAlignment.Center;
                l.Margin = new Thickness(0, 6, 0, 0);
                return new StackPanel { Children = { r.Root, l } };
            }
            var rings = new UniformGrid { Columns = 2, Children = { Col(_cpuRing, "CPU"), Col(_ramRing, "Memoria") } };
            Root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Header("\uE9D9", "Sistema"), rings } };
            return;
        }
        bool large = s == WidgetSize.Grande;
        var sp = new StackPanel { VerticalAlignment = large ? VerticalAlignment.Top : VerticalAlignment.Center };
        string[] names = { "CPU", "Memoria", "Disco" };
        string[] glyphs = { "\uE950", "\uE964", "\uEDA2" };
        for (int i = 0; i < 3; i++)
        {
            var val = T("", 12.5, FontWeights.SemiBold, font: "UiNum");
            var bar = new Bar(large ? 6 : 5);
            var head = new DockPanel { Margin = new Thickness(0, i == 0 ? 0 : large ? 12 : 9, 0, 5) };
            DockPanel.SetDock(val, Dock.Right);
            head.Children.Add(val);
            var name = T(names[i], 12.5, FontWeights.Medium);
            name.Margin = new Thickness(7, 0, 0, 0);
            head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Icon(glyphs[i], 15), name } });
            sp.Children.Add(head);
            sp.Children.Add(bar.Root);
            TextBlock? sub = null;
            if (large)
            {
                sub = T("", 11, FontWeights.Normal, "SubText", "UiNum");
                sub.Margin = new Thickness(0, 4, 0, 0);
                sp.Children.Add(sub);
            }
            _rows.Add((val, sub, bar));
        }
        if (large)
        {
            // historial de CPU de los últimos 90 s
            var label = T("Actividad del procesador (90 s)", 11, FontWeights.Medium, "SubText");
            label.Margin = new Thickness(0, 14, 0, 6);
            sp.Children.Add(label);
            var cv = new Canvas { Height = SparkH, ClipToBounds = true };
            var bg = new Border { Height = SparkH, CornerRadius = new CornerRadius(8) };
            bg.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            _sparkFill = new Polygon { Opacity = 0.25 };
            _sparkFill.SetResourceReference(Shape.FillProperty, "Accent");
            _spark = new Polyline { StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round };
            _spark.SetResourceReference(Shape.StrokeProperty, "Accent");
            cv.Children.Add(_sparkFill);
            cv.Children.Add(_spark);
            sp.Children.Add(new System.Windows.Controls.Grid { Children = { bg, cv } });
            _up = T("", 11, FontWeights.Normal, "SubText");
            _up.Margin = new Thickness(0, 8, 0, 0);
            sp.Children.Add(_up);
        }
        Root = sp;
    }

    public override void Refresh(WidgetTick what)
    {
        if (!what.HasFlag(WidgetTick.Metrics) && !what.HasFlag(WidgetTick.Style)) return;
        var (cpu, _) = _host.Metrics;
        var ram = SysMetrics.Ram();
        if (_cpuRing != null)
        {
            _cpuRing.Value.Text = $"{cpu:0}%";
            _cpuRing.Set(cpu, Level(cpu));
            _ramRing!.Value.Text = $"{ram.Pct:0}%";
            _ramRing.Set(ram.Pct, Level(ram.Pct));
            return;
        }
        _rows[0].Val.Text = $"{cpu:0} %";
        _rows[0].Bar.Set(cpu, Level(cpu));
        _rows[1].Val.Text = $"{ram.Pct:0} %";
        _rows[1].Bar.Set(ram.Pct, Level(ram.Pct));
        if (_rows[0].Sub != null)
        {
            _rows[0].Sub!.Text = SysMetrics.CpuName();
            _rows[1].Sub!.Text = $"{ram.UsedGb:0.0} de {ram.TotalGb:0.0} GB en uso";
        }
        if (what.HasFlag(WidgetTick.Minute) || what.HasFlag(WidgetTick.Style) || _rows[2].Val.Text.Length == 0)
        {
            var d = SysMetrics.Disk();
            _rows[2].Val.Text = $"{d.Pct:0} %";
            _rows[2].Bar.Set(d.Pct, Level(d.Pct));
            if (_rows[2].Sub != null) _rows[2].Sub!.Text = $"{d.FreeGb:0} GB libres de {d.TotalGb:0} GB";
            if (_up != null)
            {
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                _up.Text = up.TotalDays >= 1 ? $"Encendido hace {(int)up.TotalDays} d {up.Hours} h" : $"Encendido hace {up.Hours} h {up.Minutes:00} min";
            }
        }
        if (_spark != null)
        {
            double w = Inner.Width;
            var pts = _host.CpuHistory.ToList();
            var line = new PointCollection();
            for (int i = 0; i < pts.Count; i++) line.Add(new Point(w - (pts.Count - 1 - i) * (w / 44), SparkH - 4 - pts[i] / 100 * (SparkH - 10)));
            _spark.Points = line;
            var fill = new PointCollection(line);
            if (line.Count > 0) { fill.Add(new Point(line[^1].X, SparkH)); fill.Add(new Point(line[0].X, SparkH)); }
            _sparkFill!.Points = fill;
        }
    }
}

// ==================================================================== batería
internal sealed class BatteryWidget : WidgetContent
{
    readonly Ring _ring;
    readonly TextBlock _state = T("", 13.5, FontWeights.SemiBold);
    readonly TextBlock _left = T("", 11.5, FontWeights.Normal, "SubText");
    readonly ThemeIcon _plug = Icon("\uE945", 14, Color.FromRgb(0x34, 0xC7, 0x59));

    public BatteryWidget(WidgetSize s) : base(s)
    {
        _ring = new Ring(s == WidgetSize.Pequeño ? 92 : 108, 8, s == WidgetSize.Pequeño ? 20 : 22);
        _plug.HorizontalAlignment = HorizontalAlignment.Center;
        _plug.VerticalAlignment = VerticalAlignment.Bottom;
        _plug.Margin = new Thickness(0, 0, 0, 18);
        _ring.Root.Children.Add(_plug);
        if (s == WidgetSize.Pequeño)
        {
            _ring.Root.HorizontalAlignment = HorizontalAlignment.Center;
            _state.HorizontalAlignment = HorizontalAlignment.Center;
            _state.Margin = new Thickness(0, 8, 0, 0);
            _state.FontSize = 12.5;
            Root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _ring.Root, _state } };
            return;
        }
        _left.TextWrapping = TextWrapping.Wrap;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Children = { Header("\uE83F", "Batería"), _state, _left } };
        ((FrameworkElement)text.Children[0]).Margin = new Thickness(0, 0, 0, 4);
        _state.FontSize = 17;
        var g = new System.Windows.Controls.Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        _ring.Root.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(_ring.Root);
        System.Windows.Controls.Grid.SetColumn(text, 1);
        g.Children.Add(text);
        Root = g;
    }

    public override void Refresh(WidgetTick what)
    {
        if (!what.HasFlag(WidgetTick.Battery) && !what.HasFlag(WidgetTick.Style) && _ring.Value.Text.Length > 0) return;
        var (pct, plugged, min) = SysMetrics.Battery();
        if (pct < 0) { _ring.Value.Text = "—"; _state.Text = "Sin batería"; _left.Text = "Equipo conectado a la corriente"; _ring.Set(0); _plug.Visibility = Visibility.Collapsed; return; }
        _ring.Value.Text = $"{pct}%";
        _plug.Visibility = plugged ? Visibility.Visible : Visibility.Collapsed;
        _state.Text = plugged ? (pct >= 100 ? "Cargada" : "Cargando") : pct <= 20 ? "Batería baja" : "Con batería";
        _left.Text = plugged ? "Conectada a la corriente" : min > 0 ? $"Quedan {min / 60} h {min % 60:00} min" : "Calculando el tiempo restante…";
        _ring.Set(pct, !plugged && pct <= 20 ? Frozen(Color.FromRgb(0xFF, 0x45, 0x3A)) : plugged ? Frozen(Color.FromRgb(0x34, 0xC7, 0x59)) : null);
    }
}

// ==================================================================== información del sistema
internal sealed class InfoWidget : WidgetContent
{
    readonly TextBlock _up = T("", 12, FontWeights.Normal, "SubText", "UiNum");

    public InfoWidget(WidgetSize s) : base(s)
    {
        var ram = SysMetrics.Ram();
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var head = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, s == WidgetSize.Grande ? 10 : 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(Icon("\uE7F8", s == WidgetSize.Grande ? 52 : 34));
        var winName = T(SysMetrics.WindowsName(), 11.5, FontWeights.Normal, "SubText");
        var names = new StackPanel { Margin = new Thickness(s == WidgetSize.Grande ? 14 : 11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { T(Environment.MachineName, s == WidgetSize.Grande ? 19 : 14.5, FontWeights.SemiBold), winName } };
        if (s == WidgetSize.Grande) { winName.TextWrapping = TextWrapping.Wrap; winName.MaxHeight = 34; }
        System.Windows.Controls.Grid.SetColumn(names, 1);
        head.Children.Add(names);
        sp.Children.Add(head);
        sp.Children.Add(Row("\uE950", SysMetrics.CpuName()));
        sp.Children.Add(Row("\uE964", $"{ram.TotalGb:0.#} GB de memoria"));
        if (s == WidgetSize.Grande)
        {
            var d = SysMetrics.Disk();
            sp.Children.Add(Row("\uEDA2", $"Disco del sistema: {d.TotalGb:0} GB ({d.FreeGb:0} GB libres)"));
            var scr = System.Windows.Forms.Screen.PrimaryScreen;
            if (scr != null)
            {
                double k = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? new Window()).DpiScaleX;
                sp.Children.Add(Row("\uE7F4", $"Pantalla {scr.Bounds.Width}×{scr.Bounds.Height} · escala {k * 100:0} %"));
            }
            sp.Children.Add(Row("\uE77B", Environment.UserName));
        }
        bool big = s == WidgetSize.Grande;
        var upRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, big ? 13 : 7, 0, 0), Children = { Icon("\uE823", big ? 20 : 15), _up } };
        _up.Margin = new Thickness(big ? 11 : 9, 0, 0, 0);
        _up.VerticalAlignment = VerticalAlignment.Center;
        if (big) _up.FontSize = 13;
        sp.Children.Add(upRow);
        Root = sp;
    }

    FrameworkElement Row(string g, string text)
    {
        bool big = Size == WidgetSize.Grande;
        var t = T(text, big ? 13 : 12, FontWeights.Normal, "SubText");
        t.Margin = new Thickness(big ? 11 : 9, 0, 0, 0);
        t.MaxWidth = Inner.Width - (big ? 32 : 26);
        t.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, big ? 13 : 7, 0, 0), Children = { Icon(g, big ? 20 : 15), t } };
    }

    public override void Refresh(WidgetTick what)
    {
        if (!what.HasFlag(WidgetTick.Minute) && !what.HasFlag(WidgetTick.Style) && _up.Text.Length > 0) return;
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        _up.Text = up.TotalDays >= 1 ? $"Encendido hace {(int)up.TotalDays} d {up.Hours} h" : $"Encendido hace {up.Hours} h {up.Minutes:00} min";
    }
}

// ==================================================================== accesos rápidos
internal sealed class QuickAccessWidget : WidgetContent
{
    static readonly (string Name, string Glyph, string Target, Color Tint)[] Items =
    {
        ("Documentos", "\uE8A5", "shell:Personal", Color.FromRgb(0x0A, 0x84, 0xFF)),
        ("Descargas", "\uE896", "shell:Downloads", Color.FromRgb(0x30, 0xD1, 0x58)),
        ("Escritorio", "\uE7F4", "shell:Desktop", Color.FromRgb(0x64, 0xD2, 0xFF)),
        ("Imágenes", "\uEB9F", "shell:My Pictures", Color.FromRgb(0xFF, 0x9F, 0x0A)),
        ("Música", "\uEC4F", "shell:My Music", Color.FromRgb(0xFF, 0x37, 0x5F)),
        ("Vídeos", "\uE714", "shell:My Video", Color.FromRgb(0xBF, 0x5A, 0xF2)),
        ("Este equipo", "\uE7F8", "shell:MyComputerFolder", Color.FromRgb(0x8E, 0x8E, 0x93)),
        ("Papelera", "\uE74D", "shell:RecycleBinFolder", Color.FromRgb(0xFF, 0x45, 0x3A)),
        ("Configuración", "\uE713", "ms-settings:", Color.FromRgb(0x8E, 0x9A, 0xB0)),
    };

    public QuickAccessWidget(WidgetSize s) : base(s)
    {
        var (cols, count, tile, label) = s switch
        {
            WidgetSize.Pequeño => (2, 4, 38.0, 10.0),
            WidgetSize.Mediano => (4, 8, 38.0, 10.5),
            _ => (3, 9, 54.0, 12.0),
        };
        var grid = new UniformGrid { Columns = cols, Width = Inner.Width, Height = Inner.Height };
        foreach (var it in Items.Take(count))
        {
            var icon = Icon(it.Glyph, tile, it.Tint);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var name = T(it.Name, label, FontWeights.Medium);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 5, 0, 0);
            var cell = new Border
            {
                CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(s == WidgetSize.Pequeño ? 0 : 2),
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, name } }, ToolTip = "Abrir " + it.Name,
            };
            string target = it.Target;
            cell.MouseEnter += (_, _) => cell.SetResourceReference(Border.BackgroundProperty, "CardHover");
            cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            cell.MouseLeftButtonDown += (_, e) => e.Handled = true; // no arrastrar el widget desde un acceso
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    var psi = target.StartsWith("ms-settings:") ? new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }
                                                                : new System.Diagnostics.ProcessStartInfo("explorer.exe", target) { UseShellExecute = true };
                    System.Diagnostics.Process.Start(psi);
                }
                catch (Exception ex) { App.Log(ex); }
            };
            grid.Children.Add(cell);
        }
        Root = grid;
    }

    public override void Refresh(WidgetTick what) { }
}
