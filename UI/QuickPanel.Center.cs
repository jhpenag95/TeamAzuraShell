using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AzuraShell.Core;
using global::Windows.Devices.Radios;
using global::Windows.System.Power;

namespace AzuraShell.UI;

internal enum CcKind { Wifi, Bluetooth, Airplane, Hotspot, Dark, Saver }
internal enum CcPhase { Off, On, Busy, Error, Unavailable }

/// <summary>Estado de un control: lo que Windows dice, una orden en curso o el último error (unos segundos).</summary>
internal sealed class CcItem
{
    public CcPhase Phase = CcPhase.Off;
    public bool On;                 // estado real (aunque se muestre un error o una orden en curso)
    public string Detail = "";
    public string? Error;
    public DateTime ErrorUntil;
    public bool Busy;
}

internal enum CcSection { None, Wifi, Bluetooth, Sound, Battery }

/// <summary>
/// Centro de control: estado real de cada función, órdenes con su progreso y sus errores, sincronización con los
/// cambios hechos desde Windows y secciones desplegables (redes Wi-Fi, dispositivos Bluetooth, salidas de audio y
/// batería). Lo usan las dos disposiciones del panel (Cumbre y las demás).
/// </summary>
public sealed partial class QuickPanel
{
    readonly Dictionary<CcKind, CcItem> _cc = Enum.GetValues<CcKind>().ToDictionary(k => k, _ => new CcItem());
    (NetKind Kind, string? Name, int Quality) _net;
    readonly List<Radio> _radios = new();
    readonly DispatcherTimer _sync = new() { Interval = TimeSpan.FromMilliseconds(220) };
    readonly DispatcherTimer _bright = new() { Interval = TimeSpan.FromSeconds(1.5) };
    IDisposable? _power;
    global::Windows.Devices.Enumeration.DeviceWatcher? _btWatch;
    VolumeWatch? _volWatch;
    Border _sectionHost = new() { Visibility = Visibility.Collapsed };
    CcSection _section;
    bool _typing; // escribiendo una contraseña: la sección no se redibuja

    static readonly Brush ErrorBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x4F)));
    static readonly Brush ErrorBrushLight = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));
    static Brush Freeze(Brush b) { b.Freeze(); return b; }
    Brush ErrBrush => _app.Settings.IsDarkNow() ? ErrorBrush : ErrorBrushLight;

#if DEBUG
    internal static void TestSection(string s) { if (OpenOf<QuickPanel>() is { } p) p.ToggleSection(Enum.Parse<CcSection>(s)); }
    internal static void TestToggle(string k)
    {
        if (OpenOf<QuickPanel>() is not { } p) return;
        _ = Enum.Parse<CcKind>(k) switch { CcKind.Bluetooth => p.ToggleBluetooth(), CcKind.Hotspot => p.ToggleHotspot(), _ => Task.CompletedTask };
    }
