using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AzuraShell.Core;
using Microsoft.Win32;

namespace AzuraShell.UI;

/// <summary>Encabezado de grupo en las listas del Inicio (letra, categoría o tipo de resultado).</summary>
public sealed class LaunchHeader { public string Text { get; init; } = ""; }

sealed class RowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Row, Head;
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item is LaunchHeader ? Head : Row;
}

sealed class RowStyleSelector : StyleSelector
{
    public Style? Row, Head;
    public override Style? SelectStyle(object item, DependencyObject container) => item is LaunchHeader ? Head : Row;
}

/// <summary>Elemento que se puede abrir (app fijada, reciente, resultado): con estados de cursor, selección y arrastre.</summary>
sealed class Tile : Border
{
    internal LaunchItem Item = null!;
    internal bool Hot, Sel, Pin;
    internal FrameworkElement? Mark;
    internal FrameworkElement Icon = null!;
    internal Brush? Rest, RestBd;   // fondo y borde en reposo (las cápsulas tienen uno propio)
}

/// <summary>
/// Inicio de Azura («Neo Fluent Start»). Un lanzador propio en lugar del menú Inicio de Windows, que no se puede
/// rediseñar sin parchear archivos del sistema: el de Windows queda intacto y vuelve con solo desactivar este
/// (Ajustes → Inicio), sin reiniciar. Se adapta al tema activo:
///  · Azura, Neo Fluent e Isla: panel de vidrio sobre el dock (búsqueda, Favoritas, Recomendado, Todas las apps
///    por categorías, perfil y energía), cada uno con su propia identidad.
///  · Cumbre: lanzador a pantalla completa de cuadrícula paginada, cristal y categorías (como un Launchpad).
/// La ventana se crea una vez y se oculta al cerrar; solo se rehace si cambian el tema, el modo o el tamaño.
/// </summary>
public partial class Launcher : Window
{
    enum View { Home, All, Results }

    readonly App _app;
    Settings S => _app.Settings;
    IntPtr _h;
    bool _menuOpen, _closing, _dragging;
    DateTime _openedAt, _closedAt;

    string _key = "";
    string _style = "azura";
    bool _pad, _dark;
    Color _ac;
    View _view = View.Home, _baseView = View.Home;

    // común
    TextBox _query = null!;
    TextBlock _placeholder = null!;
    FrameworkElement _clear = null!;
    Grid _content = null!;
    readonly TranslateTransform _shift = new();
    readonly ScaleTransform _zoom = new(1, 1);
    Border? _tint;
    readonly List<TextBlock> _userNames = new();
    readonly List<(TextBlock initial, Ellipse pic)> _avatars = new();
    TextBlock? _greeting;

    // panel
    FrameworkElement _home = null!, _allView = null!, _resultsView = null!;
    UniformGrid _pinsHost = null!;
    Panel _freqHost = null!, _recentAppsHost = null!, _recentFilesHost = null!;
    FrameworkElement _recSection = null!, _freqBlock = null!, _recAppsBlock = null!, _recFilesBlock = null!;
    TextBlock _noPins = null!, _pinsInfo = null!;
    ListBox _allList = null!, _results = null!;
    StackPanel _rail = null!;
    Action<int>? _setTab;
    int _pinCols = 6, _recRows = 3;

    // Launchpad (Cumbre)
    Grid _padGrid = null!;
    StackPanel _dots = null!, _chips = null!;
    Border _shelf = null!;
    StackPanel _shelfHost = null!;
    int _page, _padCols = 7, _padRowsFull = 5, _padRowsShelf = 4;
    double _cellW = 140, _cellH = 128;
    string _chip = "fav";
    List<LaunchItem> _padFound = new();
    DateTime _wheelAt;

    // datos
    List<LaunchItem> _pins = new(), _recentFiles = new();
    List<AppUsage> _usage = new();
    AppCategory? _cat;

    Tile? _sel;

    // aspecto del tema
    Brush _hoverBg = Brushes.Transparent, _hoverBd = Brushes.Transparent, _selBg = Brushes.Transparent, _selBd = Brushes.Transparent;
    Brush? _mark;
    double _rTile = 10, _rSearch = 21, _hoverZoom = 1;

