using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AzuraShell.Core;
using global::Windows.Devices.Radios;

namespace AzuraShell.UI;

/// <summary>
/// Centro de control con la disposición de Mac (tema Cumbre): módulos de vidrio redondeados, interruptores
/// circulares, controles deslizantes gruesos para pantalla y sonido, y lo que suena ahora. Usa los mismos
/// controles reales que la configuración rápida normal (radios, brillo, volumen, modo oscuro).
/// </summary>
public sealed partial class QuickPanel
{
    bool _mac;
    StackPanel? _macBody;
    Grid? _macTop;
    UniformGrid? _macSmall;
    PillSlider? _macVol, _macBri;
    Border? _macBriModule, _macMedia;

    bool Dark => _app.Settings.IsDarkNow();

    void BuildMac()
    {
        _mac = true;
        Width = 340 + 32;
        Card.CornerRadius = new CornerRadius(22);
        Card.Padding = new Thickness(10);

        _macTop = new Grid();
        _macTop.ColumnDefinitions.Add(new ColumnDefinition());
        _macTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        _macTop.ColumnDefinitions.Add(new ColumnDefinition());

        _macBri = new PillSlider("\uE706", Dark);
        _macBri.Changed += v => { if (!_updating) QuickControls.SetBrightness((int)v); };
        _macBriModule = Module(Labeled("Pantalla", _macBri));
        _macBriModule.Visibility = Visibility.Collapsed;

        _macVol = new PillSlider("\uE767", Dark);
        _macVol.Changed += v => { if (!_updating) { Audio.Set((float)(v / 100)); _macVol.Glyph = VolGlyph(); } };
        _macVol.IconClick += () => { ToggleMute(); _macVol.Glyph = VolGlyph(); };

        _macMedia = Module(new Border());
        _macMedia.Visibility = Visibility.Collapsed;

        _macSmall = new UniformGrid { Columns = 4, Margin = new Thickness(-4, 4, -4, 0) };

        _macBody = new StackPanel();
        _macBody.Children.Add(_macTop);
        _macBody.Children.Add(Spaced(_macBriModule));
        _macBody.Children.Add(Spaced(Module(Labeled("Sonido", _macVol))));
        _macBody.Children.Add(Spaced(_macMedia));
        _macBody.Children.Add(_macSmall);
        _macBody.Children.Add(MacFooter());
        Card.Child = _macBody;

        MediaSession.Changed += UpdateMedia;
        MediaSession.Start();
        Closed += (_, _) => { MediaSession.Changed -= UpdateMedia; MediaSession.Stop(); };
        Loaded += async (_, _) => await RefreshMac();
    }

