using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Net.NetworkInformation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Barra superior estilo Mac: menú Azura y app activa a la izquierda; buscar, bandeja, red, volumen,
/// batería y reloj a la derecha. Reserva su espacio arriba (AppBar) y se oculta con apps en pantalla completa.
/// </summary>
internal sealed class TopBar : Window
{
    /// <summary>Cumbre usa la disposición de la barra de menú de Mac (transparente, 26 px, menús de la app).</summary>
    readonly bool _mac;
    internal bool MacLayout => _mac;
    double BarHeight => _mac ? 26 : 32;
    Border _logoItem = null!, _appItem = null!;
    readonly StackPanel _menus = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    Border? _menuOwner;
    System.Windows.Controls.Image? _logoImg;

    /// <summary>Emblema del tema (cambia al cambiar de tema sin recrear la barra).</summary>
    void UpdateEmblem()
    {
        if (_logoImg == null) return;
        _logoImg.Source = ThemeIcons.Emblem(S.IsDarkNow() ? Colors.White : Color.FromRgb(0x1D, 0x1D, 0x1F))
                          ?? new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/azura-small.png"));
    }
    /// <summary>Títulos de la barra que abren un menú: con un menú abierto, pasar el cursor sobre otro lo abre (como en Mac).</summary>
    readonly Dictionary<Border, Action> _openers = new();

