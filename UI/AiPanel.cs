using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Panel de IA de la barra superior: qué IA se usan hoy, cuánto (tiempo y porcentaje del total),
/// su consumo de procesador y memoria y, si hay registros locales, sus tokens. Se abre al pasar el cursor
/// (sin quitar el foco) y se cierra al salir; con un clic queda fijo.
/// </summary>
internal sealed class AiPanel : Flyout
{
    const double BarW = 318;
    readonly FrameworkElement _anchor;
    readonly StackPanel _rows = new();
    readonly LimitsCard _limits = new();
    readonly TextBlock _summary = Sub("");
    readonly Dictionary<string, AiRow> _byId = new();
    readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(120) };
    DateTime _outsideSince = DateTime.MaxValue;
    bool _pinned;
    internal static bool KeepOpenForTests = false; // solo lo cambian las pruebas (Debug)

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);

    /// <summary>Al pasar el cursor por la cápsula de IA.</summary>
    public static void Hover(FrameworkElement anchor) => ShowPassive(() => new AiPanel(anchor));

    /// <summary>Clic en la cápsula: deja el panel fijo (o lo cierra si ya lo estaba).</summary>
    public static void Pin(FrameworkElement anchor)
    {
        if (OpenOf<AiPanel>() is { } p)
        {
            if (p._pinned) { p.CloseAnimated(); return; }
            p._pinned = true;
            p.Activate();
            return;
        }
        Toggle(() => new AiPanel(anchor) { _pinned = true });
    }

    AiPanel(FrameworkElement anchor) : base(below: true, "Azura IA")
    {
        _anchor = anchor;
        if (PresentationSource.FromVisual(anchor) != null)
        {
            var c = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, anchor.ActualHeight));
            AnchorAt((int)c.X, (int)c.Y - 4); // centrado bajo la cápsula
        }
        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 12) };
        var badge = new Border { Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0), Child = Glyph("\uE99A", 15) };
        badge.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        badge.SetResourceReference(Border.BackgroundProperty, "Accent");
        badge.Child.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, OnAccentText()); // el glifo es un BarSymbol (hereda el color)
        DockPanel.SetDock(badge, System.Windows.Controls.Dock.Left);
        head.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Heading("Inteligencia artificial"));
        titles.Children.Add(_summary);
        head.Children.Add(titles);

        var foot = Sub("Límites: los de tu cuenta de Claude, consultados a Anthropic con la sesión de Claude Code. " +
                       "Uso, procesador, memoria y tokens: medidos en este equipo.", 10.5);
        foot.TextWrapping = TextWrapping.Wrap;
        foot.TextTrimming = TextTrimming.None;
        foot.Margin = new Thickness(2, 4, 2, 0);
        foot.MaxWidth = BarW + 24;

        Card.Child = new StackPanel { Width = BarW + 28, Children = { head, _limits.Root, _rows, foot } };
        Refresh(first: true);
        ClaudeLimits.Refresh(Dispatcher, OnChanged, soon: true);
        AiUsage.Changed += OnChanged;
        _hover.Tick += (_, _) => CheckHover();
        _hover.Start();
    }

    protected override void OnClosedPanel()
    {
        AiUsage.Changed -= OnChanged;
        _hover.Stop();
    }

    void OnChanged() => Refresh(first: false);

    /// <summary>Sin fijar: se cierra cuando el cursor sale del panel y de la cápsula.</summary>
    void CheckHover()
    {
        if (_pinned || KeepOpenForTests || !IsLoaded) return;
        GetCursorPos(out var p);
        bool inside = false;
        if (GetWindowRect(Handle, out var r)) inside = p.X >= r.Left && p.X < r.Right && p.Y >= r.Top - 14 && p.Y < r.Bottom;
        if (!inside && _anchor.IsLoaded && PresentationSource.FromVisual(_anchor) != null)
        {
            var a = _anchor.PointToScreen(new Point(0, 0));
            var b = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
            inside = p.X >= a.X && p.X < b.X && p.Y >= a.Y && p.Y < b.Y + 12;
        }
        if (inside) { _outsideSince = DateTime.MaxValue; return; }
        if (_outsideSince == DateTime.MaxValue) _outsideSince = DateTime.Now;
        else if ((DateTime.Now - _outsideSince).TotalMilliseconds > 280) CloseAnimated();
    }

    void Refresh(bool first)
    {
        _limits.Update(ClaudeLimits.Last, first);
        var list = AiUsage.Snapshot();
        double total = Math.Max(1, list.Sum(a => a.SecondsToday));
        int active = list.Count(a => a.Active);
        _summary.Text = list.Count == 0 ? "Hoy" : $"Hoy · {active} activa{(active == 1 ? "" : "s")} · {AiUsage.Time(list.Sum(a => a.SecondsToday))} en total";

        bool same = list.Count == _byId.Count && list.All(a => _byId.ContainsKey(a.Id));
        if (!same)
        {
            _rows.Children.Clear();
            _byId.Clear();
            if (list.Count == 0) { _rows.Children.Add(Empty()); return; }
            int i = 0;
            foreach (var a in list)
            {
                var row = new AiRow(a);
                _byId[a.Id] = row;
                _rows.Children.Add(row.Root);
                row.Enter(first ? 90 + i * 70 : i * 40);
                i++;
            }
        }
        else // el orden puede cambiar sin rehacer (se reordenan las filas existentes)
        {
            _rows.Children.Clear();
            foreach (var a in list) _rows.Children.Add(_byId[a.Id].Root);
        }
        foreach (var a in list) _byId[a.Id].Update(a, total);
    }

    static UIElement Empty()
    {
        var g = Glyph("\uE99A", 26);
        g.Opacity = 0.5;
        g.Margin = new Thickness(0, 8, 0, 8);
        var t = Sub("Todavía no has usado ninguna IA hoy.", 12);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel { Margin = new Thickness(0, 6, 0, 12), Children = { g, t } };
    }

    // ---------------------------------------------------------------- ícono de una IA (ícono real de su programa o monograma)
    static readonly Dictionary<string, ImageSource?> IconCache = new();

    public static new FrameworkElement Icon(AiInfo a, double size)
    {
        if (!IconCache.TryGetValue(a.Id, out var img))
        {
            img = null;
            if (a.ExePath != null && a.Kind is not "Terminal") try { img = Shell.Icon(a.ExePath, 64); } catch { }
            IconCache[a.Id] = img;
        }
        if (img != null)
        {
            var im = new Image { Source = img, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
            return im;
        }
        // monograma con el color de énfasis (no se dibujan logotipos de marcas)
        var initials = string.Concat(a.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        var ac = Design.AccentColor(((App)Application.Current).Settings);
        var light = Color.FromRgb((byte)(ac.R + (255 - ac.R) * 0.35), (byte)(ac.G + (255 - ac.G) * 0.35), (byte)(ac.B + (255 - ac.B) * 0.35));
        var tb = new TextBlock
        {
            Text = initials, FontSize = size * (initials.Length > 1 ? 0.40 : 0.5), FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = OnAccentText(),
        };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.3), Child = tb, VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush(light, ac, 45),
        };
    }

    static string KindText(string k) => k switch
    {
        "Terminal" => "Asistente de terminal", "Editor" => "Asistente del editor", "Local" => "Modelo local", "Web" => "En el navegador", _ => "App",
    };

    // ---------------------------------------------------------------- fila de una IA
    sealed class AiRow
    {
        public readonly Border Root;
        readonly TextBlock _status = Sub(""), _uso = Val(), _cpu = Val(), _ram = Val(), _tok = Val();
        readonly Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly Bar _usoBar = new(BarW), _cpuBar = new((BarW - 14) / 2) { ByLevel = true }, _ramBar = new((BarW - 14) / 2) { ByLevel = true };
        readonly StackPanel _consumo, _tokens;
        readonly Border[] _tokSeg = new Border[3];
        readonly TextBlock[] _tokLegend = new TextBlock[3];
        bool _pulsing;

        static TextBlock Val()
        {
            var t = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            return t;
        }

        static DockPanel Line(string label, TextBlock value, double top = 8)
        {
            var d = new DockPanel { Margin = new Thickness(0, top, 0, 4) };
            DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
            d.Children.Add(value);
            d.Children.Add(Sub(label, 11));
            return d;
        }

        public AiRow(AiInfo a)
        {
            _dot.SetResourceReference(Shape.FillProperty, "Accent");
            var name = new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, FontSize = 13 };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var kind = Sub(KindText(a.Kind), 10.5);
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _status } };
            statusRow.HorizontalAlignment = HorizontalAlignment.Right;
            statusRow.VerticalAlignment = VerticalAlignment.Top;
            var head = new DockPanel();
            var icon = Icon(a, 28);
            ((FrameworkElement)icon).Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(statusRow, System.Windows.Controls.Dock.Right);
            head.Children.Add(icon);
            head.Children.Add(statusRow);
            head.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, kind } });

            var cpuCol = new StackPanel { Width = (BarW - 14) / 2, Children = { Line("Procesador", _cpu, 0), _cpuBar.Root } };
            var ramCol = new StackPanel { Width = (BarW - 14) / 2, Margin = new Thickness(14, 0, 0, 0), Children = { Line("Memoria", _ram, 0), _ramBar.Root } };
            _consumo = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { cpuCol, ramCol } } } };

            // tokens: barra apilada salida / entrada / caché
            var stack = new StackPanel { Orientation = Orientation.Horizontal };
            var track = new Border { Width = BarW, Height = 6, CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = stack };
            track.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            string[] names = { "Salida", "Entrada", "Caché" };
            for (int i = 0; i < 3; i++)
            {
                _tokSeg[i] = new Border { Height = 6, Width = 0, Background = TokBrush(i) };
                stack.Children.Add(_tokSeg[i]);
                var dot = new Ellipse { Width = 7, Height = 7, Fill = TokBrush(i), Margin = new Thickness(i == 0 ? 0 : 12, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
                _tokLegend[i] = Sub("", 10.5);
                legend.Children.Add(dot);
                legend.Children.Add(_tokLegend[i]);
                _tokLegend[i].Tag = names[i];
            }
            _tokens = new StackPanel { Children = { Line("Tokens hoy", _tok, 10), track, legend } };
            track.CornerRadius = new CornerRadius(3);
            track.Clip = null;
            track.SnapsToDevicePixels = true;

            var body = new StackPanel { Children = { head, Line("Uso hoy", _uso, 10), _usoBar.Root, _consumo, _tokens } };
            Root = new Border { Padding = new Thickness(12, 10, 12, 12), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1), Child = body };
            Root.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
            Root.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            Root.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            Root.Opacity = 0;
            Root.RenderTransform = new TranslateTransform(0, 10);
        }

        static Brush TokBrush(int i)
        {
            var ac = Design.AccentColor(((App)Application.Current).Settings);
            return i switch
            {
                0 => new SolidColorBrush(ac),
                1 => new SolidColorBrush(Color.FromRgb((byte)(ac.R + (255 - ac.R) * 0.45), (byte)(ac.G + (255 - ac.G) * 0.45), (byte)(ac.B + (255 - ac.B) * 0.45))),
                _ => new SolidColorBrush(Color.FromArgb(0x70, ac.R, ac.G, ac.B)),
            };
        }

        /// <summary>Entrada escalonada: aparece y sube un poco.</summary>
        public void Enter(int delayMs)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var begin = TimeSpan.FromMilliseconds(delayMs);
            Root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = begin, EasingFunction = ease });
            ((TranslateTransform)Root.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = begin, EasingFunction = ease });
        }

        public void Update(AiInfo a, double total)
        {
            double share = a.SecondsToday / total * 100;
            _uso.Text = $"{AiUsage.Time(a.SecondsToday)} · {share:0} %";
            _usoBar.To(share);

            bool front = a.InFront;
            _status.Text = front ? "En uso ahora" : a.Processes > 0 ? "Abierta" : Ago(a.LastSeen);
            _dot.Visibility = front || a.Processes > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (front != _pulsing)
            {
                _pulsing = front;
                _dot.BeginAnimation(UIElement.OpacityProperty, front
                    ? new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(750)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() }
                    : null);
                _dot.Opacity = front ? 1 : 0.55;
            }

            _consumo.Visibility = a.Processes > 0 ? Visibility.Visible : Visibility.Collapsed;
            _cpu.Text = $"{a.CpuPct:0.0} %";
            _cpuBar.To(a.CpuPct, minVisible: a.CpuPct > 0.05);
            double ramPct = a.RamBytes * 100.0 / AiUsage.TotalRam;
            _ram.Text = $"{AiUsage.Bytes(a.RamBytes)} · {ramPct:0.#} %";
            _ramBar.To(ramPct, minVisible: a.RamBytes > 0);

            _tokens.Visibility = a.TokTotal > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (a.TokTotal > 0)
            {
                _tok.Text = AiUsage.Tokens(a.TokTotal);
                long[] v = { a.TokOut, a.TokIn, a.TokCache };
                for (int i = 0; i < 3; i++)
                {
                    double pct = v[i] * 100.0 / a.TokTotal;
                    _tokLegend[i].Text = $"{_tokLegend[i].Tag} {pct:0.#} %";
                    double w = Math.Max(pct > 0 ? 2 : 0, BarW * pct / 100);
                    _tokSeg[i].BeginAnimation(FrameworkElement.WidthProperty,
                        new DoubleAnimation(w, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, BeginTime = TimeSpan.FromMilliseconds(120 + i * 90) });
                }
            }
        }

        static string Ago(DateTime t)
        {
            var m = (DateTime.Now - t).TotalMinutes;
            return m < 1 ? "Hace un momento" : m < 60 ? $"Hace {(int)m} min" : $"Hoy, {t:HH:mm}";
        }
    }

    /// <summary>Tarjeta de límites del plan de Claude: barras de colores con porcentaje y reinicio, como en la página de uso de Claude.</summary>
    sealed class LimitsCard
    {
        public readonly Border Root;
        readonly StackPanel _list = new();
        readonly TextBlock _plan = Sub("", 10.5), _when = Sub("", 10.5);
        readonly Dictionary<string, (Bar bar, TextBlock val, TextBlock reset)> _items = new();

        public LimitsCard()
        {
            var title = new TextBlock { Text = "Límites de Claude", FontWeight = FontWeights.SemiBold, FontSize = 13 };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var chip = new Border { Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = _plan };
            chip.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
            chip.SetResourceReference(Border.BackgroundProperty, "CardHover");
            DockPanel.SetDock(_when, System.Windows.Controls.Dock.Right);
            _when.VerticalAlignment = VerticalAlignment.Center;
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2), Children = { _when, new StackPanel { Orientation = Orientation.Horizontal, Children = { title, chip } } } };
            Root = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed,
                                Child = new StackPanel { Children = { head, _list } } };
            Root.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
            Root.SetResourceReference(Border.BackgroundProperty, "ControlBg");
            Root.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            Root.RenderTransform = new TranslateTransform(0, 10);
        }

        public void Update(ClaudeLimits.Data? d, bool first)
        {
            if (d == null) { Root.Visibility = Visibility.Collapsed; return; }
            bool appear = Root.Visibility != Visibility.Visible;
            Root.Visibility = Visibility.Visible;
            _plan.Text = d.Plan.Length > 0 ? "Plan " + d.Plan : "Plan";
            var mins = (DateTime.Now - d.At).TotalMinutes;
            _when.Text = mins < 1 ? "Actualizado ahora" : $"Hace {(int)mins} min";
            foreach (var w in d.Windows)
            {
                if (!_items.TryGetValue(w.Name, out var it))
                {
                    var val = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
                    val.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
                    var name = new TextBlock { Text = w.Name, FontSize = 12 };
                    name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
                    DockPanel.SetDock(val, System.Windows.Controls.Dock.Right);
                    var reset = Sub("", 10.5);
                    reset.Margin = new Thickness(0, 4, 0, 0);
                    var bar = new Bar(BarW, height: 8) { ByLevel = true };
                    _list.Children.Add(new StackPanel
                    {
                        Margin = new Thickness(0, 10, 0, 0),
                        Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 5), Children = { val, name } }, bar.Root, reset },
                    });
                    it = (bar, val, reset);
                    _items[w.Name] = it;
                }
                it.val.Text = $"{w.Pct:0} % usado";
                it.val.Foreground = new SolidColorBrush(Bar.Level(w.Pct).a);
                it.reset.Text = ClaudeLimits.ResetText(w.ResetsAt);
                it.bar.To(w.Pct);
            }
            if (appear)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var begin = TimeSpan.FromMilliseconds(first ? 60 : 0);
                Root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = begin, EasingFunction = ease });
                ((TranslateTransform)Root.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = begin, EasingFunction = ease });
            }
        }
    }

    /// <summary>Barra de progreso del tema: pista suave y relleno del color de énfasis que crece con animación.</summary>
    sealed class Bar
    {
        public readonly Border Root;
        readonly Border _fill;
        readonly double _w;
        double _last = -1;

        public Bar(double width, double height = 6)
        {
            _w = width;
            var ac = Design.AccentColor(((App)Application.Current).Settings);
            var light = Color.FromRgb((byte)(ac.R + (255 - ac.R) * 0.4), (byte)(ac.G + (255 - ac.G) * 0.4), (byte)(ac.B + (255 - ac.B) * 0.4));
            _fill = new Border
            {
                Width = 0, Height = height, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(height / 2),
                Background = new LinearGradientBrush(ac, light, 0),
            };
            Root = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Child = _fill, HorizontalAlignment = HorizontalAlignment.Left };
            Root.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        }

        /// <summary>Color según el nivel: verde hasta 50 %, ámbar hasta 80 %, rojo por encima.</summary>
        public static (Color a, Color b) Level(double pct) => pct >= 80
            ? (Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0xF8, 0x71, 0x71))
            : pct >= 50 ? (Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0xFB, 0xBF, 0x24))
            : (Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0x34, 0xD3, 0x99));

        public bool ByLevel { get; init; }

        public void To(double pct, bool minVisible = true)
        {
            if (ByLevel)
            {
                var (c0, c1) = Level(pct);
                _fill.Background = new LinearGradientBrush(c0, c1, 0);
                if (_fill.Effect is System.Windows.Media.Effects.DropShadowEffect fx) fx.Color = c0;
            }
            double w = Math.Clamp(pct, 0, 100) / 100 * _w;
            if (minVisible && pct > 0) w = Math.Max(w, 6);
            if (Math.Abs(w - _last) < 0.5) return;
            bool first = _last < 0;
            _last = w;
            _fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(first ? 750 : 450))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, BeginTime = TimeSpan.FromMilliseconds(first ? 180 : 0) });
        }
    }
}