    static FrameworkElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 8, 0, 0); return e; }

    string VolGlyph()
    {
        var v = Audio.Get();
        double lvl = v?.Level ?? 0;
        return v?.Muted == true || lvl <= 0 ? "\uE74F" : lvl < 0.34 ? "\uE993" : lvl < 0.67 ? "\uE994" : "\uE995";
    }

    async Task RefreshMac()
    {
        _updating = true;
        var v = Audio.Get();
        if (v != null) _macVol!.Value = Math.Round(v.Value.Level * 100);
        _macVol!.Glyph = VolGlyph();
        var b = await Task.Run(QuickControls.GetBrightness);
        _macBriModule!.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (b != null) _macBri!.Value = b.Value;
        _updating = false;
        UpdateMedia();
        await BuildMacTiles();
    }

    async Task LaterMac()
    {
        await Task.Delay(600);
        if (IsLoaded) await BuildMacTiles();
    }

    // ---------------------------------------------------------------- módulos
    /// <summary>Módulo de vidrio: un poco más claro que el panel, con un canto de luz fino.</summary>
    Border Module(UIElement child)
    {
        bool d = Dark;
        return new Border
        {
            Child = child, CornerRadius = new CornerRadius(16), Padding = new Thickness(10),
            Background = new SolidColorBrush(d ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(d ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0.8),
        };
    }

    static FrameworkElement Labeled(string title, FrameworkElement content)
    {
        var t = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) };
        return new StackPanel { Children = { t, content } };
    }

    /// <summary>Interruptor circular: del color de énfasis encendido, gris translúcido apagado.</summary>
    Border Circle(string glyph, bool on, double size = 30)
    {
        bool d = Dark;
        if (Design.IsCumbre(((App)Application.Current).Settings))
        {
            // Cumbre: ficha de cristal líquido con el símbolo en su color; encendido, el cristal se llena del color
            var ic = new ThemeIcon(glyph, size + 6) { State = on ? IconState.Active : IconState.Normal, Margin = new Thickness(-3) };
            return new Border { Width = size, Height = size, Child = ic, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        }
        var g = Glyph(glyph, size * 0.46);
        var c = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = g, Cursor = Cursors.Hand };
        if (on)
        {
            c.SetResourceReference(Border.BackgroundProperty, "Accent");
            g.Foreground = OnAccentText();
        }
        else
        {
            c.Background = new SolidColorBrush(d ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0, 0, 0));
            g.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        }
        return c;
    }

    /// <summary>Fila con interruptor circular y nombre: el círculo cambia el estado, el nombre abre su configuración.</summary>
    FrameworkElement ToggleRow(string glyph, string name, string sub, bool on, Func<Task>? toggle, string? settings)
    {
        var circle = Circle(glyph, on);
        circle.ToolTip = toggle != null ? (on ? $"Desactivar {name}" : $"Activar {name}") : name;
        circle.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            if (toggle != null) await toggle();
            else if (settings != null) { OpenUri(settings); CloseAnimated(); }
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0), Background = Brushes.Transparent, Cursor = settings != null ? Cursors.Hand : null };
        text.Children.Add(new TextBlock { Text = name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub != "") text.Children.Add(Sub(sub, 11));
        if (settings != null) text.MouseLeftButtonUp += (_, _) => { OpenUri(settings); CloseAnimated(); };
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(circle, System.Windows.Controls.Dock.Left);
        row.Children.Add(circle);
        row.Children.Add(text);
        return row;
    }

    /// <summary>Módulo pequeño cuadrado (fila inferior): solo el ícono, en un círculo, con su nombre debajo.</summary>
    FrameworkElement Small(string glyph, string name, bool on, Func<Task>? toggle, string? settings)
    {
        var circle = Circle(glyph, on, 32);
        circle.IsHitTestVisible = false;
        var label = new TextBlock { Text = name, FontSize = 10, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0) };
        var m = Module(new StackPanel { Children = { circle, label } });
        m.Padding = new Thickness(1, 9, 1, 7);
        m.Margin = new Thickness(4, 0, 4, 0);
        m.Cursor = Cursors.Hand;
        m.ToolTip = name;
        m.MouseLeftButtonUp += async (_, _) =>
        {
            if (toggle != null) await toggle();
            else if (settings != null) { OpenUri(settings); CloseAnimated(); }
        };
        m.MouseRightButtonUp += (_, _) => { if (settings != null) { OpenUri(settings); CloseAnimated(); } };
        return m;
    }

    async Task BuildMacTiles()
    {
        var wifi = await QuickControls.GetRadio(RadioKind.WiFi);
        var bt = await QuickControls.GetRadio(RadioKind.Bluetooth);
        bool air = await QuickControls.GetAirplane();
        var net = await Task.Run(Network.Get);
        bool dark = Dark;

        // conectividad: Wi-Fi, Bluetooth y modo avión en un mismo módulo, como en Mac
        var conn = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (wifi != null)
            conn.Children.Add(ToggleRow("\uE701", "Wi-Fi", wifi.Value ? (net.Kind == NetKind.Wifi ? net.Name ?? "Conectado" : "Sin conexión") : "Desactivado", wifi.Value,
                async () => { await QuickControls.SetRadio(RadioKind.WiFi, !(wifi ?? false)); await LaterMac(); }, "ms-settings:network-wifi"));
        else
            conn.Children.Add(ToggleRow("\uE839", "Red", net.Kind == NetKind.None ? "Sin conexión" : net.Name ?? "Conectado", net.Kind != NetKind.None, null, "ms-settings:network"));
        if (bt != null)
            conn.Children.Add(ToggleRow("\uE702", "Bluetooth", bt.Value ? "Activado" : "Desactivado", bt.Value,
                async () => { await QuickControls.SetRadio(RadioKind.Bluetooth, !(bt ?? false)); await LaterMac(); }, "ms-settings:bluetooth"));
        conn.Children.Add(ToggleRow("\uE709", "Modo avión", air ? "Activado" : "Desactivado", air,
            async () => { await QuickControls.SetAirplane(!air); await LaterMac(); }, "ms-settings:network-airplanemode"));

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition());
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        right.RowDefinitions.Add(new RowDefinition());
        var darkMod = Module(ToggleRow("\uE793", "Modo oscuro", dark ? "Activado" : "Desactivado", dark, () =>
        {
            _app.Settings.Mode = dark ? ThemeMode.Claro : ThemeMode.Oscuro;
            _app.Settings.Save();
            _app.ApplyMode(force: true);
            CloseAnimated(); // los colores del panel cambian por completo
            return Task.CompletedTask;
        }, null));
        var proj = Module(ToggleRow("\uEC15", "Proyectar", "Otra pantalla", false, () => { CloseAll(); Shell.WinKey((byte)'K'); return Task.CompletedTask; }, null));
        darkMod.VerticalAlignment = proj.VerticalAlignment = VerticalAlignment.Stretch;
        right.Children.Add(darkMod);
        Grid.SetRow(proj, 2);
        right.Children.Add(proj);

        var left = Module(conn);
        _macTop!.Children.Clear();
        _macTop.Children.Add(left);
        Grid.SetColumn(right, 2);
        _macTop.Children.Add(right);

        bool saver = QuickControls.EnergySaverOn();
        _macSmall!.Children.Clear();
        _macSmall.Children.Add(Small("\uE708", "Luz nocturna", false, null, "ms-settings:nightlight"));
        _macSmall.Children.Add(Small("\uEBC0", "Ahorro", saver, null, "ms-settings:batterysaver"));
        _macSmall.Children.Add(Small("\uE776", "Accesibilidad", false, null, "ms-settings:easeofaccess"));
        _macSmall.Children.Add(Small("\uE704", "Zona Wi-Fi", false, null, "ms-settings:network-mobilehotspot"));
    }

    /// <summary>Lo que suena ahora: carátula, título y controles. Se oculta si no hay nada reproduciéndose.</summary>
    void UpdateMedia()
    {
        if (_macMedia == null) return;
        var np = MediaSession.Current;
        if (np == null) { _macMedia.Visibility = Visibility.Collapsed; return; }
        _macMedia.Visibility = Visibility.Visible;
        var cover = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(9), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0) };
        if (np.Cover != null) cover.Background = new ImageBrush(np.Cover) { Stretch = Stretch.UniformToFill };
        else { cover.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80)); cover.Child = Glyph("\uE8D6", 18); }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = np.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (np.Artist != "") text.Children.Add(Sub(np.Artist, 11));
        var ctrls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctrls.Children.Add(IconButton("\uE892", "Anterior", MediaSession.Previous, 13));
        ctrls.Children.Add(IconButton(np.Playing ? "\uE769" : "\uE768", np.Playing ? "Pausa" : "Reproducir", MediaSession.PlayPause, 16));
        ctrls.Children.Add(IconButton("\uE893", "Siguiente", MediaSession.Next, 13));
        var row = new DockPanel();
        DockPanel.SetDock(cover, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(ctrls, System.Windows.Controls.Dock.Right);
        row.Children.Add(cover);
        row.Children.Add(ctrls);
        row.Children.Add(text);
        _macMedia.Child = row;
    }

    FrameworkElement MacFooter()
    {
        var foot = new DockPanel { Margin = new Thickness(4, 8, 0, -2) };
        var more = IconButton("\uE8A7", "Abrir la configuración rápida de Windows", () => { CloseAll(); Shell.WinKey((byte)'A'); }, 13);
        var gear = IconButton("\uE713", "Configuración de Windows", () => { OpenUri("ms-settings:"); CloseAnimated(); }, 13);
        var azura = IconButton("\uE771", "Ajustes de Azura", () => { CloseAll(); _app.OpenSettings("Apariencia"); }, 13);
        foreach (var b in new[] { more, gear, azura }) { b.Width = b.Height = 28; DockPanel.SetDock(b, System.Windows.Controls.Dock.Right); foot.Children.Add(b); }
        var t = Sub("Centro de control", 11);
        t.VerticalAlignment = VerticalAlignment.Center;
        foot.Children.Add(t);
        return foot;
    }
}

