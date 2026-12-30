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

namespace AzuraShell.UI;

/// <summary>
/// Isla dinámica: una píldora que cuelga del borde superior de la pantalla principal, en todos los temas
/// (el tema solo cambia su piel, ver <see cref="Design.IslandLook"/>). Muestra lo que publica <see cref="IslandHub"/>:
/// <list type="bullet">
/// <item>En reposo: la actividad más importante (temporizador, descarga, app que no responde), la música con su
/// ecualizador, o la hora; a la derecha, puntos de micrófono y cámara en uso.</item>
/// <item>Avisos: se estira unos segundos con el aviso (notificación, descarga terminada, cargador, red, Bluetooth,
/// batería baja, temporizador terminado, canción nueva…). Clic en el aviso = su acción.</item>
/// <item>Desplegada (cursor encima o clic): música con controles o la hora, actividades en curso con su progreso
/// y botones, avisos recientes y accesos (fecha, batería, red, temporizador, apps abiertas, IA).</item>
/// </list>
/// Es una ventana en capas que no se activa: lo transparente deja pasar el mouse y se oculta con apps a pantalla completa.
/// </summary>
internal sealed class Island : Window
{
    // medidas (DIP)
    const double WinW = 560, WinH = 460;
    const double CompactW = 200, WideW = 260, CompactH = 32, BannerW = 410, BannerH = 70, FullW = 480;

    readonly App _app;
    Settings S => _app.Settings;
    IntPtr _h;
    IslandSources? _sources;

