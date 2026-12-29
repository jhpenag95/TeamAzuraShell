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
        StartCenter();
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
        var outs = Chevron(CcSection.Sound, persistent: true);
        outs.Margin = new Thickness(2, 0, -4, 0);
        DockPanel.SetDock(outs, System.Windows.Controls.Dock.Right);
        ((DockPanel)volRow).Children.Insert(0, outs);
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
        body.Children.Add(_sectionHost);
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
            var bnow = ControlCenter.BatteryNow();
            _batSym = new BarSymbol("", 15) { Level = bnow.Percent / 100.0, Charging = bnow.Charging };
            bat.Children.Add(_batSym);
            var t = new TextBlock { Text = $"{bnow.Percent} %" + (bnow.Charging ? " · cargando" : ""), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _batLabel = t;
            t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            bat.Children.Add(t);
            bat.ToolTip = "Batería y energía";
            bat.MouseLeftButtonUp += (_, _) => ToggleSection(CcSection.Battery);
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
        await ReadAll();
        RenderTiles();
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

    /// <summary>Mosaicos con el estado real de cada función (encendida, apagada, en curso, error o no disponible).</summary>
    void BuildTiles()
    {
        ClearTileChevrons();
        _tiles.Children.Clear();
        if (_cc[CcKind.Wifi].Phase == CcPhase.Unavailable && _net.Kind != NetKind.None)
            Add(null, "\uE839", "Red", null, "ms-settings:network", null, _net.Name ?? "Conectado", true);
        else Add(CcKind.Wifi, "\uE701", "Wi-Fi", ToggleWifi, "ms-settings:network-wifi", CcSection.Wifi);
        Add(CcKind.Bluetooth, "\uE702", "Bluetooth", ToggleBluetooth, "ms-settings:bluetooth", CcSection.Bluetooth);
        Add(CcKind.Airplane, "\uE709", "Modo avión", ToggleAirplane, "ms-settings:network-airplanemode", null);
        Add(CcKind.Hotspot, "\uE704", "Zona Wi-Fi", ToggleHotspot, "ms-settings:network-mobilehotspot", null);
        Add(CcKind.Dark, "\uE793", "Modo oscuro", ToggleDark, null, null);
        Add(CcKind.Saver, "\uEBC0", "Ahorro", null, "ms-settings:batterysaver", null);
        Add(null, "\uE708", "Luz nocturna", null, "ms-settings:nightlight", null, "Configurar", false);
        Add(null, "\uEC15", "Proyectar", () => { CloseAll(); Shell.WinKey((byte)'K'); return Task.CompletedTask; }, null, null, "Otra pantalla", false);
        Add(null, "\uE776", "Accesibilidad", null, "ms-settings:easeofaccess", null, "Opciones", false);
        while (_tiles.Children.Count % 3 != 0) _tiles.Children.Add(new Border());
    }

    /// <summary>
    /// Mosaico. Clic = la orden real (activar o desactivar), o abrir su configuración si Windows no deja controlarlo
    /// desde una app; el chevrón despliega su sección (redes, dispositivos) y el clic derecho abre su configuración.
    /// Mientras una orden está en curso el mosaico pulsa y no acepta más clics; un error se muestra en rojo.
    /// </summary>
    void Add(CcKind? kind, string glyph, string label, Func<Task>? toggle, string? settings, CcSection? section, string staticSub = "", bool staticOn = false)
    {
        var it = kind is { } k ? _cc[k] : null;
        var phase = it?.Phase ?? (staticOn ? CcPhase.On : CcPhase.Off);
        bool on = it?.On ?? staticOn;
        bool unavailable = phase == CcPhase.Unavailable;
        bool filled = on && phase != CcPhase.Error;
        var tile = new Border { Height = 74, Margin = new Thickness(3), Padding = new Thickness(10, 8, 8, 8), BorderThickness = new Thickness(1), Cursor = unavailable ? Cursors.Arrow : Cursors.Hand };
        tile.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        if (filled)
        {
            tile.SetResourceReference(Border.BackgroundProperty, "Accent");
            tile.SetResourceReference(Border.BorderBrushProperty, "Accent");
        }
        else
        {
            tile.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            tile.SetResourceReference(Border.BorderBrushProperty, phase == CcPhase.Error ? "Accent" : "ControlBorder");
        }
        if (unavailable) tile.Opacity = 0.5;
        var fg = filled ? OnAccentText() : null;

        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var ico = new ThemeIcon(glyph, 26) { State = filled ? IconState.Active : unavailable ? IconState.Disabled : IconState.Normal, Margin = new Thickness(-2, -2, 0, 0) };
        ico.HorizontalAlignment = HorizontalAlignment.Left;
        ico.VerticalAlignment = VerticalAlignment.Top;
        if (phase == CcPhase.Busy) Pulse(ico);
        g.Children.Add(ico);
        var name = new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        if (fg != null) name.Foreground = fg;
        Grid.SetRow(name, 1);
        g.Children.Add(name);
        TextBlock sub;
        if (kind is { } kk) sub = StateText(kk, 11, fg);
        else { sub = new TextBlock { Text = staticSub, FontSize = 11, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis }; if (fg != null) sub.Foreground = fg; }
        if (phase == CcPhase.Error) { sub.TextWrapping = TextWrapping.NoWrap; sub.TextTrimming = TextTrimming.CharacterEllipsis; }
        Grid.SetRow(sub, 2);
        g.Children.Add(sub);
        if (section is { } sec && !unavailable)
        {
            var chev = Chevron(sec, fg);
            chev.HorizontalAlignment = HorizontalAlignment.Right;
            chev.VerticalAlignment = VerticalAlignment.Top;
            chev.Margin = new Thickness(0, -5, -5, 0);
            g.Children.Add(chev);
        }
        tile.Child = g;
        tile.ToolTip = it?.Phase == CcPhase.Error ? it.Error : unavailable ? $"{label}: {it?.Detail}" : $"{label}: {(it?.Detail ?? staticSub)}";

        if (!unavailable)
        {
            tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, filled ? "AccentHover" : "CardHover");
            tile.MouseLeave += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, filled ? "Accent" : "ControlBg");
            tile.MouseLeftButtonUp += async (_, e) =>
            {
                if (e.Handled) return;
                if (toggle != null) await toggle();
                else if (settings != null) { OpenUri(settings); CloseAnimated(); }
            };
        }
        tile.MouseRightButtonUp += (_, _) => { if (settings != null) { OpenUri(settings); CloseAnimated(); } };
        _tiles.Children.Add(tile);
    }
}