    internal Launcher(App app)
    {
        _app = app;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(_h) | Native.WS_EX_TOOLWINDOW));
        };
        Deactivated += (_, _) =>
        {
            if (_menuOpen || _dragging || !IsVisible || _closing) return;
            // justo al abrir, otra ventana puede robar el foco un instante: se recupera en vez de cerrar
            if (DateTime.Now - _openedAt < TimeSpan.FromMilliseconds(600)) { Dispatcher.BeginInvoke(ForceForeground); return; }
            CloseAnimated();
        };
        PreviewKeyDown += OnKey;
        _ = LoadUser();
    }

    /// <summary>Cambió el tema, el modo o la transparencia: se rehace al volver a abrir.</summary>
    public void ApplyGlass()
    {
        _key = "";
        if (IsVisible) HideNow();
    }

    // ================================================================ abrir / cerrar
    public void Toggle()
    {
        if (IsVisible && !_closing) { CloseAnimated(); return; }
        // el clic en el botón de Inicio que acaba de cerrarlo (al perder el foco) no lo vuelve a abrir
        if ((DateTime.Now - _closedAt).TotalMilliseconds < 250) return;
        Open();
    }

    void Open()
    {
        var wa = SystemParameters.WorkArea; // descuenta la barra superior y el dock si reserva espacio
        // el dock puede no reservar espacio: el Inicio se abre siempre por encima de él, sin taparlo ni quedar detrás
        double bottom = wa.Bottom;
        if (_app.Dock is { Running: true } d && d.TopDip is { } dockTop && dockTop > wa.Top + 200) bottom = Math.Min(bottom, dockTop);
        _pad = Design.IsCumbre(S);
        Rect r;
        if (_pad) r = new Rect(wa.Left, wa.Top, wa.Width, bottom - wa.Top);
        else
        {
            double w = Math.Clamp(wa.Width - 48, 520, 800), h = Math.Clamp(bottom - wa.Top - 24, 420, 760);
            r = new Rect(wa.Left + (wa.Width - w) / 2, bottom - h - 12, w, h);
        }
        var key = $"{S.Design}|{S.IsDarkNow()}|{S.Accent}|{S.SystemTransparency}|{S.GlassLevel}|{(int)r.Width}x{(int)r.Height}";
        if (key != _key) { _key = key; Build(r.Width, r.Height); }

        StopAnimations();
        Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_h)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        Glass.Apply(_h, S, _pad ? 1 : 2);

        _cat = null; _chip = "fav"; _page = 0;
        _query.Text = "";
        _baseView = View.Home;
        ShowView(View.Home);
        RefreshPins();
        if (_pad) { UpdateChips(); RenderPad(); }
        _ = LoadData();
        _openedAt = DateTime.Now;
        _closing = false;
        Show();
        Activate();
        ForceForeground();
        _query.Focus();
        AnimateIn(r.Top);
    }

    /// <summary>Al abrir una app: se oculta al instante (la app que se abre es la que debe verse).</summary>
    void HideNow()
    {
        StopAnimations();
        _closing = false;
        _closedAt = DateTime.Now;
        Hide();
    }

    public void CloseAnimated()
    {
        if (!IsVisible || _closing) return;
        _closing = true;
        _closedAt = DateTime.Now;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(_pad ? 170 : 130);
        var fade = new DoubleAnimation(0, dur) { EasingFunction = ease };
        fade.Completed += (_, _) => { if (_closing) { _closing = false; Hide(); StopAnimations(); } };
        _content.BeginAnimation(OpacityProperty, fade);
        if (_pad)
        {
            _tint?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, dur) { EasingFunction = ease });
            _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.05, dur) { EasingFunction = ease });
            _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.05, dur) { EasingFunction = ease });
        }
        else SlideWindow(Top, Top + 16, 130, easeIn: true);
    }

    void AnimateIn(double top)
    {
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        _content.Opacity = 0;
        _content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        if (_pad)
        {
            // como un Launchpad: el fondo se oscurece y la cuadrícula llega desde un poco más cerca
            _tint?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            var z = new DoubleAnimation(1.06, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
            _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, z);
            _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, z);
        }
        else
        {
            // el panel sube desde el dock con el vidrio, y el contenido llega un instante después
            SlideWindow(top + 26, top, 260, easeIn: false);
            _shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        }
    }

    EventHandler? _slide;

    /// <summary>Mueve la ventana entera (el desenfoque de Windows va con ella; no se puede animar su opacidad).</summary>
    void SlideWindow(double from, double to, double ms, bool easeIn)
    {
        if (_slide != null) CompositionTarget.Rendering -= _slide;
        var sw = Stopwatch.StartNew();
        Top = from;
        _slide = (_, _) =>
        {
            double t = Math.Min(1, sw.Elapsed.TotalMilliseconds / ms);
            double e = easeIn ? t * t * t : 1 - Math.Pow(1 - t, 4);
            Top = from + (to - from) * e;
            if (t >= 1 && _slide != null) { CompositionTarget.Rendering -= _slide; _slide = null; }
        };
        CompositionTarget.Rendering += _slide;
    }

    void StopAnimations()
    {
        if (_slide != null) { CompositionTarget.Rendering -= _slide; _slide = null; }
        if (_content == null) return;
        _content.BeginAnimation(OpacityProperty, null);
        _content.Opacity = 1;
        _tint?.BeginAnimation(OpacityProperty, null);
        if (_tint != null) _tint.Opacity = 1;
        _zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _zoom.ScaleX = _zoom.ScaleY = 1;
        _shift.BeginAnimation(TranslateTransform.YProperty, null);
        _shift.Y = 0;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);

    /// <summary>Abierto con la tecla Windows, Windows no siempre nos deja pasar al frente: se "comparte" la entrada con la ventana activa.</summary>
    void ForceForeground()
    {
        var fg = GetForegroundWindow();
        if (fg == _h) { Keyboard.Focus(_query); return; }
        uint other = GetWindowThreadProcessId(fg, IntPtr.Zero), me = GetCurrentThreadId();
        if (other != me && other != 0)
        {
            AttachThreadInput(me, other, true);
            SetForegroundWindow(_h);
            BringWindowToTop(_h);
            AttachThreadInput(me, other, false);
        }
        else SetForegroundWindow(_h);
        Keyboard.Focus(_query);
    }

    // ================================================================ datos
    bool _loading;

    async Task LoadData()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var files = Task.Run(() => AppCatalog.Recent(8)); // puede tocar discos lentos: nunca en el hilo de la interfaz
            var apps = await AppCatalog.LoadAsync();
            InitPins();
            RefreshPins();
            var own = S.StartUsage.ToList();
            _usage = await Task.Run(() => StartData.Usage(apps, own));
            _recentFiles = await files;
            FillRecommended();
            if (!_pad && _view == View.All) FillAll();
            if (_query.Text.Trim().Length > 0) Search();
            else if (_pad) { UpdateChips(); RenderPad(keepSelection: true); }
        }
        catch (Exception ex) { App.Log(ex); }
        finally { _loading = false; }
    }

    /// <summary>La primera vez: apps comunes + las fijadas en el dock.</summary>
    void InitPins()
    {
        if (S.StartPinsInit || AppCatalog.Cached is not { } apps) return;
        S.StartPinsInit = true;
        foreach (var id in AppCatalog.DefaultPins)
        {
            var a = apps.FirstOrDefault(x => x.Target.EndsWith("\\" + id, StringComparison.OrdinalIgnoreCase));
            if (a != null) S.StartPinned.Add(a.ToPin());
        }
        foreach (var p in S.Pinned)
            if (S.StartPinned.Count < 24 && !S.StartPinned.Any(x => Same(x, p.Target, p.Aumid, p.ExePath)))
                S.StartPinned.Add(new PinnedApp { Target = p.Target, Name = p.Name, Aumid = p.Aumid, ExePath = p.ExePath });
        S.Save();
    }

    static bool Same(PinnedApp p, string target, string? aumid, string? exe) =>
        string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase) ||
        (aumid != null && string.Equals(p.Aumid, aumid, StringComparison.OrdinalIgnoreCase)) ||
        (exe != null && aumid == null && p.Aumid == null && string.Equals(p.ExePath, exe, StringComparison.OrdinalIgnoreCase));

    int PinIndex(LaunchItem it) => S.StartPinned.FindIndex(p => Same(p, it.Target, it.Aumid, it.ExePath));
    bool IsDockPinned(LaunchItem i) => S.Pinned.Any(p => Same(p, i.Target, i.Aumid, i.ExePath));

    void RefreshPins()
    {
        var cat = AppCatalog.Cached;
        // la misma instancia que el catálogo: comparte el ícono ya cargado
        _pins = S.StartPinned.Take(24).Select(p =>
            cat?.FirstOrDefault(a => Same(p, a.Target, a.Aumid, a.ExePath))
            ?? new LaunchItem { Name = p.Name, Target = p.Target, Aumid = p.Aumid, ExePath = p.ExePath }).ToList();
        if (_pad) { if (_chip == "fav" && _query.Text.Trim().Length == 0) RenderPad(keepSelection: true); return; }

        _pinsHost.Children.Clear();
        foreach (var it in _pins.Take(_pinCols * 3)) _pinsHost.Children.Add(PinTile(it));
        _noPins.Visibility = _pins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _pinsInfo.Text = _pins.Count > 1 ? "Arrastra para ordenar" : "";
        if (_sel != null && !_sel.IsVisible) _sel = null;
    }

    void FillRecommended()
    {
        var recent = _usage.Where(u => DateTime.Now - u.Last < TimeSpan.FromDays(30)).OrderByDescending(u => u.Last).Take(_pad ? 5 : _recRows).ToList();
        var shown = recent.Select(u => u.Item).ToHashSet();
        var freq = _usage.Where(u => !shown.Contains(u.Item) && u.Count > 1).OrderByDescending(u => u.Count).ThenByDescending(u => u.Last).Take(_pad ? 0 : Math.Max(3, _pinCols - 1)).ToList();

        if (_pad)
        {
            _shelfHost.Children.Clear();
            foreach (var u in recent) _shelfHost.Children.Add(ShelfTile(u.Item, StartData.Ago(u.Last)));
            foreach (var f in _recentFiles.Take(Math.Max(3, 8 - recent.Count))) _shelfHost.Children.Add(ShelfTile(f, f.Detail));
            return;
        }
        _recentAppsHost.Children.Clear();
        foreach (var u in recent) _recentAppsHost.Children.Add(RowTile(u.Item, $"{StartData.Ago(u.Last)} · {Times(u.Count)}"));
        _recentFilesHost.Children.Clear();
        foreach (var f in _recentFiles.Take(_recRows)) _recentFilesHost.Children.Add(RowTile(f, f.Detail));
        _freqHost.Children.Clear();
        foreach (var u in freq) _freqHost.Children.Add(ChipTile(u.Item, Times(u.Count)));
        _freqBlock.Visibility = freq.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _recAppsBlock.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _recFilesBlock.Visibility = _recentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _recSection.Visibility = freq.Count + recent.Count + _recentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Times(int n) => n == 1 ? "1 vez" : $"{n} veces";

    // ================================================================ aspecto por tema
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Brush B(Color c) => Frozen(new SolidColorBrush(c));
    static Color W(double a) => Design.WithA(Colors.White, a);
    static Color K(double a) => Design.WithA(Color.FromRgb(0x0A, 0x10, 0x24), a);
    Brush Res(string k) => (Brush)FindResource(k);

    /// <summary>Temas de geometría precisa (Neo Fluent, Cyan Nexus): medidas compactas, líneas en vez de pastillas.</summary>
    bool Angular => _style is "hud" or "nexus" or "mecha";
    double RA => _style == "mecha" ? 2 : _style == "nexus" ? 3 : 5;

    void ComputeLook()
    {
        _style = Design.Style(S);
        _dark = S.IsDarkNow();
        _ac = Design.AccentColor(S);
        _mark = null;
        switch (_style)
        {
            case "hud": // Neo Fluent: medidas de Windows 11, selección con píldora de luz azul → violeta, sin brillos
                _rTile = 7; _rSearch = 7; _hoverZoom = 1;
                _hoverBg = B(_dark ? W(.06) : K(.05)); _hoverBd = Res("CardBorder");
                _selBg = B(Design.WithA(_ac, _dark ? .16 : .12));
                _selBd = Frozen(new LinearGradientBrush(Design.WithA(_ac, .55), Design.WithA(Design.NeoViolet, .35), 0));
                _mark = Frozen(new LinearGradientBrush(_ac, Design.NeoViolet, 0));
                break;
            case "nexus": // Cyan Nexus: geometría angular, selección con velo cian y línea cian; sin brillos
                _rTile = 4; _rSearch = 4; _hoverZoom = 1;
                _hoverBg = B(Design.WithA(Design.NexusIce, .07)); _hoverBd = B(Design.WithA(Design.NexusIce, .22));
                _selBg = B(Design.WithA(_ac, .16));
                _selBd = B(Design.WithA(_ac, .6));
                _mark = B(_ac);
                break;
            case "mecha": // Neo Mecha (anime de acción): esquinas rectas, selección roja con borde duro; marca roja con trazo cian
                _rTile = 0; _rSearch = 0; _hoverZoom = 1.04;
                _hoverBg = B(Design.WithA(Design.MechaWhite, .06)); _hoverBd = B(Design.WithA(Design.MechaWhite, .28));
                _selBg = B(Design.WithA(_ac, .22));
                _selBd = B(_ac);
                _mark = Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new(_ac, 0), new(_ac, .78), new(Colors.Transparent, .78), new(Colors.Transparent, .84), new(Design.MechaCyan, .84), new(Design.MechaCyan, 1),
                }, 0));
                break;
            case "isla": // Isla: formas blandas y amplias, resaltado suave sin bordes
                _rTile = 18; _rSearch = 24; _hoverZoom = 1.06;
                _hoverBg = Res("CardHover"); _hoverBd = Brushes.Transparent;
                _selBg = B(Design.WithA(_ac, _dark ? .26 : .2)); _selBd = Brushes.Transparent;
                break;
            case "cumbre": // Launchpad: sin fondos; la selección es un cristal claro
                _rTile = 20; _rSearch = 18; _hoverZoom = 1.08;
                _hoverBg = B(W(.10)); _hoverBd = Brushes.Transparent;
                _selBg = B(W(.16)); _selBd = B(W(.30));
                break;
            default: // Azura: cristal azul con luz del color de énfasis
                _rTile = 12; _rSearch = 23; _hoverZoom = 1.05;
                _hoverBg = Res("CardHover"); _hoverBd = Brushes.Transparent;
                _selBg = B(Design.WithA(_ac, _dark ? .28 : .2)); _selBd = B(Design.WithA(_ac, .65));
                break;
        }
        Resources["LHover"] = _hoverBg;
        Resources["LSel"] = _selBg;
        Resources["LSelBd"] = _selBd;
        Resources["LMark"] = _mark ?? Brushes.Transparent;
        Resources["LRowRadius"] = new CornerRadius(Angular ? RA : _style == "isla" ? 14 : 9);
        Resources["LHead"] = Angular ? B(Design.WithA(_ac, .95)) : Res("SubText");
    }

    /// <summary>Luz ambiental de fondo de cada tema (detrás de todo, sin captar el ratón).</summary>
    Brush? Ambient()
    {
        switch (_style)
        {
            case "hud":
            {
                var g = new DrawingGroup();
                var a = new RadialGradientBrush(Design.WithA(_ac, _dark ? .13 : .08), Design.WithA(_ac, 0)) { Center = new Point(.5, 0), GradientOrigin = new Point(.5, 0), RadiusX = .6, RadiusY = .45 };
                var v = new RadialGradientBrush(Design.WithA(Design.NeoViolet, _dark ? .10 : .06), Design.WithA(Design.NeoViolet, 0)) { Center = new Point(1, 1), GradientOrigin = new Point(1, 1), RadiusX = .55, RadiusY = .5 };
                g.Children.Add(new GeometryDrawing(a, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                g.Children.Add(new GeometryDrawing(v, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                return Frozen(new DrawingBrush(g) { Stretch = Stretch.Fill });
            }
            case "mecha":
            {
                // portada de anime: un tajo rojo en diagonal arriba a la derecha y líneas de velocidad tenues
                var g = new DrawingGroup();
                g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                var slash = new StreamGeometry();
                using (var x = slash.Open())
                {
                    x.BeginFigure(new Point(.78, 0), true, true);
                    x.LineTo(new Point(1, 0), true, false);
                    x.LineTo(new Point(1, .05), true, false);
                    x.LineTo(new Point(.70, .30), true, false);
                    x.LineTo(new Point(.62, .30), true, false);
                }
                g.Children.Add(new GeometryDrawing(B(Design.WithA(_ac, .10)), null, slash));
                var pen = new Pen(B(Design.WithA(Design.MechaWhite, .035)), .0015);
                for (int i = 0; i < 9; i++)
                    g.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(.05 + i * .11, 1), new Point(.45 + i * .11, 0))));
                return Frozen(new DrawingBrush(g) { Stretch = Stretch.Fill });
            }
            case "nexus":
            {
                // luz cian contenida arriba al centro y la malla digital como fondo ambiental
                var g = new DrawingGroup();
                var a = new RadialGradientBrush(Design.WithA(_ac, .10), Design.WithA(_ac, 0)) { Center = new Point(.5, 0), GradientOrigin = new Point(.5, 0), RadiusX = .55, RadiusY = .4 };
                g.Children.Add(new GeometryDrawing(a, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                return Frozen(new DrawingBrush(g) { Stretch = Stretch.Fill });
            }
            case "isla":
                return Frozen(new LinearGradientBrush(Design.WithA(_ac, _dark ? .14 : .12), Design.WithA(_ac, 0), 90) { EndPoint = new Point(0, .4) });
            case "azura":
            {
                var g = new DrawingGroup();
                var a = new RadialGradientBrush(Design.WithA(_ac, _dark ? .30 : .18), Design.WithA(_ac, 0)) { Center = new Point(.12, 0), GradientOrigin = new Point(.12, 0), RadiusX = .7, RadiusY = .5 };
                var c = Color.FromRgb(0x22, 0xD3, 0xEE);
                var b = new RadialGradientBrush(Design.WithA(c, _dark ? .12 : .08), Design.WithA(c, 0)) { Center = new Point(.95, .05), GradientOrigin = new Point(.95, .05), RadiusX = .45, RadiusY = .35 };
                g.Children.Add(new GeometryDrawing(a, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
                return Frozen(new DrawingBrush(g) { Stretch = Stretch.Fill });
            }
        }
        return null;
    }

    // ================================================================ construcción
    void Build(double w, double h)
    {
        ComputeLook();
        _sel = null;
        _userNames.Clear();
        _avatars.Clear();
        _greeting = null;
        Host.Children.Clear();
        if (_pad) BuildPad(w, h); else BuildPanel(w, h);
        ApplyUser();
    }

    TextBlock Txt(string s, double size, bool sub = false, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = s, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (weight != null) t.FontWeight = weight.Value;
        if (sub) t.SetResourceReference(ForegroundProperty, "SubText");
        return t;
    }

    static void Zoom(FrameworkElement f, double to, double ms = 160)
    {
        if (f.RenderTransform is not ScaleTransform st || st.IsFrozen)
        {
            f.RenderTransformOrigin = new Point(.5, .5);
            f.RenderTransform = st = new ScaleTransform(1, 1);
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Botón redondo con ícono del tema (accesos rápidos, energía).</summary>
    Border IconButton(string glyph, string tip, Action click, double size = 38, double icon = 22)
    {
        var rest = _pad ? B(W(.14)) : Brushes.Transparent;
        var b = new Border
        {
            Width = size, Height = size, Cursor = Cursors.Hand, ToolTip = tip, Background = rest,
            CornerRadius = new CornerRadius(_pad || _style == "isla" ? size / 2 : Angular ? RA : 10),
            BorderThickness = new Thickness(1), BorderBrush = _pad ? B(W(.22)) : Brushes.Transparent,
            Child = new ThemeIcon(glyph, icon) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.MouseEnter += (_, _) => { b.Background = _pad ? B(W(.24)) : _hoverBg; if (!_pad) b.BorderBrush = _hoverBd; };
        b.MouseLeave += (_, _) => { b.Background = rest; b.BorderBrush = _pad ? B(W(.22)) : Brushes.Transparent; Zoom(b, 1); };
        b.MouseLeftButtonDown += (_, e) => { e.Handled = true; Zoom(b, .92, 80); };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Zoom(b, 1); click(); };
        return b;
    }

    /// <summary>Foto de la cuenta (o su inicial sobre el color de énfasis).</summary>
    Grid Avatar(double size)
    {
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Ellipse { Fill = Frozen(new LinearGradientBrush(Design.WithA(_ac, 1), _style == "hud" ? Design.NeoViolet : _style == "nexus" ? Design.NexusIce : _style == "mecha" ? Design.MechaSteel : Design.WithA(_ac, .7), 45)) });
        var ini = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = size * .42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var pic = new Ellipse { Visibility = Visibility.Collapsed };
        g.Children.Add(ini);
        g.Children.Add(pic);
        if (_pad) g.Children.Add(new Ellipse { Stroke = B(W(.35)), StrokeThickness = 1 });
        _avatars.Add((ini, pic));
        return g;
    }

    // ---------------------------------------------------------------- búsqueda
    FrameworkElement BuildSearch(double height, double fontSize)
    {
        _query = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = fontSize, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0), CaretBrush = B(_pad ? Colors.White : _ac),
        };
        var tpl = new ControlTemplate(typeof(TextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        tpl.VisualTree = host;
        _query.Template = tpl;
        if (_pad) _query.Foreground = Brushes.White; else _query.SetResourceReference(ForegroundProperty, "Text");
        _query.TextChanged += (_, _) => QueryChanged();

        _placeholder = new TextBlock
        {
            Text = _pad ? "Buscar" : "Busca apps, configuración y archivos", FontSize = fontSize, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        if (_pad) { _placeholder.Foreground = B(W(.6)); }
        else _placeholder.SetResourceReference(ForegroundProperty, "SubText");

        var glyph = new TextBlock { Text = "\uE721", FontSize = fontSize + 1, VerticalAlignment = VerticalAlignment.Center };
        glyph.FontFamily = (FontFamily)FindResource("Icons");
        if (_pad) glyph.Foreground = B(W(.75)); else glyph.Foreground = Angular ? B(_ac) : Res("SubText");

        var clearBtn = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
            Background = Brushes.Transparent, ToolTip = "Borrar",
            Child = new TextBlock { Text = "\uE711", FontSize = 10, FontFamily = (FontFamily)FindResource("Icons"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        clearBtn.MouseEnter += (_, _) => clearBtn.Background = _pad ? B(W(.18)) : _hoverBg;
        clearBtn.MouseLeave += (_, _) => clearBtn.Background = Brushes.Transparent;
        clearBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; _query.Text = ""; _query.Focus(); };
        _clear = clearBtn;

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(glyph);
        Grid.SetColumn(_placeholder, 1); g.Children.Add(_placeholder);
        Grid.SetColumn(_query, 1); g.Children.Add(_query);
        Grid.SetColumn(clearBtn, 2); g.Children.Add(clearBtn);

        var box = new Border
        {
            Height = height, CornerRadius = new CornerRadius(_rSearch), BorderThickness = new Thickness(1), Child = g,
            Padding = new Thickness(_pad ? 12 : 16, 0, 8, 0), Cursor = Cursors.IBeam,
        };
        box.MouseLeftButtonDown += (_, _) => _query.Focus();
        if (_pad) { box.Background = B(W(.16)); box.BorderBrush = B(W(.30)); return box; }

        box.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        box.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        var grid = new Grid();
        grid.Children.Add(box);
        if (Angular)
        {
            // Windows 11: línea de énfasis en el borde inferior del campo activo
            var line = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(_rSearch, 0, _rSearch, 0), CornerRadius = new CornerRadius(1), Background = _mark, Opacity = 0 };
            grid.Children.Add(line);
            _query.GotKeyboardFocus += (_, _) => line.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            _query.LostKeyboardFocus += (_, _) => line.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        }
        else
        {
            // Azura e Isla: halo suave del color de énfasis al escribir
            var glow = new DropShadowEffect { Color = _ac, BlurRadius = 18, ShadowDepth = 0, Opacity = 0 };
            box.Effect = glow;
            _query.GotKeyboardFocus += (_, _) => { box.BorderBrush = B(Design.WithA(_ac, .7)); glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(_dark ? .45 : .3, TimeSpan.FromMilliseconds(200))); };
            _query.LostKeyboardFocus += (_, _) => { box.SetResourceReference(Border.BorderBrushProperty, "ControlBorder"); glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200))); };
        }
        return grid;
    }

    // ---------------------------------------------------------------- panel (Azura, Neo Fluent, Isla)
    void BuildPanel(double w, double h)
    {
        double padX = _style == "isla" ? 30 : 28;
        _pinCols = Math.Clamp((int)((w - padX * 2) / 108), 4, 7);
        _recRows = h > 840 ? 3 : 2;

        var surface = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
        surface.SetResourceReference(Border.BackgroundProperty, "WindowTint");
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassEdge");
        Host.Children.Add(surface);
        if (Ambient() is { } amb) Host.Children.Add(new Border { Background = amb, CornerRadius = new CornerRadius(8), IsHitTestVisible = false });
        if (Angular)
        {
            var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(40, 1, 40, 0), IsHitTestVisible = false };
            line.SetResourceReference(Border.BackgroundProperty, "GlassLine");
            Host.Children.Add(line);
        }

        _content = new Grid { RenderTransform = _shift };
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition());
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Host.Children.Add(_content);

        // --- encabezado: saludo con el perfil, accesos rápidos y búsqueda destacada
        var top = new Grid { Margin = new Thickness(padX, 20, padX - 6, 0) };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _greeting = Txt("", _style == "isla" ? 17 : 16, weight: FontWeights.SemiBold);
        _greeting.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplay");
        top.Children.Add(_greeting);
        var quick = new StackPanel { Orientation = Orientation.Horizontal };
        quick.Children.Add(IconButton("\uE9E9", "Configuración rápida", OpenQuick, 38, 24));
        quick.Children.Add(IconButton("\uEC50", "Explorador de archivos", () => { HideNow(); Shell.Launch("explorer.exe"); }, 38, 24));
        quick.Children.Add(IconButton("\uE713", "Configuración de Windows", () => OpenUri("ms-settings:"), 38, 24));
        quick.Children.Add(IconButton("\uE771", "Temas y apariencia (Azura)", () => { HideNow(); _app.OpenSettings("temas"); }, 38, 24));
        Grid.SetColumn(quick, 1);
        top.Children.Add(quick);

        var head = new StackPanel();
        head.Children.Add(top);
        var search = BuildSearch(_style == "isla" ? 48 : 44, 14);
        search.Margin = new Thickness(padX, 12, padX, 0);
        head.Children.Add(search);
        _content.Children.Add(head);

        // --- pestañas
        var tabs = Segment(new[] { "Inicio", "Todas las apps" }, i => ShowView(i == 0 ? View.Home : View.All), out _setTab);
        tabs.Margin = new Thickness(padX, 14, padX, 4);
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(tabs, 1);
        _content.Children.Add(tabs);

        // --- cuerpo
        var body = new Grid { Margin = new Thickness(padX - 10, 8, padX - 10, 8) };
        Grid.SetRow(body, 2);
        _content.Children.Add(body);
        _home = BuildHome();
        _allView = BuildAll();
        _resultsView = BuildResults();
        body.Children.Add(_home);
        body.Children.Add(_allView);
        body.Children.Add(_resultsView);

        // --- pie: perfil, sesión y energía
        var foot = BuildFooter(padX);
        Grid.SetRow(foot, 3);
        _content.Children.Add(foot);
    }

    /// <summary>Selector de vista. Neo Fluent: pestañas con subrayado de luz (Windows 11); Azura e Isla: cápsula segmentada.</summary>
    FrameworkElement Segment(string[] labels, Action<int> pick, out Action<int> set)
    {
        var items = new List<(Border b, TextBlock t, Border? line)>();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        void Set(int sel)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var (b, t, line) = items[i];
                bool on = i == sel;
                t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                if (Angular)
                {
                    if (on) t.SetResourceReference(ForegroundProperty, "Text"); else t.SetResourceReference(ForegroundProperty, "SubText");
                    line!.Visibility = on ? Visibility.Visible : Visibility.Hidden;
                }
                else if (_style == "azura")
                {
                    b.Background = on ? B(_ac) : Brushes.Transparent;
                    if (on) t.Foreground = Brushes.White; else t.SetResourceReference(ForegroundProperty, "SubText");
                }
                else
                {
                    b.Background = on ? (_dark ? B(W(.16)) : B(W(.95))) : Brushes.Transparent;
                    b.Effect = on && !_dark ? new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = .12, Color = Colors.Black } : null;
                    if (on) t.SetResourceReference(ForegroundProperty, "Text"); else t.SetResourceReference(ForegroundProperty, "SubText");
                }
            }
        }
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var t = new TextBlock { Text = labels[i], FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var g = new Grid();
            g.Children.Add(t);
            Border? line = null;
            if (Angular)
            {
                line = new Border { Width = 18, Height = 3, CornerRadius = new CornerRadius(1.5), Background = _mark, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
                g.Children.Add(line);
            }
            var b = new Border
            {
                Child = g, Cursor = Cursors.Hand, Padding = Angular ? new Thickness(12, 6, 12, 6) : new Thickness(16, 6, 16, 6),
                CornerRadius = new CornerRadius(Angular ? RA : 16), Margin = new Thickness(0, 0, Angular ? 2 : 0, 0),
                Background = Brushes.Transparent,
            };
            if (Angular) { b.Height = 36; t.Margin = new Thickness(0, 0, 0, 4); }
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(idx); };
            b.MouseEnter += (_, _) => { if (Angular) b.Background = _hoverBg; };
            b.MouseLeave += (_, _) => { if (Angular) b.Background = Brushes.Transparent; };
            items.Add((b, t, line));
            row.Children.Add(b);
        }
        set = Set;
        Set(0);
        if (Angular) return row;
        var pill = new Border { CornerRadius = new CornerRadius(19), Padding = new Thickness(3), Child = row, BorderThickness = new Thickness(1) };
        pill.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        pill.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        return pill;
    }

    FrameworkElement SectionHead(string title, TextBlock? right = null, double top = 6)
    {
        var d = new DockPanel { Margin = new Thickness(10, top, 10, 8), LastChildFill = true };
        if (right != null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        var t = Txt(title, _style == "isla" ? 15 : 14, weight: FontWeights.SemiBold);
        d.Children.Add(t);
        return d;
    }

    TextBlock SubHead(string s)
    {
        var t = Txt(s, 12, sub: true, weight: FontWeights.SemiBold);
        t.Margin = new Thickness(10, 2, 0, 6);
        if (Angular) t.Foreground = B(Design.WithA(_ac, .9));
        return t;
    }

    FrameworkElement BuildHome()
    {
        var st = new StackPanel();
        _pinsInfo = Txt("", 12, sub: true);
        st.Children.Add(SectionHead("Favoritas", _pinsInfo, 2));
        _pinsHost = new UniformGrid { Columns = _pinCols, HorizontalAlignment = HorizontalAlignment.Left };
        st.Children.Add(_pinsHost);
        _noPins = Txt("Clic derecho en cualquier app → «Fijar en Favoritas».", 12.5, sub: true);
        _noPins.Margin = new Thickness(10, 4, 0, 10);
        st.Children.Add(_noPins);

        var rec = new StackPanel();
        rec.Children.Add(SectionHead("Recomendado", null, 16));
        var freq = new StackPanel();
        freq.Children.Add(SubHead("Más usadas"));
        _freqHost = new WrapPanel { Margin = new Thickness(6, 0, 0, 8) };
        freq.Children.Add(_freqHost);
        _freqBlock = freq;
        rec.Children.Add(freq);

        var two = new Grid();
        two.ColumnDefinitions.Add(new ColumnDefinition());
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        two.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel();
        left.Children.Add(SubHead("Apps recientes"));
        _recentAppsHost = new StackPanel();
        left.Children.Add(_recentAppsHost);
        _recAppsBlock = left;
        var right = new StackPanel();
        right.Children.Add(SubHead("Archivos recientes"));
        _recentFilesHost = new StackPanel();
        right.Children.Add(_recentFilesHost);
        _recFilesBlock = right;
        Grid.SetColumn(right, 2);
        two.Children.Add(left);
        two.Children.Add(right);
        rec.Children.Add(two);
        _recSection = rec;
        _recSection.Visibility = Visibility.Collapsed;
        st.Children.Add(rec);

        return new ScrollViewer { Content = st, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    }

    ListBox MakeList()
    {
        var l = new ListBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            ItemTemplateSelector = new RowTemplateSelector { Row = (DataTemplate)FindResource("RowTpl"), Head = (DataTemplate)FindResource("HeadTpl") },
            ItemContainerStyleSelector = new RowStyleSelector { Row = (Style)FindResource("RowItem"), Head = (Style)FindResource("HeadItem") },
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(l, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(l, true);
        VirtualizingPanel.SetScrollUnit(l, ScrollUnit.Pixel);
        l.SetResourceReference(ForegroundProperty, "Text");
        return l;
    }

    FrameworkElement BuildAll()
    {
        var g = new Grid { Visibility = Visibility.Collapsed };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(186) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        _rail = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        g.Children.Add(new ScrollViewer { Content = _rail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var sep = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "CardBorder");
        Grid.SetColumn(sep, 1);
        g.Children.Add(sep);
        _allList = MakeList();
        Grid.SetColumn(_allList, 2);
        g.Children.Add(_allList);
        return g;
    }

    FrameworkElement BuildResults()
    {
        _results = MakeList();
        _results.Visibility = Visibility.Collapsed;
        return _results;
    }

    /// <summary>Categoría de la barra lateral de «Todas las apps».</summary>
    Border RailItem(string name, string glyph, int count, bool on, Action pick)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new ThemeIcon(glyph, 20) { State = on && !Angular ? IconState.Active : IconState.Normal, HorizontalAlignment = HorizontalAlignment.Left });
        var t = Txt(name, 13, weight: on ? FontWeights.SemiBold : FontWeights.Normal);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        var c = Txt(count.ToString(), 11.5, sub: true);
        Grid.SetColumn(c, 2);
        g.Children.Add(c);
        var outer = new Grid();
        var b = new Border
        {
            Child = g, Height = 38, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand,
            CornerRadius = new CornerRadius(Angular ? RA : _style == "isla" ? 14 : 9), BorderThickness = new Thickness(1),
            Background = on ? _selBg : Brushes.Transparent, BorderBrush = on && _style == "azura" ? _selBd : Brushes.Transparent,
        };
        if (!on)
        {
            b.MouseEnter += (_, _) => { b.Background = _hoverBg; b.BorderBrush = _hoverBd; };
            b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; b.BorderBrush = Brushes.Transparent; };
        }
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(); };
        outer.Children.Add(b);
        if (on && _mark != null)
            outer.Children.Add(new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = Frozen(new LinearGradientBrush(_ac, Design.NeoViolet, 90)), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false });
        return new Border { Child = outer };
    }

    FrameworkElement BuildFooter(double padX)
    {
        var foot = new Border { Height = 66, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 8, 8) };
        foot.SetResourceReference(Border.BackgroundProperty, "SidebarTint");
        foot.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        var d = new DockPanel { Margin = new Thickness(padX - 8, 0, padX - 8, 0), LastChildFill = false };
        foot.Child = d;

        // perfil: foto, nombre y opciones de sesión
        var prof = new StackPanel { Orientation = Orientation.Horizontal };
        prof.Children.Add(Avatar(34));
        var names = new StackPanel { Margin = new Thickness(11, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var nm = Txt("", 13, weight: FontWeights.SemiBold);
        _userNames.Add(nm);
        names.Children.Add(nm);
        names.Children.Add(Txt("Cuenta y sesión", 11.5, sub: true));
        prof.Children.Add(names);
        var chev = new TextBlock { Text = "\uE70E", FontSize = 9, FontFamily = (FontFamily)FindResource("Icons"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2, 0, 0) };
        chev.SetResourceReference(ForegroundProperty, "SubText");
        prof.Children.Add(chev);
        var profBtn = new Border { Child = prof, Padding = new Thickness(8, 6, 12, 6), CornerRadius = new CornerRadius(_style == "isla" ? 22 : Angular ? RA : 10), Cursor = Cursors.Hand, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Perfil y opciones de sesión", BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent };
        profBtn.MouseEnter += (_, _) => { profBtn.Background = _hoverBg; profBtn.BorderBrush = _hoverBd; };
        profBtn.MouseLeave += (_, _) => { profBtn.Background = Brushes.Transparent; profBtn.BorderBrush = Brushes.Transparent; };
        profBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; SessionMenu(profBtn, PlacementMode.Top); };
        d.Children.Add(profBtn);

        // energía: a la vista, con confirmación en un segundo clic para lo que cierra la sesión
        var power = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        power.Children.Add(PowerButton("\uE72E", "Bloquear", null, () => LockWorkStation()));
        power.Children.Add(PowerButton("\uE708", "Suspender", null, () => SetSuspendState(false, false, false)));
        power.Children.Add(PowerButton("\uE777", "Reiniciar", "¿Reiniciar?", () => RunShutdown("/r /t 0")));
        power.Children.Add(PowerButton("\uE7E8", "Apagar", "¿Apagar?", () => RunShutdown("/s /t 0")));
        DockPanel.SetDock(power, Dock.Right);
        d.Children.Add(power);
        return foot;
    }

    /// <summary>Botón de energía. Si pide confirmación, el primer clic lo «arma» (se ve en rojo con el texto) durante 3 s.</summary>
    Border PowerButton(string glyph, string tip, string? confirm, Action act)
    {
        Border b = null!;
        bool armed = false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        var icon = new ThemeIcon(glyph, 24) { VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = confirm ?? "", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), Visibility = Visibility.Collapsed };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(icon);
        sp.Children.Add(label);
        void Disarm()
        {
            armed = false; timer.Stop();
            label.Visibility = Visibility.Collapsed;
            b.Background = Brushes.Transparent;
            b.MinWidth = 40; b.Padding = new Thickness(0);
        }
        timer.Tick += (_, _) => Disarm();
        b = new Border
        {
            Child = sp, MinWidth = 40, Height = 40, Margin = new Thickness(3, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = tip,
            CornerRadius = new CornerRadius(_style == "isla" ? 20 : Angular ? RA : 10), Background = Brushes.Transparent,
        };
        b.MouseEnter += (_, _) => { if (!armed) b.Background = _hoverBg; };
        b.MouseLeave += (_, _) => { if (!armed) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (confirm == null || armed) { Disarm(); HideNow(); act(); return; }
            armed = true;
            label.Visibility = Visibility.Visible;
            b.Padding = new Thickness(10, 0, 10, 0);
            b.Background = B(Color.FromRgb(0xC4, 0x2B, 0x1C));
            timer.Start();
        };
        return b;
    }

    // ---------------------------------------------------------------- Launchpad (Cumbre)
    void BuildPad(double w, double h)
    {
        // velo sobre el escritorio desenfocado; texto siempre claro, como un Launchpad
        _tint = new Border { Background = B(S.SystemTransparency ? Color.FromArgb(_dark ? (byte)0x80 : (byte)0x66, 0x14, 0x14, 0x1A) : Color.FromRgb(0x1C, 0x1C, 0x22)) };
        Host.Children.Add(_tint);

        _content = new Grid { RenderTransformOrigin = new Point(.5, .5), RenderTransform = _zoom, Background = Brushes.Transparent };
        TextElement.SetForeground(_content, Brushes.White);
        for (int i = 0; i < 4; i++) _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Insert(3, new RowDefinition());
        Host.Children.Add(_content);
        _content.MouseLeftButtonUp += (_, e) =>
        {
            // clic en un espacio vacío: se cierra (como en un Launchpad)
            if (e.OriginalSource == _content || e.OriginalSource == _padGrid) CloseAnimated();
        };
        _content.PreviewMouseWheel += (_, e) =>
        {
            if ((DateTime.Now - _wheelAt).TotalMilliseconds < 280) return;
            _wheelAt = DateTime.Now;
            PageTo(_page + (e.Delta < 0 ? 1 : -1), e.Delta < 0 ? 1 : -1);
        };

        // barra: perfil a la izquierda, búsqueda al centro, accesos y energía a la derecha
        var bar = new Grid { Margin = new Thickness(32, 22, 32, 0), Height = 40 };
        var prof = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Perfil y opciones de sesión" };
        prof.Children.Add(Avatar(34));
        _greeting = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Effect = TextShadow() };
        prof.Children.Add(_greeting);
        prof.MouseLeftButtonUp += (_, e) => { e.Handled = true; SessionMenu(prof, PlacementMode.Bottom); };
        bar.Children.Add(prof);
        var search = BuildSearch(36, 14);
        search.Width = Math.Min(360, w * .3);
        search.HorizontalAlignment = HorizontalAlignment.Center;
        bar.Children.Add(search);
        var quick = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Border Q(string g, string tip, Action a) { var b = IconButton(g, tip, a, 40, 28); b.Margin = new Thickness(8, 0, 0, 0); return b; }
        quick.Children.Add(Q("\uE9E9", "Centro de control", OpenQuick));
        quick.Children.Add(Q("\uE713", "Configuración de Windows", () => OpenUri("ms-settings:")));
        quick.Children.Add(Q("\uE771", "Temas y apariencia (Azura)", () => { HideNow(); _app.OpenSettings("temas"); }));
        Border? pw = null;
        pw = Q("\uE7E8", "Energía", () => PowerMenu(pw!));
        quick.Children.Add(pw);
        bar.Children.Add(quick);
        _content.Children.Add(bar);

        // categorías
        _chips = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        Grid.SetRow(_chips, 1);
        _content.Children.Add(_chips);

        // estante de recientes (solo en Favoritas)
        _shelfHost = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var shelfIn = new StackPanel();
        var shelfTitle = new TextBlock { Text = "Recientes", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B(W(.75)), Margin = new Thickness(14, 0, 0, 6) };
        shelfIn.Children.Add(shelfTitle);
        shelfIn.Children.Add(_shelfHost);
        _shelf = new Border
        {
            Child = shelfIn, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(10, 10, 10, 8),
            CornerRadius = new CornerRadius(22), Background = B(W(.10)), BorderBrush = Frozen(new LinearGradientBrush(W(.34), W(.08), 90)), BorderThickness = new Thickness(1),
        };
        Grid.SetRow(_shelf, 2);
        _content.Children.Add(_shelf);

        // cuadrícula paginada
        double usableW = w - Math.Max(120, w * .12);
        _padCols = Math.Clamp((int)(usableW / 150), 4, 8);
        _cellW = Math.Min(170, usableW / _padCols);
        _cellH = 132;
        double gridFull = h - (22 + 40) - (18 + 34) - 56;       // barra, categorías y puntos
        _padRowsFull = Math.Clamp((int)(gridFull / _cellH), 2, 6);
        _padRowsShelf = Math.Clamp((int)((gridFull - 128) / _cellH), 1, 6);
        _padGrid = new Grid { Margin = new Thickness(0, 14, 0, 0), ClipToBounds = false };
        Grid.SetRow(_padGrid, 3);
        _content.Children.Add(_padGrid);

        _dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 22), Height = 28 };
        Grid.SetRow(_dots, 4);
        _content.Children.Add(_dots);
        UpdateChips();
    }

    static DropShadowEffect TextShadow() => new() { BlurRadius = 6, ShadowDepth = 1, Opacity = .55, Color = Colors.Black };

    void UpdateChips()
    {
        if (!_pad) return;
        _chips.Children.Clear();
        var apps = AppCatalog.Cached;
        void Chip(string key, string text)
        {
            bool on = _chip == key && _query.Text.Trim().Length == 0;
            var t = new TextBlock { Text = text, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? Brushes.White : B(W(.78)) };
            var b = new Border
            {
                Child = t, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(15), Cursor = Cursors.Hand,
                Background = on ? B(W(.24)) : Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = on ? B(W(.34)) : Brushes.Transparent,
            };
            if (!on)
            {
                b.MouseEnter += (_, _) => b.Background = B(W(.12));
                b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            }
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectChip(key); };
            _chips.Children.Add(b);
        }
        Chip("fav", "Favoritas");
        Chip("all", "Todas");
        foreach (AppCategory c in Enum.GetValues<AppCategory>())
            if (apps == null || apps.Any(a => StartData.Category(a) == c)) Chip(c.ToString(), StartData.CategoryName(c));
    }

    void SelectChip(string key)
    {
        _chip = key;
        _page = 0;
        if (_query.Text.Length > 0) _query.Text = ""; // vuelve a la categoría
        UpdateChips();
        RenderPad();
    }

    List<LaunchItem> PadItems()
    {
        if (_query.Text.Trim().Length > 0) return _padFound;
        var apps = AppCatalog.Cached ?? new List<LaunchItem>();
        if (_chip == "fav") return _pins;
        if (_chip == "all") return apps;
        var c = Enum.Parse<AppCategory>(_chip);
        return apps.Where(a => StartData.Category(a) == c).ToList();
    }

    int PadPerPage => _padCols * (ShelfVisible ? _padRowsShelf : _padRowsFull);
    bool ShelfVisible => _chip == "fav" && _query.Text.Trim().Length == 0 && _shelfHost.Children.Count > 0;

    void RenderPad(bool keepSelection = false, int dir = 0)
    {
        if (!_pad) return;
        _shelf.Visibility = ShelfVisible ? Visibility.Visible : Visibility.Collapsed;
        var items = PadItems();
        int per = PadPerPage, pages = Math.Max(1, (items.Count + per - 1) / per);
        _page = Math.Clamp(_page, 0, pages - 1);
        bool pins = _chip == "fav" && _query.Text.Trim().Length == 0;
        int rows = Math.Max(1, (Math.Min(per, items.Count - _page * per) + _padCols - 1) / _padCols);
        var grid = new UniformGrid { Columns = _padCols, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        foreach (var it in items.Skip(_page * per).Take(per)) grid.Children.Add(PadTile(it, pins));
        // con pocas apps la fila queda centrada igual que un Launchpad: se completa la última con huecos
        for (int i = grid.Children.Count; i < rows * _padCols && rows > 1; i++) grid.Children.Add(new Border { Width = _cellW, Height = _cellH });
        if (items.Count == 0)
        {
            var msg = new TextBlock
            {
                Text = _query.Text.Trim().Length > 0 ? "Sin resultados" : pins ? "Clic derecho en cualquier app → «Fijar en Favoritas»" : "Cargando apps…",
                FontSize = 15, Foreground = B(W(.7)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 60, 0, 0), Effect = TextShadow(),
            };
            _padGrid.Children.Clear();
            _padGrid.Children.Add(msg);
        }
        else if (dir == 0)
        {
            _padGrid.Children.Clear();
            _padGrid.Children.Add(grid);
        }
        else
        {
            // cambio de página: la anterior se va y la nueva entra deslizándose
            var old = _padGrid.Children.OfType<FrameworkElement>().ToList();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            foreach (var o in old)
            {
                var tt = new TranslateTransform();
                o.RenderTransform = tt;
                o.IsHitTestVisible = false;
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-dir * 90, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                var f = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
                f.Completed += (_, _) => _padGrid.Children.Remove(o);
                o.BeginAnimation(OpacityProperty, f);
            }
            var nt = new TranslateTransform(dir * 90, 0);
            grid.RenderTransform = nt;
            grid.Opacity = 0;
            _padGrid.Children.Add(grid);
            nt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
            grid.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        }

        _dots.Children.Clear();
        if (pages > 1)
            for (int p = 0; p < pages; p++)
            {
                int pp = p;
                var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(5, 0, 5, 0), Fill = B(W(p == _page ? .95 : .35)), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
                var hit = new Border { Child = dot, Background = Brushes.Transparent, Padding = new Thickness(0, 8, 0, 8) };
                hit.MouseLeftButtonUp += (_, e) => { e.Handled = true; PageTo(pp, Math.Sign(pp - _page)); };
                _dots.Children.Add(hit);
            }

        if (!keepSelection || _sel == null || !_sel.IsVisible) _sel = null;
        // al buscar, el primer resultado queda listo para abrir con Intro
        if (_query.Text.Trim().Length > 0 && grid.Children.OfType<Tile>().FirstOrDefault() is { } first) Select(first, scroll: false);
    }

    void PageTo(int page, int dir, bool selectEdge = false)
    {
        if (!_pad) return;
        int per = PadPerPage, pages = Math.Max(1, (PadItems().Count + per - 1) / per);
        page = Math.Clamp(page, 0, pages - 1);
        if (page == _page) return;
        _page = page;
        RenderPad(dir: dir == 0 ? 1 : dir);
        if (selectEdge)
        {
            var tiles = (_padGrid.Children.OfType<UniformGrid>().LastOrDefault()?.Children.OfType<Tile>() ?? Enumerable.Empty<Tile>()).ToList();
            if (tiles.Count > 0) Select(dir > 0 ? tiles[0] : tiles[^1]);
        }
    }

    // ================================================================ elementos que se abren
    void WireTile(Tile t)
    {
        t.MouseEnter += (_, _) => { t.Hot = true; Paint(t); };
        t.MouseLeave += (_, _) => { t.Hot = false; Paint(t); };
        Point? down = null;
        t.MouseLeftButtonDown += (_, e) => { e.Handled = true; down = e.GetPosition(this); Zoom(t.Icon, .9, 90); };
        t.MouseMove += (_, e) =>
        {
            if (down == null || e.LeftButton != MouseButtonState.Pressed || !t.Pin) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - down.Value.X) + Math.Abs(p.Y - down.Value.Y) < 8) return;
            down = null;
            Zoom(t.Icon, 1);
            StartDrag(t);
        };
        t.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Zoom(t.Icon, t.Hot ? _hoverZoom : 1);
            if (down == null) return;
            down = null;
            Launch(t.Item);
        };
        t.MouseRightButtonUp += (_, e) => { e.Handled = true; ItemMenu(t, t.Item); };
        if (t.Pin)
        {
            t.AllowDrop = true;
            t.DragOver += (_, e) =>
            {
                bool ok = e.Data.GetData("AzuraPin") is LaunchItem src && src != t.Item;
                e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
                if (ok) { t.Background = _selBg; t.BorderBrush = B(Design.WithA(_pad ? Colors.White : _ac, .8)); }
            };
            t.DragLeave += (_, _) => Paint(t);
            t.Drop += (_, e) =>
            {
                e.Handled = true;
                Paint(t);
                if (e.Data.GetData("AzuraPin") is LaunchItem src) MovePin(src, t.Item);
            };
        }
    }

    void StartDrag(Tile t)
    {
        _dragging = true;
        t.Opacity = .4;
        try { DragDrop.DoDragDrop(t, new DataObject("AzuraPin", t.Item), DragDropEffects.Move); }
        catch { }
        finally { _dragging = false; t.Opacity = 1; t.Hot = false; Paint(t); Activate(); }
    }

    void MovePin(LaunchItem src, LaunchItem dst)
    {
        int i = PinIndex(src), j = PinIndex(dst);
        if (i < 0 || j < 0 || i == j) return;
        var p = S.StartPinned[i];
        S.StartPinned.RemoveAt(i);
        S.StartPinned.Insert(j, p);
        S.Save();
        RefreshPins();
    }

    void Paint(Tile t)
    {
        if (t.Hot && !t.Sel) { t.Background = _pad ? Brushes.Transparent : _hoverBg; t.BorderBrush = _pad ? Brushes.Transparent : _hoverBd; }
        else if (t.Sel) { t.Background = _selBg; t.BorderBrush = _selBd; }
        else { t.Background = t.Rest ?? Brushes.Transparent; t.BorderBrush = t.RestBd ?? Brushes.Transparent; }
        if (t.Mark != null) t.Mark.Visibility = t.Sel ? Visibility.Visible : Visibility.Collapsed;
        if (_hoverZoom != 1) Zoom(t.Icon, t.Hot ? _hoverZoom : 1, 180);
    }

    Image IconOf(LaunchItem it, double size)
    {
        var img = new Image { Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Image.SourceProperty, new Binding(nameof(LaunchItem.Icon)) { Source = it });
        return img;
    }

    /// <summary>App fijada (panel): ícono grande y nombre en dos líneas.</summary>
    Tile PinTile(LaunchItem it)
    {
        var img = IconOf(it, 42);
        var name = new TextBlock
        {
            Text = it.Name, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 31, LineHeight = 15, Margin = new Thickness(4, 8, 4, 0),
        };
        var sp = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        sp.Children.Add(img);
        sp.Children.Add(name);
        var g = new Grid();
        g.Children.Add(sp);
        var t = new Tile { Item = it, Pin = true, Width = 102, Height = 96, Margin = new Thickness(2), Child = g, Icon = img };
        Decorate(t, g);
        return t;
    }

    /// <summary>Fila (apps y archivos recientes): ícono, nombre y detalle.</summary>
    Tile RowTile(LaunchItem it, string? detail)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var img = IconOf(it, 30);
        img.HorizontalAlignment = HorizontalAlignment.Left;
        g.Children.Add(img);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Txt(it.Name, 13));
        if (!string.IsNullOrEmpty(detail)) sp.Children.Add(Txt(detail, 11.5, sub: true));
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        var outer = new Grid();
        outer.Children.Add(g);
        var t = new Tile { Item = it, Height = 50, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 1, 0, 1), Child = outer, Icon = img, ToolTip = it.Target.StartsWith("shell:") ? it.Name : it.Target };
        Decorate(t, outer, row: true);
        return t;
    }

    /// <summary>Cápsula (más usadas): ícono pequeño y nombre.</summary>
    Tile ChipTile(LaunchItem it, string tip)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var img = IconOf(it, 20);
        sp.Children.Add(img);
        var t0 = Txt(it.Name, 12.5);
        t0.MaxWidth = 150;
        t0.Margin = new Thickness(8, 0, 0, 0);
        sp.Children.Add(t0);
        var t = new Tile
        {
            Item = it, Height = 36, Padding = new Thickness(10, 0, 14, 0), Margin = new Thickness(4), Child = sp, Icon = img, ToolTip = $"{it.Name} · {tip}",
        };
        Decorate(t, null);
        t.CornerRadius = new CornerRadius(Angular ? RA : 18);
        t.Rest = Res("CardBg");
        t.RestBd = Res("CardBorder");
        Paint(t);
        return t;
    }

    /// <summary>Launchpad: ícono de cristal grande con el nombre debajo.</summary>
    Tile PadTile(LaunchItem it, bool pin)
    {
        var img = IconOf(it, 76);
        img.Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = .35, Color = Colors.Black, Direction = 270 };
        var name = new TextBlock
        {
            Text = it.Name, FontSize = 12.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 9, 6, 0), Effect = TextShadow(),
        };
        var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        sp.Children.Add(img);
        sp.Children.Add(name);
        var t = new Tile { Item = it, Pin = pin, Width = _cellW - 8, Height = _cellH - 8, Margin = new Thickness(4), Child = sp, Icon = img, ToolTip = it.Name };
        Decorate(t, null);
        return t;
    }

    /// <summary>Launchpad: elemento del estante de recientes.</summary>
    Tile ShelfTile(LaunchItem it, string? detail)
    {
        var img = IconOf(it, 40);
        var sp = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        sp.Children.Add(img);
        sp.Children.Add(new TextBlock { Text = it.Name, FontSize = 11.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 6, 4, 0) });
        if (!string.IsNullOrEmpty(detail)) sp.Children.Add(new TextBlock { Text = detail, FontSize = 10.5, Foreground = B(W(.6)), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 1, 4, 0) });
        var t = new Tile { Item = it, Width = 104, Height = 88, Margin = new Thickness(2, 0, 2, 0), Child = sp, Icon = img, ToolTip = it.Target.StartsWith("shell:") ? it.Name : it.Target };
        Decorate(t, null);
        return t;
    }

    void Decorate(Tile t, Grid? markHost, bool row = false)
    {
        t.Cursor = Cursors.Hand;
        t.CornerRadius = new CornerRadius(row ? (Angular ? RA : _style == "isla" ? 14 : 9) : _rTile);
        t.Background = Brushes.Transparent;
        t.BorderBrush = Brushes.Transparent;
        t.BorderThickness = new Thickness(1);
        if (_mark != null && markHost != null)
        {
            // Neo Fluent: la selección lleva la píldora de luz de Windows 11 (abajo en fichas, a la izquierda en filas)
            var m = row
                ? new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = Frozen(new LinearGradientBrush(_ac, Design.NeoViolet, 90)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-10, 0, 0, 0), Visibility = Visibility.Collapsed }
                : new Border { Width = 16, Height = 3, CornerRadius = new CornerRadius(1.5), Background = _mark, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
            markHost.Children.Add(m);
            t.Mark = m;
        }
        t.Icon.RenderTransformOrigin = new Point(.5, .5);
        WireTile(t);
    }

    // ================================================================ vistas
    void ShowView(View v)
    {
        _view = v;
        if (v != View.Results) _baseView = v;
        Select(null);
        if (_pad) return;
        _home.Visibility = v == View.Home ? Visibility.Visible : Visibility.Collapsed;
        _allView.Visibility = v == View.All ? Visibility.Visible : Visibility.Collapsed;
        _resultsView.Visibility = v == View.Results ? Visibility.Visible : Visibility.Collapsed;
        if (v != View.Results) _setTab?.Invoke(v == View.Home ? 0 : 1);
        if (v == View.All) FillAll();
    }

    void FillAll()
    {
        var apps = AppCatalog.Cached;
        _rail.Children.Clear();
        _rail.Children.Add(RailItem("Todas", "\uE8FD", apps?.Count ?? 0, _cat == null, () => { _cat = null; FillAll(); }));
        foreach (AppCategory c in Enum.GetValues<AppCategory>())
        {
            int n = apps?.Count(a => StartData.Category(a) == c) ?? 0;
            if (apps != null && n == 0) continue;
            var cc = c;
            _rail.Children.Add(RailItem(StartData.CategoryName(c), StartData.CategoryGlyph(c), n, _cat == c, () => { _cat = cc; FillAll(); }));
        }
        if (apps == null) { _allList.ItemsSource = new object[] { new LaunchHeader { Text = "Cargando apps…" } }; return; }
        var list = new List<object>();
        string? letter = null;
        foreach (var a in _cat == null ? apps : apps.Where(a => StartData.Category(a) == _cat))
        {
            var l = Letter(a.Name);
            if (l != letter) { letter = l; list.Add(new LaunchHeader { Text = l }); }
            list.Add(a);
        }
        _allList.ItemsSource = list;
        _allList.SelectedIndex = -1;
        if (list.Count > 0) _allList.ScrollIntoView(list[0]);
    }

    static string Letter(string name)
    {
        if (name.Length == 0) return "#";
        var c = name.Normalize(NormalizationForm.FormD)[0];
        c = char.ToUpper(c, CultureInfo.CurrentCulture);
        return char.IsLetter(c) ? c.ToString() : "#";
    }

    void QueryChanged()
    {
        bool empty = _query.Text.Length == 0;
        _placeholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (_query.Text.Trim().Length == 0)
        {
            if (_pad) { _page = 0; UpdateChips(); RenderPad(); }
            else if (_view == View.Results) ShowView(_baseView);
            return;
        }
        Search();
    }

    void Search()
    {
        var q = _query.Text.Trim();
        var apps = AppCatalog.Search(q, _pad ? 48 : 8);
        var sets = StartData.SearchSettings(q, _pad ? 6 : 4);
        var files = _recentFiles.Where(f => f.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).Take(3).ToList();
        var more = new LaunchItem
        {
            Name = _pad ? $"Buscar «{q}» en archivos" : $"Buscar «{q}» en mis archivos", Detail = "Explorador de archivos", Glyph = "\uE721",
            Target = "search-ms:query=" + Uri.EscapeDataString(q) + "&crumb=location:" + Uri.EscapeDataString(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        };
        if (_pad)
        {
            _padFound = apps.Concat(sets).Concat(files).Append(more).ToList();
            _page = 0;
            UpdateChips();
            RenderPad();
            return;
        }
        var list = new List<object>();
        if (AppCatalog.Cached == null) list.Add(new LaunchHeader { Text = "Cargando apps…" });
        else if (apps.Count == 0 && sets.Count == 0 && files.Count == 0) list.Add(new LaunchHeader { Text = "Sin resultados" });
        if (apps.Count > 0) { list.Add(new LaunchHeader { Text = "Apps" }); list.AddRange(apps); }
        if (sets.Count > 0) { list.Add(new LaunchHeader { Text = "Configuración" }); list.AddRange(sets); }
        if (files.Count > 0) { list.Add(new LaunchHeader { Text = "Archivos recientes" }); list.AddRange(files); }
        list.Add(new LaunchHeader { Text = "Más opciones" });
        list.Add(more);
        _results.ItemsSource = list;
        _results.SelectedItem = list.OfType<LaunchItem>().First();
        if (_view != View.Results) ShowView(View.Results);
        _results.ScrollIntoView(list[0]);
    }

    // ================================================================ teclado
    void OnKey(object sender, KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        bool searching = _query.Text.Trim().Length > 0;
        if (k == Key.Escape)
        {
            e.Handled = true;
            if (_query.Text.Length > 0) _query.Text = "";
            else if (!_pad && _view == View.All) ShowView(View.Home);
            else if (_pad && _chip != "fav") SelectChip("fav");
            else CloseAnimated();
            return;
        }
        if (!_pad && _view != View.Home)
        {
            var list = _view == View.Results ? _results : _allList;
            switch (k)
            {
                case Key.Down: Step(list, 1); break;
                case Key.Up: Step(list, -1); break;
                case Key.Enter when list.SelectedItem is LaunchItem it: Launch(it); break;
                case Key.Tab when _view == View.All: ShowView(View.Home); break;
                case Key.Left when _view == View.All && !searching: StepCategory(-1); break;
                case Key.Right when _view == View.All && !searching: StepCategory(1); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        switch (k)
        {
            case Key.Down: Move(0, 1); break;
            case Key.Up: Move(0, -1); break;
            case Key.Left when _sel != null || (_pad && !searching): Move(-1, 0); break;
            case Key.Right when _sel != null || (_pad && !searching): Move(1, 0); break;
            case Key.Enter when _sel != null: Launch(_sel.Item); break;
            case Key.Tab when !_pad: ShowView(View.All); break;
            case Key.Tab when _pad && !searching: NextChip(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); break;
            case Key.PageDown when _pad: PageTo(_page + 1, 1); break;
            case Key.PageUp when _pad: PageTo(_page - 1, -1); break;
            default: return;
        }
        e.Handled = true;
    }

    void Step(ListBox list, int d)
    {
        var items = list.Items;
        int i = list.SelectedIndex;
        for (int j = i + d; j >= 0 && j < items.Count; j += d)
            if (items[j] is LaunchItem) { list.SelectedIndex = j; list.ScrollIntoView(items[j]); return; }
        if (i < 0) for (int j = 0; j < items.Count; j++) if (items[j] is LaunchItem) { list.SelectedIndex = j; return; }
    }

    void StepCategory(int d)
    {
        var apps = AppCatalog.Cached;
        if (apps == null) return;
        var cats = new List<AppCategory?> { null };
        cats.AddRange(Enum.GetValues<AppCategory>().Where(c => apps.Any(a => StartData.Category(a) == c)).Select(c => (AppCategory?)c));
        int i = cats.IndexOf(_cat);
        _cat = cats[Math.Clamp(i + d, 0, cats.Count - 1)];
        FillAll();
    }

    void NextChip(int d)
    {
        var all = new List<string> { "fav", "all" };
        var apps = AppCatalog.Cached;
        all.AddRange(Enum.GetValues<AppCategory>().Where(c => apps == null || apps.Any(a => StartData.Category(a) == c)).Select(c => c.ToString()));
        int i = all.IndexOf(_chip);
        SelectChip(all[(i + d + all.Count) % all.Count]);
    }

    /// <summary>Teclas de flecha entre fichas: busca la más cercana en esa dirección (sirve para cualquier distribución).</summary>
    void Move(int dx, int dy)
    {
        var tiles = NavTiles();
        if (tiles.Count == 0) return;
        if (_sel == null || !tiles.Contains(_sel))
        {
            if (dy >= 0 || _pad) Select(tiles[0]);
            return;
        }
        var c = Center(_sel);
        Tile? best = null;
        double bestScore = double.MaxValue;
        foreach (var t in tiles)
        {
            if (t == _sel) continue;
            var p = Center(t);
            double along = dx != 0 ? (p.X - c.X) * dx : (p.Y - c.Y) * dy;
            if (along <= 4) continue;
            double across = dx != 0 ? Math.Abs(p.Y - c.Y) : Math.Abs(p.X - c.X);
            double score = along + across * 2.5;
            if (score < bestScore) { bestScore = score; best = t; }
        }
        if (best != null) Select(best);
        else if (_pad && dx != 0) PageTo(_page + dx, dx, selectEdge: true);
        else if (!_pad && dy < 0) { Select(null); _query.Focus(); }
    }

    Point Center(Tile t) => t.TranslatePoint(new Point(t.ActualWidth / 2, t.ActualHeight / 2), Host);

    List<Tile> NavTiles()
    {
        var list = new List<Tile>();
        void Walk(DependencyObject d)
        {
            if (d is Tile t) { if (t.IsVisible && t.IsHitTestVisible) list.Add(t); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        if (_pad) { if (_shelf.IsVisible) Walk(_shelf); Walk(_padGrid); }
        else Walk(_home);
        // de arriba abajo y de izquierda a derecha, para que «la primera» sea la de arriba a la izquierda
        return list.OrderBy(t => Math.Round(Center(t).Y / 20)).ThenBy(t => Center(t).X).ToList();
    }

    void Select(Tile? t, bool scroll = true)
    {
        if (_sel != null) { _sel.Sel = false; Paint(_sel); }
        _sel = t;
        if (t == null) return;
        t.Sel = true;
        Paint(t);
        if (scroll) t.BringIntoView();
    }

    // ================================================================ abrir
    void Row_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LaunchItem it) { e.Handled = true; Launch(it); }
    }

    void OpenUri(string uri)
    {
        HideNow();
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    void OpenQuick()
    {
        HideNow();
        Dispatcher.BeginInvoke(() => QuickPanel.Toggle(below: S.TopBarEnabled));
    }

    void Launch(LaunchItem it, bool admin = false)
    {
        HideNow();
        if (it.Target.StartsWith("azura:")) { _app.OpenSettings(it.Target["azura:".Length..]); return; }
        if (it.Aumid != null || it.ExePath != null)
        {
            StartData.Record(S, it);
            S.Save();
        }
        if (admin)
        {
            var path = it.ExePath != null && File.Exists(it.ExePath) ? it.ExePath : it.Target;
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas" }); } catch { }
            return;
        }
        if (it.Target.StartsWith("search-ms:") || it.Target.StartsWith("ms-settings:") || it.Target.StartsWith("windowsdefender:"))
        {
            try { Process.Start(new ProcessStartInfo(it.Target) { UseShellExecute = true }); } catch { }
            return;
        }
        Shell.Launch(it.Target);
    }

    // ================================================================ menús
    ContextMenu NewMenu(UIElement target, PlacementMode place)
    {
        var m = new ContextMenu { PlacementTarget = target, Placement = place };
        _menuOpen = true;
        m.Closed += (_, _) => { _menuOpen = false; if (IsVisible) { Activate(); _query.Focus(); } };
        return m;
    }

    static void AddItem(ContextMenu m, string text, string glyph, Action a)
    {
        var mi = new MenuItem { Header = text, Icon = new ThemeIcon(glyph, 18) };
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
    }

    void Item_Menu(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not LaunchItem it) return;
        e.Handled = true;
        ItemMenu((UIElement)sender, it);
    }

    void ItemMenu(UIElement target, LaunchItem it)
    {
        if (it.Glyph != null || it.Target.StartsWith("search-ms:")) return; // páginas de Configuración y búsqueda: sin menú
        var m = NewMenu(target, PlacementMode.MousePoint);
        AddItem(m, "Abrir", "\uE8A7", () => Launch(it));
        bool isFile = it.ExePath != null || File.Exists(it.Target);
        if (it.ExePath != null || it.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || it.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            AddItem(m, "Ejecutar como administrador", "\uE7EF", () => Launch(it, admin: true));
        m.Items.Add(new Separator());

        int idx = PinIndex(it);
        if (idx >= 0)
        {
            AddItem(m, "Quitar de Favoritas", "\uE77A", () => { S.StartPinned.RemoveAt(idx); S.Save(); RefreshPins(); });
            if (idx > 0)
            {
                AddItem(m, "Mover al principio", "\uE74A", () => MovePinTo(idx, 0));
                AddItem(m, "Mover antes", "\uE76B", () => MovePinTo(idx, idx - 1));
            }
            if (idx < S.StartPinned.Count - 1) AddItem(m, "Mover después", "\uE76C", () => MovePinTo(idx, idx + 1));
        }
        else if (it.Aumid != null || it.ExePath != null || it.Target.StartsWith("shell:"))
            AddItem(m, "Fijar en Favoritas", "\uE718", () => { S.StartPinned.Add(it.ToPin()); S.Save(); RefreshPins(); });

        if ((it.Aumid != null || it.ExePath != null) && !IsDockPinned(it))
            AddItem(m, "Fijar en el dock", "\uE75B", () => { S.Pinned.Add(it.ToPin()); S.Save(); _app.Dock?.Refresh(); });

        if (isFile)
        {
            var path = it.ExePath ?? it.Target;
            m.Items.Add(new Separator());
            AddItem(m, "Abrir ubicación del archivo", "\uED43", () => { HideNow(); try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } });
        }
        m.IsOpen = true;
    }

    void MovePinTo(int from, int to)
    {
        var p = S.StartPinned[from];
        S.StartPinned.RemoveAt(from);
        S.StartPinned.Insert(Math.Clamp(to, 0, S.StartPinned.Count), p);
        S.Save();
        RefreshPins();
    }

    void SessionMenu(UIElement target, PlacementMode place)
    {
        var m = NewMenu(target, place);
        AddItem(m, "Configuración de la cuenta", "\uE77B", () => OpenUri("ms-settings:yourinfo"));
        AddItem(m, "Opciones de inicio de sesión", "\uE8D7", () => OpenUri("ms-settings:signinoptions"));
        m.Items.Add(new Separator());
        AddItem(m, "Bloquear", "\uE72E", () => { HideNow(); LockWorkStation(); });
        AddItem(m, "Cambiar de usuario", "\uE748", () => { HideNow(); WTSDisconnectSession(IntPtr.Zero, -1, false); });
        AddItem(m, "Cerrar sesión", "\uF3B1", () => { HideNow(); ExitWindowsEx(0 /* EWX_LOGOFF */, 0); });
        m.IsOpen = true;
    }

    void PowerMenu(UIElement target)
    {
        var m = NewMenu(target, PlacementMode.Bottom);
        AddItem(m, "Bloquear", "\uE72E", () => { HideNow(); LockWorkStation(); });
        AddItem(m, "Cerrar sesión", "\uF3B1", () => { HideNow(); ExitWindowsEx(0, 0); });
        m.Items.Add(new Separator());
        AddItem(m, "Suspender", "\uE708", () => { HideNow(); SetSuspendState(false, false, false); });
        AddItem(m, "Reiniciar", "\uE777", () => { HideNow(); RunShutdown("/r /t 0"); });
        AddItem(m, "Apagar", "\uE7E8", () => { HideNow(); RunShutdown("/s /t 0"); });
        m.IsOpen = true;
    }

    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("user32.dll")] static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("wtsapi32.dll")] static extern bool WTSDisconnectSession(IntPtr server, int sessionId, bool wait);

    static void RunShutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }); } catch { }
    }

    // ================================================================ usuario
    static string? _userName;
    static BitmapImage? _userPic;

    [DllImport("secur32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserNameEx(int format, StringBuilder name, ref uint size);

    async Task LoadUser()
    {
        if (_userName == null)
        {
            var (name, pic) = await Task.Run(ReadUser);
            _userName = name;
            _userPic = pic;
        }
        ApplyUser();
    }

    void ApplyUser()
    {
        var name = _userName ?? Environment.UserName;
        foreach (var t in _userNames) t.Text = name;
        if (_greeting != null)
        {
            int hr = DateTime.Now.Hour;
            var first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
            _greeting.Text = (hr < 12 ? "Buenos días, " : hr < 20 ? "Buenas tardes, " : "Buenas noches, ") + first;
        }
        foreach (var (ini, pic) in _avatars)
        {
            ini.Text = name.Length > 0 ? char.ToUpper(name[0]).ToString() : "?";
            if (_userPic != null)
            {
                pic.Fill = new ImageBrush(_userPic) { Stretch = Stretch.UniformToFill };
                pic.Visibility = Visibility.Visible;
            }
        }
    }

    static (string, BitmapImage?) ReadUser()
    {
        string name = Environment.UserName;
        BitmapImage? result = null;
        try
        {
            var sb = new StringBuilder(256);
            uint size = 256;
            if (GetUserNameEx(3 /* NameDisplay */, sb, ref size) && sb.Length > 0) name = sb.ToString();
        }
        catch { }
        try
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            if (key?.GetValue("Image96") is string pic && File.Exists(pic))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 96;
                bmp.UriSource = new Uri(pic);
                bmp.EndInit();
                bmp.Freeze();
                result = bmp;
            }
        }
        catch { }
        return (name, result);
    }