#endif

    // ---------------------------------------------------------------- ciclo de vida
    void StartCenter()
    {
        _sync.Tick += async (_, _) => { _sync.Stop(); await SyncNow(); };
        _bright.Tick += async (_, _) => await SyncBrightness();
        Loaded += (_, _) =>
        {
            global::Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnNetChanged;
            _power = ControlCenter.WatchPower(SyncSoon);
            _volWatch = VolumeWatch.Start(() => Dispatcher.BeginInvoke(OnVolumeExternal), () => Dispatcher.BeginInvoke(() => { if (_section == CcSection.Sound) RenderSection(); }));
            _bright.Start();
            _ = HookRadios();
        };
        Closed += (_, _) =>
        {
            _sync.Stop(); _bright.Stop();
            global::Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnNetChanged;
            _power?.Dispose();
            _volWatch?.Dispose();
            foreach (var r in _radios) r.StateChanged -= OnRadioChanged;
            StopBtWatch();
        };
    }

    async Task HookRadios()
    {
        foreach (var r in await ControlCenter.Radios())
        {
            r.StateChanged += OnRadioChanged;
            _radios.Add(r);
        }
    }

    void OnRadioChanged(Radio r, object _) => SyncSoon();
    void OnNetChanged(object _) => SyncSoon();

    /// <summary>Algo cambió en Windows (radios, red, energía): se vuelve a leer todo, agrupando los avisos.</summary>
    void SyncSoon() => Dispatcher.BeginInvoke(() => { _sync.Stop(); _sync.Start(); });

    async Task SyncNow()
    {
        if (!IsLoaded) return;
        await ReadAll();
        RenderTiles();
        UpdateBatteryFooter();
        if (_section is CcSection.Wifi or CcSection.Bluetooth or CcSection.Battery && !_typing) RenderSection();
    }

    BarSymbol? _batSym;
    TextBlock? _batLabel;

    /// <summary>Pie: porcentaje y carga al día (Windows avisa al cambiar).</summary>
    void UpdateBatteryFooter()
    {
        if (_batSym == null || _batLabel == null) return;
        var b = ControlCenter.BatteryNow();
        _batSym.Level = b.Percent / 100.0;
        _batSym.Charging = b.Charging;
        _batLabel.Text = $"{b.Percent} %" + (b.Charging ? " · cargando" : "");
    }

    // ---------------------------------------------------------------- lectura del estado real
    async Task ReadAll()
    {
        var wifi = await ControlCenter.RadioOf(RadioKind.WiFi);
        var bt = await ControlCenter.RadioOf(RadioKind.Bluetooth);
        _net = await Task.Run(Network.Get);
        bool? air = await Task.Run(ControlCenter.AirplaneOn);
        var hs = await Task.Run(ControlCenter.Hotspot);
        var bat = ControlCenter.BatteryNow();

        if (wifi == null) Set(CcKind.Wifi, CcPhase.Unavailable, false, _net.Kind == NetKind.Ethernet ? "Cable conectado" : "Sin adaptador");
        else if (wifi.State == RadioState.On)
            Set(CcKind.Wifi, CcPhase.On, true, _net.Kind == NetKind.Wifi ? _net.Name ?? "Conectado" : "Sin conexión");
        else Set(CcKind.Wifi, CcPhase.Off, false, air == true ? "Modo avión" : "Desactivado");

        if (bt == null) Set(CcKind.Bluetooth, CcPhase.Unavailable, false, "No disponible");
        else Set(CcKind.Bluetooth, bt.State == RadioState.On ? CcPhase.On : CcPhase.Off, bt.State == RadioState.On, bt.State == RadioState.On ? "Activado" : "Desactivado");

        if (air == null) Set(CcKind.Airplane, CcPhase.Unavailable, false, "No disponible");
        else Set(CcKind.Airplane, air.Value ? CcPhase.On : CcPhase.Off, air.Value, air.Value ? "Activado" : "Desactivado");

        Set(CcKind.Hotspot, hs.State switch
        {
            ControlCenter.HotspotState.On => CcPhase.On,
            ControlCenter.HotspotState.Off => CcPhase.Off,
            ControlCenter.HotspotState.Busy => CcPhase.Busy,
            _ => CcPhase.Unavailable,
        }, hs.State == ControlCenter.HotspotState.On, hs.Detail);

        bool dark = _app.Settings.IsDarkNow();
        Set(CcKind.Dark, dark ? CcPhase.On : CcPhase.Off, dark, dark ? "Activado" : "Desactivado");

        Set(CcKind.Saver, bat.Saver switch { EnergySaverStatus.On => CcPhase.On, EnergySaverStatus.Off => CcPhase.Off, _ => CcPhase.Off },
            bat.Saver == EnergySaverStatus.On,
            bat.Saver switch { EnergySaverStatus.On => "Activado", EnergySaverStatus.Off => "Desactivado", _ => bat.Present ? (bat.PluggedIn ? "Con el cargador" : "Configurar") : "Sin batería" });
    }

    void Set(CcKind k, CcPhase phase, bool on, string detail)
    {
        var it = _cc[k];
        it.On = on;
        it.Detail = detail;
        if (it.Busy) return; // una orden en curso manda hasta que termine
        if (it.Error != null && DateTime.Now < it.ErrorUntil) { it.Phase = CcPhase.Error; return; }
        it.Error = null;
        it.Phase = phase;
    }

    /// <summary>
    /// Ejecuta una orden real sobre un control: lo marca «en curso» (sin aceptar más clics), espera a Windows con
    /// límite de tiempo, vuelve a leer el estado verdadero y, si falló, muestra el motivo unos segundos.
    /// </summary>
    async Task Run(CcKind k, string busyText, Func<Task<string?>> op)
    {
        var it = _cc[k];
        if (it.Busy || it.Phase == CcPhase.Unavailable) return;
        it.Busy = true;
        it.Phase = CcPhase.Busy;
        it.Detail = busyText;
        RenderTiles();
        string? err;
        try
        {
            var t = op();
            err = await Task.WhenAny(t, Task.Delay(ControlCenter.Timeout)) == t ? await t : "Windows no respondió a tiempo.";
        }
        catch { err = "No se pudo completar."; }
        it.Busy = false;
        if (err != null) { it.Error = err; it.ErrorUntil = DateTime.Now.AddSeconds(6); }
        await ReadAll();
        if (!IsLoaded) return;
        RenderTiles();
        if (_section is CcSection.Wifi or CcSection.Bluetooth && !_typing) RenderSection();
        if (err != null)
        {
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6.2) };
            later.Tick += async (_, _) => { later.Stop(); if (IsLoaded) { await ReadAll(); RenderTiles(); } };
            later.Start();
        }
    }

    Task ToggleWifi() => Run(CcKind.Wifi, _cc[CcKind.Wifi].On ? "Desactivando…" : "Activando…",
        () => ControlCenter.SetRadio(RadioKind.WiFi, !_cc[CcKind.Wifi].On));
    Task ToggleBluetooth() => Run(CcKind.Bluetooth, _cc[CcKind.Bluetooth].On ? "Desactivando…" : "Activando…",
        () => ControlCenter.SetRadio(RadioKind.Bluetooth, !_cc[CcKind.Bluetooth].On));
    Task ToggleAirplane() => Run(CcKind.Airplane, _cc[CcKind.Airplane].On ? "Desactivando…" : "Activando…",
        () => ControlCenter.SetAirplane(!_cc[CcKind.Airplane].On));
    Task ToggleHotspot() => Run(CcKind.Hotspot, _cc[CcKind.Hotspot].On ? "Desactivando…" : "Iniciando…",
        () => ControlCenter.SetHotspot(!_cc[CcKind.Hotspot].On));

    Task ToggleDark()
    {
        bool dark = _app.Settings.IsDarkNow();
        _app.Settings.Mode = dark ? ThemeMode.Claro : ThemeMode.Oscuro;
        _app.Settings.Save();
        _app.ApplyMode(force: true);
        CloseAnimated(); // los colores del panel cambian por completo
        return Task.CompletedTask;
    }

    /// <summary>Subtítulo de un control según su fase (error en rojo, orden en curso, o el estado).</summary>
    TextBlock StateText(CcKind k, double size, Brush? onAccent = null)
    {
        var it = _cc[k];
        var t = new TextBlock { FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (it.Phase == CcPhase.Error && it.Error != null) { t.Text = it.Error; t.Foreground = onAccent ?? ErrBrush; t.ToolTip = it.Error; t.TextWrapping = TextWrapping.Wrap; t.MaxHeight = size * 2.7; }
        else { t.Text = it.Detail; if (onAccent != null) t.Foreground = onAccent; else t.SetResourceReference(TextBlock.ForegroundProperty, "SubText"); }
        return t;
    }

    /// <summary>Pulso suave mientras una orden está en curso.</summary>
    static void Pulse(UIElement e)
    {
        var a = new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        e.BeginAnimation(OpacityProperty, a);
    }

    void RenderTiles()
    {
        if (_mac) BuildMacTiles(); else BuildTiles();
    }

    // ---------------------------------------------------------------- brillo y volumen: cambios hechos desde Windows
    async Task SyncBrightness()
    {
        if (!IsLoaded || _dragging) return;
        var b = await Task.Run(QuickControls.GetBrightness);
        if (b == null || _dragging) return;
        _updating = true;
        if (_mac) { if (Math.Abs(_macBri!.Value - b.Value) >= 1) _macBri.Value = b.Value; }
        else if (Math.Abs(_bri.Value - b.Value) >= 1) { _bri.Value = b.Value; _briPct.Text = $"{b.Value}"; }
        _updating = false;
    }

    bool _dragging => Mouse.LeftButton == MouseButtonState.Pressed && IsMouseOver;

    void OnVolumeExternal()
    {
        if (!IsLoaded || _dragging) return;
        var v = Audio.Get();
        _updating = true;
        if (v != null)
        {
            if (_mac) { _macVol!.Value = Math.Round(v.Value.Level * 100); _macVol.Glyph = VolGlyph(); }
            else { _vol.Value = Math.Round(v.Value.Level * 100); _volPct.Text = $"{(int)_vol.Value}"; UpdateVolGlyph(); }
        }
        _updating = false;
    }

    // ================================================================ secciones desplegables
    /// <summary>Botón de despliegue (chevrón) que abre o cierra una sección.</summary>
    readonly List<(CcSection S, BarSymbol G, bool Keep)> _chevrons = new();

    /// <summary>Los mosaicos se redibujan: sus chevrones dejan de seguirse (los de los controles fijos se quedan).</summary>
    void ClearTileChevrons() => _chevrons.RemoveAll(c => !c.Keep);

    void UpdateChevrons()
    {
        foreach (var (s, g, _) in _chevrons) g.Text = _section == s ? "\uE70E" : "\uE70D";
    }

    Border Chevron(CcSection s, Brush? fg = null, bool persistent = false)
    {
        var g = Glyph(_section == s ? "\uE70E" : "\uE70D", 10);
        _chevrons.Add((s, g, persistent));
        if (fg != null) g.Foreground = fg;
        var b = new Border
        {
            Width = 26, Height = 26, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = g, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = _section == s ? "Ocultar" : s switch { CcSection.Wifi => "Redes Wi-Fi", CcSection.Bluetooth => "Dispositivos Bluetooth", CcSection.Sound => "Salida de audio", _ => "Batería" },
            CornerRadius = new CornerRadius(13),
        };
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x80));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; ToggleSection(s); };
        return b;
    }

    void ToggleSection(CcSection s)
    {
        _section = _section == s ? CcSection.None : s;
        _typing = false;
        StopBtWatch();
        if (_section == CcSection.Bluetooth) _btWatch = ControlCenter.WatchBluetooth(() => Dispatcher.BeginInvoke(() => { if (_section == CcSection.Bluetooth) RenderSection(); }));
        RenderTiles(); // los chevrones cambian de sentido
        UpdateChevrons();
        RenderSection(animate: true);
    }

    void StopBtWatch()
    {
        try { _btWatch?.Stop(); } catch { }
        _btWatch = null;
    }

    int _renderId;

    async void RenderSection(bool animate = false)
    {
        int id = ++_renderId;
        if (_section == CcSection.None)
        {
            _sectionHost.Visibility = Visibility.Collapsed;
            _sectionHost.Child = null;
            return;
        }
        var body = new StackPanel();
        switch (_section)
        {
            case CcSection.Wifi: await WifiSection(body); break;
            case CcSection.Bluetooth: await BluetoothSection(body); break;
            case CcSection.Sound: SoundSection(body); break;
            case CcSection.Battery: BatterySection(body); break;
        }
        if (id != _renderId || !IsLoaded) return; // otra sección se pidió mientras se leía esta
        _sectionHost.Child = SectionCard(body);
        _sectionHost.Visibility = Visibility.Visible;
        // la búsqueda de redes tarda unos segundos: la lista conocida se muestra ya y la nueva llega después
        if (_section == CcSection.Wifi && animate) _ = RescanWifi();
        if (animate)
        {
            var tr = new TranslateTransform(0, -6);
            _sectionHost.RenderTransform = tr;
            _sectionHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    FrameworkElement SectionCard(UIElement body)
    {
        if (_mac) { var m = Module(body); m.Margin = new Thickness(0, 8, 0, 0); return m; }
        var b = new Border { Margin = new Thickness(3, 10, 3, 0), Padding = new Thickness(10, 8, 10, 8), BorderThickness = new Thickness(1), Child = body };
        b.SetResourceReference(Border.BackgroundProperty, "CardBg");
        b.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        return b;
    }

    FrameworkElement SectionHeader(string title, UIElement? right = null)
    {
        var d = new DockPanel { Margin = new Thickness(2, 0, 0, 6) };
        if (right != null) { DockPanel.SetDock(right, System.Windows.Controls.Dock.Right); d.Children.Add(right); }
        d.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        return d;
    }

    /// <summary>Fila de una lista: ícono, nombre, estado y acción al hacer clic (con resalte al pasar).</summary>
    Border ListRow(string glyph, string name, string sub, bool active, Action? click, UIElement? right = null, Brush? subBrush = null)
    {
        var dot = Glyph(glyph, 14);
        var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = dot, Margin = new Thickness(0, 0, 10, 0) };
        if (active) { circle.SetResourceReference(Border.BackgroundProperty, "Accent"); dot.Foreground = OnAccentText(); }
        else circle.Background = new SolidColorBrush(_app.Settings.IsDarkNow() ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0, 0, 0));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal });
        if (sub != "")
        {
            var s = Sub(sub, 11);
            if (subBrush != null) s.Foreground = subBrush;
            s.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(s);
        }
        var row = new DockPanel();
        DockPanel.SetDock(circle, System.Windows.Controls.Dock.Left);
        row.Children.Add(circle);
        if (right != null) { DockPanel.SetDock(right, System.Windows.Controls.Dock.Right); row.Children.Add(right); }
        row.Children.Add(text);
        var b = new Border { Child = row, Padding = new Thickness(4, 4, 4, 4), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, MinHeight = 40 };
        if (click != null)
        {
            b.Cursor = Cursors.Hand;
            b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x1E, 0x80, 0x80, 0x80));
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (_, e) => { if (!e.Handled) click(); };
        }
        return b;
    }

    TextBlock LinkText(string text, Action click)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, Cursor = Cursors.Hand, Margin = new Thickness(4, 8, 0, 2) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        t.MouseEnter += (_, _) => t.TextDecorations = TextDecorations.Underline;
        t.MouseLeave += (_, _) => t.TextDecorations = null;
        t.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return t;
    }

    void Settings(string uri) { OpenUri(uri); CloseAnimated(); }

    FrameworkElement Message(string text, Brush? fg = null)
    {
        var t = Sub(text, 11.5);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(4, 2, 4, 6);
        if (fg != null) t.Foreground = fg;
        return t;
    }

    // ---------------------------------------------------------------- Wi-Fi
    string? _wifiConnecting, _wifiAsk, _wifiError, _wifiErrorSsid;
    bool _scanning;
    List<ControlCenter.WifiNet> _nets = new();

    static string Bars(byte b) => b switch { >= 4 => "\uE701", 3 => "\uE874", 2 => "\uE873", _ => "\uE872" };

    /// <summary>Pide a Windows una búsqueda nueva (en segundo plano) y redibuja la lista al terminar.</summary>
    async Task RescanWifi()
    {
        if (_scanning) return;
        _scanning = true;
        if (!_typing) RenderSection(); // «Buscando redes…» y el botón girando, al instante
        await ControlCenter.ScanWifi(rescan: true);
        _scanning = false;
        if (IsLoaded && _section == CcSection.Wifi && !_typing) RenderSection();
    }

    async Task WifiSection(StackPanel body)
    {
        var refresh = IconButton("\uE72C", _scanning ? "Buscando…" : "Buscar redes", () => _ = RescanWifi(), 12);
        refresh.Width = refresh.Height = 26;
        if (_scanning && refresh.Child is FrameworkElement spin)
        {
            spin.RenderTransformOrigin = new Point(0.5, 0.5);
            var rt = new RotateTransform();
            spin.RenderTransform = rt;
            rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        body.Children.Add(SectionHeader(_scanning ? "Buscando redes…" : "Redes Wi-Fi", refresh));
        if (_cc[CcKind.Wifi].Phase == CcPhase.Unavailable) { body.Children.Add(Message("Este equipo no tiene Wi-Fi.")); return; }
        if (!_cc[CcKind.Wifi].On)
        {
            body.Children.Add(Message("El Wi-Fi está desactivado."));
            body.Children.Add(LinkText("Activar Wi-Fi", () => _ = ToggleWifi()));
            body.Children.Add(LinkText("Configuración de Wi-Fi", () => Settings("ms-settings:network-wifi")));
            return;
        }
        // sin búsqueda nueva: lo último que Windows encontró (instantáneo)
        var (nets, err) = await ControlCenter.ScanWifi(rescan: false);
        if (err != null)
        {
            body.Children.Add(Message(err, ErrBrush));
            body.Children.Add(LinkText("Abrir el permiso de ubicación", () => Settings("ms-settings:privacy-location")));
            body.Children.Add(LinkText("Configuración de Wi-Fi", () => Settings("ms-settings:network-wifi")));
            return;
        }
        _nets = nets;
        var list = new StackPanel();
        foreach (var n in nets.Take(12))
        {
            bool connecting = _wifiConnecting == n.Ssid;
            string sub = connecting ? "Conectando…"
                : n.Connected ? (_net.Kind == NetKind.Wifi ? "Conectada" : "Conectada, sin Internet")
                : _wifiErrorSsid == n.Ssid && _wifiError != null ? _wifiError
                : n.Saved ? "Guardada" : n.Secured ? "Protegida" : "Abierta";
            UIElement? right = null;
            if (n.Connected)
            {
                var off = PillButton("Desconectar", async () =>
                {
                    _wifiConnecting = null;
                    var e2 = await ControlCenter.DisconnectWifi();
                    _wifiError = e2; _wifiErrorSsid = n.Ssid;
                    await Task.Delay(800); await ReadAll(); RenderTiles(); RenderSection();
                });
                right = off;
            }
            else if (n.Secured) right = Glyph("\uE72E", 11);
            var row = ListRow(Bars(n.Bars), n.Ssid, sub, n.Connected, n.Connected || connecting ? null : () =>
            {
                if (n.Saved || !n.Secured) _ = ConnectTo(n, null);
                else { _wifiAsk = _wifiAsk == n.Ssid ? null : n.Ssid; _wifiError = null; RenderSection(); }
            }, right, _wifiErrorSsid == n.Ssid && _wifiError != null && !connecting ? ErrBrush : null);
            if (connecting) Pulse(((DockPanel)row.Child).Children[0]);
            list.Children.Add(row);
            if (_wifiAsk == n.Ssid && !connecting) list.Children.Add(PasswordRow(n));
        }
        if (nets.Count == 0) list.Children.Add(Message(_scanning ? "Buscando redes cercanas…" : "No se encontraron redes."));
        var scroll = new ScrollViewer { Content = list, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(-2, 0, -2, 0) };
        body.Children.Add(scroll);
        body.Children.Add(LinkText("Configuración de Wi-Fi", () => Settings("ms-settings:network-wifi")));
    }

    FrameworkElement PasswordRow(ControlCenter.WifiNet n)
    {
        var box = new PasswordBox { FontSize = 12.5, Padding = new Thickness(8, 5, 8, 5), BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(Control.BackgroundProperty, "ControlBg");
        box.SetResourceReference(Control.BorderBrushProperty, "ControlBorder");
        box.SetResourceReference(Control.ForegroundProperty, "Text");
        box.SetResourceReference(PasswordBox.CaretBrushProperty, "Text");
        box.GotKeyboardFocus += (_, _) => _typing = true;
        box.LostKeyboardFocus += (_, _) => _typing = false;
        void Go() { if (box.Password.Length > 0) { _typing = false; _ = ConnectTo(n, box.Password); } }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(); } else if (e.Key == Key.Escape) { e.Handled = true; _wifiAsk = null; _typing = false; RenderSection(); } };
        var ok = PillButton("Conectar", Go);
        ok.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel { Margin = new Thickness(42, 2, 4, 8) };
        DockPanel.SetDock(ok, System.Windows.Controls.Dock.Right);
        row.Children.Add(ok);
        row.Children.Add(box);
        var wrap = new StackPanel { Children = { row } };
        if (_wifiError != null && _wifiErrorSsid == n.Ssid) wrap.Children.Add(new TextBlock { Text = _wifiError, Foreground = ErrBrush, FontSize = 11, Margin = new Thickness(44, -4, 0, 6) });
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { box.Focus(); Keyboard.Focus(box); });
        return wrap;
    }

    async Task ConnectTo(ControlCenter.WifiNet n, string? password)
    {
        if (_wifiConnecting != null) return; // una conexión a la vez
        _wifiConnecting = n.Ssid;
        _wifiError = null; _wifiErrorSsid = null;
        _cc[CcKind.Wifi].Busy = true; _cc[CcKind.Wifi].Phase = CcPhase.Busy; _cc[CcKind.Wifi].Detail = "Conectando…";
        RenderTiles();
        RenderSection();
        var err = await ControlCenter.ConnectWifi(n, password);
        _wifiConnecting = null;
        _cc[CcKind.Wifi].Busy = false;
        if (err != null) { _wifiError = err; _wifiErrorSsid = n.Ssid; if (password != null || err.Contains("Contraseña")) _wifiAsk = n.Ssid; }
        else { _wifiAsk = null; }
        await Task.Delay(400);
        await ReadAll();
        if (!IsLoaded) return;
        RenderTiles();
        RenderSection();
    }

    Border PillButton(string text, Action click)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var b = new Border { Child = t, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    // ---------------------------------------------------------------- Bluetooth
    async Task BluetoothSection(StackPanel body)
    {
        body.Children.Add(SectionHeader("Dispositivos Bluetooth"));
        var bt = _cc[CcKind.Bluetooth];
        if (bt.Phase == CcPhase.Unavailable) { body.Children.Add(Message("Este equipo no tiene Bluetooth.")); return; }
        if (!bt.On)
        {
            body.Children.Add(Message(bt.Busy ? "Activando el Bluetooth…" : "El Bluetooth está desactivado."));
            if (!bt.Busy) body.Children.Add(LinkText("Activar Bluetooth", () => _ = ToggleBluetooth()));
            body.Children.Add(LinkText("Configuración de Bluetooth", () => Settings("ms-settings:bluetooth")));
            return;
        }
        var devs = await ControlCenter.PairedBluetooth();
        if (devs.Count == 0) body.Children.Add(Message("No hay dispositivos vinculados."));
        foreach (var d in devs)
            body.Children.Add(ListRow(d.Glyph, d.Name, d.Connected ? "Conectado" : "No conectado", d.Connected,
                () => Settings("ms-settings:bluetooth")));
        // Windows no ofrece a las apps una forma de conectar cualquier dispositivo: se conecta desde su configuración
        if (devs.Any(d => !d.Connected)) body.Children.Add(Message("Para conectar un dispositivo, pulsa en él: se abre la configuración de Bluetooth de Windows."));
        body.Children.Add(LinkText("Agregar un dispositivo", () => Settings("ms-settings:connecteddevices")));
    }

    // ---------------------------------------------------------------- sonido
    string? _outError;

    void SoundSection(StackPanel body)
    {
        body.Children.Add(SectionHeader("Salida de audio"));
        var outs = ControlCenter.AudioOutputs();
        if (outs.Count == 0) body.Children.Add(Message("No hay salidas de audio activas."));
        foreach (var o in outs)
        {
            var low = o.Name.ToLowerInvariant();
            string glyph = low.Contains("auricular") || low.Contains("headphone") || low.Contains("headset") || low.Contains("buds") ? "\uE7F6" : low.Contains("hdmi") || low.Contains("display") ? "\uE7F4" : "\uE7F5";
            body.Children.Add(ListRow(glyph, o.Name, o.Default ? "En uso" : "", o.Default, o.Default ? null : () =>
            {
                _outError = ControlCenter.SetDefaultOutput(o.Id);
                RenderSection();
                OnVolumeExternal();
            }, o.Default ? Glyph("\uE73E", 12) : null));
        }
        if (_outError != null) body.Children.Add(Message(_outError, ErrBrush));
        body.Children.Add(LinkText("Configuración de sonido", () => Settings("ms-settings:sound")));
        body.Children.Add(LinkText("Mezclador de volumen", () => Settings("ms-settings:apps-volume")));
    }

    // ---------------------------------------------------------------- batería
    void BatterySection(StackPanel body)
    {
        var b = ControlCenter.BatteryNow();
        body.Children.Add(SectionHeader("Batería"));
        if (!b.Present) { body.Children.Add(Message("Este equipo funciona conectado a la corriente.")); }
        else
        {
            string state = b.Charging ? "Cargando" : b.PluggedIn ? "Conectado, sin cargar" : "Con la batería";
            if (b.Remaining is { } r) state += $" · quedan {(r.TotalHours >= 1 ? $"{(int)r.TotalHours} h {r.Minutes} min" : $"{r.Minutes} min")}";
            body.Children.Add(ListRow(b.Charging ? "\uE83E" : "\uE83F", $"{b.Percent} %", state, b.Charging, null));
            var saver = _cc[CcKind.Saver];
            body.Children.Add(ListRow("\uEBC0", "Ahorro de energía", saver.Detail, saver.On, () => Settings("ms-settings:batterysaver")));
            // Windows no permite que las apps activen el ahorro de energía: se cambia en su configuración
            body.Children.Add(Message("El ahorro de energía se activa desde la configuración de Windows (no deja que las apps lo cambien)."));
        }
        body.Children.Add(LinkText("Opciones de energía", () => Settings("ms-settings:powersleep")));
    }

    // ================================================================ aviso de volumen de Windows mientras el panel está abierto
    sealed class VolumeWatch : IDisposable, Audio.IAudioEndpointVolumeCallback, Audio.IMMNotificationClient
    {
        Audio.IMMDeviceEnumerator? _en;
        Audio.IAudioEndpointVolume? _vol;
        IntPtr _cb;
        Action _changed = () => { }, _devices = () => { };

        public static VolumeWatch? Start(Action changed, Action devices)
        {
            try
            {
                var w = new VolumeWatch { _changed = changed, _devices = devices };
                w._en = (Audio.IMMDeviceEnumerator)new Audio.MMDeviceEnumerator();
                w._en.RegisterEndpointNotificationCallback(w);
                w.Attach();
                return w;
            }
            catch { return null; }
        }

        void Attach()
        {
            Detach();
            try
            {
                _en!.GetDefaultAudioEndpoint(0, 1, out var d);
                var iid = typeof(Audio.IAudioEndpointVolume).GUID;
                d.Activate(ref iid, 23, IntPtr.Zero, out var o);
                Marshal.ReleaseComObject(d);
                _vol = (Audio.IAudioEndpointVolume)o;
                _cb = Marshal.GetComInterfaceForObject(this, typeof(Audio.IAudioEndpointVolumeCallback));
                _vol.RegisterControlChangeNotify(_cb);
            }
            catch { Detach(); }
        }

        void Detach()
        {
            try { if (_vol != null && _cb != IntPtr.Zero) _vol.UnregisterControlChangeNotify(_cb); } catch { }
            if (_cb != IntPtr.Zero) { Marshal.Release(_cb); _cb = IntPtr.Zero; }
            if (_vol != null) { try { Marshal.ReleaseComObject(_vol); } catch { } _vol = null; }
        }

        int Audio.IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
        {
            try { if (Marshal.PtrToStructure<Guid>(data) != Audio.OwnContext) _changed(); } catch { }
            return 0;
        }

        void Audio.IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string? id)
        {
            if (flow != 0 || role != 1) return;
            Application.Current?.Dispatcher.BeginInvoke(() => { Attach(); _changed(); _devices(); });
        }
        void Audio.IMMNotificationClient.OnDeviceStateChanged(string id, int state) => _devices();
        void Audio.IMMNotificationClient.OnDeviceAdded(string id) => _devices();
        void Audio.IMMNotificationClient.OnDeviceRemoved(string id) => _devices();
        void Audio.IMMNotificationClient.OnPropertyValueChanged(string id, Audio.PropKey key) { }

        public void Dispose()
        {
            Detach();
            try { _en?.UnregisterEndpointNotificationCallback(this); } catch { }
            if (_en != null) { try { Marshal.ReleaseComObject(_en); } catch { } _en = null; }
        }
    }
}
