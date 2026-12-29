using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Reloj ambiental («Ambient Depth Clock»): reloj editorial de gran formato que flota sobre el fondo de pantalla, sin
/// tarjeta ni contenedor.
///
/// Composición centrada, en tres líneas:
///   · la hora, en cifras altas y esbeltas (Inter Display ExtraLight), con el a. m./p. m. pequeño y espaciado, apenas
///     superpuesto arriba a la derecha de los minutos (un hueco igual a la izquierda mantiene el centro);
///   · el día de la semana, en mayúsculas espaciadas de tamaño intermedio;
///   · la fecha completa, más pequeña y discreta.
/// Las proporciones salen todas del tamaño de las cifras: el conjunto crece o se reduce sin deformarse. En tamaños
/// pequeños el trazo engrosa un poco (ExtraLight → Light → Regular) y la fecha se acorta, para que se siga leyendo.
///
/// Profundidad ambiental (sin bisel, sin extrusión, sin sombras negras):
///   · luz ambiental: un resplandor muy difuso del color del fondo detrás de la composición;
///   · sombra difusa: la silueta de las cifras desenfocada, de un tono profundo del propio fondo (u halo claro sobre
///     fondos claros);
///   · sombra de contacto: la misma silueta, cercana y tenue, que despega las cifras del fondo;
///   · cara: las cifras con transparencia sutil, algo más presente arriba que abajo, dejan ver el fondo.
/// Las siluetas son pinceles de la propia composición (VisualBrush): no hay texto duplicado que mantener.
///
/// Adaptación: se mide la zona del fondo de pantalla que queda detrás (<see cref="WallpaperTone"/>: luminosidad,
/// complejidad y color dominante) al colocarlo, moverlo, cambiar de tamaño y cambiar el fondo. De ahí salen el tono
/// (claro sobre oscuro, oscuro sobre claro, siempre teñido del color dominante), la opacidad y la fuerza de las
/// sombras (más cuanto más compleja es la foto o más intermedia su luminosidad).
///
/// Coste: se redibuja solo al cambiar el minuto (sin animaciones); la medición del fondo va en segundo plano.
/// </summary>
internal sealed class AmbientClock : WidgetContent
{
    static readonly Uri FontUri = new("pack://application:,,,/Assets/Fonts/");
    const string Tracking = "\u202F"; // espacio fino que no corta la línea

    readonly WidgetConfig _cfg;
    readonly DesktopWidgets _host;
    readonly double _hero;
    readonly Grid _root;
    readonly StackPanel _face;
    readonly TextBlock _hours, _colon, _minutes, _ampm, _day, _date;
    readonly ColumnDefinition _leftPad, _rightPad;
    readonly System.Windows.Shapes.Rectangle _ambientShadow, _contactShadow;
    readonly BlurEffect _ambientBlur, _contactBlur;
    readonly System.Windows.Shapes.Ellipse _light;
    readonly LinearGradientBrush _faceMask;
    readonly FontWeight _baseWeight;
    int _shownMinute = -1, _shownDay = -1;
    bool _dark;
    Tone _tone = Tone.Unknown;
    string? _toneKey;
    Rect _toneRect = Rect.Empty;

    public override bool Frameless => true;