#if DEBUG
    /// <summary>Pruebas: abrir, cambiar de vista, buscar, mover la selección y cerrar sin tocar el ratón.</summary>
    internal void Test(string cmd)
    {
        if (cmd == "inicio") { if (!IsVisible) Open(); return; }
        if (cmd.StartsWith("inicio-diseno:"))
        {
            // solo en memoria: el diseño de los recursos, sin aplicar el tema completo
            HideNow();
            S.AllowDesignPreview = true;
            S.Design = Enum.Parse<UiDesign>(cmd["inicio-diseno:".Length..]);
            S.Accent = ThemeProfiles.Get(S.Design).Accent;
            _app.ApplyDesign(false);
            Open();
            return;
        }
        if (cmd == "inicio-claro" || cmd == "inicio-oscuro")
        {
            HideNow();
            _app.TestDark(cmd == "inicio-oscuro");
            Open();
            return;
        }
        if (!IsVisible) Open();
        if (cmd == "inicio-todas") { if (_pad) SelectChip("all"); else ShowView(View.All); }
        else if (cmd.StartsWith("inicio-cat:")) { var c = Enum.Parse<AppCategory>(cmd["inicio-cat:".Length..]); if (_pad) SelectChip(c.ToString()); else { ShowView(View.All); _cat = c; FillAll(); } }
        else if (cmd.StartsWith("inicio-buscar:")) _query.Text = cmd["inicio-buscar:".Length..];
        else if (cmd == "inicio-abajo") Move(0, 1);
        else if (cmd == "inicio-derecha") Move(1, 0);
        else if (cmd == "inicio-pagina") PageTo(_page + 1, 1);
        else if (cmd == "inicio-cerrar") CloseAnimated();
    }
#endif
}
