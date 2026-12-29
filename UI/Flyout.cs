using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Base de los paneles emergentes de Azura (bandeja, configuración rápida, notificaciones):
/// tarjeta con el diseño activo, colocada junto al botón que la abrió, con entrada y salida suaves.
/// Solo hay uno abierto a la vez.
/// </summary>
public abstract class Flyout : Window
{
    static Flyout? _open;
    static readonly Dictionary<Type, DateTime> _closedAt = new();

    protected readonly bool Below;
    protected readonly Border Card;
    int _ax, _ay;
    protected IntPtr Handle => new WindowInteropHelper(this).Handle;
    Native.RECT _mon;

    /// <summary>Coloca el panel bajo un punto de pantalla (en píxeles) en vez de bajo el cursor.</summary>
    protected void AnchorAt(int x, int y)
    {
        _ax = x; _ay = y;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(new PT { X = x, Y = y }, 2), ref mi);
        _mon = mi.rcMonitor;
    }
    bool _closing, _shown, _closed;

    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>Abre el panel (o lo cierra si ya estaba abierto). Cierra cualquier otro panel de Azura.</summary>
    public static void Toggle<T>(Func<T> make) where T : Flyout
    {
        if (_open is T cur) { cur.CloseAnimated(); return; }
        // el clic sobre el botón que cerró este mismo panel (al perder el foco) no debe reabrirlo
        if (_closedAt.TryGetValue(typeof(T), out var t) && (DateTime.Now - t).TotalMilliseconds < 300) return;
        CloseAll();
        var f = make();
        _open = f;
        f.Show();
        f.Activate();
    }

    public static void CloseAll() { if (_open is { _closed: false } o) o.Close(); }

    /// <summary>Panel abierto de ese tipo, si lo hay.</summary>
    public static T? OpenOf<T>() where T : Flyout => _open is T { _closed: false, _closing: false } f ? f : null;

    /// <summary>Abre el panel sin quitarle el foco a la ventana en uso (al pasar el cursor).</summary>
    public static T ShowPassive<T>(Func<T> make) where T : Flyout
    {
        if (OpenOf<T>() is { } cur) return cur;
        CloseAll();
        var f = make();
        f.ShowActivated = false;
        _open = f;
        f.Show();
        return f;
    }

    protected Flyout(bool below, string title)
    {
        Below = below;
        GetCursorPos(out var p);
        _ax = p.X; _ay = p.Y;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(p, 2), ref mi);
        _mon = mi.rcMonitor;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = title;
        Opacity = 0;

        Card = new Border { Padding = new Thickness(14, 12, 14, 12), BorderThickness = new Thickness(1), Margin = new Thickness(16) };
        Card.SetResourceReference(Border.CornerRadiusProperty, "RadiusL");
        Card.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        Card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        Card.SetResourceReference(TextElement.ForegroundProperty, "Text");
        Card.SetResourceReference(TextElement.FontFamilyProperty, "Ui");
        Card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black };
        TextElement.SetFontSize(Card, 13);
        Card.Opacity = 0;
        Card.RenderTransformOrigin = new Point(0.5, below ? 0 : 1); // crece desde el lado del botón
        Card.RenderTransform = Side
            ? new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform(60, 0) } }
            : new TransformGroup { Children = { new ScaleTransform(0.94, 0.94), new TranslateTransform(0, below ? -10 : 10) } };
        Content = Card;

        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => { if (IsLoaded) Place(); };
        Deactivated += (_, _) => { if (IsLoaded) CloseAnimated(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CloseAnimated(); };
        Closing += (_, _) => _closed = true;
        Closed += (_, _) =>
        {
            if (_open == this) _open = null;
            _closedAt[GetType()] = DateTime.Now;
            OnClosedPanel();
        };
    }

    protected virtual void OnClosedPanel() { }

    /// <summary>Panel lateral (Centro de notificaciones de Cumbre): pegado al borde derecho, bajo la barra, entra deslizándose.</summary>
    protected virtual bool Side => false;

    // ---------------------------------------------------------------- piezas comunes
    /// <summary>Símbolo del paquete del tema (mismo estilo que las barras).</summary>
    protected static BarSymbol Glyph(string g, double size = 14) => new(g, size) { HorizontalAlignment = HorizontalAlignment.Center };

    protected static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplay");
        return t;
    }

    protected static TextBlock Sub(string text, double size = 11.5)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
        return t;
    }

    /// <summary>Botón pequeño sin fondo que se ilumina al pasar el ratón.</summary>
    protected static Border IconButton(string glyph, string tip, Action click, double size = 14)
    {
        var b = new Border { Width = 32, Height = 32, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip, Child = Glyph(glyph, size) };
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>Texto legible sobre el color de énfasis (oscuro sobre colores claros como el cian del HUD).</summary>
    protected static Brush OnAccentText()
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(((App)Application.Current).Settings.Accent); }
        catch { c = Colors.DodgerBlue; }
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        return new SolidColorBrush(l > 0.36 ? Color.FromRgb(0x06, 0x14, 0x22) : Colors.White);
    }

    protected static void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    // ---------------------------------------------------------------- animación
    static readonly Duration InTime = TimeSpan.FromMilliseconds(260), OutTime = TimeSpan.FromMilliseconds(140);

    void AnimateIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
        var g = (TransformGroup)Card.RenderTransform;
        var sc = (ScaleTransform)g.Children[0];
        var tr = (TranslateTransform)g.Children[1];
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(200))) { EasingFunction = ease });
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, InTime) { EasingFunction = back });
        sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, InTime) { EasingFunction = back });
        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, InTime) { EasingFunction = ease });
        if (Side) tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
    }

    public void CloseAnimated()
    {
        if (_closing || _closed) return;
        _closing = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var g = (TransformGroup)Card.RenderTransform;
        var sc = (ScaleTransform)g.Children[0];
        var tr = (TranslateTransform)g.Children[1];
        var fade = new DoubleAnimation(0, OutTime) { EasingFunction = ease };
        fade.Completed += (_, _) => { if (!_closed) Close(); };
        Card.BeginAnimation(OpacityProperty, fade);
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, OutTime) { EasingFunction = ease });
        sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, OutTime) { EasingFunction = ease });
        if (Side) tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(50, OutTime) { EasingFunction = ease });
        else tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Below ? -6 : 6, OutTime) { EasingFunction = ease });
    }

    /// <summary>Junto al botón: encima del dock, o debajo de la barra superior; siempre dentro de la pantalla.</summary>
    void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        double k = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        int w = (int)Math.Ceiling(ActualWidth * k), hh = (int)Math.Ceiling(ActualHeight * k);
        var m = _mon;
        int x = Math.Clamp(_ax - w / 2, m.Left, m.Right - w);
        int y = Below ? _ay + (int)(8 * k) : _ay - hh - (int)(20 * k);
        if (Side) { x = m.Right - w; y = m.Top + (int)(18 * k); } // la tarjeta ya deja 16 de margen para la sombra
        y = Math.Clamp(y, m.Top, m.Bottom - hh);
        SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        Opacity = 1;
        if (!_shown) { _shown = true; AnimateIn(); }
    }
}