    readonly Border _pill = new();
    readonly Grid _compact = new();
    readonly Grid _banner = new();
    readonly StackPanel _full = new();
    readonly DispatcherTimer _enter = new() { Interval = TimeSpan.FromMilliseconds(140) };
    readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(340) };
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _clock = new();
    readonly DispatcherTimer _bannerEnd = new();
    readonly DispatcherTimer _outside = new() { Interval = TimeSpan.FromMilliseconds(120) };

    enum State { Compact, Banner, Full }
    State _state = State.Compact;
    bool _pinned, _hiddenForFullscreen, _timerPicker;
    string _lastTrack = "";
    readonly List<Activity> _queue = new();   // avisos en espera, ordenados por prioridad (alertas primero)
    DateTime _lastOver = DateTime.Now;         // última vez que el cursor estuvo sobre la isla
    static readonly TimeSpan IdleCollapse = TimeSpan.FromSeconds(8);
    Activity? _shown;
    Design.IslandStyle _look = null!;

    // material: ventana de vidrio debajo (capa de composición), con la misma forma que la píldora
    IslandGlass? _glass;
    readonly Border _rim = new() { BorderThickness = new Thickness(1), IsHitTestVisible = false, SnapsToDevicePixels = false };
    readonly Border _sheen = new() { IsHitTestVisible = false };
    double _k = 1;                 // píxeles físicos por DIP
    readonly Queue<(double W, double H)> _recent = new();
    readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(70) };


    // reposo
    readonly TextBlock _cTime = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _cCover = new() { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 9, 0) };
    readonly TextBlock _cGlyph = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBlock _cLabel = new() { FontSize = 12.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
    readonly StackPanel _eq = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 14 };
    readonly TextBlock _cInfo = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _cDot = new() { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _cPriv = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _cBatt = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
    readonly Border _cRing = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    string _cBattKey = "";

    // música desplegada: barra de progreso que avanza sola (se mueve sin reconstruir la vista)
    readonly DispatcherTimer _mediaTick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    Grid? _mTrack;
    Border? _mFill;
    Ellipse? _mKnob;
    TextBlock? _mPos, _mLen;
    double _scrub = -1;          // fracción mientras se arrastra (−1 = sin arrastrar)
    bool _bannerOpen;            // aviso de notificación ampliado (cursor encima)

    // paleta de la variante actual (oscura o clara); la fija Restyle según el modo
    static bool Light;
    static Color FgColor = Colors.White;
    static SolidColorBrush Fg = Frozen(Colors.White);
    static SolidColorBrush Sub = Frozen(Color.FromRgb(0xA1, 0xA1, 0xA8));
    static SolidColorBrush Faint = Frozen(Color.FromArgb(0x1A, 255, 255, 255));
    static SolidColorBrush CtlBg = Frozen(Color.FromArgb(0x1F, 255, 255, 255));    // botones redondos
    static SolidColorBrush ChipBg = Frozen(Color.FromArgb(0x16, 255, 255, 255));
    static SolidColorBrush ChipOn = Frozen(Color.FromArgb(0x30, 255, 255, 255));
    static SolidColorBrush ChipHover = Frozen(Color.FromArgb(0x2A, 255, 255, 255));
    static Color? Meter;            // color de las barras sin color propio (lo da la piel del tema)
    static Color IslandFill = Colors.Black;

    static void SetPalette(bool light)
    {
        Light = light;
        Color ink = light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Colors.White;
        Color Ink(byte a) => Color.FromArgb(a, ink.R, ink.G, ink.B);
        FgColor = ink;
        Fg = Frozen(ink);
        Sub = Frozen(light ? Color.FromRgb(0x6B, 0x6B, 0x72) : Color.FromRgb(0xA1, 0xA1, 0xA8));
        Faint = Frozen(Ink(light ? (byte)0x16 : (byte)0x1A));
        CtlBg = Frozen(Ink(light ? (byte)0x10 : (byte)0x1F));
        ChipBg = Frozen(Ink(light ? (byte)0x0C : (byte)0x16));
        ChipOn = Frozen(Ink(light ? (byte)0x1C : (byte)0x30));
        ChipHover = Frozen(Ink(light ? (byte)0x18 : (byte)0x2A));
    }
    static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static FontFamily IconFont => (FontFamily)Application.Current.FindResource("Icons");

    public Island(App app)
    {
        _app = app;
        Title = "Azura Isla";
        WindowStyle = WindowStyle.None;
        // contenido en una ventana en capas (lo transparente deja pasar el mouse); el vidrio va en otra ventana debajo
        // (IslandGlass), porque la capa de composición oculta lo que WPF dibuja en su misma ventana
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = WinW;
        Height = WinH;
        Left = -20000; Top = -20000;
        SetResourceReference(FontFamilyProperty, "Ui");
        Content = Build();
        Restyle();
        SourceInitialized += (_, _) => Init();
        Closed += (_, _) => Cleanup();
    }

    // ---------------------------------------------------------------- construcción
    UIElement Build()
    {
        _pill.HorizontalAlignment = HorizontalAlignment.Center;
        _pill.VerticalAlignment = VerticalAlignment.Top;
        _pill.Width = CompactW;
        _pill.Height = 0; // aparece creciendo desde el borde de la pantalla
        // sin borde exterior ni sombra: la forma es una sola superficie con el canto de luz por dentro
        _pill.BorderThickness = new Thickness(0);
        _pill.Cursor = Cursors.Hand;
        _pill.SizeChanged += (_, _) => UpdateShape();
        _pill.MouseEnter += (_, _) =>
        {
            _leave.Stop();
            if (_state == State.Banner) { _bannerEnd.Stop(); OpenBanner(); return; } // el aviso espera mientras se lee (y se amplía)
            if (_state != State.Full) { _enter.Stop(); _enter.Start(); }
        };
        _pill.MouseLeave += (_, _) =>
        {
            _enter.Stop();
            if (_state == State.Banner) { _bannerEnd.Interval = TimeSpan.FromSeconds(1.5); _bannerEnd.Start(); return; }
            if (!_pinned) { _leave.Stop(); _leave.Start(); }
        };
        _pill.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            if (_state == State.Banner) { var a = _shown; EndBanner(); a?.Click?.Invoke(); return; }
            _lastOver = DateTime.Now;
            if (_state != State.Full) { _pinned = true; Expand(); }
            else { _pinned = !_pinned; if (!_pinned && !_pill.IsMouseOver) Collapse(); }
            if (_pinned) _outside.Start(); else _outside.Stop();
        };
        _enter.Tick += (_, _) => { _enter.Stop(); if (_pill.IsMouseOver && _state == State.Compact) Expand(); };
        _leave.Tick += (_, _) => { _leave.Stop(); if (!_pinned && !_pill.IsMouseOver && _state == State.Full) Collapse(); };
        _bannerEnd.Tick += (_, _) => { _bannerEnd.Stop(); if (_state == State.Banner && !_pill.IsMouseOver) EndBanner(); };
        _outside.Tick += (_, _) => CheckOutsideClick();

        BuildCompact();
        _banner.Margin = new Thickness(14, 0, 14, 0);
        _banner.Height = BannerH;
        _banner.VerticalAlignment = VerticalAlignment.Top;
        _full.Margin = new Thickness(20, 16, 20, 14);
        _full.VerticalAlignment = VerticalAlignment.Top;
        var layers = new Grid();
        layers.Children.Add(_sheen);
        layers.Children.Add(_compact);
        layers.Children.Add(_banner);
        layers.Children.Add(_full);
        layers.Children.Add(_rim);
        foreach (var l in new UIElement[] { _banner, _full }) { l.Opacity = 0; l.IsHitTestVisible = false; }
        _pill.Child = layers;

        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(_pill);
        return root;
    }

    void BuildCompact()
    {
        _compact.Height = CompactH;
        _compact.VerticalAlignment = VerticalAlignment.Top;
        _compact.Margin = new Thickness(16, 0, 14, 0);
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _compact.ColumnDefinitions.Add(new ColumnDefinition());
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _cGlyph.FontFamily = IconFont;
        left.Children.Add(_cCover);
        left.Children.Add(_cRing);
        left.Children.Add(_cGlyph);
        left.Children.Add(_cTime);
        Grid.SetColumn(_cLabel, 1);
        _cLabel.Margin = new Thickness(2, 0, 8, 0);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var info = new Grid { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(_eq);
        info.Children.Add(_cInfo);
        info.Children.Add(_cDot);
        right.Children.Add(_cBatt);
        right.Children.Add(info);
        right.Children.Add(_cPriv);
        Grid.SetColumn(right, 2);
        _compact.Children.Add(left);
        _compact.Children.Add(_cLabel);
        _compact.Children.Add(right);
        // ecualizador: cuatro barras que laten a distinto ritmo (solo animadas si suena algo)
        foreach (var sp in new[] { 0.42, 0.31, 0.47, 0.36 })
        {
            var bar = new Rectangle { Width = 3, Height = 14, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(1.2, 0, 1.2, 0), RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new ScaleTransform(1, 0.4), Tag = sp };
            bar.SetResourceReference(Shape.FillProperty, "Accent");
            _eq.Children.Add(bar);
        }
        _cDot.SetResourceReference(Shape.FillProperty, "Accent");
    }

    /// <summary>Piel del tema: color, canto de luz, sombra y redondeo. Se llama al cambiar de tema o de color.</summary>
    public void Restyle() => Restyle(S);

#if DEBUG
    /// <summary>Pruebas: ver la piel de otro tema sin aplicarlo.</summary>
    internal void TestSkin(UiDesign d) => Restyle(new Settings { Design = d, Accent = ThemeProfiles.Get(d).Accent, SystemTransparency = S.SystemTransparency });
#endif

    void Restyle(Settings S)
    {
        _look = Design.IslandLook(S, _app.DarkNow);
        SetPalette(_look.Light);
        Meter = _look.Meter;
        IslandFill = _look.Solid;
        _cBattKey = "";
        _cTime.Foreground = Fg;
        _cLabel.Foreground = Fg;
        _rim.BorderBrush = _look.Edge;
        _sheen.Background = _look.Sheen;
        ApplyMaterial();
        if (_state == State.Full) BuildFull(animate: false);
        if (IsLoaded) UpdateCompact();
        if (MediaSession.Current is { } np && np.Cover == null) _cCover.Background = CoverPlaceholder();
    }

    // ---------------------------------------------------------------- piezas
    Border RoundButton(string glyph, double size, Action click, bool primary = false, string? tip = null)
    {
        var t = new TextBlock
        {
            Text = glyph, FontFamily = IconFont, FontSize = size * 0.38, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Foreground = primary ? new SolidColorBrush(Light ? Colors.White : Colors.Black) : Fg,
        };
        var b = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = t, Margin = new Thickness(5, 0, 0, 0), ToolTip = tip,
            Background = primary ? Fg : CtlBg, Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
        };
        b.MouseEnter += (_, _) => Pop(b, 1.08);
        b.MouseLeave += (_, _) => Pop(b, 1);
        b.MouseLeftButtonDown += (_, e) => { Pop(b, 0.92); e.Handled = true; };
        b.MouseLeftButtonUp += (_, e) => { Pop(b, 1.08); e.Handled = true; click(); };
        return b;
    }

    static void Pop(FrameworkElement el, double to)
    {
        var st = (ScaleTransform)el.RenderTransform;
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Verde de carga legible en las dos variantes.</summary>
    static Color ChargeGreen => Light ? Color.FromRgb(0x04, 0x78, 0x57) : IslandSources.Green;

    /// <summary>
    /// Pila dibujada: contorno, nivel (verde conectada, rojo baja) y rayo. <paramref name="from"/> anima el nivel desde
    /// ese valor (al conectar el cargador se llena hasta el actual). Mientras carga, un brillo suave recorre el nivel;
    /// llena, sin cargar o desconectada queda quieta. Las animaciones se sueltan al quitarla de la isla.
    /// </summary>
    static FrameworkElement BatteryView(double w, int pct, bool charging, bool online, int? from)
    {
        double h = Math.Round(w * 0.5), stroke = Math.Max(1, w / 18), pad = Math.Max(1.2, w / 16);
        double inner = w - 2 * (stroke + pad), innerH = h - 2 * (stroke + pad);
        var ink = Color.FromArgb(Light ? (byte)0x70 : (byte)0x8C, FgColor.R, FgColor.G, FgColor.B);
        var level = online ? ChargeGreen : pct <= 20 ? (Light ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0xFF, 0x5A, 0x4F)) : FgColor;
        var fill = new Border
        {
            Height = innerH, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(Math.Max(1, innerH * 0.28)),
            Background = new SolidColorBrush(level), Width = Math.Max(1.5, inner * pct / 100.0), ClipToBounds = true,
        };
        var body = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(h * 0.3), BorderThickness = new Thickness(stroke),
            BorderBrush = new SolidColorBrush(ink), Padding = new Thickness(pad), Child = new Grid { Children = { fill } },
        };
        var cap = new Border { Width = Math.Max(1.5, w * 0.07), Height = h * 0.38, CornerRadius = new CornerRadius(0, 2, 2, 0), Background = new SolidColorBrush(ink), Margin = new Thickness(1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(body);
        row.Children.Add(cap);
        grid.Children.Add(row);
        if (online)
        {
            // rayo recortado sobre el nivel (color de la isla) o del color del texto si el nivel aún no llega al centro
            var bolt = new TextBlock
            {
                Text = "\uE945", FontFamily = IconFont, FontSize = h * 0.78, Margin = new Thickness(0, 0, cap.Width + 1, 0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(pct >= 58 ? IslandFill : FgColor),
            };
            grid.Children.Add(bolt);
        }
        if (from is int f && f != pct)
            fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(Math.Max(1.5, inner * f / 100.0), Math.Max(1.5, inner * pct / 100.0), TimeSpan.FromMilliseconds(900))
            { BeginTime = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        if (charging && pct < 100)
        {
            var glow = new Rectangle
            {
                Width = Math.Max(6, inner * 0.45), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TranslateTransform(),
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0), new GradientStop(Color.FromArgb(Light ? (byte)0x80 : (byte)0x6A, 255, 255, 255), 0.5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
                }, 0),
            };
            fill.Child = glow;
            ((TranslateTransform)glow.RenderTransform).X = -glow.Width;
            // un destello cada 4,5 s a 30 fps y quieta entre medias: la isla es una ventana en capas que se vuelve a
            // dibujar entera en cada fotograma, así que una animación continua costaría CPU todo el rato que carga
            var run = new DoubleAnimation(-glow.Width, inner, TimeSpan.FromSeconds(1.3)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(run, 30);
            run.Freeze();
            var beat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            void Sweep() => ((TranslateTransform)glow.RenderTransform).BeginAnimation(TranslateTransform.XProperty, run);
            beat.Tick += (_, _) => Sweep();
            grid.Loaded += (_, _) => { Sweep(); beat.Start(); };
            grid.Unloaded += (_, _) => { beat.Stop(); ((TranslateTransform)glow.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null); };
        }
        return grid;
    }

    /// <summary>Anillo de progreso con el glifo en el centro (temporizador, Pomodoro).</summary>
    static FrameworkElement Ring(double p, Color? tint, string glyph, double size)
    {
        var c = tint is { } t ? Lighten(t) : FgColor;
        double th = Math.Max(2, size * 0.1), r = (size - th) / 2;
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Ellipse { Stroke = Faint, StrokeThickness = th });
        p = Math.Clamp(double.IsNaN(p) ? 0 : p, 0, 1);
        if (p >= 0.999) g.Children.Add(new Ellipse { Stroke = new SolidColorBrush(c), StrokeThickness = th });
        else if (p > 0.002)
        {
            double a = p * 2 * Math.PI, cx = size / 2, cy = size / 2;
            var fig = new PathFigure { StartPoint = new Point(cx, cy - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment(new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a)), new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true));
            g.Children.Add(new Path { Data = new PathGeometry { Figures = { fig } }, Stroke = new SolidColorBrush(c), StrokeThickness = th, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
        g.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = size * 0.4, Foreground = new SolidColorBrush(c), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }

    /// <summary>Ícono de una actividad: la imagen (logo, carátula) o su glifo sobre un círculo del color del aviso.</summary>
    static FrameworkElement Badge(Activity a, double size)
    {
        // cargador: la pila dibujada que se llena hasta el nivel actual
        if (a.Kind == ActivityKind.Battery && a.Progress is double bp && !double.IsNaN(bp))
        {
            var r = BatteryInfo.Read();
            return new Border
            {
                Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center,
                Child = BatteryView(size * 0.86, (int)Math.Round(bp * 100), r.State == PowerState.Charging, r.Online, a.From is double fb ? (int)Math.Round(fb * 100) : null),
            };
        }
        if (a.Ring && a.Progress is double rp) return Ring(rp, a.Tint, a.Glyph, size);
        if (a.Image != null)
            return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), Background = new ImageBrush(a.Image) { Stretch = Stretch.UniformToFill }, VerticalAlignment = VerticalAlignment.Center };
        // ícono del paquete del tema, con el color del aviso (rojo alerta, verde cargando…)
        return new ThemeIcon(a.Glyph, size, a.Tint) { VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>Color de un aviso ajustado al fondo: más claro sobre la isla oscura, más oscuro sobre la clara.</summary>
    static Color Lighten(Color c) => Light
        ? Color.FromRgb((byte)(c.R * 0.78), (byte)(c.G * 0.78), (byte)(c.B * 0.78))
        : Color.FromRgb((byte)(c.R + (255 - c.R) * 0.25), (byte)(c.G + (255 - c.G) * 0.25), (byte)(c.B + (255 - c.B) * 0.25));

    /// <summary>Barra de progreso fina; con progreso desconocido, un brillo que recorre la barra.</summary>
    static FrameworkElement ProgressBar(double? p, Color? tint, double? from = null)
    {
        var c = tint ?? Meter ?? FgColor;
        var track = new Grid { Height = 4, Margin = new Thickness(0, 6, 0, 0), ClipToBounds = true };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Faint });
        if (p is double v && !double.IsNaN(v))
        {
            var fill = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(c), HorizontalAlignment = HorizontalAlignment.Left };
            bool first = true;
            track.SizeChanged += (_, e) =>
            {
                double to = Math.Max(4, e.NewSize.Width * Math.Clamp(v, 0, 1));
                // valor anterior conocido (volumen que sube o baja): la barra se desliza del viejo al nuevo
                if (first && from is double f && !double.IsNaN(f) && Math.Abs(f - v) > 0.001)
                    fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(Math.Max(4, e.NewSize.Width * Math.Clamp(f, 0, 1)), to, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                else { fill.BeginAnimation(FrameworkElement.WidthProperty, null); fill.Width = to; }
                first = false;
            };
            track.Children.Add(fill);
        }
        else
        {
            var run = new Border { Width = 70, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(c), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TranslateTransform() };
            track.Children.Add(run);
            track.Loaded += (_, _) =>
                ((TranslateTransform)run.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                    Fps30(new DoubleAnimation(-70, Math.Max(80, track.ActualWidth), TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }));
            track.Unloaded += (_, _) => ((TranslateTransform)run.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null);
        }
        return track;
    }

    static DoubleAnimation Fps30(DoubleAnimation a) { Timeline.SetDesiredFrameRate(a, 30); return a; }

    /// <summary>Fila de una actividad: ícono, textos, progreso y botones.</summary>
    FrameworkElement ActivityRow(Activity a, double icon, double titleSize, bool closeOnAction, bool wrap = false)
    {
        var row = new Grid { Background = Brushes.Transparent, Cursor = a.Click != null ? Cursors.Hand : null };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Badge(a, icon));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        var top = new DockPanel();
        if (a.Short != "" && a.Kind is ActivityKind.Timer or ActivityKind.Stopwatch or ActivityKind.Volume)
        {
            var big = new TextBlock { Text = a.Short, FontSize = titleSize + 1, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(a.Tint is { } tc ? Lighten(tc) : FgColor), Margin = new Thickness(8, 0, 0, 0) };
            big.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            DockPanel.SetDock(big, System.Windows.Controls.Dock.Right);
            top.Children.Add(big);
        }
        top.Children.Add(new TextBlock { Text = a.Title, FontSize = titleSize, FontWeight = FontWeights.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(top);
        if (a.Detail != "")
            text.Children.Add(new TextBlock
            {
                Text = a.Detail, FontSize = 12, Foreground = Sub, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0),
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = wrap ? 64 : double.PositiveInfinity,
            });
        if (a.Progress != null && a.Kind != ActivityKind.Battery && !a.Ring) text.Children.Add(ProgressBar(a.Progress, a.Tint, a.From));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (a.Actions.Count > 0)
        {
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (g, tip, run) in a.Actions)
            {
                var r = run;
                acts.Children.Add(RoundButton(g, 30, () => { r(); if (closeOnAction) EndBanner(); }, tip: tip));
            }
            Grid.SetColumn(acts, 2);
            row.Children.Add(acts);
        }
        if (a.Click != null && !closeOnAction)
            row.MouseLeftButtonUp += (_, e) => { if (e.Handled) return; e.Handled = true; a.Click(); };
        return row;
    }

    Border Chip(string glyph, string text, Action click, string tip, bool on = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 13, Foreground = on ? Fg : Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        row.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center });
        var normal = on ? ChipOn : ChipBg;
        var b = new Border
        {
            Child = row, Padding = new Thickness(11, 6, 12, 6), Margin = new Thickness(0, 0, 7, 7), CornerRadius = new CornerRadius(Design.IsMecha(S) ? 0 : Design.IsNexus(S) ? 3 : 12),
            Background = normal, Cursor = Cursors.Hand, ToolTip = tip,
        };
        b.MouseEnter += (_, _) => b.Background = ChipHover;
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    // ---------------------------------------------------------------- ventana
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

    void Init()
    {
        _h = new WindowInteropHelper(this).Handle;
        Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(_h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        ApplyMaterial();
        HwndSource.FromHwnd(_h)!.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; /* MA_NOACTIVATE */ }
            if (msg == 0x007E /* WM_DISPLAYCHANGE */ || msg == 0x02E0 /* WM_DPICHANGED */) Dispatcher.BeginInvoke(Place, DispatcherPriority.Background);
            return IntPtr.Zero;
        });
        Place();

        _clock.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _watch.Tick += (_, _) => Watch();
        _watch.Start();
        MediaSession.Changed += OnMedia;
        AiUsage.Changed += UpdateCompact;
        IslandHub.Banner += OnBanner;
        IslandHub.Changed += OnActivities;
        BatteryInfo.Changed += OnBattery;
        _mediaTick.Tick += (_, _) => UpdateMediaProgress();
        _settle.Tick += (_, _) => { _settle.Stop(); _recent.Clear(); UpdateShape(); };
        // la isla aparece ya; multimedia y fuentes de avisos (Bluetooth, red, notificaciones…) se conectan justo
        // después, con la pantalla ya dibujada, sin retrasar el arranque
        Dispatcher.BeginInvoke(() =>
        {
            if (_shut || _sources != null) return;
            MediaSession.Start();
            _sources = new IslandSources(S);
            UpdateMedia();
            UpdateCompact();
        }, DispatcherPriority.Background);
        UpdateMedia();

        UpdateCompact();
        // aparece creciendo desde el borde de la pantalla (la forma, el recorte y el vidrio la siguen en cada fotograma)
        Morph(CompactWidth(), CompactH, spring: true);
    }

    /// <summary>Centrada arriba en la pantalla principal (en píxeles reales).</summary>
    void Place()
    {
        if (_h == IntPtr.Zero) return;
        var mon = Native.PrimaryMonitor();
        double k = GetDpiForMonitor(Native.MonitorFromPoint(new System.Drawing.Point(mon.Left + 1, mon.Top + 1), 1), 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        _k = k;
        int w = (int)Math.Round(WinW * k), h = (int)Math.Round(WinH * k);
        _glass?.Place(mon.Left + (mon.W - w) / 2, mon.Top, w, h);
        Dispatcher.BeginInvoke(UpdateShape, DispatcherPriority.Render);
        SetWindowPos(_h, (IntPtr)(-1) /* TOPMOST */, mon.Left + (mon.W - w) / 2, mon.Top, w, h, 0x0010 /* NOACTIVATE */);
    }

    /// <summary>Por encima de la barra superior y oculta con apps a pantalla completa (juegos, videos).</summary>
    void Watch()
    {
        var fg = Native.GetForegroundWindow();
        bool full = false;
        if (fg != IntPtr.Zero && fg != _h && Native.ClassName(fg) is not ("Progman" or "WorkerW"))
        {
            var mon = Native.PrimaryMonitor();
            if (Native.MonitorFromWindow(fg, 2) == Native.MonitorFromPoint(new System.Drawing.Point(mon.Left + 1, mon.Top + 1), 1) && Native.GetWindowRect(fg, out var r))
                full = r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom;
        }
        // Windows también informa juegos D3D exclusivos y el modo presentación (QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        // QUNS_PRESENTATION_MODE = 4); QUNS_BUSY (2) solo cuenta si además la ventana cubre el monitor
        if (!full && SHQueryUserNotificationState(out int quns) == 0 && quns is 3 or 4) full = true;
        if (full != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = full;
            _pill.Visibility = full ? Visibility.Hidden : Visibility.Visible;
            UpdateShape(); // sin región ni vidrio mientras está oculta
            if (full && _state != State.Compact) { _queue.Clear(); Collapse(); }
        }
        if (!full) SetWindowPos(_h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    /// <summary>Con la isla fijada, un clic fuera de ella la cierra.</summary>
    void CheckOutsideClick()
    {
        if (!_pinned) { _outside.Stop(); return; }
        if (_pill.IsMouseOver || _timerPicker) _lastOver = DateTime.Now;
        else if (DateTime.Now - _lastOver > IdleCollapse) { Collapse(); return; } // fijada pero sin usar: se recoge sola
        if ((GetAsyncKeyState(0x01) & 0x8000) == 0 && (GetAsyncKeyState(0x02) & 0x8000) == 0) return;
        if (_pill.IsMouseOver) return;
        _pinned = false;
        _outside.Stop();
        Collapse();
    }

    bool _shut;

    void Cleanup()
    {
        _shut = true;
        foreach (var t in new[] { _enter, _leave, _watch, _clock, _bannerEnd, _outside, _mediaTick, _settle }) t.Stop();
        BatteryInfo.Changed -= OnBattery;
        MediaSession.Changed -= OnMedia;
        MediaSession.Stop();
        AiUsage.Changed -= UpdateCompact;
        IslandHub.Banner -= OnBanner;
        IslandHub.Changed -= OnActivities;
        _sources?.Dispose();
        _sources = null;
        _glass?.Close();
        _glass = null;
    }

    /// <summary>Vuelve a crear las fuentes de eventos (al encender o apagar una función de la isla en la configuración).</summary>
    internal void ReloadSources()
    {
        _sources?.Stop(clear: false);
        _sources = new IslandSources(S);
        _cBattKey = "";
        UpdateCompact();
        if (_state == State.Full) BuildFull(animate: false);
    }

    void OnBattery()
    {
        UpdateCompact();
        if (_state == State.Compact) Morph(CompactWidth(), CompactH, spring: false);
        else if (_state == State.Full) BuildFull(animate: false);
    }

#if DEBUG
    /// <summary>Pruebas: ampliar el aviso visible como si el cursor estuviera encima.</summary>
    internal void TestOpenBanner() { _bannerEnd.Stop(); OpenBanner(); }
    /// <summary>Pruebas: arrastrar la barra de la música hasta esa fracción.</summary>
    internal void TestSeek(double f) { if (MediaSession.Current is { CanSeek: true } np) MediaSession.Seek(TimeSpan.FromTicks((long)(np.Length.Ticks * f))); }
#endif

    /// <summary>Pruebas: abrir o cerrar como si el cursor entrara o saliera.</summary>
    internal void TestExpand(bool open) { if (open) { _pinned = true; _lastOver = DateTime.Now; _outside.Start(); Expand(); } else Collapse(); }

    /// <summary>Pruebas: estado actual (para comprobar transiciones sin capturas).</summary>
    internal string TestState()
    {
        var np = MediaSession.Current;
        var b = BatteryInfo.Read();
        string media = np == null ? "sin música" : $"«{np.Title}» de {np.App} sonando={np.Playing} ant={np.CanPrev} sig={np.CanNext} pp={np.CanPlayPause} saltar={np.CanSeek} dur={np.Length:mm\\:ss} pos={np.Now:mm\\:ss}";
        return $"{_state} fijada={_pinned} cola={_queue.Count} [{string.Join(", ", _queue.Select(q => q.Kind + ":" + q.Title))}] visible={_shown?.Title} detalle={_shown?.Detail} ampliado={_bannerOpen} " +
               $"pantallaCompleta={_hiddenForFullscreen} recogida=({_why}) ancho={_pill.ActualWidth:0} alto={_pill.ActualHeight:0} | batería={b.State} {b.Pct}% {BatteryInfo.Detail(b)} animando={_cBattKey} | {media} | barra={(_mTrack != null ? "sí" : "no")} reloj={_mediaTick.IsEnabled}";
    }

    // ---------------------------------------------------------------- estados y animación
    void Morph(double w, double h, bool spring)
    {
        // el rebote es parte de la piel: preciso en Neo Fluent, suave en Cumbre (ver Design.IslandLook)
        double amp = _look?.Spring ?? 0.3;
        spring &= amp > 0.01;
        var dur = TimeSpan.FromMilliseconds(spring ? 380 + amp * 330 : 300);
        IEasingFunction ease = spring ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = amp } : new CubicEase { EasingMode = EasingMode.EaseInOut };
        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
        _pill.BeginAnimation(HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
    }

    static void Fade(UIElement el, double to, int ms, int delay = 0)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay) });
        el.IsHitTestVisible = to > 0.5;
    }


    /// <summary>Solo una capa visible: la de reposo, la del aviso o la desplegada.</summary>
    void Show(UIElement layer)
    {
        foreach (var l in new UIElement[] { _compact, _banner, _full })
            if (l == layer) Fade(l, 1, 240, 130); else Fade(l, 0, 110);
    }

    void Expand()
    {
        if (_state == State.Full) return;
        if (_state == State.Banner) { _bannerEnd.Stop(); _shown = null; }
        _state = State.Full;
        _timerPicker = false;
        _bannerOpen = false;
        UpdateMedia();
        Watch();
        BuildFull(animate: true);
        Show(_full);
    }

    string _why = "";
    void Collapse([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        _why = $"línea {line} a las {DateTime.Now:HH:mm:ss}";
        _state = State.Compact;
        _pinned = false;
        _outside.Stop();
        _bannerEnd.Stop();
        _mediaTick.Stop();
        _mTrack = null;
        _shown = null;
        _bannerOpen = false;
        UpdateCompact();
        Morph(CompactWidth(), CompactH, spring: false);
        Show(_compact);
        if (_queue.Count > 0) Dispatcher.BeginInvoke(ShowNextBanner, DispatcherPriority.Background);
    }

    /// <summary>
    /// Material según la piel: con vidrio (transparencias del sistema activadas) el tinte translúcido va sobre el
    /// desenfoque de la capa de composición; si no se puede, la superficie queda opaca del mismo color.
    /// </summary>
    void ApplyMaterial()
    {
        if (_look == null) return;
        bool want = _look.Glass && S.SystemTransparency && _h != IntPtr.Zero;
        if (want && _glass == null)
        {
            _glass = new IslandGlass();
            if (!_glass.Ready) { _glass.Close(); _glass = null; }
            else
            {
                // la isla queda «hija» del vidrio: Windows la mantiene siempre encima de él
                Native.SetWindowLongPtr(_h, -8 /* GWLP_HWNDPARENT */, _glass.Handle);
                Place();
            }
        }
        else if (!want && _glass != null) { Native.SetWindowLongPtr(_h, -8, IntPtr.Zero); _glass.Close(); _glass = null; }
        // con vidrio, la superficie compartida con la barra; sin desenfoque, el mismo tono opaco (un tinte
        // translúcido dejaría ver el fondo sin difuminar)
        _pill.Background = _glass != null ? _look.Surface : new SolidColorBrush(_look.Solid);
        UpdateShape();
    }

    /// <summary>
    /// Forma: el mismo radio en todos los estados (lo fija la piel), esquinas superiores rectas pegadas al borde.
    /// En cada cambio de tamaño (también durante las animaciones) se ajustan juntos el recorte del contenido,
    /// el canto, el vidrio (mismo redondeo, suavizado) y la región de la ventana.
    /// </summary>
    void UpdateShape()
    {
        if (_look == null) return;
        double w = _pill.ActualWidth, h = _pill.ActualHeight;
        double r = Math.Min(_look.Radius, Math.Max(0, Math.Min(h, w / 2)));
        var corners = new CornerRadius(0, 0, r, r);
        _pill.CornerRadius = corners;
        _rim.CornerRadius = corners;
        _sheen.CornerRadius = corners;
        // el contenido se recorta con la misma curva (nada asoma por las esquinas durante las animaciones)
        _pill.Clip = w > 0 && h > 0 ? new RectangleGeometry(new Rect(0, -r, w, h + r), r, r) : null;
        if (_glass == null) return;
        bool shown = _pill.Visibility == Visibility.Visible && w > 0.5 && h > 0.5;
        // el vidrio (capa de composición) se aplica al instante y la ventana en capas de WPF se presenta un par de
        // fotogramas después: al crecer, el vidrio va por detrás (nunca asoma un marco alrededor del contenido);
        // al encogerse sigue al instante; al quedarse quieta se ajusta exacto
        _recent.Enqueue((w, h));
        while (_recent.Count > 4) _recent.Dequeue();
        double gw = Math.Min(w, _recent.Min(x => x.W)), gh = Math.Min(h, _recent.Min(x => x.H));
        double gr = Math.Min(_look.Radius, Math.Max(0, Math.Min(gh, gw / 2)));
        _glass.Shape(shown ? (WinW - gw) / 2 : 0, shown ? gw : 0, shown ? gh : 0, gr, _k, WinW, WinH);
        _settle.Stop();
        if (shown && (gw != w || gh != h)) _settle.Start();
    }

    // ---------------------------------------------------------------- avisos
    void OnBanner(Activity a)
    {
        if (_hiddenForFullscreen && a.Kind != ActivityKind.Alert) return; // no se interrumpen juegos ni videos
        if (_state == State.Full) { if (!a.Transient) BuildFull(animate: false); return; } // ya se ve en «Recientes»
        if (a.Group != null)
        {
            // mismo grupo ya visible (el volumen mientras se mueve): se actualiza en su sitio, sin parpadeo ni cola
            if (_state == State.Banner && _shown?.Group == a.Group)
            {
                a.From ??= _shown.Progress;
                _shown = a;
                RenderBanner(a, enter: false);
                _bannerEnd.Stop();
                _bannerEnd.Interval = a.Duration;
                if (!_pill.IsMouseOver) _bannerEnd.Start();
                return;
            }
            _queue.RemoveAll(x => x.Group == a.Group); // solo cuenta el último estado
        }
        // el mismo aviso ya visible o esperando: no se repite
        bool Same(Activity x) => x.Kind == a.Kind && x.Title == a.Title && x.Detail == a.Detail;
        if (_shown != null && Same(_shown) || _queue.Any(Same)) return;
        if (a.Kind == ActivityKind.Media) _queue.RemoveAll(x => x.Kind == ActivityKind.Media); // solo cuenta la última canción
        int at = _queue.FindIndex(x => x.Priority > a.Priority);
        _queue.Insert(at < 0 ? _queue.Count : at, a);
        while (_queue.Count > 4) _queue.RemoveAt(_queue.Count - 1); // se descarta lo menos importante
        if (_state == State.Compact) ShowNextBanner();
        else if (_state == State.Banner && _shown != null && a.Priority < _shown.Priority && !_pill.IsMouseOver)
        {
            // algo más importante (alerta, temporizador) interrumpe el aviso actual, que vuelve a la cola
            var cur = _shown;
            _queue.Insert(_queue.IndexOf(a) + 1, cur);
            _state = State.Compact;
            ShowNextBanner();
        }
    }

    void ShowNextBanner()
    {
        // la información pasajera que esperó demasiado (un volumen de hace rato) ya no sirve
        _queue.RemoveAll(x => x.Transient && (DateTime.Now - x.Time).TotalSeconds > 4);
        if (_state != State.Compact || _queue.Count == 0 || _hiddenForFullscreen && _queue[0].Kind != ActivityKind.Alert) return;
        var a = _queue[0];
        _queue.RemoveAt(0);
        _shown = a;
        _state = State.Banner;
        _bannerOpen = false;
        RenderBanner(a, enter: true);
        Morph(BannerW, BannerH, spring: true);
        Show(_banner);
        _bannerEnd.Interval = a.Duration;
        _bannerEnd.Start();
    }

    /// <summary>Dibuja el aviso; al entrar, el contenido baja un poco y el ícono aparece con un pequeño rebote.</summary>
    void RenderBanner(Activity a, bool enter, bool open = false)
    {
        _banner.Children.Clear();
        _banner.Height = BannerH;
        var row = ActivityRow(a, a.Kind == ActivityKind.Media ? 46 : 40, 14, closeOnAction: true, wrap: open);
        row.VerticalAlignment = VerticalAlignment.Center;
        _banner.Children.Add(row);
        if (!enter) return;
        var slide = new TranslateTransform(0, -7);
        row.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(360)) { BeginTime = TimeSpan.FromMilliseconds(90), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        if (row is Panel panel && panel.Children.Count > 0 && panel.Children[0] is FrameworkElement badge)
        {
            var sc = new ScaleTransform(0.55, 0.55);
            badge.RenderTransformOrigin = new Point(0.5, 0.5);
            badge.RenderTransform = sc;
            var pop = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(460)) { BeginTime = TimeSpan.FromMilliseconds(110), EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
    }

    /// <summary>Notificación con texto largo: con el cursor encima se amplía para leerla entera (hasta 4 líneas).</summary>
    void OpenBanner()
    {
        if (_state != State.Banner || _bannerOpen || _shown is not { Kind: ActivityKind.Notification } a || a.Detail.Length < 38) return;
        _bannerOpen = true;
        RenderBanner(a, enter: false, open: true);
        var row = (FrameworkElement)_banner.Children[0];
        row.Measure(new Size(BannerW - 30, double.PositiveInfinity));
        double h = Math.Max(BannerH, Math.Min(150, row.DesiredSize.Height + 26));
        _banner.Height = h;
        Morph(BannerW, h, spring: true);
    }

    void EndBanner()
    {
        if (_state != State.Banner) return;
        _shown = null;
        Collapse();
    }

    void OnActivities()
    {
        UpdateCompact();
        if (_state == State.Compact) Morph(CompactWidth(), CompactH, spring: true);
        else if (_state == State.Full) BuildFull(animate: false);
    }

    // ---------------------------------------------------------------- reposo
    /// <summary>La actividad que manda en reposo (las de privacidad y tareas solo se ven como puntos o al desplegar).</summary>
    static Activity? Primary() => IslandHub.Ongoing.FirstOrDefault(a => a.Kind is not (ActivityKind.Privacy or ActivityKind.Task));

    double CompactWidth()
    {
        var p = Primary();
        if (p == null) return CompactW + (_cPriv.Children.Count > 0 ? 18 : 0);
        return p.Kind == ActivityKind.Alert ? BannerW - 60 : WideW;
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        _cTime.Text = now.ToString("HH:mm");
        _clock.Interval = TimeSpan.FromSeconds(60 - now.Second + 0.05);
        _clock.Start();
    }

    /// <summary>Contenido de reposo: actividad principal &gt; música &gt; hora; a la derecha, su dato y los puntos de privacidad.</summary>
    void UpdateCompact()
    {
        try { UpdateCompactCore(); }
        finally
        {
            // pila oculta: se suelta (y con ella su animación)
            if (_cBatt.Visibility != Visibility.Visible && _cBatt.Child != null) { _cBatt.Child = null; _cBattKey = ""; }
        }
    }

    void UpdateCompactCore()
    {
        var p = Primary();
        var np = MediaSession.Current;
        _cPriv.Children.Clear();
        foreach (var priv in IslandHub.Ongoing.Where(a => a.Kind == ActivityKind.Privacy))
            _cPriv.Children.Add(new Ellipse { Width = 7, Height = 7, Margin = new Thickness(7, 0, 0, 0), Fill = new SolidColorBrush(priv.Tint ?? Colors.Orange), ToolTip = $"{priv.Title}: {priv.Detail}" });

        _cGlyph.Visibility = _cLabel.Visibility = Visibility.Collapsed;
        _cCover.Visibility = _cRing.Visibility = _cBatt.Visibility = Visibility.Collapsed;
        _cTime.Visibility = Visibility.Visible;
        _eq.Visibility = _cInfo.Visibility = _cDot.Visibility = Visibility.Collapsed;

        if (p != null)
        {
            _cGlyph.Text = p.Glyph;
            _cGlyph.Foreground = new SolidColorBrush(p.Tint is { } t ? Lighten(t) : FgColor);
            _cGlyph.Visibility = Visibility.Visible;
            if (p.Ring && p.Progress is double rp) { _cRing.Child = Ring(rp, p.Tint, p.Glyph, 20); _cRing.Visibility = Visibility.Visible; _cGlyph.Visibility = Visibility.Collapsed; }
            _cTime.Visibility = Visibility.Collapsed;
            _cLabel.Text = p.Title;
            _cLabel.Visibility = Visibility.Visible;
            if (p.Short != "")
            {
                _cInfo.Text = p.Short;
                _cInfo.Foreground = new SolidColorBrush(p.Tint is { } t2 ? Lighten(t2) : FgColor);
                _cInfo.Visibility = Visibility.Visible;
            }
            return;
        }
        if (np != null)
        {
            _cCover.Visibility = Visibility.Visible;
            if (_eqOn) { _eq.Visibility = Visibility.Visible; return; }
        }
        // sin actividad: uso de Claude, batería o un punto
        var lim = ClaudeLimits.Last?.Windows.FirstOrDefault();
        bool claude = lim != null && S.TopBarShowAi && AiUsage.Snapshot().Any(a => a.Active && a.Id is "claude" or "claude-code");
        var br = BatteryInfo.Read();
        bool battery = br.State != PowerState.NoBattery;
        int pct = br.Pct;
        bool charging = br.Online;
        // cargando: la pila manda sobre el uso de Claude (es un estado en vivo; el uso sigue en la isla desplegada)
        bool chargingView = battery && charging && S.IslandBattery && !br.Full;
        if (claude && !chargingView) { _cInfo.Text = $"{lim!.Pct:0} %"; _cInfo.Foreground = Level(lim.Pct); _cInfo.Visibility = Visibility.Visible; }
        else if (battery)
        {
            _cInfo.Text = $"{pct} %";
            _cInfo.Foreground = pct <= 15 && !charging ? Level(90) : charging ? Frozen(ChargeGreen) : Sub;
            _cInfo.Visibility = Visibility.Visible;
            // conectada: la pila con su nivel y, mientras carga, un brillo que la recorre (se detiene llena o sin cargar)
            if (S.IslandBattery && charging)
            {
                string key = $"{br.State}{pct}{Light}";
                if (key != _cBattKey) { _cBattKey = key; _cBatt.Child = BatteryView(21, pct, br.State == PowerState.Charging, true, null); }
                _cBatt.Visibility = Visibility.Visible;
            }
            else { _cBattKey = ""; _cBatt.Child = null; }
        }
        else if (_cPriv.Children.Count == 0) _cDot.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- música
    string _mediaShape = "";
    void OnMedia()
    {
        var np = MediaSession.Current;
        string key = np == null ? "" : np.Title + "|" + np.Artist;
        bool changed = key != _lastTrack;
        _lastTrack = key;
        // solo avanzó la línea de tiempo (la app la publica a menudo): se mueve la barra, sin reconstruir nada
        string shape = np == null ? "" : $"{key}|{np.Playing}|{np.CanPrev}{np.CanNext}{np.CanPlayPause}{np.CanSeek}|{np.HasTimeline}|{np.Cover != null}";
        bool sameShape = shape == _mediaShape;
        _mediaShape = shape;
        if (sameShape) { UpdateMediaProgress(); return; }
        UpdateMedia();
        UpdateCompact();
        if (_state == State.Full) BuildFull(animate: false);
        else if (_state == State.Compact) Morph(CompactWidth(), CompactH, spring: false);
        if (changed && np != null && np.Playing && _state != State.Full && S.IslandMedia)
        {
            // canción nueva: asoma con la carátula (no se guarda en «Recientes»)
            IslandHub.LastMedia = (np.Title ?? "", DateTime.Now);
            var banner = new Activity
            {
                Kind = ActivityKind.Media, Image = np.Cover, Glyph = "\uE8D6", Title = np.Title ?? "", Detail = string.IsNullOrEmpty(np.Artist) ? AppLabel(np.App) : np.Artist,
                Duration = TimeSpan.FromSeconds(3.6), Click = MediaSession.OpenApp,
            };
            // solo los controles que la app admite
            if (np.CanPlayPause) banner.Actions.Add(("\uE769", "Pausa", MediaSession.PlayPause));
            if (np.CanNext) banner.Actions.Add(("\uE893", "Siguiente", MediaSession.Next));
            OnBanner(banner);
        }
    }

    void UpdateMedia()
    {
        var np = MediaSession.Current;
        if (np != null) _cCover.Background = np.Cover != null ? new ImageBrush(np.Cover) { Stretch = Stretch.UniformToFill } : CoverPlaceholder();
        SetEqualizer(np?.Playing == true);
    }

    static Brush CoverPlaceholder()
    {
        var g = Light ? new LinearGradientBrush(Color.FromRgb(0xE4, 0xE4, 0xEA), Color.FromRgb(0xC8, 0xC8, 0xD0), 45)
                      : new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x40), Color.FromRgb(0x1C, 0x1C, 0x20), 45);
        g.Freeze();
        return g;
    }

    static string AppLabel(string aumid)
    {
        var a = aumid.ToLowerInvariant();
        if (a.Contains("spotify")) return "Spotify";
        if (a.Contains("chrome")) return "Chrome";
        if (a.Contains("msedge") || a.Contains("edge")) return "Edge";
        if (a.Contains("firefox")) return "Firefox";
        if (a.Contains("brave")) return "Brave";
        if (a.Contains("zune") || a.Contains("media")) return "Reproductor multimedia";
        return "Reproduciendo";
    }

    bool _eqOn;
    void SetEqualizer(bool on)
    {
        if (on == _eqOn) return;
        _eqOn = on;
        foreach (Rectangle bar in _eq.Children)
        {
            var st = (ScaleTransform)bar.RenderTransform;
            if (on)
            {
                var eq = new DoubleAnimation(0.25, 1, TimeSpan.FromSeconds((double)bar.Tag))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                Timeline.SetDesiredFrameRate(eq, 30); // 30 fps bastan para barras pequeñas y cuestan la mitad
                st.BeginAnimation(ScaleTransform.ScaleYProperty, eq);
            }
            else { st.BeginAnimation(ScaleTransform.ScaleYProperty, null); st.ScaleY = 0.35; }
        }
    }

    // ---------------------------------------------------------------- desplegada
    (NetKind Kind, string? Name, int Q) _net = (NetKind.None, null, 0);
    DateTime _netAt = DateTime.MinValue;

    void BuildFull(bool animate)
    {
        _full.Children.Clear();
        var np = MediaSession.Current;

        // 1) música con controles, o la hora grande con la fecha
        _mTrack = null;
        _mediaTick.Stop();
        if (np != null) _full.Children.Add(BuildMedia(np));
        else
        {
            var now = DateTime.Now;
            var clock = new StackPanel();
            var big = new TextBlock { Text = now.ToString("HH:mm"), FontSize = 36, FontWeight = FontWeights.Light, Foreground = Fg, Margin = new Thickness(0, -6, 0, 0) };
            big.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            string date = now.ToString("dddd, d 'de' MMMM", System.Globalization.CultureInfo.CurrentCulture);
            clock.Children.Add(big);
            clock.Children.Add(new TextBlock { Text = char.ToUpper(date[0]) + date[1..], FontSize = 13, Foreground = Sub });
            _full.Children.Add(clock);
        }

        // 2) actividades en curso (temporizador, descargas, micrófono, app colgada, reinicio pendiente…)
        var ongoing = IslandHub.Ongoing.Take(4).ToList();
        if (ongoing.Count > 0) _full.Children.Add(Section("En curso"));
        foreach (var a in ongoing)
        {
            var r = ActivityRow(a, 32, 13, closeOnAction: false);
            if (a.Dismiss is { } dismiss) r = WithClose(r, "Quitar", () => { dismiss(); BuildFull(false); });
            r.Margin = new Thickness(0, 0, 0, 8);
            _full.Children.Add(r);
        }

        // 3) avisos recientes
        var recent = IslandHub.Recent.Where(a => a.Kind != ActivityKind.Media && (DateTime.Now - a.Time).TotalMinutes < 30).Take(3).ToList();
        if (recent.Count > 0)
        {
            // encabezado con «Borrar»: vacía la lista
            var head = new DockPanel();
            var clear = new TextBlock
            {
                Text = "Borrar", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Sub, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 12, 4, 7), ToolTip = "Borrar los avisos recientes",
            };
            clear.MouseEnter += (_, _) => clear.Foreground = Fg;
            clear.MouseLeave += (_, _) => clear.Foreground = Sub;
            clear.MouseLeftButtonUp += (_, e) => { e.Handled = true; IslandHub.ClearRecent(); BuildFull(false); };
            DockPanel.SetDock(clear, System.Windows.Controls.Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(Section("Recientes"));
            _full.Children.Add(head);
        }
        foreach (var a in recent)
        {
            var copy = new Activity { Kind = a.Kind, Glyph = a.Glyph, Image = a.Image, Tint = a.Tint, Title = a.Title, Detail = a.Detail, Click = a.Click, Short = Ago(a.Time) };
            var orig = a;
            var r = WithClose(ActivityRow(copy, 28, 12.5, closeOnAction: false), "Quitar de recientes", () => { IslandHub.Forget(orig); BuildFull(false); });
            r.Margin = new Thickness(0, 0, 0, 7);
            _full.Children.Add(r);
        }
        if (IslandHub.NotesAccess == false)
            _full.Children.Add(new TextBlock
            {
                Text = "Las notificaciones de Windows no llegan a la isla: falta el permiso de acceso a notificaciones (Configuración → Privacidad y seguridad → Notificaciones). Se vuelve a comprobar cada minuto.",
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Sub, Margin = new Thickness(0, 4, 0, 0),
            });

        // 4) elegir temporizador
        if (_timerPicker)
        {
            _full.Children.Add(Section("Temporizador"));
            var pick = new WrapPanel();
            foreach (var m in new[] { 1, 3, 5, 10, 15, 25 })
            {
                int min = m;
                pick.Children.Add(Chip("\uE916", $"{m} min", () => { IslandTimers.StartTimer(TimeSpan.FromMinutes(min)); _timerPicker = false; BuildFull(false); }, $"Temporizador de {m} minutos"));
            }
            pick.Children.Add(Chip("\uE916", "Cronómetro", () => { IslandTimers.StartWatch(); _timerPicker = false; BuildFull(false); }, "Cronómetro"));
            pick.Children.Add(Chip("\uE7C1", "Pomodoro 25 + 5", () => { IslandTimers.StartPomodoro(); _timerPicker = false; BuildFull(false); }, "Cuatro bloques de 25 minutos de enfoque con descansos de 5 (y 15 al final)", on: IslandTimers.PomoActive));
            _full.Children.Add(pick);
        }

        // 5) accesos
        _full.Children.Add(new Border { Height = 1, Background = Faint, Margin = new Thickness(0, 6, 0, 10) });
        _full.Children.Add(BuildChips());

        // altura según el contenido (con un rebote al abrir)
        // el ancho medido incluye el margen (20 + 20) y el borde (1 + 1), como en la isla real
        _full.Measure(new Size(FullW - 2, double.PositiveInfinity));
        double h = Math.Min(WinH - 24, _full.DesiredSize.Height - 7 + 1); // los accesos dejan 7 de margen abajo
        Morph(FullW, h, spring: animate);
    }

    /// <summary>
    /// Centro multimedia: carátula (clic = abrir la app), título y artista, controles que la app admite de verdad
    /// (los demás se ven desactivados) y, si la app publica la línea de tiempo, barra con tiempo transcurrido y
    /// duración; si además deja saltar, la barra se arrastra. En pausa la carátula se atenúa.
    /// </summary>
    FrameworkElement BuildMedia(NowPlaying np)
    {
        var box = new StackPanel();
        var media = new Grid();
        media.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        media.ColumnDefinitions.Add(new ColumnDefinition());
        media.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string app = AppLabel(np.App);
        var cover = new Border
        {
            Width = 58, Height = 58, CornerRadius = new CornerRadius(Design.IsMecha(S) ? 0 : Design.IsNexus(S) ? 4 : 14), Cursor = Cursors.Hand, ToolTip = app == "Reproduciendo" ? "Abrir la app" : $"Abrir {app}",
            Background = np.Cover != null ? new ImageBrush(np.Cover) { Stretch = Stretch.UniformToFill } : CoverPlaceholder(),
            Opacity = np.Playing ? 1 : 0.55, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(np.Playing ? 1 : 0.94, np.Playing ? 1 : 0.94),
        };
        if (np.Cover == null) cover.Child = new TextBlock { Text = "\uE8D6", FontFamily = IconFont, FontSize = 22, Foreground = Sub, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        cover.MouseLeftButtonDown += (_, e) => e.Handled = true;
        cover.MouseLeftButtonUp += (_, e) => { e.Handled = true; _pinned = false; Collapse(); MediaSession.OpenApp(); };
        media.Children.Add(cover);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 10, 0) };
        text.Children.Add(new TextBlock { Text = np.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
        string who = string.IsNullOrEmpty(np.Artist) ? app : np.Artist;
        text.Children.Add(new TextBlock { Text = np.Playing ? who : $"En pausa · {who}", FontSize = 12.5, Foreground = Sub, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(text, 1);
        media.Children.Add(text);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(Enabled(RoundButton("\uE892", 34, MediaSession.Previous, tip: "Anterior"), np.CanPrev, "Esta app no permite volver a la anterior"));
        controls.Children.Add(Enabled(RoundButton(np.Playing ? "\uE769" : "\uE768", 42, MediaSession.PlayPause, primary: true, tip: np.Playing ? "Pausa" : "Reproducir"), np.CanPlayPause, "Esta app no permite pausar desde fuera"));
        controls.Children.Add(Enabled(RoundButton("\uE893", 34, MediaSession.Next, tip: "Siguiente"), np.CanNext, "Esta app no permite pasar a la siguiente"));
        Grid.SetColumn(controls, 2);
        media.Children.Add(controls);
        box.Children.Add(media);
        if (np.HasTimeline && S.IslandMedia) box.Children.Add(BuildTimeline(np));
        return box;
    }

    /// <summary>Control desactivado: atenuado, sin clic y con la razón en la ayuda (nunca se simula lo que la app no hace).</summary>
    static Border Enabled(Border b, bool on, string why)
    {
        if (on) return b;
        b.Opacity = 0.3;
        b.Cursor = Cursors.Arrow;
        b.ToolTip = why;
        ToolTipService.SetShowOnDisabled(b, true);
        b.IsHitTestVisible = false;
        return b;
    }

    FrameworkElement BuildTimeline(NowPlaying np)
    {
        var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        TextBlock Num(HorizontalAlignment al) { var t = new TextBlock { FontSize = 11, Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = al }; t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum"); return t; }
        _mPos = Num(HorizontalAlignment.Left);
        _mLen = Num(HorizontalAlignment.Right);
        _mLen.Text = Clock(np.Length);
        Grid.SetColumn(_mLen, 2);
        var meter = Meter ?? FgColor;
        // zona de clic más alta que la barra (fácil de acertar); la barra engorda al pasar el cursor si se puede saltar
        _mTrack = new Grid { Height = 16, Background = Brushes.Transparent, Margin = new Thickness(4, 0, 4, 0), Cursor = np.CanSeek ? Cursors.Hand : Cursors.Arrow };
        var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Faint });
        _mFill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = new SolidColorBrush(np.Playing ? meter : Color.FromArgb(0xA0, meter.R, meter.G, meter.B)) };
        bar.Children.Add(_mFill);
        _mTrack.Children.Add(bar);
        _mKnob = new Ellipse { Width = 11, Height = 11, Fill = new SolidColorBrush(meter), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false, RenderTransform = new TranslateTransform() };
        _mTrack.Children.Add(_mKnob);
        if (np.CanSeek)
        {
            var track = _mTrack;
            track.ToolTip = "Arrastra para ir a otro momento";
            track.MouseEnter += (_, _) => { bar.Height = 6; _mKnob.Opacity = 1; };
            track.MouseLeave += (_, _) => { if (_scrub < 0) { bar.Height = 4; _mKnob.Opacity = 0; } };
            double Frac(MouseEventArgs e) => Math.Clamp(e.GetPosition(track).X / Math.Max(1, track.ActualWidth), 0, 1);
            track.MouseLeftButtonDown += (_, e) => { e.Handled = true; track.CaptureMouse(); _scrub = Frac(e); UpdateMediaProgress(); };
            track.MouseMove += (_, e) => { if (_scrub >= 0) { _scrub = Frac(e); UpdateMediaProgress(); } };
            track.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_scrub < 0) return;
                var to = TimeSpan.FromTicks((long)(np.Length.Ticks * _scrub));
                _scrub = -1;
                track.ReleaseMouseCapture();
                MediaSession.Seek(to);
            };
            track.LostMouseCapture += (_, _) => { if (_scrub >= 0) { _scrub = -1; UpdateMediaProgress(); } };
        }
        _mTrack.SizeChanged += (_, _) => UpdateMediaProgress();
        Grid.SetColumn(_mTrack, 1);
        row.Children.Add(_mPos);
        row.Children.Add(_mTrack);
        row.Children.Add(_mLen);
        UpdateMediaProgress();
        if (np.Playing) _mediaTick.Start();
        return row;
    }

    /// <summary>Mueve la barra y el tiempo transcurrido (cada medio segundo mientras suena, o al arrastrar).</summary>
    void UpdateMediaProgress()
    {
        var np = MediaSession.Current;
        if (_mTrack == null || _mFill == null || np == null || !np.HasTimeline) { _mediaTick.Stop(); return; }
        double f = _scrub >= 0 ? _scrub : np.Now.TotalSeconds / np.Length.TotalSeconds;
        f = Math.Clamp(f, 0, 1);
        double w = Math.Max(0, _mTrack.ActualWidth);
        _mFill.Width = w * f;
        if (_mKnob != null) ((TranslateTransform)_mKnob.RenderTransform).X = Math.Clamp(w * f - 5.5, -2, Math.Max(0, w - 9));
        if (_mPos != null) _mPos.Text = Clock(TimeSpan.FromTicks((long)(np.Length.Ticks * f)));
        if (_mLen != null) _mLen.Text = Clock(np.Length);
        if (!np.Playing && _scrub < 0) _mediaTick.Stop();
        else if (np.Playing && _state == State.Full && !_mediaTick.IsEnabled) _mediaTick.Start();
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    /// <summary>Añade a la derecha de una fila un botón × pequeño.</summary>
    FrameworkElement WithClose(FrameworkElement row, string tip, Action close)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(row);
        var x = RoundButton("\uE711", 24, close, tip: tip);
        x.VerticalAlignment = VerticalAlignment.Center;
        x.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(x, 1);
        g.Children.Add(x);
        return g;
    }

    static FrameworkElement Section(string text) => new TextBlock
    {
        Text = text.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Sub, Margin = new Thickness(2, 12, 0, 7),
    };

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "ahora" : $"hace {(int)d.TotalMinutes} min";
    }

    FrameworkElement BuildChips()
    {
        var chips = new WrapPanel();
        var now = DateTime.Now;
        chips.Children.Add(Chip("\uE787", now.ToString("ddd d MMM"), () => NotifyPanel.Toggle(below: true), "Notificaciones y calendario"));

        var br = BatteryInfo.Read();
        if (br.State != PowerState.NoBattery)
        {
            int pct = br.Pct;
            bool charging = br.Online;
            int idx = Math.Clamp(pct / 10, 0, 10);
            string glyph = ((char)(charging ? (idx == 10 ? 0xE83E : 0xE85A + idx) : (idx == 10 ? 0xE83F : 0xE850 + idx))).ToString();
            // conectada: «81 % · Cargando» o «Carga completa»; la ayuda lleva el tiempo estimado
            string label = br.Online && S.IslandBattery ? (br.Full ? "Carga completa" : $"{pct} % · {BatteryInfo.Title(br)}") : $"{pct} %";
            chips.Children.Add(Chip(glyph, label, () => QuickPanel.Toggle(below: true), $"{BatteryInfo.Title(br)} · {BatteryInfo.Detail(br)}"));
        }

        // red (se lee como mucho cada 20 s, fuera de la interfaz)
        if ((DateTime.Now - _netAt).TotalSeconds > 20)
        {
            _netAt = DateTime.Now;
            Task.Run(Network.Get).ContinueWith(r => { _net = r.Result; if (_state == State.Full) BuildFull(false); }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        string netText = _net.Kind switch { NetKind.Wifi => _net.Name ?? "Wi-Fi", NetKind.Ethernet => "Ethernet", _ => "Sin red" };
        chips.Children.Add(Chip(_net.Kind == NetKind.Ethernet ? "\uE839" : _net.Kind == NetKind.Wifi ? "\uE701" : "\uEB55", netText, () => QuickPanel.Toggle(below: true), "Red y Bluetooth"));

        bool timing = IslandTimers.TimerActive || IslandTimers.WatchActive || IslandTimers.PomoActive;
        chips.Children.Add(Chip("\uE916", timing ? "Temporizador activo" : "Temporizador", () => { _timerPicker = !_timerPicker; BuildFull(false); }, "Temporizador y cronómetro", on: _timerPicker));

        int apps = CountApps();
        chips.Children.Add(Chip("\uE7C4", apps == 1 ? "1 app" : $"{apps} apps", () => { _pinned = false; Collapse(); Shell.WinKey(0x09 /* Tab: vista de tareas */); }, "Apps abiertas: ver todas"));

        var ai = S.TopBarShowAi ? AiUsage.Snapshot().Where(a => a.Active).ToList() : new List<AiInfo>();
        if (ai.Count > 0)
        {
            var lim = ClaudeLimits.Last?.Windows.FirstOrDefault();
            bool claude = lim != null && ai.Any(a => a.Id is "claude" or "claude-code");
            var main = ai.FirstOrDefault(a => a.InFront) ?? ai[0];
            Border? chip = null;
            chip = Chip("\uE8F2", claude ? $"{main.Name} {lim!.Pct:0} %" : main.Name, () => AiPanel.Pin(chip!), "Uso de la IA");
            chips.Children.Add(chip);
        }
        return chips;
    }

    /// <summary>Ventanas de apps abiertas (visibles, con título, sin dueño y no ocultas en otro escritorio).</summary>
    static int CountApps()
    {
        int n = 0;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero || GetWindowTextLength(h) == 0) return true;
            if ((Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (Native.ClassName(h) is "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            n++;
            return true;
        }, IntPtr.Zero);
        return n;
    }

    // niveles: tonos vivos sobre la isla oscura, más profundos sobre la clara (contraste legible en ambas)
    static Brush Level(double pct) => Frozen(Light
        ? (pct >= 80 ? Color.FromRgb(0xDC, 0x26, 0x26) : pct >= 50 ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0x04, 0x78, 0x57))
        : (pct >= 80 ? Color.FromRgb(0xF8, 0x71, 0x71) : pct >= 50 ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0x34, 0xD3, 0x99)));
}

