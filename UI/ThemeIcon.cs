using System.Windows;
using System.Windows.Media;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Ícono del paquete del tema activo. Se usa en XAML (<c>&lt;ui:ThemeIcon Glyph="&amp;#xE701;" /&gt;</c>) o en código.
/// Se vuelve a dibujar solo al cambiar de tema, color o modo. Estados: normal, cursor encima, activo y deshabilitado.
/// </summary>
public sealed class ThemeIcon : FrameworkElement
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(ThemeIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(IconState), typeof(ThemeIcon),
        new FrameworkPropertyMetadata(IconState.Normal, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty HueProperty = DependencyProperty.Register(nameof(Hue), typeof(Color?), typeof(ThemeIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public IconState State { get => (IconState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    /// <summary>Color propio (alertas, estados); si no, el del paquete del tema.</summary>
    public Color? Hue { get => (Color?)GetValue(HueProperty); set => SetValue(HueProperty, value); }

    public ThemeIcon()
    {
        Width = Height = 24;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeIcons.Changed += Redraw;
        Unloaded += (_, _) => ThemeIcons.Changed -= Redraw;
    }

    public ThemeIcon(string glyph, double size, Color? hue = null) : this()
    {
        Glyph = glyph;
        Width = Height = size;
        Hue = hue;
    }

    void Redraw() => InvalidateVisual();

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsEnabledProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Glyph)) return;
        var img = ThemeIcons.Get(Glyph, IsEnabled ? State : IconState.Disabled, Hue);
        if (!IsEnabled) dc.PushOpacity(0.5);
        dc.DrawImage(img, new Rect(0, 0, ActualWidth, ActualHeight));
        if (!IsEnabled) dc.Pop();
    }
}
