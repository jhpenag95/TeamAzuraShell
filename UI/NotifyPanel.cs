using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Notificaciones y calendario con el diseño de Azura. Lee las notificaciones de Windows,
/// permite abrir la app que la envió, descartarlas una a una o todas.
/// </summary>
public sealed class NotifyPanel : Flyout
{
    public static void Toggle(bool below) => Toggle(() => new NotifyPanel(below));

    static readonly CultureInfo Es = new("es-ES");
    readonly StackPanel _list = new();
    readonly TextBlock _count = Sub("", 11.5);
    readonly Border _clear;
    readonly UniformGrid _days = new() { Columns = 7 };
    readonly TextBlock _month = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    DateTime _shownMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    string _signature = "";

    static bool MacStyle => ((App)Application.Current).Settings is var s && Design.IsCumbre(s) && s.TopBarEnabled;
    protected override bool Side => MacStyle;
    readonly bool _mac = MacStyle;
    readonly HashSet<string> _expanded = new();

    NotifyPanel(bool below) : base(below, "Azura Notificaciones")
    {
        Width = (_mac ? 356 : 400) + 32;
        SizeToContent = SizeToContent.Height;

        // ------- notificaciones
        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 8) };
        _clear = TextButton("Borrar todo", async () =>
        {
            // la lista se vacía al momento; luego se confirma con lo que queda en Windows
            _list.Children.Clear();
            _list.Children.Add(E("\uEA8F", "Sin notificaciones nuevas", "Aquí aparecerán los avisos de tus apps."));
            _clear!.Visibility = Visibility.Collapsed; // ya asignado: el clic llega después de crear el botón
            _count.Text = "";
            await Notifications.ClearAll();
            await Task.Delay(400);
            _signature = "";
            await Load();
        });
        DockPanel.SetDock(_clear, System.Windows.Controls.Dock.Right);
        head.Children.Add(_clear);
        var titles = new StackPanel { Orientation = Orientation.Horizontal };
        titles.Children.Add(Heading("Notificaciones"));
        _count.Margin = new Thickness(8, 1, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Center;
        titles.Children.Add(_count);
        head.Children.Add(titles);

        var scroll = new ScrollViewer { Content = _list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 2, 0) };

        // ------- calendario
        var cal = new Border { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12, 10, 12, 10), BorderThickness = new Thickness(1) };
        cal.SetResourceReference(Border.BackgroundProperty, "CardBg");
        cal.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        cal.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        var calHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var next = IconButton("\uE70D", "Mes siguiente", () => { _shownMonth = _shownMonth.AddMonths(1); BuildMonth(); }, 11);
        var prev = IconButton("\uE70E", "Mes anterior", () => { _shownMonth = _shownMonth.AddMonths(-1); BuildMonth(); }, 11);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(prev, System.Windows.Controls.Dock.Right);
        calHead.Children.Add(next);
        calHead.Children.Add(prev);
        _month.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplay");
        _month.Cursor = Cursors.Hand;
        _month.ToolTip = "Volver a hoy";
        _month.MouseLeftButtonUp += (_, _) => { _shownMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1); BuildMonth(); };
        calHead.Children.Add(_month);
        var today = Sub(Cap(DateTime.Today.ToString("dddd, d 'de' MMMM", Es)), 12);
        today.Margin = new Thickness(0, 0, 0, 8);
        var calBody = new StackPanel();
        calBody.Children.Add(today);
        calBody.Children.Add(calHead);
        calBody.Children.Add(_days);
        cal.Child = calBody;

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(scroll);
        body.Children.Add(cal);
        Card.Padding = new Thickness(14, 12, 14, 12);
        Card.Child = body;
        if (_mac)
        {
            // Mac: sin panel de fondo; las notificaciones y los widgets flotan como tarjetas de vidrio sobre el escritorio
            Card.Background = Brushes.Transparent;
            Card.BorderThickness = new Thickness(0);
            Card.Effect = null;
            Card.Padding = new Thickness(0);
            var titles2 = (StackPanel)head.Children[1];
            head.Margin = new Thickness(0, 0, 0, 8);
            var pill = MacGlass(new Border(), 14);
            pill.Padding = new Thickness(12, 5, 4, 5);
            head.Children.Clear();
            var inner = new DockPanel();
            DockPanel.SetDock(_clear, System.Windows.Controls.Dock.Right);
            inner.Children.Add(_clear);
            inner.Children.Add(titles2);
            pill.Child = inner;
            head.Children.Add(pill);
            scroll.MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 420);
            MacGlass(cal, 20);
            cal.Padding = new Thickness(14, 12, 14, 12);
            cal.Margin = new Thickness(0, 4, 0, 0);
        }

        BuildMonth();
        Loaded += async (_, _) => { await Load(); _poll.Start(); };
        _poll.Tick += async (_, _) => await Load();
    }

    protected override void OnClosedPanel() => _poll.Stop();

    Border TextButton(string text, Func<Task> click)
    {
        var t = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var b = new Border { Padding = new Thickness(8, 4, 8, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = t };
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += async (_, _) => await click();
        return b;
    }

    // ---------------------------------------------------------------- notificaciones
    async Task Load()
    {
        var notes = await Notifications.GetAsync();
        string sig = notes == null ? "x" : string.Join(",", notes.Select(n => n.Id));
        if (sig == _signature) return; // sin cambios: no se reconstruye (evita parpadeos)
        _signature = sig;
        _list.Children.Clear();
        if (notes == null)
        {
            _list.Children.Add(E("\uE7BA", "Windows no permite leer las notificaciones", "Actívalo en Configuración › Privacidad › Notificaciones."));
            _clear.Visibility = Visibility.Collapsed;
            _count.Text = "";
            return;
        }
        _count.Text = notes.Count == 0 ? "" : notes.Count.ToString();
        _clear.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (notes.Count == 0) { _list.Children.Add(E("\uEA8F", "Sin notificaciones nuevas", "Aquí aparecerán los avisos de tus apps.")); return; }
        if (_mac) { MacGroups(notes); return; }
        foreach (var n in notes) _list.Children.Add(NoteCard(n));
    }

    /// <summary>Tarjeta de vidrio de Cumbre: muy redondeada, con canto de luz y sombra suave.</summary>
    Border MacGlass(Border b, double radius)
    {
        b.CornerRadius = new CornerRadius(radius);
        b.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        bool dark = ((App)Application.Current).Settings.IsDarkNow();
        b.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
        b.BorderThickness = new Thickness(0.8);
        b.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.25, Color = Colors.Black };
        return b;
    }

    /// <summary>
    /// Notificaciones agrupadas por app, como en Mac: una pila muestra la más reciente con las demás asomando
    /// debajo; al hacer clic se despliega el grupo (con «Mostrar menos» y borrar el grupo).
    /// </summary>
    void MacGroups(List<Note> notes)
    {
        foreach (var g in notes.GroupBy(n => n.App))
        {
            var items = g.ToList();
            string key = g.Key;
            if (items.Count == 1) { _list.Children.Add(Glassy(NoteCard(items[0]))); continue; }
            if (_expanded.Contains(key))
            {
                var hdr = new DockPanel { Margin = new Thickness(4, 2, 0, 6) };
                var clearG = IconButton("\uE711", "Borrar estas notificaciones", () => { }, 9);
                clearG.Width = clearG.Height = 22;
                clearG.MouseLeftButtonUp += async (_, e) => { e.Handled = true; foreach (var n in items) await Notifications.Remove(n.Id); _signature = ""; await Load(); };
                var less = TextButton("Mostrar menos", () => { _expanded.Remove(key); _signature = ""; return Load(); });
                MacGlass(clearG, 11);
                MacGlass(less, 11);
                less.Margin = new Thickness(0, 0, 6, 0);
                DockPanel.SetDock(clearG, System.Windows.Controls.Dock.Right);
                DockPanel.SetDock(less, System.Windows.Controls.Dock.Right);
                hdr.Children.Add(clearG);
                hdr.Children.Add(less);
                var name = new TextBlock { Text = key, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White };
                name.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.6, Color = Colors.Black };
                hdr.Children.Add(name);
                _list.Children.Add(hdr);
                foreach (var n in items) _list.Children.Add(Glassy(NoteCard(n)));
                continue;
            }
            // pila: la tarjeta de arriba y hasta dos láminas asomando debajo
            var stack = new Grid { Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, ToolTip = $"{items.Count} notificaciones de {key}" };
            int layers = Math.Min(2, items.Count - 1);
            for (int i = layers; i >= 1; i--)
            {
                var plate = MacGlass(new Border { Height = 20, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10 * i, 0, 10 * i, -7 * i), Opacity = 1 - 0.25 * i }, 16);
                plate.Effect = null;
                stack.Children.Add(plate);
            }
            var top = (Border)Glassy(NoteCard(items[0]));
            top.Margin = new Thickness(0);
            var count = Sub($"{items.Count - 1} más", 11);
            ((StackPanel)top.Child).Children.Add(count);
            stack.Children.Add(top);
            stack.Margin = new Thickness(0, 0, 0, 6 + 7 * layers);
            stack.PreviewMouseLeftButtonUp += async (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindParentButton(d)) return; // el botón de descartar sigue funcionando
                e.Handled = true;
                _expanded.Add(key);
                _signature = "";
                await Load();
            };
            _list.Children.Add(stack);
        }
    }

    static bool FindParentButton(DependencyObject d)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is Border { ToolTip: "Descartar" }) return true;
        return false;
    }

    /// <summary>Convierte la tarjeta normal en una de vidrio de Cumbre.</summary>
    FrameworkElement Glassy(FrameworkElement card)
    {
        if (card is not Border b) return card;
        MacGlass(b, 18);
        b.Padding = new Thickness(12, 10, 8, 11);
        b.Margin = new Thickness(0, 0, 0, 8);
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        return b;
    }

    FrameworkElement E(string glyph, string text, string sub) => _mac ? Glassy(new Border { Child = Empty(glyph, text, sub) }) : Empty(glyph, text, sub);

    static FrameworkElement Empty(string glyph, string text, string sub)
    {
        var p = new StackPanel { Margin = new Thickness(0, 18, 0, 18), HorizontalAlignment = HorizontalAlignment.Center };
        var g = Glyph(glyph, 26);
        g.Opacity = 0.55;
        p.Children.Add(g);
        p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 2), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold });
        var s = Sub(sub, 11.5);
        s.HorizontalAlignment = HorizontalAlignment.Center;
        p.Children.Add(s);
        return p;
    }

    FrameworkElement NoteCard(Note n)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(10, 9, 8, 10), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
        card.SetResourceReference(Border.BackgroundProperty, "ControlBg");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        card.SetResourceReference(Border.CornerRadiusProperty, "RadiusM");
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "CardHover");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "ControlBg");

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var close = IconButton("\uE711", "Descartar", () => { }, 10);
        close.Width = close.Height = 24;
        close.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await Notifications.Remove(n.Id); await Load(); };
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        top.Children.Add(close);
        var time = Sub(Ago(n.Time), 11);
        time.VerticalAlignment = VerticalAlignment.Center;
        time.Margin = new Thickness(6, 0, 4, 0);
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
        top.Children.Add(time);
        if (n.Logo != null)
        {
            var img = new Image { Source = n.Logo, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(img, System.Windows.Controls.Dock.Left);
            top.Children.Add(img);
        }
        else
        {
            var ico = new ThemeIcon("\uEA8F", 18) { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ico, System.Windows.Controls.Dock.Left);
            top.Children.Add(ico);
        }
        var app = Sub(n.App, 11.5);
        app.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(app);

        var body = new StackPanel();
        body.Children.Add(top);
        if (n.Title != "")
            body.Children.Add(new TextBlock { Text = n.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, TextTrimming = TextTrimming.CharacterEllipsis });
        if (n.Body != "")
        {
            var t = Sub(n.Body, 12);
            t.TextWrapping = TextWrapping.Wrap;
            t.MaxHeight = 52;
            t.Margin = new Thickness(0, 2, 0, 0);
            body.Children.Add(t);
        }
        card.Child = body;
        card.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.Handled) return;
            if (n.Aumid != null)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + n.Aumid) { UseShellExecute = true }); } catch { }
            }
            await Notifications.Remove(n.Id);
            CloseAnimated();
        };
        return card;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Es) + s[1..];

    static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d.TotalMinutes < 1) return "ahora";
        if (d.TotalMinutes < 60) return $"hace {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24 && t.LocalDateTime.Date == DateTime.Today) return t.LocalDateTime.ToString("HH:mm");
        if (t.LocalDateTime.Date == DateTime.Today.AddDays(-1)) return "ayer";
        return t.LocalDateTime.ToString("d MMM", Es);
    }

    // ---------------------------------------------------------------- calendario
    void BuildMonth()
    {
        _month.Text = Cap(_shownMonth.ToString("MMMM yyyy", Es));
        _days.Children.Clear();
        foreach (var d in new[] { "lu", "ma", "mi", "ju", "vi", "sá", "do" })
        {
            var h = Sub(d, 11);
            h.HorizontalAlignment = HorizontalAlignment.Center;
            h.Margin = new Thickness(0, 0, 0, 4);
            _days.Children.Add(h);
        }
        int offset = ((int)_shownMonth.DayOfWeek + 6) % 7; // semana desde el lunes
        var start = _shownMonth.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            if (i >= 35 && day.Month != _shownMonth.Month) break; // sin sexta fila vacía
            bool inMonth = day.Month == _shownMonth.Month;
            bool isToday = day == DateTime.Today;
            var t = new TextBlock { Text = day.Day.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "UiNum");
            if (!inMonth) t.Opacity = 0.35;
            var cell = new Border { Width = _mac ? 28 : 32, Height = _mac ? 28 : 30, Margin = new Thickness(_mac ? 3 : 1, 1, _mac ? 3 : 1, 1), Child = t };
            if (_mac) cell.CornerRadius = new CornerRadius(14); // hoy: círculo, como en Mac
            else cell.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
            if (isToday)
            {
                cell.SetResourceReference(Border.BackgroundProperty, "Accent");
                t.Foreground = OnAccentText();
                t.FontWeight = FontWeights.SemiBold;
            }
            _days.Children.Add(cell);
        }
    }
}
