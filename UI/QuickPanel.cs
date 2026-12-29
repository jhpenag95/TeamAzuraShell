using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AzuraShell.Core;
using global::Windows.Devices.Radios;

namespace AzuraShell.UI;

/// <summary>
/// Configuración rápida con el diseño de Azura: Wi-Fi, Bluetooth, modo avión, modo oscuro, accesos,
/// brillo, volumen y batería. Sustituye al panel de Windows (que sigue disponible desde el pie).
/// </summary>
public sealed partial class QuickPanel : Flyout
{
    public static void Toggle(bool below) => Toggle(() => new QuickPanel(below));

    readonly App _app = (App)Application.Current;
    readonly UniformGrid _tiles = new() { Columns = 3 };
    readonly Slider _vol = new() { Minimum = 0, Maximum = 100, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider _bri = new() { Minimum = 0, Maximum = 100, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _volPct = new() { Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    readonly TextBlock _briPct = new() { Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    readonly BarSymbol _volGlyph = Glyph("\uE767", 15);
    readonly FrameworkElement _briRow;
    bool _updating;

    QuickPanel(bool below) : base(below, "Azura Configuración rápida")
    {
        Width = 380 + 32; // ancho fijo (la tarjeta + el margen de la sombra)
        SizeToContent = SizeToContent.Height;
        if (Design.IsCumbre(_app.Settings)) { _briRow = new Border(); BuildMac(); return; }

        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 12) };
        var gear = IconButton("\uE713", "Toda la configuración de Windows", () => { OpenUri("ms-settings:"); CloseAnimated(); });
        DockPanel.SetDock(gear, System.Windows.Controls.Dock.Right);
        head.Children.Add(gear);
        head.Children.Add(Heading("Configuración rápida"));

        // brillo y volumen
        var mute = IconButton("", "Silenciar", ToggleMute);
        mute.Child = _volGlyph;
        var volRow = SliderRow(mute, _vol, _volPct);
        var sun = IconButton("\uE706", "Brillo", () => { });
        _briRow = SliderRow(sun, _bri, _briPct);

        _vol.ValueChanged += (_, e) => { if (_updating) return; Audio.Set((float)(e.NewValue / 100)); _volPct.Text = $"{(int)e.NewValue}"; UpdateVolGlyph(); };
        _bri.ValueChanged += (_, e) => { if (_updating) return; QuickControls.SetBrightness((int)e.NewValue); _briPct.Text = $"{(int)e.NewValue}"; };

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(_tiles);
        var sliders = new Border { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(8, 6, 10, 6), BorderThickness = new Thickness(1) };
        sliders.SetResourceReference(Border.BackgroundProperty, "CardBg");
        sliders.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        sliders.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        sliders.Child = new StackPanel { Children = { _briRow, volRow } };
        body.Children.Add(sliders);
        body.Children.Add(Footer());
        Card.Padding = new Thickness(14, 12, 14, 12);
        Card.Child = body;

        Loaded += async (_, _) => await Refresh();
    }

    static FrameworkElement SliderRow(FrameworkElement icon, Slider s, TextBlock pct)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(pct, System.Windows.Controls.Dock.Right);
        s.Margin = new Thickness(6, 0, 4, 0);
        row.Children.Add(icon);
        row.Children.Add(pct);
        row.Children.Add(s);
        return row;
    }

    FrameworkElement Footer()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        bool hasBat = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1;
        var foot = new DockPanel { Margin = new Thickness(2, 10, 0, 0) };
        var more = IconButton("\uE8A7", "Abrir la configuración rápida de Windows", () => { CloseAll(); Shell.WinKey((byte)'A'); });
        var azura = IconButton("\uE771", "Ajustes de Azura", () => { CloseAll(); _app.OpenSettings("Apariencia"); });
        DockPanel.SetDock(more, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(azura, System.Windows.Controls.Dock.Right);
        foot.Children.Add(more);
        foot.Children.Add(azura);
        if (hasBat)
        {
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            var bat = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Opciones de energía" };
            bat.Children.Add(Glyph(charging ? "\uE83E" : "\uE859", 15));
            var t = new TextBlock { Text = $"{pct} %" + (charging ? " · cargando" : ""), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            bat.Children.Add(t);
            bat.MouseLeftButtonUp += (_, _) => { OpenUri("ms-settings:batterysaver"); CloseAnimated(); };
            foot.Children.Add(bat);
        }
        else foot.Children.Add(new Border());
        return foot;
    }

    // ---------------------------------------------------------------- estado
    async Task Refresh()
    {
        _updating = true;
        var v = Audio.Get();
        if (v != null) { _vol.Value = Math.Round(v.Value.Level * 100); _volPct.Text = $"{(int)_vol.Value}"; }
        UpdateVolGlyph();
        var b = await Task.Run(QuickControls.GetBrightness);
        _briRow.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        if (b != null) { _bri.Value = b.Value; _briPct.Text = $"{b.Value}"; }
        _updating = false;
        await BuildTiles();
    }

    void UpdateVolGlyph()
    {
        var v = Audio.Get();
        double lvl = v?.Level ?? 0;
        _volGlyph.Text = v?.Muted == true || lvl <= 0 ? "\uE74F" : lvl < 0.34 ? "\uE993" : lvl < 0.67 ? "\uE994" : "\uE995";
    }

    void ToggleMute()
    {
        var v = Audio.Get();
        if (v == null) return;
        Audio.SetMute(!v.Value.Muted);
        UpdateVolGlyph();
    }

    async Task BuildTiles()
    {
        var wifi = await QuickControls.GetRadio(RadioKind.WiFi);
        var bt = await QuickControls.GetRadio(RadioKind.Bluetooth);
        bool air = await QuickControls.GetAirplane();
        var net = await Task.Run(Network.Get);
        bool dark = _app.Settings.IsDarkNow();

        _tiles.Children.Clear();
        if (wifi != null)
            Add("\uE701", "Wi-Fi", wifi.Value ? (net.Kind == NetKind.Wifi ? net.Name ?? "Conectado" : "Sin conexión") : "Apagado", wifi.Value,
                async () => { await QuickControls.SetRadio(RadioKind.WiFi, !(wifi ?? false)); await Later(); }, "ms-settings:network-wifi");
        else
            Add("\uE839", "Red", net.Kind == NetKind.None ? "Sin conexión" : net.Name ?? "Conectado", net.Kind != NetKind.None, null, "ms-settings:network");
        if (bt != null)
            Add("\uE702", "Bluetooth", bt.Value ? "Activado" : "Apagado", bt.Value,
                async () => { await QuickControls.SetRadio(RadioKind.Bluetooth, !(bt ?? false)); await Later(); }, "ms-settings:bluetooth");
        Add("\uE709", "Modo avión", air ? "Activado" : "Desactivado", air,
            async () => { await QuickControls.SetAirplane(!air); await Later(); }, "ms-settings:network-airplanemode");
        Add("\uE793", "Modo oscuro", "Azura y Windows", dark, () =>
        {
            _app.Settings.Mode = dark ? ThemeMode.Claro : ThemeMode.Oscuro;
            _app.Settings.Save();
            _app.ApplyMode(force: true);
            return Later();
        }, null);
        bool saver = QuickControls.EnergySaverOn();
        Add("\uEBC0", "Ahorro", saver ? "Activado" : "Desactivado", saver, null, "ms-settings:batterysaver");
        Add("\uE708", "Luz nocturna", "Configurar", false, null, "ms-settings:nightlight");
        Add("\uEC15", "Proyectar", "Otra pantalla", false, () => { CloseAll(); Shell.WinKey((byte)'K'); return Task.CompletedTask; }, null);
        Add("\uE776", "Accesibilidad", "Opciones", false, null, "ms-settings:easeofaccess");
        Add("\uE704", "Zona Wi-Fi", "Compartir red", false, null, "ms-settings:network-mobilehotspot");
        while (_tiles.Children.Count % 3 != 0) _tiles.Children.Add(new Border());
    }

    /// <summary>Las radios tardan un momento en cambiar: se vuelve a leer el estado.</summary>
    async Task Later()
    {
        await Task.Delay(600);
        if (IsLoaded) await BuildTiles();
    }

    /// <summary>
    /// Mosaico: clic = activar/desactivar (o abrir su configuración si no tiene interruptor);
    /// la flecha de la esquina o el clic derecho abren su configuración.
    /// </summary>
    void Add(string glyph, string label, string sub, bool on, Func<Task>? toggle, string? settings)
    {
        var tile = new Border { Height = 74, Margin = new Thickness(3), Padding = new Thickness(10, 8, 8, 8), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
        tile.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        if (on)
        {
            tile.SetResourceReference(Border.BackgroundProperty, "Accent");
            tile.SetResourceReference(Border.BorderBrushProperty, "Accent");
            TextElement.SetForeground(tile, OnAccentText());
        }
        else
        {
            tile.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            tile.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        }

        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var ico = new ThemeIcon(glyph, 26) { State = on ? IconState.Active : IconState.Normal, Margin = new Thickness(-2, -2, 0, 0) };
        ico.HorizontalAlignment = HorizontalAlignment.Left;
        ico.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(ico);
        var name = new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(name, 1);
        g.Children.Add(name);
        var s = new TextBlock { Text = sub, FontSize = 11, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(s, 2);
        g.Children.Add(s);
        if (toggle != null && settings != null)
        {
            var arrow = new Border { Width = 22, Height = 22, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -3, 0), ToolTip = "Configuración", Child = Glyph("\uE76C", 10) };
            arrow.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
            arrow.MouseEnter += (_, _) => arrow.Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            arrow.MouseLeave += (_, _) => arrow.Background = Brushes.Transparent;
            arrow.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenUri(settings); CloseAnimated(); };
            g.Children.Add(arrow);
        }
        if (on)
        {
            // el estilo general de los textos ignora el color heredado: se asigna a cada uno
            var fg = OnAccentText();
            foreach (var tb in g.Children.OfType<TextBlock>()) tb.Foreground = fg;
            if (g.Children.OfType<Border>().FirstOrDefault(b => b.Child is TextBlock)?.Child is TextBlock at) at.Foreground = fg;
        }
        tile.Child = g;
        tile.ToolTip = sub == "" ? label : $"{label}: {sub}";

        if (!on)
        {
            tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "CardHover");
            tile.MouseLeave += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        }
        else
        {
            tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "AccentHover");
            tile.MouseLeave += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "Accent");
        }
        tile.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.Handled) return;
            if (toggle != null) await toggle();
            else if (settings != null) { OpenUri(settings); CloseAnimated(); }
        };
        tile.MouseRightButtonUp += (_, _) => { if (settings != null) { OpenUri(settings); CloseAnimated(); } };
        _tiles.Children.Add(tile);
    }
}