    readonly App _app;
    Settings S => _app.Settings;
    IntPtr _h, _fg;
    uint _appBarMsg, _taskbarCreatedMsg;
    bool _appBar, _fullscreen;
    readonly Native.WinEventProc _proc;
    readonly List<IntPtr> _hooks = new();
    readonly DispatcherTimer _clockTimer = new(), _statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    int _statusTicks;
    readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    readonly TextBlock _appName = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380, Margin = new Thickness(4, 0, 0, 0) };
    readonly TextBlock _clock = new() { VerticalAlignment = VerticalAlignment.Center };
    // símbolos del paquete del tema (no TextBlocks de la fuente de Windows): cambian solos con el tema
    readonly BarSymbol _netGlyph = Glyph("\uE701"), _volGlyph = Glyph("\uE995"), _batGlyph = new BarSymbol { FontSize = 12, Level = 1 };
    readonly TextBlock _batText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    Border _netBtn = null!, _volBtn = null!, _batBtn = null!, _trayBtn = null!;
    readonly Popup _volPopup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };
    readonly Slider _volSlider = new() { Minimum = 0, Maximum = 100, Width = 220, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
    readonly TextBlock _volPct = new() { Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly BarSymbol _volMuteGlyph = Glyph("\uE767", 16);
    bool _volUpdating;

    readonly IntPtr _monitor;
    readonly bool _primary;
    Grid _root = null!;
    readonly Border _relief = new() { IsHitTestVisible = false };
    readonly Border _glow = new() { IsHitTestVisible = false };

    readonly List<Border> _capsules = new();
    // IA en uso (centro de la barra)
    readonly StackPanel _aiIcons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _aiLabel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontSize = 12.5 };
    readonly System.Windows.Shapes.Ellipse _aiDot = new() { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _aiPct = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) };
    readonly DispatcherTimer _aiHover = new() { Interval = TimeSpan.FromMilliseconds(260) };
    Border _aiCapsule = null!;
    string _aiKey = "";
    bool _aiPulse;
    Border? _appCapsule;

    /// <summary>Agrupa elementos en una cápsula (los colores dependen del diseño: ver UpdateRelief).</summary>
    Border Capsule(UIElement child)
    {
        var b = new Border { Child = child, Height = 24, Margin = new Thickness(6, 0, 6, 0), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0, 4, 0) };
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        b.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        b.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        if (child is Border inner) { inner.Margin = new Thickness(0); inner.SetResourceReference(Border.CornerRadiusProperty, "RadiusS"); }
        _capsules.Add(b);
        return b;
    }

    /// <summary>Degradados que dan volumen a la barra (dependen del modo y del color de énfasis).</summary>
    void UpdateRelief()
    {
        bool dark = S.IsDarkNow();
        foreach (var c in _capsules)
        {
            c.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
            if (c.Child is Border inner) inner.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        }
        // material compartido con la isla dinámica (Design.Chrome): velo y luz de la barra salen de ahí
        var look = Design.Chrome(S, dark);
        _relief.Background = look.Veil();
        _glow.Background = look.Glow;
        if (_mac) { MacRelief(dark); return; }
        if (Design.IsIsla(S)) { IslaRelief(dark); return; }
        if (Design.IsCumbre(S)) { CumbreRelief(dark); return; }
        if (Design.IsNexus(S)) { NexusRelief(); return; }
        if (Design.IsMecha(S)) { MechaRelief(); return; }
        if (!Design.IsHud(S)) { AzuraRelief(dark); return; }
        NeoRelief(dark);
    }

    /// <summary>
    /// Neo Fluent: barra de acrílico grafito azul noche; cápsulas como los controles de Windows 11 (velo blanco
    /// leve, borde de 1 px con luz arriba) y la app activa con un toque del énfasis. Una luz ambiental azul y
    /// violeta muy tenue baja desde el centro, sin líneas de neón.
    /// </summary>
    void NeoRelief(bool dark)
    {
        var ac = Design.AccentColor(S);
        var vi = Design.NeoViolet;
        foreach (var c in _capsules)
        {
            bool app = c == _appCapsule;
            c.Background = dark
                ? new LinearGradientBrush(app ? Color.FromArgb(0x30, ac.R, ac.G, ac.B) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF),
                                         app ? Color.FromArgb(0x1C, vi.R, vi.G, vi.B) : Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 0)
                : new LinearGradientBrush(app ? Color.FromArgb(0x26, ac.R, ac.G, ac.B) : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF),
                                         app ? Color.FromArgb(0x16, vi.R, vi.G, vi.B) : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF), 0);
            c.BorderBrush = dark
                ? new LinearGradientBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 90)
                : new LinearGradientBrush(Color.FromArgb(0x14, 0x0A, 0x10, 0x24), Color.FromArgb(0x24, 0x0A, 0x10, 0x24), 90);
        }
    }

    /// <summary>
    /// Cyan Nexus: cápsulas de pizarra translúcida con esquinas mínimas y un borde de 1 px en azul hielo (más luz
    /// arriba); la app activa lleva un velo cian y un borde cian eléctrico, sin brillos.
    /// </summary>
    void NexusRelief()
    {
        var ac = Design.AccentColor(S);
        var ice = Design.NexusIce;
        foreach (var c in _capsules)
        {
            bool app = c == _appCapsule;
            c.CornerRadius = new CornerRadius(3);
            if (c.Child is Border inner) inner.CornerRadius = new CornerRadius(2);
            c.Background = app
                ? new LinearGradientBrush(Color.FromArgb(0x2C, ac.R, ac.G, ac.B), Color.FromArgb(0x10, ac.R, ac.G, ac.B), 90)
                : new LinearGradientBrush(Color.FromArgb(0x66, 0x16, 0x2A, 0x3A), Color.FromArgb(0x40, 0x12, 0x22, 0x2F), 90);
            c.BorderBrush = app
                ? new LinearGradientBrush(Color.FromArgb(0x99, ac.R, ac.G, ac.B), Color.FromArgb(0x33, ac.R, ac.G, ac.B), 90)
                : new LinearGradientBrush(Color.FromArgb(0x40, ice.R, ice.G, ice.B), Color.FromArgb(0x12, ice.R, ice.G, ice.B), 90);
        }
    }

    /// <summary>
    /// Neo Mecha: cápsulas tácticas de grafito con borde de acero; la app activa con un canto cian que se enciende
    /// desde la izquierda (como un indicador de sistema) sobre azul acero.
    /// </summary>
    void MechaRelief()
    {
        var ac = Design.AccentColor(S);
        var st = Design.MechaSteel;
        foreach (var c in _capsules)
        {
            bool app = c == _appCapsule;
            c.CornerRadius = new CornerRadius(0);
            if (c.Child is Border inner) inner.CornerRadius = new CornerRadius(0);
            if (app)
            {
                // la app activa es el «titular»: placa roja con la entrada cortada en diagonal y un trazo cian
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.22) };
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.035));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, Design.MechaCyan.R, Design.MechaCyan.G, Design.MechaCyan.B), 0.035));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, Design.MechaCyan.R, Design.MechaCyan.G, Design.MechaCyan.B), 0.055));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.055));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.075));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0xEE, ac.R, ac.G, ac.B), 0.075));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0xEE, ac.R, ac.G, ac.B), 1));
                c.Background = g;
                c.BorderBrush = Brushes.Transparent;
            }
            else
            {
                c.Background = new SolidColorBrush(Color.FromArgb(0x90, 0x0B, 0x11, 0x18));
                c.BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x2B, 0x37));
            }
        }
    }

    /// <summary>
    /// Diseño Azura: vidrio azul profundo y uniforme (tapa los colores del fondo de escritorio),
    /// cápsulas de cristal con brillo arriba y la app activa teñida con el color de énfasis.
    /// </summary>
    void AzuraRelief(bool dark)
    {
        var ac = Design.AccentColor(S);
        foreach (var c in _capsules)
        {
            bool app = c == _appCapsule;
            c.Background = dark
                ? new LinearGradientBrush(app ? Color.FromArgb(0x40, ac.R, ac.G, ac.B) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                                         app ? Color.FromArgb(0x22, ac.R, ac.G, ac.B) : Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF), 90)
                : new LinearGradientBrush(app ? Color.FromArgb(0x38, ac.R, ac.G, ac.B) : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF),
                                         app ? Color.FromArgb(0x1E, ac.R, ac.G, ac.B) : Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF), 90);
            c.BorderBrush = dark
                ? new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 90)
                : new SolidColorBrush(Color.FromArgb(0x26, 0x10, 0x20, 0x40));
        }
    }

    /// <summary>Cumbre: barra de menú plana y translúcida (sin cápsulas); solo un resalte suave al pasar el cursor.</summary>
    void CumbreRelief(bool dark)
    {
        foreach (var c in _capsules)
        {
            c.Background = Brushes.Transparent;
            c.BorderBrush = Brushes.Transparent;
            c.CornerRadius = new CornerRadius(6);
            if (c.Child is Border inner) inner.CornerRadius = new CornerRadius(6);
        }
    }

    /// <summary>Isla: barra de grafito casi transparente y cápsulas tipo píldora con un canto de luz.</summary>
    void IslaRelief(bool dark)
    {
        foreach (var c in _capsules)
        {
            c.CornerRadius = new CornerRadius(12);
            c.Background = dark
                ? new LinearGradientBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 90)
                : new LinearGradientBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF), 90);
            c.BorderBrush = dark
                ? new LinearGradientBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), 90)
                : new SolidColorBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            if (c.Child is Border inner) inner.CornerRadius = new CornerRadius(11);
        }
    }

    /// <summary>Pantallas conectadas (la principal primero).</summary>
    public static List<IntPtr> Monitors()
    {
        var list = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) => { list.Add(h); return true; }, IntPtr.Zero);
        var primary = Native.MonitorFromPoint(new System.Drawing.Point(0, 0), 1);
        list.Remove(primary);
        list.Insert(0, primary);
        return list;
    }

    delegate bool MonitorEnumProc(IntPtr mon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);

    Native.RECT MonitorRect()
    {
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(_monitor, ref mi);
        return mi.rcMonitor;
    }

    public TopBar(App app, IntPtr monitor, bool primary, int index)
    {
        _app = app;
        _monitor = monitor;
        _primary = primary;
        _mac = Design.IsCumbre(app.Settings);
        _proc = OnWinEvent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Title = primary ? "Azura Barra superior" : $"Azura Barra superior {index + 1}";
        DpiChanged += (_, _) => { if (_appBar) SetAppBarPos(); }; // al pasar a una pantalla con otra escala
        Width = 800;
        Height = BarHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -20000; // se coloca en su pantalla al crearse, sin aparecer antes en la principal
        Background = Brushes.Transparent;
        SetResourceReference(FontFamilyProperty, "Ui");
        FontSize = 13;
        SetResourceReference(ForegroundProperty, "Text");
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        { CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
        Content = _mac ? BuildMac() : Build();
        SourceInitialized += (_, _) => Init();
        Closed += (_, _) => Cleanup();
    }

    // ---------------------------------------------------------------- construcción
    static BarSymbol Glyph(string g, double size = 14) => new(g, size);

    Border Item(UIElement content, Action<MouseButtonEventArgs> click, string? tip = null)
    {
        var b = new Border { Child = content, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(1, 3, 1, 3), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => click(e);
        return b;
    }

    static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    UIElement Build()
    {
        var logo = _logoImg = new System.Windows.Controls.Image
        {
            // emblema del tema (HUD, Isla) o el logo de Azura
            Source = ThemeIcons.Emblem(((S.IsDarkNow() ? Colors.White : Color.FromRgb(0x1D, 0x1D, 0x1F))))
                     ?? new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/azura-small.png")), Width = 17, Height = 17,
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        // app activa en una cápsula con un punto del color de énfasis
        var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new Thickness(2, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        var appItem = Item(Row(dot, _appName), _ => AppMenu());
        appItem.Padding = new Thickness(10, 0, 12, 0);
        var titleItem = Item(_title, _ => AppMenu());
        titleItem.Padding = new Thickness(8, 0, 8, 0);
        _appItem = appItem;
        var left = Row(
            _logoItem = Item(logo, _ => LogoMenu(), "Azura"),
            _appCapsule = Capsule(appItem),
            titleItem);
        left.Margin = new Thickness(12, 0, 0, 0);

        _trayBtn = Item(Glyph("\uE70E", 12), _ => _app.Dock?.PeekTray(below: true), "Bandeja del sistema");
        _netBtn = Item(_netGlyph, _ => QuickPanel.Toggle(below: true), "Configuración rápida");
        _volBtn = Item(_volGlyph, _ => ToggleVolume(), "Volumen");
        _volBtn.MouseWheel += (_, e) => { var v = Audio.Get(); if (v != null) { Audio.Set(v.Value.Level + (e.Delta > 0 ? 0.02f : -0.02f)); UpdateVolume(); } };
        _batBtn = Item(Row(_batGlyph, _batText), _ => QuickPanel.Toggle(below: true), "Configuración rápida");
        // buscador en forma de cápsula, estado del sistema agrupado y reloj aparte
        var searchText = new TextBlock { Text = "Buscar", FontSize = 12, Margin = new Thickness(9, 0, 34, 0), VerticalAlignment = VerticalAlignment.Center };
        searchText.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
        var search = Item(Row(Glyph("\uE721", 12), searchText), _ => _app.ToggleStart(), "Buscar apps, archivos y configuración");
        search.Padding = new Thickness(12, 0, 8, 0);
        foreach (var b in new[] { _trayBtn, _netBtn, _volBtn, _batBtn }) { b.Padding = new Thickness(10, 0, 10, 0); b.Margin = new Thickness(2, 2, 2, 2); }
        var clockItem = Item(_clock, _ => NotifyPanel.Toggle(below: true), "Notificaciones y calendario");
        clockItem.Padding = new Thickness(12, 0, 12, 0);
        var right = Row(
            Capsule(search),
            Capsule(Row(_trayBtn, _netBtn, _volBtn, _batBtn)),
            Capsule(clockItem));
        right.Margin = new Thickness(0, 0, 12, 0);
        right.HorizontalAlignment = HorizontalAlignment.Right;

        // centro: IA en uso; al pasar el cursor se abre su panel de uso y consumo
        _aiDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        var aiItem = Item(Row(_aiDot, _aiIcons, _aiLabel, _aiPct), _ => AiPanel.Pin(_aiCapsule));
        aiItem.Padding = new Thickness(10, 0, 12, 0);
        aiItem.ToolTip = null;
        _aiCapsule = Capsule(aiItem);
        _aiCapsule.HorizontalAlignment = HorizontalAlignment.Center;
        _aiCapsule.Visibility = Visibility.Collapsed;
        _aiCapsule.RenderTransformOrigin = new Point(0.5, 0.5);
        _aiCapsule.RenderTransform = new ScaleTransform(1, 1);
        aiItem.MouseEnter += (_, _) => { _aiHover.Stop(); _aiHover.Start(); };
        aiItem.MouseLeave += (_, _) => _aiHover.Stop();
        _aiHover.Tick += (_, _) => { _aiHover.Stop(); if (_aiCapsule.IsMouseOver) AiPanel.Hover(_aiCapsule); };

        BuildVolumePopup();

        _clock.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
        _batText.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
        var grid = _root = new Grid();
        grid.SetResourceReference(Panel.BackgroundProperty, "TopBarTint");
        var shine = new Border { BorderThickness = new Thickness(0, 0, 0, 1), IsHitTestVisible = false };
        shine.SetResourceReference(Border.BackgroundProperty, "GlassFrost");
        shine.SetResourceReference(Border.BorderBrushProperty, "GlassLine");
        grid.Children.Add(shine);
        // relieve: luz arriba y un resplandor tenue del color de énfasis en el borde inferior
        grid.Children.Add(_relief);
        grid.Children.Add(_glow);
        grid.Children.Add(left);
        grid.Children.Add(_aiCapsule);
        grid.Children.Add(right);
        return grid;
    }

    // ---------------------------------------------------------------- disposición Mac (Cumbre)
    /// <summary>
    /// Barra de menú como la de macOS: transparente sobre el fondo, emblema del sistema, nombre de la app en
    /// negrita y sus menús a la izquierda; extras monocromos, Centro de control y fecha y hora a la derecha.
    /// </summary>
    UIElement BuildMac()
    {
        FontSize = 13;
        var summit = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,11.5 L4.6,4.2 L7.2,7.6 L10.9,1.5 L16,11.5 Z"), Width = 16, Height = 12, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        summit.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Text");
        _logoItem = MacItem(summit, LogoMenu);
        _openers[_logoItem] = LogoMenu;
        _logoItem.Padding = new Thickness(12, 0, 12, 0);
        _appName.FontWeight = FontWeights.Bold;
        _appItem = MacItem(_appName, AppMenu);
        _openers[_appItem] = AppMenu;
        var left = Row(_logoItem, _appItem, _menus);
        left.Margin = new Thickness(6, 0, 0, 0);

        _trayBtn = MacItem(Glyph("\uE70E", 11), () => _app.Dock?.PeekTray(below: true), "Apps en segundo plano");
        _batBtn = MacItem(Row(_batText, _batGlyph), () => QuickPanel.Toggle(below: true), "Batería");
        _batText.Margin = new Thickness(0, 0, 6, 0);
        _batText.FontSize = 12.5;
        _batGlyph.FontSize = 12.5;
        _netBtn = MacItem(_netGlyph, () => QuickPanel.Toggle(below: true), "Wi-Fi");
        _volBtn = MacItem(_volGlyph, ToggleVolume, "Sonido");
        _volBtn.MouseWheel += (_, e) => { var v = Audio.Get(); if (v != null) { Audio.Set(v.Value.Level + (e.Delta > 0 ? 0.02f : -0.02f)); UpdateVolume(); } };
        var search = MacItem(Glyph("\uE721", 13), () => _app.ToggleStart(), "Buscar");
        var cc = MacItem(ControlCenterGlyph(), () => QuickPanel.Toggle(below: true), "Centro de control");
        var clockItem = MacItem(_clock, () => NotifyPanel.Toggle(below: true), "Centro de notificaciones");
        clockItem.Padding = new Thickness(8, 0, 12, 0);

        _aiDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        var aiItem = MacItem(Row(_aiDot, _aiIcons, _aiLabel, _aiPct), () => AiPanel.Pin(_aiCapsule));
        _aiPct.Margin = new Thickness(6, 0, 0, 0);
        _aiCapsule = aiItem;
        _aiCapsule.Visibility = Visibility.Collapsed;
        _aiCapsule.RenderTransformOrigin = new Point(0.5, 0.5);
        _aiCapsule.RenderTransform = new ScaleTransform(1, 1);
        aiItem.MouseEnter += (_, _) => { _aiHover.Stop(); _aiHover.Start(); };
        aiItem.MouseLeave += (_, _) => _aiHover.Stop();
        _aiHover.Tick += (_, _) => { _aiHover.Stop(); if (_aiCapsule.IsMouseOver) AiPanel.Hover(_aiCapsule); };

        var right = Row(aiItem, _trayBtn, _batBtn, _netBtn, _volBtn, search, cc, clockItem);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        right.Margin = new Thickness(0, 0, 4, 0);

        BuildVolumePopup();
        _clock.SetResourceReference(TextBlock.FontFamilyProperty, "Ui");
        _batText.SetResourceReference(TextBlock.FontFamilyProperty, "Ui");
        var grid = _root = new Grid();
        grid.Children.Add(_relief);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>Pruebas: abre un menú de la barra (-1 emblema, 0 app, 1… menús de la app).</summary>
    internal void TestOpenMenu(int i)
    {
        if (i < 0) LogoMenu();
        else if (i == 0) AppMenu();
        else if (i - 1 < _menus.Children.Count && _menus.Children[i - 1] is Border b) RaiseClick(b);
    }

    static void RaiseClick(Border b) => b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });

    /// <summary>Ícono del Centro de control: dos interruptores tipo píldora.</summary>
    UIElement ControlCenterGlyph()
    {
        var g = new Canvas { Width = 15, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        void Pill(double y, bool knobLeft)
        {
            var pill = new Border { Width = 15, Height = 5.4, CornerRadius = new CornerRadius(2.7), BorderThickness = new Thickness(1.2) };
            pill.SetResourceReference(Border.BorderBrushProperty, "Text");
            Canvas.SetTop(pill, y);
            g.Children.Add(pill);
            var knob = new System.Windows.Shapes.Ellipse { Width = 5.4, Height = 5.4 };
            knob.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Text");
            Canvas.SetTop(knob, y);
            Canvas.SetLeft(knob, knobLeft ? 0 : 9.6);
            g.Children.Add(knob);
        }
        Pill(0, false);
        Pill(6.6, true);
        return g;
    }

    SolidColorBrush MacHover => new(S.IsDarkNow() ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0, 0, 0));

    /// <summary>Elemento de la barra de Mac: resalte redondeado al pasar el cursor y mientras su menú está abierto.</summary>
    Border MacItem(UIElement content, Action click, string? tip = null)
    {
        var b = new Border { Child = content, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(1, 3, 1, 3), Background = Brushes.Transparent, CornerRadius = new CornerRadius(5), ToolTip = tip };
        b.MouseEnter += (_, _) => b.Background = MacHover;
        b.MouseLeave += (_, _) => { if (_menuOwner != b) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>Velo casi invisible: deja ver el fondo (como Tahoe) y asegura que el texto se lea.</summary>
    void MacRelief(bool dark)
    {
    }

    /// <summary>Menús de la app activa (los suyos si tiene menú de Windows; si no, los comunes).</summary>
    void RefreshMenus(IntPtr h, string? exe)
    {
        foreach (var old in _menus.Children.OfType<Border>()) _openers.Remove(old);
        _menus.Children.Clear();
        foreach (var menu in MenuBarMenus.For(h, exe))
        {
            var text = new TextBlock { Text = menu.Title, VerticalAlignment = VerticalAlignment.Center };
            Border item = null!;
            var m = menu;
            item = MacItem(text, () => OpenBarMenu(item, m));
            _openers[item] = () => OpenBarMenu(item, m);
            _menus.Children.Add(item);
        }
    }

    ContextMenu OwnedMenu(Border owner)
    {
        var m = NewMenu(owner);
        if (_mac)
        {
            m.HorizontalOffset = -10; // compensa el margen de la sombra: el menú queda alineado con el título
            m.VerticalOffset = 0;
            if (_menuOwner != null && _menuOwner != owner) _menuOwner.Background = Brushes.Transparent;
            _menuOwner = owner;
            owner.Background = MacHover;
            m.Closed += (_, _) =>
            {
                if (_menuOwner == owner) _menuOwner = null;
                if (_menuOwner != owner && !owner.IsMouseOver) owner.Background = Brushes.Transparent;
            };
            // el menú abierto se queda con el ratón: desde aquí se detecta el paso a otro título de la barra
            m.PreviewMouseMove += (_, e) =>
            {
                foreach (var (b, open) in _openers)
                {
                    if (b == owner || !b.IsVisible) continue;
                    var p = e.GetPosition(b);
                    if (p.X < 0 || p.Y < 0 || p.X >= b.ActualWidth || p.Y >= b.ActualHeight) continue;
                    m.IsOpen = false;
                    Dispatcher.BeginInvoke(open);
                    return;
                }
            };
        }
        return m;
    }

    void OpenBarMenu(Border owner, MenuBarMenu menu)
    {
        List<MenuEntry> entries;
        try { entries = menu.Items(); } catch (Exception ex) { App.Log(ex); return; }
        if (entries.Count == 0) return;
        var m = OwnedMenu(owner);
        AddEntries(m.Items, entries);
        m.IsOpen = true;
    }

    static void AddEntries(ItemCollection items, List<MenuEntry> entries)
    {
        foreach (var e in entries)
        {
            if (e.IsSeparator) { items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = e.Text, InputGestureText = e.Shortcut ?? "", IsEnabled = e.Enabled, IsChecked = e.Checked };
            if (e.Sub != null)
            {
                var sub = e.Sub;
                mi.Items.Add(new MenuItem { Header = "…" }); // marcador: se lee al abrir el submenú
                bool loaded = false;
                mi.SubmenuOpened += (_, _) =>
                {
                    if (loaded) return;
                    loaded = true;
                    mi.Items.Clear();
                    try { AddEntries(mi.Items, sub()); } catch (Exception ex) { App.Log(ex); }
                };
            }
            else if (e.Run != null)
            {
                var run = e.Run;
                mi.Click += (_, _) => { try { run(); } catch (Exception ex) { App.Log(ex); } };
            }
            items.Add(mi);
        }
    }

    void BuildVolumePopup()
    {
        var mute = Item(_volMuteGlyph, _ => { var v = Audio.Get(); if (v != null) { Audio.SetMute(!v.Value.Muted); UpdateVolume(); } }, "Silenciar");
        mute.Margin = new Thickness(0, 0, 8, 0);
        mute.Height = 32;
        _volSlider.ValueChanged += (_, e) => { if (!_volUpdating) { Audio.Set((float)(e.NewValue / 100)); UpdateVolume(); } };
        var link = new TextBlock { Text = "Más opciones de sonido…", FontSize = 12, Margin = new Thickness(4, 10, 0, 0), Cursor = Cursors.Hand };
        link.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
        link.MouseLeftButtonUp += (_, _) => { _volPopup.IsOpen = false; OpenUri("ms-settings:sound"); };
        var title = new TextBlock { Text = "Sonido", FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 8) };
        var body = new StackPanel();
        body.Children.Add(title);
        body.Children.Add(Row(mute, _volSlider, _volPct));
        body.Children.Add(link);
        var border = new Border { Child = body, Padding = new Thickness(14, 12, 14, 12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0) };
        border.SetResourceReference(Border.CornerRadiusProperty, "RadiusL");
        border.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        border.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        border.SetResourceReference(TextElement.ForegroundProperty, "Text");
        TextElement.SetFontFamily(border, FontFamily);
        TextElement.SetFontSize(border, 13);
        _volPopup.Child = border;
        _volPopup.PlacementTarget = _volBtn;
    }

    // ---------------------------------------------------------------- ventana y AppBar
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);

    void Init()
    {
        _h = new WindowInteropHelper(this).Handle;
        Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(_h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        var src = HwndSource.FromHwnd(_h)!;
        src.CompositionTarget!.BackgroundColor = Colors.Transparent;
        _appBarMsg = RegisterWindowMessage("AzuraTopBarAppBar");
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        Native.ChangeWindowMessageFilterEx(_h, _taskbarCreatedMsg, 1, IntPtr.Zero); // también si Azura corre como administrador
        src.AddHook(WndProc);
        ApplyGlass();
        RegisterAppBar();

        _hooks.Add(Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT));
        _hooks.Add(Native.SetWinEventHook(0x800C, 0x800C /* NAMECHANGE */, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT));
        // guardia de la franja: ventanas que se abren, se restauran o se sueltan tras moverlas
        _hooks.Add(Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(Native.SetWinEventHook(0x000B, 0x000B /* MOVESIZEEND */, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(Native.SetWinEventHook(0x0017, 0x0017 /* MINIMIZEEND */, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS));
        OnForeground(Native.GetForegroundWindow());

        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _statusTimer.Tick += (_, _) => UpdateStatus();
        AiUsage.Changed += UpdateAi;
        UpdateStatus(full: true);
        _statusTimer.Start();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    void OnNetworkChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(UpdateNetwork);

    public void ApplyGlass()
    {
        if (_h == IntPtr.Zero) return;
        if (_mac) Glass.ApplyClear(_h, S); else Glass.Apply(_h, S, 1 /* sin redondear */);
        UpdateOptions();
        if (_appBar) SetAppBarPos();
    }

    /// <summary>Lo que depende de los ajustes.</summary>
    /// <summary>Cápsula central: íconos de las IA activas y el nombre de la que está en uso.</summary>
    void UpdateAi()
    {
        var list = S.TopBarShowAi ? AiUsage.Snapshot().Where(a => a.Active).ToList() : new List<AiInfo>();
        if (_primary && S.IslandEnabled && S.ThemeActive) list.Clear(); // con la isla dinámica, la IA se ve en ella (centro de la barra)
        bool show = list.Count > 0 && !_fullscreen;
        if (show && _aiCapsule.Visibility != Visibility.Visible)
        {
            _aiCapsule.Visibility = Visibility.Visible;
            var ease = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.3 };
            var sc = (ScaleTransform)_aiCapsule.RenderTransform;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
            _aiCapsule.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
        }
        else if (!show) { _aiCapsule.Visibility = Visibility.Collapsed; return; }

        var shown = list.Take(4).ToList();
        var key = string.Join(",", shown.Select(a => a.Id));
        if (key != _aiKey)
        {
            _aiKey = key;
            _aiIcons.Children.Clear();
            foreach (var a in shown)
            {
                var ic = AiPanel.Icon(a, 16);
                ic.Margin = new Thickness(_aiIcons.Children.Count == 0 ? 0 : 4, 0, 0, 0);
                ic.ToolTip = a.Name;
                _aiIcons.Children.Add(ic);
            }
        }
        var front = list.FirstOrDefault(a => a.InFront);
        var main = front ?? list[0];
        _aiLabel.Text = list.Count > 4 ? $"{main.Name} +{list.Count - 4}" : main.Name;
        _aiLabel.Visibility = _mac ? Visibility.Collapsed : Visibility.Visible; // en Cumbre: ícono y % como un extra de la barra
        // uso de la sesión actual de Claude, con el color de su nivel
        var lim = ClaudeLimits.Last?.Windows.FirstOrDefault();
        bool claude = list.Any(a => a.Id is "claude" or "claude-code");
        _aiPct.Visibility = lim != null && claude ? Visibility.Visible : Visibility.Collapsed;
        if (lim != null)
        {
            _aiPct.Text = $"{lim.Pct:0} %";
            _aiPct.Foreground = new SolidColorBrush(lim.Pct >= 80 ? Color.FromRgb(0xF8, 0x71, 0x71) : lim.Pct >= 50 ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0x34, 0xD3, 0x99));
            _aiPct.FontFamily = (FontFamily)FindResource("UiNum");
        }
        bool pulse = front != null;
        if (pulse != _aiPulse)
        {
            _aiPulse = pulse;
            _aiDot.BeginAnimation(OpacityProperty, pulse
                ? new System.Windows.Media.Animation.DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(750)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever }
                : null);
            _aiDot.Opacity = pulse ? 1 : 0.45;
        }
    }

    /// <summary>Pruebas: abre el panel de IA como al pasar el cursor.</summary>
    internal void OpenAiPassive() { if (_aiCapsule.Visibility == Visibility.Visible) AiPanel.Hover(_aiCapsule); }

    public void UpdateOptions()
    {
        UpdateEmblem();
        UpdateAi();
        _title.Visibility = S.TopBarShowTitle ? Visibility.Visible : Visibility.Collapsed;
        _trayBtn.Visibility = S.DockEnabled && _primary ? Visibility.Visible : Visibility.Collapsed; // sin dock, la barra de Windows ya muestra la bandeja
        UpdateRelief();
        UpdateClock();
        UpdateStatus(full: true);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0 && (DateTime.Now - TrayService.LastOwnBroadcast).TotalSeconds > 3)
        {
            // el Explorador se reinició y olvidó el espacio reservado: se vuelve a registrar la barra
            Dispatcher.BeginInvoke(async () => { await Task.Delay(1500); ReRegister(); });
        }
        else if (msg == _appBarMsg)
        {
            if (wp == (IntPtr)1 /* ABN_POSCHANGED */) SetAppBarPos();
            else if (wp == (IntPtr)2 /* ABN_FULLSCREENAPP */)
            {
                _fullscreen = lp != IntPtr.Zero;
                Visibility = _fullscreen && S.TopBarHideOnFullscreen ? Visibility.Hidden : Visibility.Visible;
            }
        }
        else if (msg == 0x0021 /* WM_MOUSEACTIVATE */) { handled = true; return (IntPtr)3; /* MA_NOACTIVATE */ }
        else if (msg == 0x02E0 /* WM_DPICHANGED */ && _appBar)
        {
            // WPF reescala la ventana al cambiar de escala (p. ej. 100 % → 125 %): se vuelve a ajustar a su pantalla
            Dispatcher.BeginInvoke(SetAppBarPos, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    int PixelHeight
    {
        get
        {
            uint dpi = GetDpiForMonitor(_monitor, 0 /* efectivo */, out var x, out _) == 0 ? x : Native.GetDpiForSystem();
            return (int)Math.Round(BarHeight * dpi / 96.0);
        }
    }

    [System.Diagnostics.Conditional("DEBUG")] static void DbgLog(string s) { try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_appbar.txt"), $"{DateTime.Now:T} barra: {s}\n"); } catch { } }

    void ReRegister()
    {
        DbgLog("re-registro");
        if (_h == IntPtr.Zero) return;
        var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h };
        Shell.SHAppBarMessage(Shell.ABM_REMOVE, ref abd);
        RegisterAppBar();
    }

    /// <summary>Por si se perdió la reserva sin aviso: si las ventanas pueden ocupar el espacio de la barra, se vuelve a pedir.</summary>
    void CheckReserved()
    {
        if (!_appBar || _fullscreen) { DbgLog($"omitido appBar={_appBar} full={_fullscreen}"); return; }
        var mi = new MONITORINFO_TB { cbSize = Marshal.SizeOf<MONITORINFO_TB>() };
        if (!GetMonitorInfoTB(_monitor, ref mi)) { DbgLog("sin info de monitor"); return; }
        DbgLog($"check top={mi.rcWork.Top} mon={mi.rcMonitor.Top} h={PixelHeight}");
        if (mi.rcWork.Top < mi.rcMonitor.Top + PixelHeight - 1) ReRegister();
    }

    // ---------------------------------------------------------------- guardia de la franja de la barra
    readonly Dictionary<IntPtr, (DateTime First, int Count)> _nudges = new();

    /// <summary>
    /// Revisa la ventana un instante después (cuando la app terminó de colocarla): si su borde superior queda bajo la
    /// barra, se baja al área libre. Cubre lo que la reserva de espacio no cubre: ventanas no maximizadas que se abren
    /// en una posición guardada con y = 0, y ventanas maximizadas mientras Windows había perdido la reserva.
    /// </summary>
    void KeepClearSoon(IntPtr h)
    {
        if (h == IntPtr.Zero || h == _h || !S.TopBarEnabled) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        t.Tick += (_, _) => { t.Stop(); try { KeepClear(h); } catch { } };
        t.Start();
    }


    void KeepClear(IntPtr h)
    {
        if (!_appBar || _fullscreen || Visibility != Visibility.Visible) return;
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.GetAncestor(h, 2 /* GA_ROOT */) != h) return;
        long st = Native.Style(h), ex = Native.ExStyle(h);
        const long WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
        if ((st & WS_CHILD) != 0 || (ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return;
        // solo ventanas de verdad: con barra de título o borde redimensionable (también las de marco propio, como Chrome)
        if ((st & WS_CAPTION) != WS_CAPTION && (st & WS_THICKFRAME) == 0) return;
        if (Native.ClassName(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow"
            or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow" or "ForegroundStaging") return;
        if (Native.DwmGetWindowAttribute(h, 14 /* CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return;
        if (Native.MonitorFromWindow(h, 2 /* NEAREST */) != _monitor) return;

        var mi = new MONITORINFO_TB { cbSize = Marshal.SizeOf<MONITORINFO_TB>() };
        if (!GetMonitorInfoTB(_monitor, ref mi)) return;
        var mon = mi.rcMonitor; var work = mi.rcWork;
        if (work.Top < mon.Top + PixelHeight - 1)
        {
            // Windows perdió la reserva: se recupera ya (no a la siguiente revisión) y se vuelve a mirar la ventana
            ReRegister();
            KeepClearSoon(h);
            return;
        }
        if (!Native.GetWindowRect(h, out var win)) return;
        if (Native.DwmGetWindowAttribute(h, 9 /* EXTENDED_FRAME_BOUNDS */, out Native.RECT vis, Marshal.SizeOf<Native.RECT>()) != 0) vis = win;
        if (vis.Top >= work.Top - 1) return; // no invade la franja
        // pantalla completa (videos, juegos, F11): se respeta
        if (vis.Left <= mon.Left && vis.Top <= mon.Top && vis.Right >= mon.Right && vis.Bottom >= mon.Bottom) return;
        if (vis.Bottom <= mon.Top + 4 || vis.Right - vis.Left < 120 || vis.Bottom - vis.Top < 80) return; // fuera de la pantalla o diminuta

        // sin pelear con apps que se recolocan solas: como mucho 3 ajustes por ventana y minuto
        var now = DateTime.Now;
        if (_nudges.TryGetValue(h, out var n) && (now - n.First).TotalSeconds < 60 && n.Count >= 3) return;
        _nudges[h] = n.First == default || (now - n.First).TotalSeconds >= 60 ? (now, 1) : (n.First, n.Count + 1);
        if (_nudges.Count > 200) _nudges.Clear();

        const uint NOZORDER = 0x0004, NOACTIVATE = 0x0010, NOSIZE = 0x0001, NOOWNERZORDER = 0x0200;
        int bl = vis.Left - win.Left, bt = vis.Top - win.Top, br = win.Right - vis.Right, bb = win.Bottom - vis.Bottom; // bordes invisibles
        if (Native.IsZoomed(h))
        {
            // maximizada sobre la barra: se ajusta al área de trabajo
            Native.SetWindowPos(h, IntPtr.Zero, work.Left - bl, work.Top - bt, (work.Right - work.Left) + bl + br, (work.Bottom - work.Top) + bt + bb, NOZORDER | NOACTIVATE | NOOWNERZORDER);
            return;
        }
        int dy = work.Top - vis.Top, height = vis.Bottom - vis.Top;
        if (vis.Bottom + dy > work.Bottom && (st & WS_THICKFRAME) != 0)
        {
            // no cabe al bajarla: se acorta para que quede entera entre la barra y el borde inferior
            int newH = Math.Max(200, work.Bottom - work.Top);
            Native.SetWindowPos(h, IntPtr.Zero, win.Left, work.Top - bt, win.Right - win.Left, Math.Min(height, newH) + bt + bb, NOZORDER | NOACTIVATE | NOOWNERZORDER);
        }
        else Native.SetWindowPos(h, IntPtr.Zero, win.Left, win.Top + dy, 0, 0, NOSIZE | NOZORDER | NOACTIVATE | NOOWNERZORDER);
        DbgLog($"franja: {Native.ClassName(h)} bajada {dy}px");
    }

    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO_TB { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoTB(IntPtr m, ref MONITORINFO_TB mi);

    void RegisterAppBar()
    {
        var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h, uCallbackMessage = _appBarMsg };
        Shell.SHAppBarMessage(Shell.ABM_NEW, ref abd);
        _appBar = true;
        SetAppBarPos();
    }

    void SetAppBarPos()
    {
        var mon = MonitorRect();
        int h = PixelHeight;
        var abd = new Shell.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h, uEdge = 1 /* ABE_TOP */,
            rc = new Native.RECT { Left = mon.Left, Right = mon.Right, Top = mon.Top, Bottom = mon.Top + h },
        };
        Shell.SHAppBarMessage(Shell.ABM_QUERYPOS, ref abd);
        abd.rc.Bottom = abd.rc.Top + h;
        Shell.SHAppBarMessage(Shell.ABM_SETPOS, ref abd);
        Native.SetWindowPos(_h, (IntPtr)(-1) /* TOPMOST */, abd.rc.Left, abd.rc.Top, abd.rc.Right - abd.rc.Left, h, 0x0010 /* NOACTIVATE */);
    }

    void Cleanup()
    {
        foreach (var hk in _hooks) if (hk != IntPtr.Zero) Native.UnhookWinEvent(hk);
        _hooks.Clear();
        _clockTimer.Stop();
        _statusTimer.Stop();
        AiUsage.Changed -= UpdateAi;
        _aiHover.Stop();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        if (!_appBar) return;
        var abd = new Shell.APPBARDATA { cbSize = Marshal.SizeOf<Shell.APPBARDATA>(), hWnd = _h };
        Shell.SHAppBarMessage(Shell.ABM_REMOVE, ref abd);
        _appBar = false;
    }

    // ---------------------------------------------------------------- app activa
    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev is Native.EVENT_SYSTEM_FOREGROUND or Native.EVENT_OBJECT_SHOW or 0x000B or 0x0017 && idObject == 0 && idChild == 0) KeepClearSoon(hwnd);
        if (ev == Native.EVENT_SYSTEM_FOREGROUND) OnForeground(hwnd);
        else if (hwnd == _fg && idObject == 0 && hwnd != IntPtr.Zero) _title.Text = TitleFor(hwnd);
    }

    void OnForeground(IntPtr h)
    {
        if (h == IntPtr.Zero || h == _h) return;
        var root = Native.GetAncestor(h, 3 /* GA_ROOTOWNER */);
        if (root != IntPtr.Zero) h = root;
        // como en Mac: la barra de la pantalla donde estás trabajando se ve plena; las demás, atenuadas
        if (_root != null) _root.Opacity = Native.MonitorFromWindow(h, 2 /* NEAREST */) == _monitor ? 1 : 0.6;
        var cls = Native.ClassName(h);
        if (cls is "Progman" or "WorkerW")
        {
            _fg = IntPtr.Zero;
            _appName.Text = "Escritorio";
            _title.Text = "";
            if (_mac) RefreshMenus(IntPtr.Zero, null);
            return;
        }
        // menús, el dock, la bandeja o la vista de tareas no cambian la app activa
        if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow" or "ForegroundStaging") return;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == Environment.ProcessId && (Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0) return; // dock, Inicio, esta barra
        _fg = h;
        _appName.Text = AppName(pid, h);
        _title.Text = TitleFor(h);
        if (_mac) RefreshMenus(h, Native.ProcessPath(pid));
    }

    string TitleFor(IntPtr h)
    {
        var t = Native.Title(h);
        return string.Equals(t, _appName.Text, StringComparison.OrdinalIgnoreCase) ? "" : t;
    }

    string AppName(uint pid, IntPtr h)
    {
        if (pid == Environment.ProcessId) return "Azura Shell";
        var exe = Native.ProcessPath(pid);
        if (exe == null) return Native.Title(h);
        var file = Path.GetFileName(exe);
        if (file.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return Native.Title(h); // apps de la Tienda
        if (file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return "Explorador de archivos";
        if (!_names.TryGetValue(exe, out var name))
            _names[exe] = name = TaskTracker.FriendlyName(exe, Native.Title(h));
        return name;
    }

    // ---------------------------------------------------------------- menús
    ContextMenu NewMenu(UIElement target) => new() { PlacementTarget = target, Placement = PlacementMode.Bottom, VerticalOffset = 2 };

    static MenuItem Mi(string text, Action a, string? glyph = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = text, IsEnabled = enabled };
        if (glyph != null) mi.Icon = new ThemeIcon(glyph, 18);
        mi.Click += (_, _) => a();
        return mi;
    }

    static void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("user32.dll")] static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);

    static void Shutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }); } catch { }
    }

    void LogoMenu()
    {
        var m = OwnedMenu(_logoItem);
        m.Items.Add(Mi("Acerca de este equipo", () => OpenUri("ms-settings:about"), "\uE946"));
        m.Items.Add(new Separator());
        m.Items.Add(Mi("Configuración de Windows", () => OpenUri("ms-settings:"), "\uE713"));
        m.Items.Add(Mi("Ajustes de Azura Shell", () => _app.OpenSettings("Barra"), "\uE771"));
        m.Items.Add(Mi("Administrador de tareas", () => { try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { } }, "\uE9D9"));
        m.Items.Add(new Separator());
        m.Items.Add(Mi("Suspender", () => SetSuspendState(false, false, false), "\uE708"));
        m.Items.Add(Mi("Reiniciar…", () => Shutdown("/r /t 0"), "\uE777"));
        m.Items.Add(Mi("Apagar…", () => Shutdown("/s /t 0"), "\uE7E8"));
        m.Items.Add(new Separator());
        m.Items.Add(Mi("Bloquear pantalla", () => LockWorkStation(), "\uE72E"));
        m.Items.Add(Mi($"Cerrar sesión de {Environment.UserName}…", () => ExitWindowsEx(0, 0), "\uF3B1"));
        m.IsOpen = true;
    }

    void AppMenu()
    {
        var m = OwnedMenu(_appItem);
        var h = _fg;
        bool win = h != IntPtr.Zero && IsWindow(h);
        if (!win)
        {
            m.Items.Add(Mi("Mostrar el escritorio", () => Shell.WinKey((byte)'D'), "\uE8FC"));
            m.Items.Add(Mi("Abrir Explorador de archivos", () => Shell.Launch("explorer.exe"), "\uEC50"));
            m.IsOpen = true;
            return;
        }
        bool max = Native.IsZoomed(h);
        m.Items.Add(Mi("Minimizar", () => Shell.Minimize(h), "\uE921"));
        m.Items.Add(Mi(max ? "Restaurar tamaño" : "Maximizar", () => ShowWindow(h, max ? 9 : 3), max ? "\uE923" : "\uE922"));
        m.Items.Add(Mi("Ocultar las demás ventanas", () => MinimizeOthers(h), "\uE8A0"));
        m.Items.Add(new Separator());
        m.Items.Add(Mi("Cerrar ventana", () => Shell.Close(h), "\uE8BB"));
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid != Environment.ProcessId)
            m.Items.Add(Mi($"Salir de {_appName.Text}", () => CloseApp(pid), "\uE7E8"));
        m.IsOpen = true;
    }

    /// <summary>"Salir" como en Mac: cierra (WM_CLOSE) todas las ventanas de esa app, que puede preguntar si guardar.</summary>
    static void CloseApp(uint pid)
    {
        Native.EnumWindows((w, _) =>
        {
            Native.GetWindowThreadProcessId(w, out uint p);
            if (p == pid && Native.IsWindowVisible(w)) Shell.Close(w);
            return true;
        }, IntPtr.Zero);
    }

    void MinimizeOthers(IntPtr keep)
    {
        Native.EnumWindows((w, _) =>
        {
            if (w != keep && w != _h && Native.IsWindowVisible(w) && !Native.IsIconic(w) && Native.GetWindowTextLength(w) > 0 &&
                (Native.ExStyle(w) & Native.WS_EX_TOOLWINDOW) == 0 && Native.GetAncestor(w, 3) == w && !Native.IsCloaked(w))
            {
                Native.GetWindowThreadProcessId(w, out uint p);
                var cls = Native.ClassName(w);
                if (p != Environment.ProcessId && cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
                    ShowWindow(w, 6);
            }
            return true;
        }, IntPtr.Zero);
    }

    // ---------------------------------------------------------------- estado
    void UpdateClock()
    {
        var now = DateTime.Now;
        // fecha atenuada y hora destacada
        _clock.Inlines.Clear();
        if (_mac)
        {
            // como en Mac: "jue 24 dic  12:57", todo del mismo color
            var es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
            _clock.Inlines.Add(new System.Windows.Documents.Run(S.TopBarShowDate ? $"{now.ToString("ddd d MMM", es).Replace(".", "")}  {now:HH:mm}" : now.ToString("HH:mm")));
            _clockTimer.Interval = TimeSpan.FromSeconds(60 - now.Second + 0.05);
            _clockTimer.Start();
            return;
        }
        if (S.TopBarShowDate)
        {
            var d = new System.Windows.Documents.Run($"{now:ddd d MMM}  ");
            d.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SubText");
            _clock.Inlines.Add(d);
        }
        _clock.Inlines.Add(new System.Windows.Documents.Run(now.ToString("HH:mm")) { FontWeight = FontWeights.SemiBold });
        _clockTimer.Interval = TimeSpan.FromSeconds(60 - now.Second + 0.05); // justo al cambiar el minuto
        _clockTimer.Start();
    }

    void UpdateStatus(bool full = false)
    {
        if (_statusTicks % 4 == 0) CheckReserved(); // cada ~12 s
        UpdateBattery();
        if (full || _volPopup.IsOpen || _statusTicks % 2 == 0) UpdateVolume();
        if (full || _statusTicks % 10 == 0) UpdateNetwork(); // cada 30 s (y al instante si cambia la red)
        _statusTicks++;
    }

    void UpdateBattery()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        bool has = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1;
        _batBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has) return;
        int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
        int idx = Math.Clamp(pct / 10, 0, 10);
        bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        _batGlyph.Level = pct / 100.0; // batería dibujada por el tema, con su nivel real
        _batGlyph.Charging = charging;
        _batText.Text = S.TopBarShowBatteryPercent ? $"{pct} %" : "";
        _batText.Visibility = S.TopBarShowBatteryPercent ? Visibility.Visible : Visibility.Collapsed;
        _batBtn.ToolTip = charging ? $"Batería: {pct} % (cargando)" : $"Batería: {pct} %";
    }

    void UpdateVolume()
    {
        var v = Audio.Get();
        if (v == null) { _volBtn.Visibility = Visibility.Collapsed; return; }
        _volBtn.Visibility = Visibility.Visible;
        var (level, muted) = v.Value;
        int pct = (int)Math.Round(level * 100);
        string g = muted ? "\uE74F" : pct == 0 ? "\uE992" : pct < 34 ? "\uE993" : pct < 67 ? "\uE994" : "\uE995";
        _volGlyph.Text = g;
        _volMuteGlyph.Text = muted ? "\uE74F" : "\uE767";
        _volBtn.ToolTip = muted ? "Volumen: silenciado" : $"Volumen: {pct} %";
        _volPct.Text = $"{pct} %";
        _volUpdating = true;
        _volSlider.Value = pct;
        _volUpdating = false;
    }

    void UpdateNetwork()
    {
        var (kind, name, quality) = Network.Get();
        _netGlyph.Text = kind switch { NetKind.Ethernet => "\uE839", _ => "\uE701" };
        _netGlyph.Opacity = kind == NetKind.None ? 0.35 : kind == NetKind.Wifi && quality < 35 ? 0.65 : 1;
        _netBtn.ToolTip = kind switch
        {
            NetKind.Wifi => $"Wifi: {name} ({quality} %)",
            NetKind.Ethernet => "Conectado por cable",
            _ => "Sin conexión",
        };
    }

    void ToggleVolume()
    {
        if (_volPopup.IsOpen) { _volPopup.IsOpen = false; return; }
        UpdateVolume();
        _volPopup.IsOpen = true;
    }
}