    public AmbientClock(WidgetSize s, WidgetConfig cfg, DesktopWidgets host) : base(s)
    {
        _cfg = cfg; _host = host;
        double scale = Math.Clamp(cfg.Scale <= 0 ? 1 : cfg.Scale, 0.5, 2.5);
        double h = _hero = Math.Round(s switch { WidgetSize.Pequeño => 92, WidgetSize.Mediano => 148, _ => 208 } * scale);
        var display = new FontFamily(FontUri, "./#Inter Display, Segoe UI Variable Display, Segoe UI");
        // trazo: fino en gran formato; un poco más firme cuando las cifras son pequeñas (legibilidad)
        var heroWeight = _baseWeight = FontWeight.FromOpenTypeWeight(h >= 170 ? 200 : h >= 90 ? 300 : 400);

        TextBlock Digits(string text = "")
        {
            var t = new TextBlock { Text = text, FontFamily = display, FontWeight = heroWeight, FontSize = h, VerticalAlignment = VerticalAlignment.Center };
            t.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            // sin el aire de la línea (ascendentes y descendentes que las cifras no usan): la composición queda compacta
            t.Margin = new Thickness(0, -h * 0.19, 0, -h * 0.21);
            return t;
        }
        _hours = Digits();
        _minutes = Digits();
        _colon = Digits(":");
        _colon.Margin = new Thickness(h * 0.015, -h * 0.25, h * 0.015, -h * 0.15); // los dos puntos, a la altura media de las cifras
        _colon.Opacity = 0.66;
        var digits = new StackPanel { Orientation = Orientation.Horizontal, Children = { _hours, _colon, _minutes } };

        // a. m./p. m.: pequeño, espaciado, apenas superpuesto al último dígito; la columna izquierda iguala su ancho
        _ampm = new TextBlock
        {
            FontFamily = display, FontWeight = FontWeights.Medium, FontSize = Math.Max(11, Math.Round(h * 0.12)),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-h * 0.04, h * 0.02, 0, 0),
        };
        _leftPad = new ColumnDefinition { Width = new GridLength(0) };
        _rightPad = new ColumnDefinition { Width = GridLength.Auto };
        _ampm.SizeChanged += (_, e) => _leftPad.Width = new GridLength(Math.Max(0, Math.Round(e.NewSize.Width + _ampm.Margin.Left)));
        var time = new Grid { ColumnDefinitions = { _leftPad, new ColumnDefinition { Width = GridLength.Auto }, _rightPad }, HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(digits, 1);
        Grid.SetColumn(_ampm, 2);
        time.Children.Add(digits);
        time.Children.Add(_ampm);

        _day = new TextBlock
        {
            FontFamily = display, FontWeight = h >= 110 ? FontWeights.Regular : FontWeights.Medium,
            FontSize = Math.Max(14, Math.Round(h * 0.135)), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, h * 0.12, 0, 0),
        };
        _date = new TextBlock
        {
            FontFamily = display, FontWeight = h >= 110 ? FontWeights.Light : FontWeights.Regular,
            FontSize = Math.Max(12.5, Math.Round(h * 0.1)), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, h * 0.035, 0, 0),
        };
        _day.Visibility = cfg.ShowDay ? Visibility.Visible : Visibility.Collapsed;
        _date.Visibility = cfg.ShowDate ? Visibility.Visible : Visibility.Collapsed;
        if (!cfg.ShowDay) _date.Margin = new Thickness(0, h * 0.12, 0, 0);

        _face = new StackPanel { Children = { time, _day, _date }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // transparencia sutil y degradada: más presente arriba, deja ver el fondo hacia abajo
        _faceMask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        time.OpacityMask = _faceMask;

        // capas de profundidad: siluetas de la composición (el color lo pone el relleno, la forma la máscara)
        // el pincel toma exactamente el rectángulo de la composición (no los límites de lo dibujado, que sobresalen)
        var silhouette = new VisualBrush(_face) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.RelativeToBoundingBox };
        _face.SizeChanged += (_, e) => silhouette.Viewbox = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        _ambientBlur = new BlurEffect { Radius = h * 0.16, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        _contactBlur = new BlurEffect { Radius = Math.Max(2, h * 0.025), KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        _ambientShadow = Silhouette(silhouette, _ambientBlur);
        _contactShadow = Silhouette(silhouette, _contactBlur);
        // luz ambiental: resplandor difuso sin bordes (se desvanece a cero mucho antes del contorno)
        _light = new System.Windows.Shapes.Ellipse { IsHitTestVisible = false, Margin = new Thickness(-h * 0.35, -h * 0.25, -h * 0.35, -h * 0.25) };

        // margen para que el desenfoque no se corte en el borde de la ventana
        double room = Math.Round(h * 0.3);
        _root = new Grid { Margin = new Thickness(room, room * 0.7, room, room * 0.9), Children = { _light, _ambientShadow, _contactShadow, _face } };
        _root.ClipToBounds = false;
        TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(_root, TextRenderingMode.Grayscale); // ventana transparente: sin ClearType
        _root.UseLayoutRounding = true;
        _root.SizeChanged += (_, _) => Resample();
        _root.Opacity = Math.Clamp(cfg.Opacity <= 0 ? 1 : cfg.Opacity, 0.3, 1);
        Root = _root;
    }

    System.Windows.Shapes.Rectangle Silhouette(VisualBrush shape, Effect blur)
    {
        var r = new System.Windows.Shapes.Rectangle { IsHitTestVisible = false, OpacityMask = shape, Effect = blur, RenderTransform = new TranslateTransform() };
        // ocupa exactamente lo que la cara (la máscara se alinea arriba a la izquierda, sin escalar)
        r.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding("ActualWidth") { Source = _face });
        r.SetBinding(FrameworkElement.HeightProperty, new System.Windows.Data.Binding("ActualHeight") { Source = _face });
        r.HorizontalAlignment = HorizontalAlignment.Center;
        r.VerticalAlignment = VerticalAlignment.Center;
        return r;
    }

    public override void Restyle(bool dark, double radius)
    {
        base.Restyle(dark, radius);
        _dark = dark;
        Paint();
        Resample(force: true);
        _shownMinute = -1; _shownDay = -1;
    }

    public override void OnMoved() => Resample();

    public override void Refresh(WidgetTick what)
    {
        if (what.HasFlag(WidgetTick.Wallpaper)) Resample(force: true);
        else if (what.HasFlag(WidgetTick.Minute)) Resample();
        var n = DateTime.Now;
        int minute = n.Hour * 60 + n.Minute;
        if (minute != _shownMinute)
        {
            _hours.Text = _cfg.Hour12 ? ((n.Hour + 11) % 12 + 1).ToString() : n.Hour.ToString("00");
            _minutes.Text = n.Minute.ToString("00");
            if (_cfg.Hour12)
            {
                _ampm.Text = Spaced(n.Hour < 12 ? "AM" : "PM");
                _ampm.Visibility = Visibility.Visible;
            }
            else
            {
                _ampm.Visibility = Visibility.Collapsed;
                _leftPad.Width = new GridLength(0);
            }
            _shownMinute = minute;
        }
        if (n.DayOfYear != _shownDay)
        {
            _day.Text = Spaced(n.ToString("dddd", Es).ToUpper(Es));
            _date.Text = Cap(n.ToString(_hero < 120 ? "d 'de' MMMM" : "d 'de' MMMM 'de' yyyy", Es));
            _shownDay = n.DayOfYear;
        }
    }

    /// <summary>Mayúsculas con espacios finos entre letras (tracking amplio).</summary>
    static string Spaced(string s) => string.Join(Tracking, s.ToCharArray());

    /// <summary>Mide el fondo detrás del reloj (en segundo plano) si cambió el fondo o el reloj se movió o creció.</summary>
    void Resample(bool force = false)
    {
        if (PresentationSource.FromVisual(_face) == null || _face.ActualWidth < 1) return;
        Rect r;
        try { r = new Rect(_face.PointToScreen(new Point(0, 0)), _face.PointToScreen(new Point(_face.ActualWidth, _face.ActualHeight))); }
        catch { return; }
        var key = WallpaperTone.CurrentKey();
        bool moved = _toneRect.IsEmpty || Math.Abs(r.X - _toneRect.X) > 8 || Math.Abs(r.Y - _toneRect.Y) > 8 || Math.Abs(r.Width - _toneRect.Width) > 8;
        if (!force && !moved && key == _toneKey) return;
        _toneRect = r; _toneKey = key;
        Task.Run(() => WallpaperTone.Sample(r)).ContinueWith(t =>
        {
            if (t.Result == _tone) return;
            _tone = t.Result;
            Paint();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Tono, opacidad y profundidad según el fondo que queda detrás.</summary>
    void Paint()
    {
        var t = _tone;
        double lum = t.Known ? t.Lum : (_dark ? 0.2 : 0.8);
        bool lightBg = lum > 0.58;
        double complexity = t.Known ? t.Complexity : 0.4;
        // dificultad de lectura: foto compleja o luminosidad intermedia (ni clara ni oscura)
        double need = Math.Clamp(complexity * 0.75 + (1 - Math.Abs(lum - 0.5) * 2) * 0.55, 0, 1);
        var hue = t.Known ? t.Dominant : (_dark ? Color.FromRgb(0x4A, 0x55, 0x78) : Color.FromRgb(0xA8, 0xB4, 0xCC));

        Color face, ambient, contact, light;
        double faceA, ambientA, contactA, lightA;
        if (!lightBg)
        {
            face = Mix(Colors.White, Mix(hue, Colors.White, 0.45), 0.16);    // blanco con un velo del color del fondo
            faceA = 0.80 + 0.17 * need;
            ambient = Mix(hue, Colors.Black, 0.78);                           // sombra del tono del fondo, nunca negro puro
            ambientA = 0.30 + 0.40 * need;
            contact = Mix(hue, Colors.Black, 0.85);
            contactA = 0.12 + 0.48 * need * need;                             // fondos complejos: sombra cercana más densa
            light = Mix(hue, Colors.White, 0.55);                             // luz ambiental del mismo color
            lightA = 0.10 + 0.06 * (1 - need);
        }
        else
        {
            face = Mix(Mix(hue, Colors.Black, 0.72), Color.FromRgb(0x12, 0x14, 0x1A), 0.35); // tinta del color del fondo
            faceA = 0.76 + 0.20 * need;
            ambient = Mix(hue, Colors.White, 0.85);                           // halo claro: separa sin ensuciar
            ambientA = 0.35 + 0.45 * need;
            contact = Mix(hue, Colors.White, 0.9);                            // sobre claro, el contacto también es luz
            contactA = 0.10 + 0.50 * need * need;
            light = Colors.White;
            lightA = 0.12 + 0.10 * need;
        }

        // foto compleja: el trazo sube un paso (ExtraLight → Light → Regular) para no perderse entre los detalles
        var weight = FontWeight.FromOpenTypeWeight(Math.Min(400, _baseWeight.ToOpenTypeWeight() + (need > 0.62 ? 100 : 0)));
        _hours.FontWeight = _colon.FontWeight = _minutes.FontWeight = weight;
        _contactBlur.Radius = Math.Max(2, _hero * (0.02 + 0.02 * need));
        var faceBrush = Frozen(face);
        _hours.Foreground = _colon.Foreground = _minutes.Foreground = _ampm.Foreground = _date.Foreground = faceBrush;
        // el día: en los temas con color propio, un matiz del acento armonizado con el tono de la cara;
        // en Cumbre, neutro como el resto
        var accent = (Application.Current.Resources["Accent"] as SolidColorBrush)?.Color ?? face;
        _day.Foreground = Design.IsCumbre(_host.S) ? faceBrush : Frozen(Mix(face, Readable(accent, lightBg), 0.45));

        _faceMask.GradientStops = Freeze(new GradientStopCollection
        {
            new(Color.FromArgb((byte)(255 * Math.Min(1, faceA + 0.03)), 0, 0, 0), 0.1),
            new(Color.FromArgb((byte)(255 * (faceA - 0.13)), 0, 0, 0), 0.9),
        });
        _day.Opacity = Math.Min(1, faceA + 0.02);
        _date.Opacity = faceA * 0.78;

        _ambientShadow.Fill = Frozen(Color.FromArgb((byte)(255 * Math.Clamp(ambientA, 0, 1)), ambient.R, ambient.G, ambient.B));
        ((TranslateTransform)_ambientShadow.RenderTransform).Y = lightBg ? 0 : _hero * 0.045; // luz cenital: cae hacia abajo
        _ambientBlur.Radius = _hero * (lightBg ? 0.12 : 0.16);
        _contactShadow.Fill = Frozen(Color.FromArgb((byte)(255 * Math.Clamp(contactA, 0, 1)), contact.R, contact.G, contact.B));
        ((TranslateTransform)_contactShadow.RenderTransform).Y = Math.Max(1, _hero * 0.012);

        var glow = new RadialGradientBrush
        {
            GradientStops =
            {
                new(Color.FromArgb((byte)(255 * lightA), light.R, light.G, light.B), 0),
                new(Color.FromArgb((byte)(255 * lightA * 0.45), light.R, light.G, light.B), 0.45),
                new(Color.FromArgb(0, light.R, light.G, light.B), 1),
            },
        };
        glow.Freeze();
        _light.Fill = glow;
    }

    static GradientStopCollection Freeze(GradientStopCollection c) { c.Freeze(); return c; }
    static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
    static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    /// <summary>El acento aclarado u oscurecido hasta leerse sobre el fondo.</summary>
    static Color Readable(Color accent, bool lightBg)
    {
        var c = accent;
        for (int i = 0; i < 12 && (lightBg ? Lum(c) > 0.3 : Lum(c) < 0.6); i++) c = Mix(c, lightBg ? Colors.Black : Colors.White, 0.18);
        return c;
    }
}
