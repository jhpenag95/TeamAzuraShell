using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AzuraShell.Core;
using Microsoft.Win32;

namespace AzuraShell.UI;

public partial class MainWindow : Window
{
    readonly App _app;
    Settings S => _app.Settings;
    bool _loading = true;
    readonly ObservableCollection<AppRule> _rules = new();
    readonly System.Windows.Threading.DispatcherTimer _usageTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    static readonly (string Name, string Hex)[] Palette =
    {
        ("Azura", "#2F7BFF"), ("Cielo", "#3FA9FF"), ("Índigo", "#5B4BFF"), ("Turquesa", "#00B7C3"),
        ("Violeta", "#8B5CF6"), ("Rosa", "#E0457B"), ("Esmeralda", "#10B981"), ("Ámbar", "#F59E0B"),
        ("Grafito", "#64748B"), ("Marino", "#1E3A8A"),
    };

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyGlass();
        _usageTimer.Tick += (_, _) => UpdateUsage();
        IsVisibleChanged += (_, _) => { if (IsVisible) _usageTimer.Start(); else _usageTimer.Stop(); };
        LoadValues();
        _loading = false;
    }

    // ================================================================ vidrio de esta ventana
    public void ApplyGlass()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        HwndSource.FromHwnd(h)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        Glass.Apply(h, S, 2);
    }

    // ================================================================ carga
    void LoadValues()
    {
        UpdateWindowsModeUi();
        CurrentThemeCard.Visibility = S.ThemeActive ? Visibility.Visible : Visibility.Collapsed;
        CurrentThemeName.Text = S.ThemeActive ? $"Tema aplicado: {ThemeProfiles.Get(S.Design).Name}" : "Sin tema: Windows está como antes de Azura";
        BuildThemes();
        IconApps.IsChecked = S.IconPackApps;
        IconExplorer.IsChecked = S.IconPackExplorer;
        IconSystem.IsChecked = S.IconPackSystem;
        // los temas ya no cambian los íconos de carpetas: el interruptor solo aparece para quitar los de una versión
        // anterior que pidió permiso de administrador (todas las carpetas y unidades)
        ExplorerIconsCard.Visibility = S.IconPackExplorer || S.IconPackSystem ? Visibility.Visible : Visibility.Collapsed;

        ModeDark.IsChecked = S.Mode == ThemeMode.Oscuro;
        ModeLight.IsChecked = S.Mode == ThemeMode.Claro;
        ModeAuto.IsChecked = S.Mode == ThemeMode.Automatico;
        ModeNexusNote.Visibility = S.ThemeActive && (Design.IsNexus(S) || Design.IsMecha(S)) ? Visibility.Visible : Visibility.Collapsed;
        ModeNexusNote.Text = $"{ThemeProfiles.Get(S.Design).Name} es un tema oscuro: mientras esté aplicado, todo se ve en modo oscuro. El modo que elijas aquí se guarda y vuelve al cambiar a otro tema.";
        AutoPanel.Visibility = S.Mode == ThemeMode.Automatico ? Visibility.Visible : Visibility.Collapsed;
        LightHour.Text = S.LightFromHour.ToString();
        DarkHour.Text = S.DarkFromHour.ToString();
        AccentHex.Text = S.Accent;
        BuildSwatches();
        SysTransparency.IsChecked = S.SystemTransparency;
        GlassSutil.IsChecked = S.GlassLevel == GlassLevel.Sutil;
        GlassMedia.IsChecked = S.GlassLevel == GlassLevel.Media;
        GlassAlta.IsChecked = S.GlassLevel == GlassLevel.Alta;
        GlassLevelCard.IsEnabled = S.SystemTransparency;
        GlassLevelCard.Opacity = S.SystemTransparency ? 1 : 0.5;
        TitleNeutro.IsChecked = S.TitleAccentStyle == TitleAccent.Neutro;
        TitleBorde.IsChecked = S.TitleAccentStyle == TitleAccent.Borde;
        TitleTinte.IsChecked = S.TitleAccentStyle == TitleAccent.Tinte;
        UpdateVisualFxText();

        FxOn.IsChecked = S.WindowEffects;
        AnimOn.IsChecked = S.WindowAnimations;
        AnimDesc.Text = AnimText();
        LookCustom.IsChecked = S.WindowLook == WindowLook.Personalizado;
        LookGlass.IsChecked = S.WindowLook == WindowLook.Glass;
        LookMac.IsChecked = S.WindowLook == WindowLook.Mac;
        LookDesc.Text = LookText(S.WindowLook);
        SetCaptionRadios();
        BdNone.IsChecked = S.Backdrop == Backdrop.Ninguno;
        BdMica.IsChecked = S.Backdrop == Backdrop.Mica;
        BdMicaAlt.IsChecked = S.Backdrop == Backdrop.MicaAlt;
        BdAcrylic.IsChecked = S.Backdrop == Backdrop.Acrylic;
        GlassAll.IsChecked = S.GlassWholeWindow;
        ActiveOp.Value = S.ActiveOpacity;
        InactiveOp.Value = S.InactiveOpacity;
        TitleFollow.IsChecked = S.TitleBarsFollowMode;
        Corners.IsChecked = S.RoundCorners;
        _rules.Clear();
        foreach (var r in S.Rules) _rules.Add(r);
        RulesList.ItemsSource = _rules;
        UpdateFxUi();

        LoadWallpaperValues();

        BuildCursorPacks();

        LoadDockValues();
        LoadStartValues();
        LoadWidgetValues();
        LoadExplorerValues();
        LoadSoundValues();
        LoadBarValues();
        Startup.IsChecked = S.StartWithWindows;
        UpdAuto.IsChecked = S.UpdateAutoCheck;
        DonateBtn.Visibility = Core.Community.CanDonate ? Visibility.Visible : Visibility.Collapsed;
        DonateNote.Text = Core.Community.CanDonate ? "Se abre PayPal en tu navegador: tú eliges la cantidad." : "";
        ShowUpdateState();
        About.Text = $"Azura Shell {typeof(App).Assembly.GetName().Version?.ToString(3)} · Configuración en {Core.Settings.Dir}";
    }

    void Save() => S.Save();

    // ================================================================ navegación
    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageTemas == null || NavGeneral == null) return;
        var pages = new FrameworkElement[] { PageTemas, PageApariencia, PageVentanas, PageFondos, PageCursores, PageDock, PageInicio, PageBarra, PageWidgets, PageExplorer, PageSonidos, PageGeneral, PageApoyo };
        var navs = new[] { NavTemas, NavApariencia, NavVentanas, NavFondos, NavCursores, NavDock, NavInicio, NavBarra, NavWidgets, NavExplorer, NavSonidos, NavGeneral, NavApoyo };
        for (int i = 0; i < pages.Length; i++)
            pages[i].Visibility = navs[i].IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavVentanas.IsChecked == true) RefreshOpenApps();
        if (NavFondos.IsChecked == true) BuildWallGrid();
        if (NavGeneral.IsChecked == true) UpdateUsage();
    }

    public void ShowPage(string name)
    {
        var nav = name.ToLowerInvariant() switch
        {
            "ventanas" => NavVentanas, "fondos" => NavFondos, "dock" => NavDock, "inicio" => NavInicio, "barra" => NavBarra, "widgets" => NavWidgets, "explorador" => NavExplorer, "sonidos" => NavSonidos, "cursores" => NavCursores, "general" => NavGeneral, "apoyo" => NavApoyo, "apariencia" => NavApariencia, _ => NavTemas,
        };
        nav.IsChecked = true;
    }

    // ================================================================ ventana (semáforo)
    void Close_Click(object s, RoutedEventArgs e) => Close();
    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnClosed(EventArgs e)
    {
        _usageTimer.Stop();
        _debounce?.Stop();
        WallGrid.Children.Clear();
        base.OnClosed(e);
    }

    // ================================================================ apariencia
    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.Mode = ModeDark.IsChecked == true ? ThemeMode.Oscuro : ModeLight.IsChecked == true ? ThemeMode.Claro : ThemeMode.Automatico;
        AutoPanel.Visibility = S.Mode == ThemeMode.Automatico ? Visibility.Visible : Visibility.Collapsed;
        Save();
        _app.ApplyMode(force: true);
    }

    void Hours_Changed(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(LightHour.Text, out var l) && l is >= 0 and < 24) S.LightFromHour = l;
        if (int.TryParse(DarkHour.Text, out var d) && d is >= 0 and < 24) S.DarkFromHour = d;
        LightHour.Text = S.LightFromHour.ToString();
        DarkHour.Text = S.DarkFromHour.ToString();
        Save();
        _app.ApplyMode(force: false);
    }

    void BuildSwatches()
    {
        Swatches.Children.Clear();
        foreach (var (name, hex) in Palette)
        {
            var c = ThemeService.ParseColor(hex);
            bool sel = string.Equals(hex, S.Accent, StringComparison.OrdinalIgnoreCase);
            var b = new Button
            {
                Width = 40, Height = 40, Margin = new Thickness(0, 0, 10, 8), ToolTip = name, Cursor = Cursors.Hand, Tag = hex,
                Template = SwatchTemplate(sel), Background = new SolidColorBrush(c),
            };
            b.Click += (s, _) => SetAccent((string)((Button)s).Tag);
            Swatches.Children.Add(b);
        }
    }

    static ControlTemplate SwatchTemplate(bool selected)
    {
        var t = new ControlTemplate(typeof(Button));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(20));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2.5 : 0));
        ring.SetResourceReference(Border.BorderBrushProperty, "Text");
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        dot.SetValue(FrameworkElement.MarginProperty, new Thickness(selected ? 5 : 3));
        dot.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        grid.AppendChild(ring);
        grid.AppendChild(dot);
        t.VisualTree = grid;
        return t;
    }

    string AnimText() => Design.IsCumbre(S)
        ? "Tema Cumbre: al abrir, la ventana se asienta con un leve zoom; al cerrar, se aleja y se desvanece; al minimizar, efecto genio: se estrecha por abajo y se desliza dentro del dock (y vuelve al restaurar)."
        : Design.IsIsla(S)
        ? "Tema Isla: al abrir, la ventana sale de la isla negra y se estira hasta su lugar con un rebote suave; al cerrar, se encoge y vuelve a la isla; al minimizar y restaurar, viaja al dock como una píldora."
        : Design.IsMecha(S)
        ? "Tema Neo Mecha: al abrir, un tajo ámbar cruza la ventana en diagonal con líneas de velocidad y la viñeta entra de golpe con su sombra ámbar; al cerrar, la ventana se parte por la diagonal y las mitades salen despedidas; al minimizar y restaurar, viaja al dock dejando líneas de velocidad."
        : Design.IsNexus(S)
        ? "Tema Cyan Nexus: al abrir, un marco biselado de línea fina aparece con marcas cian en las esquinas y un barrido de luz recorre la ventana de arriba abajo; al cerrar, el marco se contrae y se apaga; al minimizar y restaurar, viaja al dock y vuelve, sin rebotes."
        : Design.IsHud(S)
        ? "Tema Neo Fluent: al abrir, la ventana sube y se asienta con un leve zoom mientras una luz ambiental azul y violeta se desvanece; al cerrar, baja y se disuelve; al minimizar y restaurar, viaja al dock y vuelve."
        : "Tema Azura: al abrir, un aro de cristal luminoso se expande con un brillo; al cerrar, se encoge y se desvanece; al minimizar y restaurar, vuela al dock y vuelve.";

    void AnimOn_Click(object sender, RoutedEventArgs e)
    {
        S.WindowAnimations = AnimOn.IsChecked == true;
        Save();
        _app.ApplyWindowAnimations();
    }

    void ReloadAll() { _loading = true; LoadValues(); _loading = false; }

    /// <summary>Quita el tema por completo y deja Windows como estaba (General).</summary>
    async Task RunRestore(TextBlock status)
    {
        RestoreBtn.IsEnabled = false;
        status.Visibility = Visibility.Visible;
        status.Text = "Quitando el tema y dejando Windows como estaba…";
        string msg;
        try { msg = await _app.RestoreWindows(); }
        catch (Exception ex) { msg = "No se pudo restaurar todo: " + ex.Message; }
        ReloadAll();
        status.Visibility = Visibility.Visible;
        status.Text = msg + " Para volver a aplicarlo, elige un tema en Temas.";
        RestoreBtn.IsEnabled = true;
    }

    void OpenWinPersonalization_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:personalization") { UseShellExecute = true }); } catch { }
    }

    /// <summary>En "Windows original": se ocultan los ajustes de tema de Azura y se avisa en Fondos y Cursores.</summary>
    void UpdateWindowsModeUi()
    {
        bool win = !S.ThemeActive;
        AzuraLook.Visibility = win ? Visibility.Collapsed : Visibility.Visible;
        WindowsInfo.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
        ReapplyBtn.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
        foreach (var page in new[] { PageFondos, PageCursores })
        {
            var banner = page.Children.OfType<Border>().FirstOrDefault(b => Equals(b.Tag, "win-banner"));
            if (banner == null)
            {
                var text = new TextBlock { Style = (Style)FindResource("Sub"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                    Text = "El tema de Azura está quitado y Windows está como antes. Aplica el tema para usar esto." };
                var btn = new Button { Style = (Style)FindResource("AccentBtn"), Content = "Aplicar el tema", VerticalAlignment = VerticalAlignment.Center };
                btn.Click += async (_, _) => { btn.IsEnabled = false; await _app.ApplyTheme(S.Design); ReloadAll(); btn.IsEnabled = true; };
                DockPanel.SetDock(btn, System.Windows.Controls.Dock.Right);
                banner = new Border { Style = (Style)FindResource("Card"), Tag = "win-banner", Margin = new Thickness(0, 18, 0, 4), Child = new DockPanel { Children = { btn, text } } };
                page.Children.Insert(2, banner);
            }
            banner.Visibility = win ? Visibility.Visible : Visibility.Collapsed;
            foreach (var child in page.Children.OfType<FrameworkElement>().Skip(3))
            {
                child.IsEnabled = !win;
                child.Opacity = win ? 0.45 : 1;
            }
        }
    }


    void IconApps_Click(object sender, RoutedEventArgs e)
    {
        S.IconPackApps = IconApps.IsChecked == true;
        Save();
        _app.RefreshAppIcons();
    }

    /// <summary>Un solo interruptor: carpetas personales (sin permisos) y todas las carpetas y unidades (administrador, una vez).</summary>
    /// <summary>Un solo interruptor: carpetas personales (sin permisos) y todas las carpetas y unidades (administrador, una vez).</summary>
    async void IconExplorer_Click(object sender, RoutedEventArgs e)
    {
        bool on = IconExplorer.IsChecked == true;
        IconExplorer.IsEnabled = false;
        ShowIconStatus(on ? "Aplicando los íconos… Windows pedirá permiso de administrador para todas las carpetas." : "Devolviendo los íconos de Windows…");
        var r = await _app.SetThemePart(S.Design, ThemePart.IconosExplorador, on);
        IconExplorer.IsEnabled = true;
        IconSystem.IsChecked = S.IconPackSystem;
        ShowIconStatus(r.Status == PartStatus.Listo ? r.Message + ". Pulsa «Reiniciar el Explorador» para verlos ya en todas partes." : r.Message + ".");
        BuildThemes();
    }

    async void IconSystem_Click(object sender, RoutedEventArgs e)
    {
        bool on = IconSystem.IsChecked == true;
        IconSystem.IsEnabled = false;
        ShowIconStatus("Esperando el permiso de administrador…");
        bool ok = await Task.Run(() => ExplorerIcons.RunElevated(on, S));
        IconSystem.IsEnabled = true;
        if (!ok)
        {
            IconSystem.IsChecked = !on; // sin permiso: nada cambió
            ShowIconStatus("No se aplicó: el permiso de administrador no se concedió.");
            return;
        }
        S.IconPackSystem = on;
        Save();
        ShowIconStatus(on ? "Listo: todas las carpetas y unidades usan los íconos de Azura. Las ventanas ya abiertas se actualizan al volver a abrirlas."
                          : "Listo: carpetas y unidades con los íconos de Windows.");
    }

    void ShowIconStatus(string text)
    {
        IconStatus.Text = text;
        IconStatusRow.Visibility = Visibility.Visible;
    }

    void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        ShowIconStatus("Reiniciando el Explorador…");
        Task.Run(ExplorerIcons.RestartExplorerClean).ContinueWith(_ => Dispatcher.Invoke(() => ShowIconStatus("Explorador reiniciado con los íconos nuevos.")));
    }

    void SetAccent(string hex)
    {
        var c = ThemeService.ParseColor(hex);
        S.Accent = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        AccentHex.Text = S.Accent;
        Save();
        ThemeService.SetAccent(c, false);
        if (_app.Effects.Running) _app.Effects.ApplyToAll();
        _app.ApplyAccentFrame();
        _app.UpdateUiAccent();
        if (Design.IsHud(S) || Design.IsIsla(S) || Design.IsCumbre(S)) _app.ApplyDesign(); // HUD (líneas) e Isla (carpetas) usan el color de énfasis
        BuildSwatches();
    }

    void AccentHex_Click(object sender, RoutedEventArgs e)
    {
        var t = AccentHex.Text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        SetAccent(t);
    }

    void SysTransparency_Click(object sender, RoutedEventArgs e)
    {
        S.SystemTransparency = SysTransparency.IsChecked == true;
        Save();
        ThemeService.SetSystemTransparency(S.SystemTransparency);
        GlassLevelCard.IsEnabled = S.SystemTransparency;
        GlassLevelCard.Opacity = S.SystemTransparency ? 1 : 0.5;
        _app.ApplyGlassAll();
    }

    void GlassLevel_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.GlassLevel = Enum.Parse<GlassLevel>((string)((FrameworkElement)sender).Tag);
        Save();
        _app.ApplyGlassAll();
    }

    void TitleAccent_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.TitleAccentStyle = Enum.Parse<TitleAccent>((string)((FrameworkElement)sender).Tag);
        Save();
        _app.Effects.Refresh(S); // arranca o detiene el motor según haga falta y aplica a todas las ventanas
        _app.ApplyAccentFrame();
    }

    // ---------------------------------------------------------------- efectos visuales
    readonly Dictionary<string, CheckBox> _fxSwitches = new();
    bool _fxUpdating, _fxCustomView;

    void UpdateVisualFxText()
    {
        if (FxList.Children.Count == 0) BuildFxList();
        _fxUpdating = true;
        foreach (var fx in VisualEffects.All) _fxSwitches[fx.Id].IsChecked = fx.Get();
        var preset = _fxCustomView ? FxPreset.Personalizado : VisualEffects.Current();
        FxBest.IsChecked = preset == FxPreset.MejorApariencia;
        FxBalanced.IsChecked = preset == FxPreset.Equilibrado;
        FxPerf.IsChecked = preset == FxPreset.Rendimiento;
        FxCustom.IsChecked = preset == FxPreset.Personalizado;
        _fxUpdating = false;
        int on = VisualEffects.All.Count(f => _fxSwitches[f.Id].IsChecked == true);
        VisualFxText.Text = preset switch
        {
            FxPreset.MejorApariencia => $"Todos los efectos activos ({on} de {VisualEffects.All.Length}). Recomendado para Azura.",
            FxPreset.Equilibrado => $"Lo que más se nota, sin detalles menores ({on} de {VisualEffects.All.Length}).",
            FxPreset.Rendimiento => "⚠ Casi todo apagado: Windows se verá plano y sin sombras. Útil solo en equipos muy lentos.",
            _ => S.FxCustom == null
                ? "Activa o desactiva los efectos de abajo: tu combinación quedará guardada en este botón."
                : $"Tu combinación: {on} de {VisualEffects.All.Length} efectos activos. Se recupera al pulsar Personalizado.",
        };
    }

    void BuildFxList()
    {
        bool first = true;
        foreach (var fx in VisualEffects.All)
        {
            if (!first)
                FxList.Children.Add(new Border { Height = 1, Margin = new Thickness(52, 0, 8, 0), Background = (Brush)FindResource("CardBorder") });
            first = false;

            var icon = new ThemeIcon(fx.Glyph, 34) { Margin = new Thickness(0, 0, 14, 0) };

            var sw = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center, Tag = fx };
            sw.Click += FxSwitch_Click;
            _fxSwitches[fx.Id] = sw;

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = fx.Title, FontSize = 14, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = fx.Description, Style = (Style)FindResource("Sub") });

            var row = new DockPanel { Margin = new Thickness(8, 10, 8, 10), LastChildFill = true };
            DockPanel.SetDock(sw, Dock.Right);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(sw);
            row.Children.Add(icon);
            row.Children.Add(text);
            FxList.Children.Add(row);
        }
    }

    void FxSwitch_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        ((VisualEffect)cb.Tag).Set(cb.IsChecked == true);
        VisualEffects.SaveMode();
        // cada cambio a mano se guarda como "tu combinación"
        S.FxCustom = VisualEffects.All.ToDictionary(f => f.Id, f => _fxSwitches[f.Id].IsChecked == true);
        Save();
        _fxCustomView = true;
        UpdateVisualFxText();
    }

    void FxPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_fxUpdating || _loading) return;
        var preset = Enum.Parse<FxPreset>((string)((FrameworkElement)sender).Tag);
        _fxCustomView = preset == FxPreset.Personalizado;
        if (_fxCustomView)
        {
            if (S.FxCustom != null) VisualEffects.ApplyCustom(S.FxCustom);
        }
        else VisualEffects.ApplyPreset(preset);
        UpdateVisualFxText();
    }
    // ================================================================ ventanas
    void UpdateFxUi()
    {
        FxPanel.IsEnabled = S.WindowEffects;
        FxPanel.Opacity = S.WindowEffects ? 1 : 0.5;
        ActiveLbl.Text = $"{S.ActiveOpacity} %";
        InactiveLbl.Text = $"{S.InactiveOpacity} %";
        FxStatus.Text = S.WindowEffects
            ? $"Activo · {_app.Effects.TrackedCount} ventanas con efectos"
            : "Desactivado: las ventanas se ven como en Windows normal.";
    }

    static string LookText(WindowLook l) => l switch
    {
        WindowLook.Glass => "Vidrio acrílico en las barras de título, ventanas translúcidas (las de segundo plano mucho más), filo de luz en el borde y botones circulares de cristal.",
        WindowLook.Mac => "Barra de título unificada en grafito, borde fino, esquinas redondeadas, títulos atenuados en segundo plano y botones semáforo que muestran su símbolo al pasar el ratón.",
        _ => "Tus propios ajustes de abajo, con los botones que elijas. Si cambias cualquiera de ellos, el estilo pasa a Personalizado.",
    };

    void SetCaptionRadios()
    {
        CapNativos.IsChecked = S.CaptionButtons == CaptionStyle.Nativos;
        CapAzura.IsChecked = S.CaptionButtons == CaptionStyle.Azura;
        CapCristal.IsChecked = S.CaptionButtons == CaptionStyle.Cristal;
        CapSemaforo.IsChecked = S.CaptionButtons == CaptionStyle.Semaforo;
        CapHud.IsChecked = S.CaptionButtons == CaptionStyle.Hud;
        CapPatch.IsChecked = S.CaptionPatchApps;
    }

    void CapPatch_Click(object sender, RoutedEventArgs e)
    {
        S.CaptionPatchApps = CapPatch.IsChecked == true;
        Save();
        _app.RebuildCaptionButtons();
    }

    void CaptionStyle_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.CaptionButtons = Enum.Parse<CaptionStyle>((string)((FrameworkElement)sender).Tag);
        MarkCustomLook();
        Save();
        _app.ApplyCaptionButtons();
    }

    void Look_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var look = Enum.Parse<WindowLook>((string)((FrameworkElement)sender).Tag);
        S.WindowLook = look;
        switch (look)
        {
            case WindowLook.Glass:
                S.WindowEffects = true; S.Backdrop = Backdrop.Acrylic; S.GlassWholeWindow = false;
                S.ActiveOpacity = 90; S.InactiveOpacity = 72; S.RoundCorners = true; S.TitleBarsFollowMode = true;
                S.CaptionButtons = CaptionStyle.Cristal;
                break;
            case WindowLook.Mac:
                S.WindowEffects = true; S.Backdrop = Backdrop.MicaAlt; S.GlassWholeWindow = false;
                S.ActiveOpacity = 100; S.InactiveOpacity = 96; S.RoundCorners = true; S.TitleBarsFollowMode = true;
                S.CaptionButtons = CaptionStyle.Semaforo;
                break;
            default:
                S.CaptionButtons = CaptionStyle.Azura; // diseño propio; en "Botones de ventana" se puede volver a los de Windows
                break;
        }
        Save();
        // reflejar el preajuste en los controles de abajo sin que cuenten como cambio manual
        _loading = true;
        FxOn.IsChecked = S.WindowEffects;
        BdNone.IsChecked = S.Backdrop == Backdrop.Ninguno;
        BdMica.IsChecked = S.Backdrop == Backdrop.Mica;
        BdMicaAlt.IsChecked = S.Backdrop == Backdrop.MicaAlt;
        BdAcrylic.IsChecked = S.Backdrop == Backdrop.Acrylic;
        GlassAll.IsChecked = S.GlassWholeWindow;
        ActiveOp.Value = S.ActiveOpacity;
        InactiveOp.Value = S.InactiveOpacity;
        TitleFollow.IsChecked = S.TitleBarsFollowMode;
        Corners.IsChecked = S.RoundCorners;
        SetCaptionRadios();
        _loading = false;
        LookDesc.Text = LookText(look);
        UpdateFxUi();
        _app.Effects.Refresh(S);
        _app.ApplyCaptionButtons();
    }

    /// <summary>Un ajuste manual de abajo convierte el estilo en Personalizado.</summary>
    void MarkCustomLook()
    {
        if (S.WindowLook == WindowLook.Personalizado) return;
        S.WindowLook = WindowLook.Personalizado;
        _loading = true;
        LookCustom.IsChecked = true;
        _loading = false;
        LookDesc.Text = LookText(S.WindowLook);
    }

    void Fx_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender != FxOn) MarkCustomLook();
        S.WindowEffects = FxOn.IsChecked == true;
        S.Backdrop = BdMica.IsChecked == true ? Backdrop.Mica : BdMicaAlt.IsChecked == true ? Backdrop.MicaAlt
                   : BdAcrylic.IsChecked == true ? Backdrop.Acrylic : Backdrop.Ninguno;
        S.GlassWholeWindow = GlassAll.IsChecked == true;
        S.TitleBarsFollowMode = TitleFollow.IsChecked == true;
        S.RoundCorners = Corners.IsChecked == true;
        Save();
        _app.Effects.Refresh(S);
        _app.ApplyCaptionButtons();
        UpdateFxUi();
    }

    void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        MarkCustomLook();
        S.ActiveOpacity = (int)ActiveOp.Value;
        S.InactiveOpacity = (int)InactiveOp.Value;
        UpdateFxUi();
        _debounce?.Stop();
        _debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) => { _debounce!.Stop(); Save(); _app.Effects.Refresh(S); };
        _debounce.Start();
    }
    System.Windows.Threading.DispatcherTimer? _debounce;

    void Rule_Changed(object sender, RoutedEventArgs e)
    {
        RulesList.Items.Refresh();
        Save();
        _app.Effects.Refresh(S);
    }

    void RuleDelete_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not AppRule r) return;
        S.Rules.Remove(r);
        _rules.Remove(r);
        Save();
        _app.Effects.ApplyToAll();
        RefreshOpenApps();
    }

    void RefreshApps_Click(object sender, RoutedEventArgs e) => RefreshOpenApps();

    void RefreshOpenApps()
    {
        OpenApps.Children.Clear();
        foreach (var name in _app.Effects.OpenAppNames())
        {
            if (S.Rules.Any(r => string.Equals(r.Process, name, StringComparison.OrdinalIgnoreCase))) continue;
            var b = new Button { Style = (Style)FindResource("Chip"), Content = "+ " + name, Tag = name };
            b.Click += (s, _) =>
            {
                var r = new AppRule { Process = (string)((Button)s).Tag, Opacity = 90 };
                S.Rules.Add(r);
                _rules.Add(r);
                Save();
                _app.Effects.Refresh(S);
                RefreshOpenApps();
            };
            OpenApps.Children.Add(b);
        }
        UpdateFxUi();
    }

    // ================================================================ fondos
    void LoadWallpaperValues()
    {
        WkImage.IsChecked = S.WallpaperKind == WallpaperKind.Imagen;
        WkSlides.IsChecked = S.WallpaperKind == WallpaperKind.Presentacion;
        WkVideo.IsChecked = S.WallpaperKind == WallpaperKind.Video;
        foreach (RadioButton rb in IntervalButtons.Children)
            rb.IsChecked = (string)rb.Tag == S.SlideshowMinutes.ToString();
        SrcMine.IsChecked = S.SlideshowSource == SlideSource.MisImagenes;
        SrcAzura.IsChecked = S.SlideshowSource == SlideSource.Azura;
        SrcAll.IsChecked = S.SlideshowSource == SlideSource.Todas;
        Shuffle.IsChecked = S.SlideshowShuffle;
        VidCovered.IsChecked = S.VideoPauseWhenCovered;
        VidBattery.IsChecked = S.VideoPauseOnBattery;
        VidSound.IsChecked = S.VideoSound;
        WpFollow.IsChecked = S.WallpaperFollowsMode;
        UpdateWallPanels();
    }

    void UpdateWallPanels()
    {
        SlidesPanel.Visibility = S.WallpaperKind == WallpaperKind.Presentacion ? Visibility.Visible : Visibility.Collapsed;
        VideoPanel.Visibility = S.WallpaperKind == WallpaperKind.Video ? Visibility.Visible : Visibility.Collapsed;
        FollowCard.Visibility = S.WallpaperKind == WallpaperKind.Imagen ? Visibility.Visible : Visibility.Collapsed;

        int n = _app.Wallpapers.SlideCandidates(S.IsDarkNow()).Count;
        SlideInfo.Text = S.SlideshowSource == SlideSource.MisImagenes && n == 0
            ? "No tienes imágenes propias: se usarán las de Azura. Agrega las tuyas abajo."
            : $"{n} imágenes en la presentación" + (_app.Wallpapers.CurrentSlide != null ? $" · ahora: {Path.GetFileNameWithoutExtension(_app.Wallpapers.CurrentSlide)}" : "");

        VideoName.Text = S.VideoPath != null ? Path.GetFileName(S.VideoPath) : "Ningún video elegido";
        VideoState.Text = S.VideoPath == null ? "Elige un video para usarlo como fondo."
            : !File.Exists(S.VideoPath) ? "⚠ El archivo ya no existe."
            : _app.Wallpapers.VideoRunning ? "▶ Reproduciéndose en el escritorio" : "Detenido";
        RecentVideos.Children.Clear();
        var options = Assets.AzuraVideos().Concat(S.RecentVideos.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase)
                            .Where(v => !string.Equals(v, S.VideoPath, StringComparison.OrdinalIgnoreCase)).Take(8);
        foreach (var v in options)
        {
            var b = new Button { Style = (Style)FindResource("Chip"), Content = "▶ " + Path.GetFileNameWithoutExtension(v).Replace('-', ' '), Tag = v, ToolTip = v };
            b.Click += (s, _) => SetVideo((string)((Button)s).Tag);
            RecentVideos.Children.Add(b);
        }
    }

    void ApplyWallpaper()
    {
        S.ThemeWallpaper = true;
        Save();
        _app.Wallpapers.Apply(S, S.IsDarkNow());
        UpdateWallPanels();
    }

    void WallKind_Click(object sender, RoutedEventArgs e)
    {
        S.WallpaperKind = WkSlides.IsChecked == true ? WallpaperKind.Presentacion
                        : WkVideo.IsChecked == true ? WallpaperKind.Video : WallpaperKind.Imagen;
        if (S.WallpaperKind == WallpaperKind.Video && (S.VideoPath == null || !File.Exists(S.VideoPath)))
        {
            var builtIn = Assets.AzuraVideos().FirstOrDefault();
            if (builtIn != null) SetVideo(builtIn); else { UpdateWallPanels(); PickVideo_Click(sender, e); }
            return;
        }
        ApplyWallpaper();
    }

    void Interval_Click(object sender, RoutedEventArgs e)
    {
        S.SlideshowMinutes = int.Parse((string)((RadioButton)sender).Tag);
        ApplyWallpaper();
    }

    void Source_Click(object sender, RoutedEventArgs e)
    {
        S.SlideshowSource = SrcAzura.IsChecked == true ? SlideSource.Azura : SrcAll.IsChecked == true ? SlideSource.Todas : SlideSource.MisImagenes;
        ApplyWallpaper();
    }

    void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        S.SlideshowShuffle = Shuffle.IsChecked == true;
        ApplyWallpaper();
    }

    void NextSlide_Click(object sender, RoutedEventArgs e)
    {
        _app.Wallpapers.NextSlide();
        UpdateWallPanels();
    }

    // ---- video
    void PickVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Elegir video para el fondo",
            Filter = "Videos|" + string.Join(";", Assets.VideoExt.Select(x => "*" + x)) + "|Todos los archivos|*.*",
        };
        if (dlg.ShowDialog(this) == true) SetVideo(dlg.FileName);
        else if (S.VideoPath == null) { S.WallpaperKind = WallpaperKind.Imagen; _loading = true; LoadWallpaperValues(); _loading = false; }
    }

    void SetVideo(string path)
    {
        S.VideoPath = path;
        S.RecentVideos.Remove(path);
        S.RecentVideos.Insert(0, path);
        if (S.RecentVideos.Count > 10) S.RecentVideos.RemoveRange(10, S.RecentVideos.Count - 10);
        S.WallpaperKind = WallpaperKind.Video;
        WkVideo.IsChecked = true;
        _app.Wallpapers.StopVideo(restoreStatic: false); // reiniciar con el video nuevo
        ApplyWallpaper();
    }

    void VideoOpt_Click(object sender, RoutedEventArgs e)
    {
        S.VideoPauseWhenCovered = VidCovered.IsChecked == true;
        S.VideoPauseOnBattery = VidBattery.IsChecked == true;
        S.VideoSound = VidSound.IsChecked == true;
        if (S.WallpaperKind == WallpaperKind.Video) _app.Wallpapers.StopVideo(restoreStatic: false);
        ApplyWallpaper();
    }

    // ---- imágenes
    void BuildWallGrid()
    {
        MineGrid.Children.Clear();
        WallGrid.Children.Clear();
        var mine = Assets.UserImages(S).ToList();
        MineEmpty.Visibility = mine.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var path in mine) MineGrid.Children.Add(WallCard(path, deletable: true));
        foreach (var path in Assets.AzuraWallpapers()) WallGrid.Children.Add(WallCard(path, deletable: false));
        UpdateWallPanels();
    }

    FrameworkElement WallCard(string path, bool deletable)
    {
        BitmapImage img;
        try
        {
            img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(path);
            img.DecodePixelWidth = 240; // miniatura: poca memoria
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
        }
        catch { return new Border(); } // imagen dañada o formato no soportado

        bool isDark = S.WallpaperKind == WallpaperKind.Imagen && string.Equals(path, S.WallpaperDark, StringComparison.OrdinalIgnoreCase);
        bool isLight = S.WallpaperKind == WallpaperKind.Imagen && string.Equals(path, S.WallpaperLight, StringComparison.OrdinalIgnoreCase);
        var overlay = new Grid();
        var badge = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6) };
        if (isDark) badge.Children.Add(Badge("🌙 Oscuro"));
        if (isLight) badge.Children.Add(Badge("☀️ Claro"));
        overlay.Children.Add(badge);
        if (deletable)
        {
            var del = new Button
            {
                Content = "\uE711", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 10, Padding = new Thickness(6),
                Style = (Style)FindResource("Btn"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6), ToolTip = Assets.IsUserCopy(path) ? "Quitar imagen" : "Quitar carpeta de la lista", Tag = path,
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x0A, 0x15, 0x30)), Foreground = Brushes.White,
            };
            del.Click += (s, ev) => { ev.Handled = true; RemoveImage((string)((Button)s).Tag); };
            overlay.Children.Add(del);
        }

        var card = new Border
        {
            Width = 240, Height = 135, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 12),
            Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill }, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(isDark || isLight ? 2.5 : 1), Tag = path,
            ToolTip = Path.GetFileNameWithoutExtension(path), Child = overlay,
        };
        card.SetResourceReference(Border.BorderBrushProperty, isDark || isLight ? "Accent" : "CardBorder");
        card.MouseLeftButtonUp += (s, _) => PickWallpaper((string)((Border)s).Tag, forOtherMode: false);
        card.MouseRightButtonUp += (s, _) => PickWallpaper((string)((Border)s).Tag, forOtherMode: true);
        return card;
    }

    static Border Badge(string text) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x0A, 0x15, 0x30)), CornerRadius = new CornerRadius(6),
        Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(0, 0, 4, 0),
        Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 11 },
    };

    void PickWallpaper(string path, bool forOtherMode)
    {
        // elegir una imagen pasa al modo "Imagen" (deja la presentación o el video)
        bool dark = S.IsDarkNow();
        bool target = forOtherMode ? !dark : dark;
        if (!S.WallpaperFollowsMode) { S.WallpaperDark = S.WallpaperLight = path; target = dark; }
        else if (target) S.WallpaperDark = path; else S.WallpaperLight = path;
        S.WallpaperKind = WallpaperKind.Imagen;
        _loading = true; LoadWallpaperValues(); _loading = false;
        S.ThemeWallpaper = true;
        Save();
        _app.Wallpapers.Apply(S, dark, modeChanged: target == dark);
        BuildWallGrid();
    }

    void RemoveImage(string path)
    {
        if (Assets.IsUserCopy(path)) { try { File.Delete(path); } catch { } }
        else
        {
            var folder = S.WallpaperFolders.FirstOrDefault(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));
            if (folder != null) S.WallpaperFolders.Remove(folder);
        }
        Save();
        BuildWallGrid();
    }

    void WpFollow_Click(object sender, RoutedEventArgs e)
    {
        S.WallpaperFollowsMode = WpFollow.IsChecked == true;
        Save();
    }

    void AddImages_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Agregar imágenes de fondo", Multiselect = true,
            Filter = "Imágenes|" + string.Join(";", Assets.ImageExt.Select(x => "*" + x)),
        };
        if (dlg.ShowDialog(this) != true) return;
        Assets.ImportImages(dlg.FileNames);
        BuildWallGrid();
        if (S.WallpaperKind == WallpaperKind.Presentacion) ApplyWallpaper();
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Carpeta con tus fondos (se usan sin copiarlos)" };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        if (!S.WallpaperFolders.Contains(dlg.SelectedPath)) S.WallpaperFolders.Add(dlg.SelectedPath);
        Save();
        BuildWallGrid();
        if (S.WallpaperKind == WallpaperKind.Presentacion) ApplyWallpaper();
    }

    void OpenMine_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Assets.UserWallpapers);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Assets.UserWallpapers}\"") { UseShellExecute = true });
    }
    // ================================================================ cursores
    static readonly (CursorScheme Scheme, string Name, string Desc, string? Preview)[] CursorPackList =
    {
        (CursorScheme.SegunModo, "Según el modo", "Azura Oscuro de noche y Azura Claro de día.", "Oscuro"),
        (CursorScheme.AzuraOscuro, "Azura Oscuro", "Azul marino con borde blanco.", "Oscuro"),
        (CursorScheme.AzuraClaro, "Azura Claro", "Blanco con borde azul.", "Claro"),
        (CursorScheme.Neon, "Neón", "Trazos de luz cian, retícula y espera hexagonal.", "Neon"),
        (CursorScheme.Aurora, "Aurora", "Formas suaves y redondeadas, órbita de puntos violeta y turquesa.", "Aurora"),
        (CursorScheme.Cristal, "Cristal", "Minimalista: vidrio translúcido, trazos finos y flecha recortada.", "Cristal"),
        (CursorScheme.Grafito, "Grafito", "Retro pixel-art con reloj de arena animado.", "Grafito"),
        (CursorScheme.Coral, "Coral", "Caricatura: formas gruesas, contorno marcado y molinete.", "Coral"),
        (CursorScheme.Cumbre, "Cumbre", "Estilo de escritorio Mac: flecha negra con borde blanco, mano blanca y anillo azul.", "Cumbre"),
        (CursorScheme.Nexus, "Cyan Nexus", "Dardo angular de pizarra con contorno hielo y filete cian.", "Nexus"),
        (CursorScheme.Mecha, "Neo Mecha", "Tajo ámbar con contorno de tinta grueso, sombra dura y filo blanco.", "Mecha"),
        (CursorScheme.Windows, "Windows", "Los cursores originales del sistema.", null),
    };

    void BuildCursorPacks()
    {
        CursorPacks.Children.Clear();
        foreach (var (scheme, name, desc, preview) in CursorPackList)
        {
            bool sel = S.Cursors == scheme;
            FrameworkElement art = preview != null
                ? new Image { Source = new BitmapImage(new Uri($"pack://application:,,,/Assets/Cursores/{preview}.png")), Height = 34, Stretch = Stretch.Uniform }
                : new TextBlock { Text = "\uE8B0", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 26, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
            var stage = new Border
            {
                Height = 62, CornerRadius = new CornerRadius(8), Child = art, Padding = new Thickness(10, 0, 10, 0),
                // fondo medio para que se vean tanto los cursores claros como los oscuros
                Background = new LinearGradientBrush(Color.FromRgb(0x2B, 0x4C, 0x86), Color.FromRgb(0x5B, 0x7F, 0xB8), 0),
            };
            var title = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 9, 0, 0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var sub = new TextBlock { Text = desc, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 0) };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
            var card = new PackCard
            {
                Width = 214, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(10), CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(sel ? 2 : 1), Cursor = Cursors.Hand, Tag = scheme,
                Child = new StackPanel { Children = { stage, title, sub } },
            };
            card.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            card.SetResourceReference(Border.BorderBrushProperty, sel ? "Accent" : "CardBorder");
            AutomationProperties.SetAutomationId(card, "Cur" + scheme);
            AutomationProperties.SetName(card, name);
            card.MouseLeftButtonUp += (s, _) => PickCursors((CursorScheme)((Border)s).Tag);
            card.Focusable = true;
            card.KeyDown += (s, ev) => { if (ev.Key is Key.Enter or Key.Space) { ev.Handled = true; PickCursors((CursorScheme)((Border)s).Tag); } };
            CursorPacks.Children.Add(card);
        }
    }

    /// <summary>Tarjeta visible para lectores de pantalla y la automatización (un Border normal no lo es).</summary>
    sealed class PackCard : Border
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
            new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
    }

    void PickCursors(CursorScheme scheme)
    {
        S.Cursors = scheme;
        S.ThemeCursors = true;
        Save();
        ThemeService.ApplyCursorsFor(S, S.IsDarkNow());
        BuildCursorPacks();
        (CursorPacks.Children.OfType<Border>().FirstOrDefault(b => (CursorScheme)b.Tag == scheme))?.Focus();
    }

    // ================================================================ dock
    void LoadDockValues()
    {
        DockOn.IsChecked = S.DockEnabled;
        DockSize.Value = S.DockIconSize;
        DockMag.IsChecked = S.DockMagnify;
        DockMagPct.Value = S.DockMagnifyPercent;
        DockRunning.IsChecked = S.DockShowRunning;
        DockSystem.IsChecked = S.DockShowSystem;
        DockReserve.IsChecked = S.DockReserveSpace;
        DockFull.IsChecked = S.DockHideOnFullscreen;
        DockAuto.IsChecked = S.DockAutoHide;
        DockDelay.Value = S.DockAutoHideDelay;
        UpdateDockUi();
    }

    void UpdateDockUi()
    {
        DockPanelOpts.Opacity = S.DockEnabled ? 1 : 0.5;
        DockSizeLbl.Text = $"{S.DockIconSize} px";
        DockMagLbl.Text = $"{S.DockMagnifyPercent} %";
        DockMagPct.IsEnabled = S.DockMagnify;
        DockDelayLbl.Text = S.DockAutoHideDelay < 1000 ? $"{S.DockAutoHideDelay} ms" : $"{S.DockAutoHideDelay / 1000.0:0.#} s";
        DockAutoOpts.Visibility = S.DockAutoHide ? Visibility.Visible : Visibility.Collapsed;
        // con ocultación automática no se reserva espacio (las ventanas maximizadas usan toda la pantalla)
        DockReserveRow.IsEnabled = !S.DockAutoHide;
        DockReserveRow.Opacity = S.DockAutoHide ? 0.45 : 1;
    }

    void DockOn_Click(object sender, RoutedEventArgs e)
    {
        S.DockEnabled = DockOn.IsChecked == true;
        Save();
        if (S.DockEnabled) _app.StartDock(); else _app.Dock.Stop();
        _app.ForEachTopBar(b => b.UpdateOptions());
        UpdateDockUi();
    }

    void DockOpt_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.DockMagnify = DockMag.IsChecked == true;
        S.DockShowRunning = DockRunning.IsChecked == true;
        S.DockShowSystem = DockSystem.IsChecked == true;
        S.DockReserveSpace = DockReserve.IsChecked == true;
        S.DockHideOnFullscreen = DockFull.IsChecked == true;
        S.DockAutoHide = DockAuto.IsChecked == true;
        Save();
        _app.Dock.Refresh();
        UpdateDockUi();
    }

    void DockSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        S.DockIconSize = (int)DockSize.Value;
        S.DockMagnifyPercent = (int)DockMagPct.Value;
        S.DockAutoHideDelay = (int)DockDelay.Value;
        UpdateDockUi();
        _dockDebounce?.Stop();
        _dockDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _dockDebounce.Tick += (_, _) => { _dockDebounce!.Stop(); Save(); _app.Dock.Refresh(); };
        _dockDebounce.Start();
    }
    System.Windows.Threading.DispatcherTimer? _dockDebounce;

    // ================================================================ inicio
    void LoadStartValues()
    {
        StartOn.IsChecked = S.StartEnabled;
        StartKey.IsChecked = S.StartWinKey;
        StartKey.IsEnabled = S.StartEnabled;
        StartPinsInfo.Text = S.StartPinsInit ? $"{S.StartPinned.Count} apps fijadas" : "Se eligen al abrir el Inicio por primera vez";
    }

    void StartOpt_Click(object sender, RoutedEventArgs e)
    {
        S.StartEnabled = StartOn.IsChecked == true;
        S.StartWinKey = StartKey.IsChecked == true;
        Save();
        _app.ApplyStartSettings();
        LoadStartValues();
        LoadBarValues();
    }

    void StartResetPins_Click(object sender, RoutedEventArgs e)
    {
        S.StartPinned.Clear();
        S.StartPinsInit = false;
        Save();
        LoadStartValues();
        LoadBarValues();
    }

    void StartOpen_Click(object sender, RoutedEventArgs e) => _app.ToggleStart();

    // ================================================================ barra superior
    void LoadBarValues()
    {
        BarOn.IsChecked = S.TopBarEnabled;
        BarTitle.IsChecked = S.TopBarShowTitle;
        BarDate.IsChecked = S.TopBarShowDate;
        BarAi.IsChecked = S.TopBarShowAi;
        BarIsland.IsChecked = S.IslandEnabled;
        BarIslandRow.Visibility = Visibility.Visible;
        BarBattery.IsChecked = S.TopBarShowBatteryPercent;
        BarFull.IsChecked = S.TopBarHideOnFullscreen;
        IslMedia.IsChecked = S.IslandMedia;
        IslBattery.IsChecked = S.IslandBattery;
        IslVolume.IsChecked = S.IslandVolume;
        IslNetwork.IsChecked = S.IslandNetwork;
        IslDevices.IsChecked = S.IslandDevices;
        IslNotes.IsChecked = S.IslandNotifications;
        IslDownloads.IsChecked = S.IslandDownloads;
        IslFeat.IsEnabled = S.IslandEnabled;
        IslFeat.Opacity = IslFeatTitle.Opacity = S.IslandEnabled ? 1 : 0.5;
        BarOpts.Opacity = S.TopBarEnabled ? 1 : 0.5;
    }

    void BarOpt_Click(object sender, RoutedEventArgs e)
    {
        bool wasOn = S.TopBarEnabled;
        S.TopBarEnabled = BarOn.IsChecked == true;
        S.TopBarShowTitle = BarTitle.IsChecked == true;
        S.TopBarShowDate = BarDate.IsChecked == true;
        S.TopBarShowAi = BarAi.IsChecked == true;
        if (S.TopBarShowAi && S.TopBarEnabled) AiUsage.Start(Dispatcher);
        S.TopBarShowBatteryPercent = BarBattery.IsChecked == true;
        S.TopBarHideOnFullscreen = BarFull.IsChecked == true;
        S.IslandEnabled = BarIsland.IsChecked == true;
        Save();
        _app.ApplyIsland();
        if (S.TopBarEnabled && !wasOn) _app.StartTopBar();
        else if (!S.TopBarEnabled && wasOn) _app.StopTopBar();
        else _app.ForEachTopBar(b => b.UpdateOptions());
        if (S.TopBarEnabled != wasOn) _app.Dock.Refresh();
        LoadBarValues();
    }

    /// <summary>Funciones de la isla: cada una se enciende o apaga por separado (sus fuentes se vuelven a crear al momento).</summary>
    void IslFeat_Click(object sender, RoutedEventArgs e)
    {
        S.IslandMedia = IslMedia.IsChecked == true;
        S.IslandBattery = IslBattery.IsChecked == true;
        S.IslandVolume = IslVolume.IsChecked == true;
        S.IslandNetwork = IslNetwork.IsChecked == true;
        S.IslandDevices = IslDevices.IsChecked == true;
        S.IslandNotifications = IslNotes.IsChecked == true;
        S.IslandDownloads = IslDownloads.IsChecked == true;
        Save();
        _app.ReloadIslandSources();
    }

    // ================================================================ sonidos y bloqueo
    void LoadSoundValues()
    {
        bool was = _loading; _loading = true;
        string pack = SoundScheme.PackFor(S);
        SndOn.IsChecked = S.ThemeSounds;
        LockOn.IsChecked = S.ThemeLockScreen;
        SndDesc.Text = pack == "Cumbre"
            ? "Paquete «Cumbre» (tema actual): tonos cálidos de vidrio, madera y burbujas, suaves como en un Mac. Sonidos originales de Azura."
            : "Paquete «Azura» (tema actual): tonos cristalinos y digitales. Con el tema Cumbre se usa el paquete «Cumbre». Sonidos originales de Azura.";
        LockStatus.Text = S.LockAppliedImage != null && S.ThemeActive && S.ThemeLockScreen ? "Imagen actual: " + Path.GetFileNameWithoutExtension(S.LockAppliedImage) : "";
        SndList.Children.Clear();
        foreach (var (file, name) in SoundScheme.Catalog)
        {
            var b = new Button { Style = (Style)FindResource("Chip"), Margin = new Thickness(0, 0, 8, 8), Content = "\u25B6  " + name };
            b.Click += (_, _) => SoundScheme.Preview(SoundScheme.PackFor(S), file);
            SndList.Children.Add(b);
        }
        _loading = was;
    }

    void Sounds_Click(object sender, RoutedEventArgs e)
    {
        S.ThemeSounds = SndOn.IsChecked == true;
        Save();
        SoundScheme.Sync(S);
    }

    async void Lock_Click(object sender, RoutedEventArgs e)
    {
        S.ThemeLockScreen = LockOn.IsChecked == true;
        Save();
        LockStatus.Text = "Aplicando…";
        await LockScreenImage.Sync(S);
        LoadSoundValues();
    }

    // ================================================================ explorador
    void LoadExplorerValues()
    {
        bool was = _loading; _loading = true;
        QlOn.IsChecked = S.QuickLook;
        (S.ExplorerOpenAt switch { 1 => ExOpenPc, 2 => ExOpenHome, 3 => ExOpenDownloads, _ => ExOpenDefault }).IsChecked = true;
        ExHideGallery.IsChecked = S.ExplorerHideGallery;
        _loading = was;
    }

    void ExplorerOpt_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.QuickLook = QlOn.IsChecked == true;
        S.ExplorerOpenAt = ExOpenPc.IsChecked == true ? 1 : ExOpenHome.IsChecked == true ? 2 : ExOpenDownloads.IsChecked == true ? 3 : null;
        S.ExplorerHideGallery = ExHideGallery.IsChecked == true;
        Save();
        _app.ApplyExplorer();
    }

    void GoIcons_Click(object sender, RoutedEventArgs e) => NavApariencia.IsChecked = true;
    void GoThemes_Click(object sender, RoutedEventArgs e) => NavTemas.IsChecked = true;

    // ================================================================ widgets
    static readonly (WidgetKind Kind, string Name, string Desc, string Glyph)[] WidgetCatalog =
    {
        (WidgetKind.Reloj, "Reloj analógico", "Esfera con segundero y el día.", "\uE823"),
        (WidgetKind.RelojDigital, "Reloj digital", "Hora grande con segundos y la fecha.", "\uE916"),
        (WidgetKind.RelojProfundo, "Reloj ambiental", "Reloj de gran formato que flota sobre el fondo de pantalla y toma sus colores. Tamaño libre, transparencia, 12 o 24 horas, día y fecha (clic derecho).", "\uE916"),
        (WidgetKind.Calendario, "Calendario", "El mes actual con el día de hoy resaltado.", "\uE787"),
        (WidgetKind.Clima, "Clima", "Temperatura, sensación, humedad, viento, lluvia y pronóstico por horas y días.", "\uE753"),
        (WidgetKind.Sistema, "Monitor del sistema", "Uso de CPU, memoria y disco en tiempo real.", "\uE9D9"),
        (WidgetKind.Bateria, "Batería", "Carga, estado y tiempo restante.", "\uE83F"),
        (WidgetKind.Info, "Información del equipo", "Nombre, versión de Windows, procesador, memoria y tiempo encendido.", "\uE7F8"),
        (WidgetKind.Accesos, "Accesos rápidos", "Documentos, Descargas, Escritorio, Imágenes, Este equipo y Papelera.", "\uE8FC"),
    };

    internal void LoadWidgetValues()
    {
        bool was = _loading; _loading = true;
        WidgOn.IsChecked = S.WidgetsEnabled;
        WidgOpts.Opacity = S.WidgetsEnabled ? 1 : 0.5;
        WidgOpacity.Value = Math.Round(S.WidgetOpacity * 100);
        WidgLock.IsChecked = S.WidgetsLocked;
        WeatherCity.Text = S.WeatherCity ?? "";
        WeatherAuto.IsChecked = S.WeatherAuto;
        WidgSnap.IsChecked = S.WidgetsSnap;
        WeatherStatus.Text = WeatherSummary();
        WidgList.Children.Clear();
        bool first = true;
        foreach (var (kind, name, desc, glyph) in WidgetCatalog)
        {
            var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = S.Widgets.Any(w => w.Kind == kind), Tag = kind, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(sw, "Widg" + kind);
            AutomationProperties.SetName(sw, name);
            sw.Click += WidgKind_Click;
            DockPanel.SetDock(sw, System.Windows.Controls.Dock.Right);
            var icon = new ThemeIcon(glyph, 32) { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            var texts = new StackPanel { Children = { new TextBlock { Text = name, Style = (Style)FindResource("H2") }, new TextBlock { Text = desc, Style = (Style)FindResource("Sub"), TextWrapping = TextWrapping.Wrap } } };
            WidgList.Children.Add(new DockPanel { Margin = new Thickness(0, first ? 0 : 14, 0, 0), Children = { sw, icon, texts } });
            first = false;
        }
        _loading = was;
    }

    void WidgOn_Click(object sender, RoutedEventArgs e)
    {
        S.WidgetsEnabled = WidgOn.IsChecked == true;
        // al activarlos por primera vez, un conjunto inicial
        if (S.WidgetsEnabled && S.Widgets.Count == 0)
            foreach (var k in new[] { WidgetKind.Reloj, WidgetKind.Calendario, WidgetKind.Clima, WidgetKind.Sistema })
                S.Widgets.Add(new WidgetConfig { Kind = k });
        Save();
        _app.ApplyWidgets();
        LoadWidgetValues();
    }

    void WidgKind_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        var kind = (WidgetKind)cb.Tag;
        if (cb.IsChecked == true)
        {
            if (S.Widgets.All(w => w.Kind != kind)) S.Widgets.Add(new WidgetConfig { Kind = kind });
            S.WidgetsEnabled = true;
        }
        else S.Widgets.RemoveAll(w => w.Kind == kind);
        Save();
        _app.ApplyWidgets();
        LoadWidgetValues();
    }

    async void WeatherSave_Click(object sender, RoutedEventArgs e)
    {
        S.WeatherCity = WeatherCity.Text.Trim();
        Save();
        WeatherStatus.Text = "Buscando…";
        await Weather.Refresh(S, force: true);
        WeatherStatus.Text = WeatherSummary();
    }

    async void WeatherAuto_Click(object sender, RoutedEventArgs e)
    {
        S.WeatherAuto = WeatherAuto.IsChecked == true;
        if (S.WeatherAuto) S.WeatherAutoAt = null; // volver a pedir la ubicación
        Save();
        if (!string.IsNullOrWhiteSpace(S.WeatherCity)) return;
        WeatherStatus.Text = "Buscando…";
        await Weather.Refresh(S, force: true);
        WeatherStatus.Text = WeatherSummary();
    }

    /// <summary>Estado real del clima para la página de Ajustes.</summary>
    static string WeatherSummary()
    {
        var d = Weather.Usable;
        if (d == null) return Weather.State == WeatherState.Loading ? "Aún sin datos." : Weather.Message;
        string src = string.IsNullOrWhiteSpace(((App)Application.Current).Settings.WeatherCity) ? "automática" : "ciudad escrita";
        string line = $"Ubicación ({src}): {d.Place} · {Math.Round(d.Temp)}°, {Weather.Describe(d.Code).ToLowerInvariant()} · actualizado {Weather.Ago(d.Fetched)}";
        return Weather.State == WeatherState.Ok ? line : line + " · " + Weather.Message;
    }

    void WidgSnap_Click(object sender, RoutedEventArgs e) { S.WidgetsSnap = WidgSnap.IsChecked == true; Save(); }

    void WidgOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || WidgOpacity == null) return;
        S.WidgetOpacity = WidgOpacity.Value / 100;
        Save();
        _app.ApplyWidgets();
    }

    void WidgLock_Click(object sender, RoutedEventArgs e) { S.WidgetsLocked = WidgLock.IsChecked == true; Save(); }

    void WidgReset_Click(object sender, RoutedEventArgs e) => _app.ResetWidgetPositions();

    // ================================================================ general
    void Startup_Click(object sender, RoutedEventArgs e)
    {
        S.StartWithWindows = Startup.IsChecked == true;
        Save();
        bool startup = S.StartWithWindows;
        Task.Run(() => { try { ThemeService.SetStartup(startup); } catch (Exception ex) { App.Log(ex); } });
    }

    // ---------------------------------------------------------------- actualizaciones
    bool _updBusy;

    void UpdAuto_Click(object sender, RoutedEventArgs e) { S.UpdateAutoCheck = UpdAuto.IsChecked == true; Save(); }

    /// <summary>Muestra la versión instalada y, si se encontró una más nueva, sus novedades.</summary>
    internal void ShowUpdateState(string? message = null)
    {
        var cur = Core.Updater.Installed.ToString(3);
        var m = Core.Updater.Available;
        UpdStatus.Text = message ?? (m != null ? $"Versión instalada: {cur}. Hay una versión nueva."
            : S.UpdateLastCheck is { } t ? $"Versión instalada: {cur}. Última comprobación: {t.ToLocalTime():g}." : $"Versión instalada: {cur}.");
        UpdPanel.Visibility = m != null ? Visibility.Visible : Visibility.Collapsed;
        if (m != null)
        {
            UpdTitle.Text = $"Azura Shell {m.ParsedVersion.ToString(3)} · {m.Date.ToLocalTime():d} · {m.Size / 1048576.0:0} MB";
            UpdNotes.Text = m.Notes.Replace("**", "");
        }
    }

    async void UpdCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_updBusy) return;
        _updBusy = true; UpdCheckBtn.IsEnabled = false;
        UpdStatus.Text = "Buscando actualizaciones…";
        ShowUpdateState(await _app.CheckForUpdates(manual: true));
        UpdCheckBtn.IsEnabled = true; _updBusy = false;
    }

    async void UpdInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_updBusy || Core.Updater.Available is not { } m) return;
        _updBusy = true; UpdInstallBtn.IsEnabled = false; UpdCheckBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(p => UpdProgress.Text = $"Descargando… {p:P0}");
            var file = await Core.Updater.DownloadAsync(m, progress);
            UpdProgress.Text = "Verificado (firma digital y SHA-256). Instalando: Azura se cerrará y volverá a abrirse.";
            Core.Boot.Note($"actualización {m.Version}: descargada y verificada, se instala");
            Core.Updater.Install(file, m);
        }
        catch (Core.UpdateRejected ex)
        {
            Core.Boot.Note("actualización rechazada: " + ex.Message);
            UpdProgress.Text = "No se instaló: " + ex.Message + ". Tu versión actual sigue igual.";
            UpdInstallBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            UpdProgress.Text = "No se pudo descargar (" + ex.Message + "). Inténtalo de nuevo más tarde.";
            UpdInstallBtn.IsEnabled = true;
        }
        finally { UpdCheckBtn.IsEnabled = true; _updBusy = false; }
    }

    // ---------------------------------------------------------------- apoyo y sugerencias
    void Donate_Click(object sender, RoutedEventArgs e) => Core.Community.Open(Core.Community.DonateUrl);
    void Suggest_Click(object sender, RoutedEventArgs e) => Core.Community.Open(Core.Community.SuggestUrl);
    void Bug_Click(object sender, RoutedEventArgs e) => Core.Community.Open(Core.Community.BugUrl(S.ThemeActive ? Core.ThemeProfiles.Get(S.Design).Name : "Windows original"));
    void Repo_Click(object sender, RoutedEventArgs e) => Core.Community.Open(Core.Community.RepoUrl);

    void Restore_Click(object sender, RoutedEventArgs e)
    {
        RestoreConfirm.Visibility = Visibility.Visible;
        RestoreStatus.Visibility = Visibility.Collapsed;
    }

    void RestoreCancel_Click(object sender, RoutedEventArgs e) => RestoreConfirm.Visibility = Visibility.Collapsed;

    async void RestoreYes_Click(object sender, RoutedEventArgs e)
    {
        RestoreConfirm.Visibility = Visibility.Collapsed;
        await RunRestore(RestoreStatus);
    }

    async void Reapply_Click(object sender, RoutedEventArgs e)
    {
        ReapplyBtn.IsEnabled = false;
        RestoreStatus.Visibility = Visibility.Visible;
        RestoreStatus.Text = "Aplicando el tema…";
        await _app.ApplyTheme(S.Design);
        ReloadAll();
        RestoreStatus.Visibility = Visibility.Visible;
        RestoreStatus.Text = "Listo: el tema volvió a aplicarse completo.";
        ReapplyBtn.IsEnabled = true;
    }

    void UpdateUsage()
    {
        using var p = Process.GetCurrentProcess();
        Usage.Text = $"Memoria: {p.PrivateMemorySize64 / 1048576} MB · CPU total usada: {p.TotalProcessorTime.TotalSeconds:0.0} s · " +
                     $"Ventanas con efectos: {_app.Effects.TrackedCount}";
        if (PageVentanas.Visibility == Visibility.Visible) UpdateFxUi();
    }

    public void ReloadFromSettings()
    {
        _loading = true;
        LoadValues();
        _loading = false;
        ApplyGlass();
    }
}