/// <summary>Control deslizante grueso de Mac: pista translúcida, relleno blanco con perilla y el ícono dentro.</summary>
internal sealed class PillSlider : Grid
{
    const double H = 24;
    readonly Border _fill;
    readonly Ellipse _knob;
    readonly TextBlock _icon;
    readonly Border _iconHit;
    double _v;

    public event Action<double>? Changed;
    public event Action? IconClick;

    public double Value { get => _v; set { _v = Math.Clamp(value, 0, 100); Lay(); } }
    public string Glyph { set => _icon.Text = value; }

    public PillSlider(string glyph, bool dark)
    {
        Height = H;
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        Children.Add(new Border
        {
            CornerRadius = new CornerRadius(H / 2),
            Background = new SolidColorBrush(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0, 0, 0)),
        });
        _fill = new Border { CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)) };
        Children.Add(_fill);
        _knob = new Ellipse
        {
            Width = H, Height = H, HorizontalAlignment = HorizontalAlignment.Left, Fill = Brushes.White,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.3, Color = Colors.Black },
        };
        Children.Add(_knob);
        _icon = new TextBlock
        {
            Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x76)), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };
        _iconHit = new Border { Width = H + 4, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Child = _icon };
        Children.Add(_iconHit);
        _iconHit.MouseLeftButtonDown += (_, e) => { e.Handled = true; IconClick?.Invoke(); };

        SizeChanged += (_, _) => Lay();
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); SetFrom(e.GetPosition(this).X); e.Handled = true; };
        MouseMove += (_, e) => { if (IsMouseCaptured) SetFrom(e.GetPosition(this).X); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        MouseWheel += (_, e) => { Value += e.Delta > 0 ? 5 : -5; Changed?.Invoke(_v); };
    }

    void SetFrom(double x)
    {
        double w = ActualWidth - H;
        if (w <= 0) return;
        Value = (x - H / 2) / w * 100;
        Changed?.Invoke(_v);
    }

    void Lay()
    {
        double w = Math.Max(0, ActualWidth - H);
        double pos = w * _v / 100;
        _fill.Width = pos + H;
        _knob.Margin = new Thickness(pos, 0, 0, 0);
    }
}
