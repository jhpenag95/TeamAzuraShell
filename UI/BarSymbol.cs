using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Símbolo de las barras (superior y dock) dibujado por el paquete del tema activo: monocromo sólido en Cumbre,
/// cristal con halo en Azura, contorno luminoso en HUD, dos tonos en Isla. Se usa como un TextBlock de íconos
/// (<see cref="Text"/>, <see cref="FontSize"/>, color heredado del texto) y con <see cref="Level"/> dibuja la batería.
/// Se redibuja solo al cambiar de tema, color o modo.
/// </summary>
public sealed class BarSymbol : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(BarSymbol),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(BarSymbol),
        new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(BarSymbol),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(double), typeof(BarSymbol),
        new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ChargingProperty = DependencyProperty.Register(nameof(Charging), typeof(bool), typeof(BarSymbol),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>Nivel de batería 0–1 (con un valor ≥ 0 se dibuja la batería del tema en vez del símbolo).</summary>
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool Charging { get => (bool)GetValue(ChargingProperty); set => SetValue(ChargingProperty, value); }

    public BarSymbol()
    {
        VerticalAlignment = VerticalAlignment.Center;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeIcons.Changed += Redraw;
        Unloaded += (_, _) => ThemeIcons.Changed -= Redraw;
    }

    public BarSymbol(string glyph, double size = 14) : this() { Text = glyph; FontSize = size; }

    void Redraw() => InvalidateVisual();

    bool IsBattery => Level >= 0;

    protected override Size MeasureOverride(Size available) =>
        IsBattery ? new Size(FontSize * 1.75, FontSize) : new Size(FontSize, FontSize);

    protected override void OnRender(DrawingContext dc)
    {
        var fg = (Foreground as SolidColorBrush)?.Color ?? Colors.White;
        double w = IsBattery ? FontSize * 1.75 : FontSize;
        double x = Math.Max(0, (ActualWidth - w) / 2), y = Math.Max(0, (ActualHeight - FontSize) / 2); // centrado si el espacio es mayor
        if (IsBattery)
        {
            dc.DrawImage(ThemeIcons.Battery(Level, Charging, fg), new Rect(x, y + FontSize * 0.08, w, FontSize * 0.97));
            return;
        }
        if (string.IsNullOrEmpty(Text)) return;
        dc.DrawImage(ThemeIcons.Symbol(Text, fg), new Rect(x, y, FontSize, FontSize));
    }
}