/// <summary>
/// Vidrio de la isla: ventana sin contenido WPF, debajo de la isla, con el desenfoque de la capa de composición
/// recortado con la forma exacta de la píldora (bordes suavizados, sin sombra ni marco). Su región sigue a la
/// píldora, así que fuera de ella el mouse pasa a lo que hay debajo. Es la misma técnica que el vidrio del dock.
/// </summary>
internal sealed class IslandGlass : Window
{
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    BackdropBlur? _blur;
    int _l = -1, _r = -1, _b = -1;
    public IntPtr Handle { get; private set; }
    public bool Ready => _blur != null;

    public IslandGlass()
    {
        Title = "Azura Isla (vidrio)";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        Width = 1; Height = 1; Left = -20000; Top = -20000;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        { CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
        var helper = new WindowInteropHelper(this);
        Handle = helper.EnsureHandle();
        var src = HwndSource.FromHwnd(Handle)!;
        src.CompositionTarget!.BackgroundColor = Colors.Transparent;
        src.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
        {
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; /* MA_NOACTIVATE */ }
            return IntPtr.Zero;
        });
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(Handle) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        // nada de lo que Windows 11 añade a las ventanas: ni borde fino, ni esquinas, ni sombra, ni animaciones
        Native.SetDwmColor(Handle, 34 /* DWMWA_BORDER_COLOR */, 0xFFFFFFFEu /* DWMWA_COLOR_NONE */);
        Native.SetDwm(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, 1 /* DWMWCP_DONOTROUND */);
        Native.SetDwm(Handle, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, 1);
        SetWindowRgn(Handle, CreateRectRgn(0, 0, 0, 0), true); // sin forma hasta la primera medida
        _blur = BackdropBlur.TryCreate(Handle);
        if (_blur != null) Show();
        Closed += (_, _) => { _blur?.Dispose(); _blur = null; };
    }

    /// <summary>Misma posición y tamaño que la ventana de la isla (píxeles físicos), debajo de ella.</summary>
    public void Place(int x, int y, int w, int h)
    {
        SetWindowPos(Handle, (IntPtr)(-1) /* TOPMOST */, x, y, w, h, 0x0010 /* NOACTIVATE */);
        _l = -1;
        Native.SetDwm(Handle, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, 1); // DWM lo olvida al redimensionar
    }

    /// <summary>
    /// Forma de la píldora (DIP): izquierda, ancho, alto y radio inferior; las esquinas de arriba quedan fuera de la
    /// pantalla. El vidrio va 0,6 px hacia dentro para que su borde quede siempre bajo el tinte de la isla.
    /// </summary>
    public void Shape(double left, double w, double h, double r, double k, double winW, double winH)
    {
        if (_blur == null) return;
        bool shown = w > 0.5 && h > 0.5;
        const float inset = 0.6f;
        float top = (float)(r * k);
        if (shown) _blur.Place((int)Math.Round(winW * k), (int)Math.Round(winH * k), (float)(left * k) + inset, -top, (float)(w * k) - inset * 2, (float)(h * k) + top - inset, (float)(r * k));
        else _blur.Place(1, 1, 0, 0, 0, 0, 0);
        // región: el rectángulo de la píldora (más 2 px para el suavizado); fuera, el mouse pasa a lo de abajo
        int l = shown ? (int)Math.Floor(left * k) - 2 : 0, rr = shown ? (int)Math.Ceiling((left + w) * k) + 2 : 0, b = shown ? (int)Math.Ceiling(h * k) + 2 : 0;
        if (l == _l && rr == _r && b == _b) return;
        _l = l; _r = rr; _b = b;
        SetWindowRgn(Handle, CreateRectRgn(l, 0, rr, b), true); // Windows se queda con la región
        Native.SetDwm(Handle, 17, 1);
    }
}
