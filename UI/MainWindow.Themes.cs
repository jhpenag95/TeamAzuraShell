using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Página Temas: una tarjeta por perfil (vista previa, descripción, componentes, estado y «Aplicar tema»)
/// y, al entrar en un tema, sus componentes con un interruptor cada uno, el progreso de aplicación y
/// «Restablecer tema». Todo pasa por el motor central de App (ApplyTheme / SetThemePart / ResetTheme).
/// </summary>
public partial class MainWindow
{
    UiDesign? _detail;                                   // tema abierto en detalle (null = tarjetas)
    bool _themeBusy;
    readonly Dictionary<ThemePart, PartResult> _lastResults = new();
    UiDesign? _lastResultsFor;
    string? _themeSummary;
    readonly Dictionary<ThemePart, (CheckBox Sw, TextBlock Status)> _partRows = new();
    readonly Dictionary<string, BitmapSource?> _thumbs = new();
    TextBlock? _progressText;
    bool _syncingSwitch;   // el interruptor cambia por código (progreso), no por el usuario

    void SyncSwitch(CheckBox sw, bool on) { _syncingSwitch = true; sw.IsChecked = on; _syncingSwitch = false; }

    /// <summary>Texto blanco para los botones de color (el estilo de texto general lo pondría oscuro).</summary>
    static object White(string text) => new TextBlock { Text = text, Foreground = Brushes.White };

    static readonly SolidColorBrush OkBrush = Frozen(0x34, 0xC7, 0x59), WarnBrush = Frozen(0xFF, 0x9F, 0x0A), ErrBrush = Frozen(0xFF, 0x45, 0x3A);
    static SolidColorBrush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    Style St(string key) => (Style)FindResource(key);

    // ================================================================ tarjetas
    void BuildThemes()
    {
        ThemeCards.Children.Clear();
        _partRows.Clear();
        int i = 0;
        foreach (var p in ThemeProfiles.All) ThemeCards.Children.Add(ThemeCard(p, i++));
        ThemesHome.Visibility = _detail == null ? Visibility.Visible : Visibility.Collapsed;
        ThemeDetail.Visibility = _detail == null ? Visibility.Collapsed : Visibility.Visible;
        if (_detail is { } d) BuildDetail(d);
    }

    bool IsApplied(ThemeProfile p) => S.ThemeActive && S.Design == p.Design;

    FrameworkElement ThemeCard(ThemeProfile p, int index)
    {
        bool applied = IsApplied(p);
        bool left = index % 2 == 0;
        var body = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };

        var head = new DockPanel();
        var badge = Badge(p);
        if (badge != null) { DockPanel.SetDock(badge, System.Windows.Controls.Dock.Right); head.Children.Add(badge); }
        head.Children.Add(new TextBlock { Text = p.Name, Style = St("H2"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(head);
        body.Children.Add(new TextBlock { Text = p.Tagline, Style = St("Sub") });
        body.Children.Add(new TextBlock { Text = p.Description, Style = St("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MaxHeight = 52, TextTrimming = TextTrimming.WordEllipsis });

        int on = p.Parts.Count(x => ThemeProfiles.Wanted(S, p, x));
        body.Children.Add(new TextBlock
        {
            Style = St("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
            Text = $"{on} de {p.Parts.Length} componentes activos · {p.Font} · sonidos «{p.SoundPack}»",
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var apply = new Button { Style = St(applied ? "Btn" : "AccentBtn"), Content = applied ? "Volver a aplicar" : White("Aplicar tema"), IsEnabled = !_themeBusy };
        AutomationProperties.SetAutomationId(apply, "ThemeApply" + p.Design);
        apply.Click += async (_, _) => { _detail = p.Design; await ApplyThemeUi(p.Design); };
        var custom = new Button { Style = St("Btn"), Content = "Personalizar", Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetAutomationId(custom, "ThemeOpen" + p.Design);
        custom.Click += (_, _) => OpenDetail(p.Design);
        buttons.Children.Add(apply);
        buttons.Children.Add(custom);
        body.Children.Add(buttons);

        var stack = new StackPanel();
        stack.Children.Add(Preview(p, 150, top: true));
        stack.Children.Add(body);
        var card = new Border
        {
            Style = St("Card"), Padding = new Thickness(0), Margin = new Thickness(left ? 0 : 6, 0, left ? 6 : 0, 12),
            Child = stack, Cursor = Cursors.Hand,
        };
        if (applied) card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        card.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not DependencyObject o || FindParent<Button>(o) == null) OpenDetail(p.Design); };
        return card;
    }

    static T? FindParent<T>(DependencyObject o) where T : DependencyObject
    {
        while (o != null && o is not T) o = o is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);
        return o as T;
    }

    Border? Badge(ThemeProfile p)
    {
        string? text = null;
        bool accent = false;
        if (IsApplied(p)) { text = "Aplicado"; accent = true; }
        else if (ThemeProfiles.Peek(S, p.Design) is { IsEmpty: false }) text = "Personalizado";
        if (text == null) return null;
        var b = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 2, 9, 3), VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        if (accent) { b.SetResourceReference(Border.BackgroundProperty, "Accent"); t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent"); } // oscuro sobre énfasis claros
        else { b.SetResourceReference(Border.BackgroundProperty, "ControlBg"); t.SetResourceReference(TextBlock.ForegroundProperty, "SubText"); }
        b.Child = t;
        return b;
    }

    // ================================================================ vista previa (fondo real del tema + escritorio en miniatura)
    BitmapSource? Thumb(string file)
    {
        if (_thumbs.TryGetValue(file, out var b)) return b;
        try
        {
            if (File.Exists(file))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(file);
                bi.DecodePixelWidth = 720;
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();
                bi.Freeze();
                b = bi;
            }
        }
        catch { b = null; }
        return _thumbs[file] = b;
    }

    FrameworkElement Preview(ThemeProfile p, double height, bool top)
    {
        bool dark = S.IsDarkNow();
        var radius = (CornerRadius)FindResource("RadiusL");
        var shape = top ? new CornerRadius(radius.TopLeft, radius.TopRight, 0, 0) : radius;
        var grid = new Grid { Height = height, ClipToBounds = true };
        var img = Thumb(p.WallpaperFile(dark));
        var bg = new Border { CornerRadius = shape };
        bg.Background = img != null ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromRgb(0x20, 0x28, 0x3A));
        grid.Children.Add(bg);

        var accent = ThemeService.ParseColor(IsApplied(p) ? S.Accent : p.Accent);
        bool hud = p.Design == UiDesign.Hud, isla = p.Design == UiDesign.Isla, mac = p.Design == UiDesign.Cumbre, mecha = p.Design == UiDesign.Mecha, nexus = p.Design == UiDesign.Nexus || mecha;
        // líneas finas: azul hielo (Cyan Nexus) o ámbar industrial (Neo Mecha, con un ícono en cian)
        Color Ln(byte a) => mecha ? Color.FromArgb(a, 0xFF, 0x9A, 0x3C) : Color.FromArgb(a, 0x7D, 0xD3, 0xFC);
        var ice2 = mecha ? Color.FromRgb(0x55, 0xC7, 0xE8) : Color.FromRgb(0x7D, 0xD3, 0xFC);
        Color glass = mecha ? Color.FromArgb(0xC0, 0x15, 0x1F, 0x29) : nexus ? Color.FromArgb(0xB0, 0x12, 0x22, 0x2F) : dark ? Color.FromArgb(0x8C, 0x1C, 0x1C, 0x22) : Color.FromArgb(0xB4, 0xF4, 0xF4, 0xF6);
        if (nexus) { var wp = Thumb(p.WallpaperFile(true)); if (wp != null) bg.Background = new ImageBrush(wp) { Stretch = Stretch.UniformToFill }; } // siempre oscuro
        double k = height / 150.0;

        bool Want(ThemePart x) => IsApplied(p) ? ThemeProfiles.Info(x).Get(S) : ThemeProfiles.Wanted(S, p, x);

        // barra superior
        var bar = new Border { Height = 9 * k, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(hud ? Color.FromArgb(0xC0, 0x12, 0x16, 0x24) : nexus ? Color.FromArgb(0xD0, 0x0A, 0x10, 0x17) : glass), CornerRadius = new CornerRadius(shape.TopLeft, shape.TopRight, 0, 0) };
        if (nexus) { bar.BorderBrush = new SolidColorBrush(Ln(0x70)); bar.BorderThickness = new Thickness(0, 0, 0, 1); }
        if (Want(ThemePart.BarraSuperior)) grid.Children.Add(bar);
        if (isla && Want(ThemePart.Isla)) grid.Children.Add(new Border { Width = 46 * k, Height = 12 * k, CornerRadius = new CornerRadius(6 * k), Background = Brushes.Black, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3 * k, 0, 0) });

        // ventana
        var win = new Border
        {
            Width = 150 * k, Height = 78 * k, CornerRadius = new CornerRadius((mecha ? 0 : nexus ? 2 : 6) * k), Margin = new Thickness(-30 * k, 8 * k, 0, 0),
            Background = new SolidColorBrush(glass), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(nexus ? Ln(0x80) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6 * k, 5 * k, 0, 0), HorizontalAlignment = mac || isla ? HorizontalAlignment.Left : HorizontalAlignment.Right };
        var colors = mac || isla ? new[] { Color.FromRgb(0xFF, 0x5F, 0x57), Color.FromRgb(0xFE, 0xBC, 0x2E), Color.FromRgb(0x28, 0xC8, 0x40) } : new[] { accent, accent, accent };
        foreach (var c in colors)
            dots.Children.Add(new Border { Width = 6 * k, Height = 6 * k, CornerRadius = new CornerRadius(3 * k), Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, 4 * k, 0), Opacity = mac || isla ? 1 : 0.85 });
        var winContent = new Grid();
        winContent.Children.Add(dots);
        var line = new Border { Height = 4 * k, Width = 60 * k, CornerRadius = new CornerRadius(2 * k), Background = new SolidColorBrush(Color.FromArgb(0x90, accent.R, accent.G, accent.B)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10 * k, 22 * k, 0, 0) };
        winContent.Children.Add(line);
        win.Child = winContent;
        grid.Children.Add(win);

        // widgets
        if (Want(ThemePart.Widgets))
        {
            var wcol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 16 * k, 10 * k, 0) };
            for (int i = 0; i < 2; i++)
                wcol.Children.Add(new Border { Width = 38 * k, Height = 30 * k, CornerRadius = new CornerRadius((nexus ? 2 : 7) * k), Background = new SolidColorBrush(glass), Margin = new Thickness(0, 0, 0, 5 * k),
                                               BorderBrush = nexus ? new SolidColorBrush(Ln(0x60)) : null, BorderThickness = new Thickness(nexus ? 1 : 0) });
            grid.Children.Add(wcol);
        }

        // dock
        var dock = new Border
        {
            Height = 16 * k, CornerRadius = new CornerRadius(isla ? 8 * k : 5 * k), Background = new SolidColorBrush(glass),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6 * k),
            Padding = new Thickness(4 * k, 3 * k, 4 * k, 3 * k),
        };
        if (hud) { dock.BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)); dock.BorderThickness = new Thickness(1); }
        if (nexus) { dock.CornerRadius = new CornerRadius((mecha ? 0 : 2) * k); dock.BorderBrush = new SolidColorBrush(Ln(0x80)); dock.BorderThickness = new Thickness(1); }
        var icons = new StackPanel { Orientation = Orientation.Horizontal };
        var iconColors = nexus ? new[] { accent, Ln(0xFF), accent, ice2, accent, Ln(0xFF) } : new[] { accent, Color.FromRgb(0x34, 0xC7, 0x59), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xAF, 0x52, 0xDE), Color.FromRgb(0x5A, 0xC8, 0xFA), Color.FromRgb(0xFF, 0x45, 0x3A) };
        foreach (var c in iconColors)
            icons.Children.Add(new Border { Width = 10 * k, Height = 10 * k, CornerRadius = new CornerRadius(3 * k), Background = new SolidColorBrush(isla ? Color.FromRgb(0x3A, 0x3A, 0x3E) : mecha ? Color.FromRgb(0x1C, 0x29, 0x36) : nexus ? Color.FromRgb(0x16, 0x2A, 0x3A) : c), Margin = new Thickness(1.5 * k, 0, 1.5 * k, 0),
                                              BorderBrush = nexus ? new SolidColorBrush(c) : null, BorderThickness = new Thickness(nexus ? 1 : 0) });
        dock.Child = icons;
        if (Want(ThemePart.Dock)) grid.Children.Add(dock);
        return grid;
    }

    // ================================================================ detalle de un tema
    void OpenDetail(UiDesign d)
    {
        _detail = d;
        if (_lastResultsFor != d) { _lastResults.Clear(); _themeSummary = null; }
        BuildThemes();
        ScrollTop();
    }

    void ScrollTop()
    {
        DependencyObject? o = PageTemas;
        while (o != null && o is not ScrollViewer) o = VisualTreeHelper.GetParent(o);
        (o as ScrollViewer)?.ScrollToTop();
    }

    void BuildDetail(UiDesign d)
    {
        var p = ThemeProfiles.Get(d);
        bool applied = IsApplied(p);
        var pr = ThemeProfiles.Peek(S, d);
        ThemeDetail.Children.Clear();
        _partRows.Clear();

        var back = new Button { Style = St("Btn"), Content = "‹  Todos los temas", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14), IsEnabled = !_themeBusy };
        AutomationProperties.SetAutomationId(back, "ThemeBack");
        back.Click += (_, _) => { _detail = null; BuildThemes(); };
        ThemeDetail.Children.Add(back);

        var hero = new Border { Style = St("Card"), Padding = new Thickness(0), Child = Preview(p, 210, top: false) };
        ThemeDetail.Children.Add(hero);

        var head = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var badge = Badge(p);
        if (badge != null) { DockPanel.SetDock(badge, System.Windows.Controls.Dock.Right); head.Children.Add(badge); }
        head.Children.Add(new TextBlock { Text = p.Name, Style = St("H1") });
        ThemeDetail.Children.Add(head);
        ThemeDetail.Children.Add(new TextBlock { Text = p.Description, Style = St("Sub"), TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var apply = new Button { Style = St("AccentBtn"), Content = White(applied ? "Volver a aplicar" : "Aplicar tema"), IsEnabled = !_themeBusy };
        AutomationProperties.SetAutomationId(apply, "ThemeApplyDetail");
        apply.Click += async (_, _) => await ApplyThemeUi(d);
        bool hasAccent = ThemeProfiles.SavedAccent(S, d) is { } a
                         && !string.Equals(a, p.Accent, StringComparison.OrdinalIgnoreCase);
        var reset = new Button
        {
            Style = St("Btn"), Content = "Restablecer tema", Margin = new Thickness(8, 0, 0, 0), IsEnabled = !_themeBusy && (pr is { IsEmpty: false } || hasAccent || applied),
            ToolTip = "Vuelve a la configuración original del tema: todos sus componentes, su color, su fondo y sus cursores.",
        };
        AutomationProperties.SetAutomationId(reset, "ThemeReset");
        reset.Click += async (_, _) => await ResetThemeUi(d);
        buttons.Children.Add(apply);
        buttons.Children.Add(reset);
        ThemeDetail.Children.Add(buttons);

        _progressText = new TextBlock { Style = St("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 0, 0) };
        _progressText.Text = _themeSummary ?? (applied
            ? (pr is { IsEmpty: false } ? $"Aplicado con {pr.Changes} cambio(s) tuyo(s). «Restablecer tema» lo deja como viene." : "Aplicado tal como viene.")
            : "Este tema no está aplicado. Los interruptores guardan tus preferencias y se usarán al aplicarlo.");
        ThemeDetail.Children.Add(_progressText);

        // componentes
        ThemeDetail.Children.Add(new TextBlock { Text = "Componentes", Style = St("Section") });
        var list = new StackPanel();
        bool first = true;
        foreach (var part in p.Parts)
        {
            list.Children.Add(PartRow(p, ThemeProfiles.Info(part), applied, first));
            first = false;
        }
        ThemeDetail.Children.Add(new Border { Style = St("Card"), Child = list });

        // recursos
        ThemeDetail.Children.Add(new TextBlock { Text = "Recursos del tema", Style = St("Section") });
        var res = new StackPanel();
        void Line(string k, string v) => res.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 3, 0, 3),
            Children = { new TextBlock { Text = k, Width = 170, Style = St("Sub"), Margin = new Thickness(0) }, new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap } },
        });
        string accent = applied ? S.Accent : (ThemeProfiles.SavedAccent(S, d) ?? p.Accent);
        Line("Color de énfasis", accent.ToUpperInvariant());
        Line("Fondo", $"«{(p.Wallpaper == "NeoFluent" ? "Neo Fluent" : p.Wallpaper)}» claro y oscuro (según el modo)");
        Line("Cursores", p.Cursors switch { CursorScheme.SegunModo => "Azura (según el modo)", CursorScheme.Neon => "Neón", var c => c.ToString() });
        Line("Botones de ventana", p.Caption switch { CaptionStyle.Semaforo => "Semáforo", CaptionStyle.Hud => "Fluent", var c => c.ToString() });
        Line("Tipografía", p.Font + (p.Font == "Inter" ? " (incluida, licencia libre SIL OFL)" : " (incluida en Windows)"));
        Line("Sonidos", $"Paquete «{p.SoundPack}» (sonidos originales de Azura)");
        Line("Animaciones", p.Animations);
        Line("Dependencias", "Ninguna instalación externa: todo va dentro de Azura y se comparte entre temas.");
        ThemeDetail.Children.Add(new Border { Style = St("Card"), Child = res });
    }

    FrameworkElement PartRow(ThemeProfile p, PartInfo info, bool applied, bool first)
    {
        bool on = applied ? info.Get(S) : ThemeProfiles.Wanted(S, p, info.Part);
        var sw = new CheckBox { Style = St("Switch"), IsChecked = on, IsEnabled = !_themeBusy, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(sw, "Part" + info.Part);
        AutomationProperties.SetName(sw, info.Name);
        sw.Checked += async (_, _) => { if (!_syncingSwitch) await TogglePart(p.Design, info.Part, true); };
        sw.Unchecked += async (_, _) => { if (!_syncingSwitch) await TogglePart(p.Design, info.Part, false); };
        DockPanel.SetDock(sw, System.Windows.Controls.Dock.Right);

        var row = new DockPanel { Margin = new Thickness(0, first ? 0 : 14, 0, 0) };
        row.Children.Add(sw);
        if (info.Page != null && applied)
        {
            var adjust = new Button { Style = St("Chip"), Content = "Ajustar", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Ajustes finos de este componente" };
            adjust.Click += (_, _) => ShowPage(info.Page);
            DockPanel.SetDock(adjust, System.Windows.Controls.Dock.Right);
            row.Children.Add(adjust);
        }
        var icon = new ThemeIcon(info.Glyph, 32) { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        row.Children.Add(icon);

        var status = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
        var texts = new StackPanel { Children = { new TextBlock { Text = info.Name, Style = St("H2") }, new TextBlock { Text = info.Desc, Style = St("Sub"), TextWrapping = TextWrapping.Wrap }, status } };
        row.Children.Add(texts);
        _partRows[info.Part] = (sw, status);

        if (_lastResultsFor == p.Design && _lastResults.TryGetValue(info.Part, out var r)) ShowStatus(status, r);
        else if (applied) ShowStatus(status, _app.PartState(info.Part));
        else ShowStatus(status, new PartResult(info.Part, on ? PartStatus.Pendiente : PartStatus.Apagado,
            on == p.DefaultOn(info.Part) ? "" : on ? "Activado por ti: se aplicará con el tema" : "Desactivado por ti: no se aplicará"));
        return row;
    }

    void ShowStatus(TextBlock t, PartResult r)
    {
        string icon = r.Status switch { PartStatus.Listo => "✓  ", PartStatus.Aviso => "⚠  ", PartStatus.Error => "✕  ", PartStatus.Aplicando => "…  ", _ => "" };
        t.Text = icon + r.Message;
        switch (r.Status)
        {
            case PartStatus.Listo: t.Foreground = OkBrush; break;
            case PartStatus.Aviso: t.Foreground = WarnBrush; break;
            case PartStatus.Error: t.Foreground = ErrBrush; break;
            case PartStatus.Aplicando: t.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); break;
            default: t.SetResourceReference(TextBlock.ForegroundProperty, "SubText"); break;
        }
        t.Visibility = string.IsNullOrEmpty(r.Message) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ================================================================ acciones
    void SetThemeBusy(bool busy)
    {
        _themeBusy = busy;
        foreach (var (sw, _) in _partRows.Values) sw.IsEnabled = !busy;
        foreach (var b in FindButtons(ThemeDetail).Concat(FindButtons(ThemeCards))) b.IsEnabled = !busy;
    }

    static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (c is Button b) yield return b;
            foreach (var x in FindButtons(c)) yield return x;
        }
    }

    async Task ApplyThemeUi(UiDesign d)
    {
        if (_themeBusy) return;
        var p = ThemeProfiles.Get(d);
        _detail = d;
        _lastResults.Clear();
        _lastResultsFor = d;
        _themeSummary = null;
        BuildThemes();
        ScrollTop();
        SetThemeBusy(true);
        int done = 0;
        if (_progressText != null) _progressText.Text = $"Aplicando el tema {p.Name}…";
        List<PartResult> results;
        try
        {
            results = await _app.ApplyTheme(d, r =>
            {
                _lastResults[r.Part] = r;
                if (_partRows.TryGetValue(r.Part, out var row))
                {
                    ShowStatus(row.Status, r);
                    if (r.Status is not (PartStatus.Pendiente or PartStatus.Aplicando)) SyncSwitch(row.Sw, r.Status != PartStatus.Apagado);
                }
                if (r.Status == PartStatus.Aplicando && _progressText != null)
                    _progressText.Text = $"Aplicando {++done} de {p.Parts.Length}: {ThemeProfiles.Info(r.Part).Name}…";
            });
        }
        catch (Exception ex) { results = new(); _themeSummary = "No se pudo aplicar el tema: " + ex.Message; App.Log(ex); }
        _themeSummary ??= Summary(p, results);
        _themeBusy = false;
        ReloadAll();
    }

    static string Summary(ThemeProfile p, List<PartResult> results) => $"Tema {p.Name} aplicado: {Counts(results)}";

    static string Counts(List<PartResult> results)
    {
        int ok = results.Count(r => r.Status == PartStatus.Listo), off = results.Count(r => r.Status == PartStatus.Apagado);
        int warn = results.Count(r => r.Status == PartStatus.Aviso), err = results.Count(r => r.Status == PartStatus.Error);
        var parts = new List<string> { $"{ok} aplicados" };
        if (off > 0) parts.Add($"{off} desactivados por ti");
        if (warn > 0) parts.Add($"{warn} con aviso");
        if (err > 0) parts.Add($"{err} con error");
        string tail = warn + err > 0 ? " Revisa los marcados abajo: cada uno explica el motivo." : "";
        return $"{string.Join(", ", parts)}.{tail}";
    }

    async Task ResetThemeUi(UiDesign d)
    {
        if (_themeBusy) return;
        var p = ThemeProfiles.Get(d);
        if (!IsApplied(p))
        {
            await _app.ResetTheme(d);
            _lastResults.Clear();
            _themeSummary = $"Tema {p.Name} restablecido: se aplicará tal como viene.";
            _lastResultsFor = d;
            ReloadAll();
            return;
        }
        _lastResults.Clear();
        _lastResultsFor = d;
        _themeSummary = null;
        SetThemeBusy(true);
        if (_progressText != null) _progressText.Text = $"Restableciendo el tema {p.Name}…";
        var results = await _app.ResetTheme(d, r =>
        {
            _lastResults[r.Part] = r;
            if (_partRows.TryGetValue(r.Part, out var row))
            {
                ShowStatus(row.Status, r);
                if (r.Status is not (PartStatus.Pendiente or PartStatus.Aplicando)) SyncSwitch(row.Sw, r.Status != PartStatus.Apagado);
            }
        });
        _themeSummary = $"Tema {p.Name} restablecido a su configuración original: {Counts(results)}";
        _themeBusy = false;
        ReloadAll();
    }

    async Task TogglePart(UiDesign d, ThemePart part, bool on)
    {
        if (_themeBusy) return;
        var p = ThemeProfiles.Get(d);
        bool applied = IsApplied(p);
        if (_lastResultsFor != d) { _lastResults.Clear(); _lastResultsFor = d; }
        _themeSummary = null;
        if (_partRows.TryGetValue(part, out var row))
        {
            row.Sw.IsEnabled = false;
            ShowStatus(row.Status, new PartResult(part, PartStatus.Aplicando, on ? "Activando…" : "Desactivando…"));
        }
        var r = await _app.SetThemePart(d, part, on);
        _lastResults[part] = r;
        // otras piezas pueden depender de esta (p. ej. los botones necesitan los efectos en ventanas)
        if (applied)
            foreach (var other in p.Parts.Where(x => ThemeProfiles.Info(x).Needs.Contains(part))) _lastResults[other] = _app.PartState(other);
        ReloadAll();
    }
}
