using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AzuraShell.Core;

/// <summary>Estado visual de un ícono: cada paquete lo dibuja a su manera.</summary>
public enum IconState { Normal, Hover, Active, Disabled }

/// <summary>
/// Paquete de íconos de un tema: dibuja un símbolo (vectorial) dentro de la forma, el material y los efectos propios
/// del tema. El símbolo es el mismo para todos (mismo significado, mismas referencias); lo que cambia por completo es
/// la pieza que lo contiene. Para un tema nuevo basta con una clase nueva y registrarla en <see cref="ThemeIcons"/>.
/// </summary>
internal abstract class IconPainter
{
    /// <summary>Dibuja en un lienzo de 100 × 100.</summary>
    public abstract void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark);

    /// <summary>
    /// Símbolo suelto, sin placa (barra superior, dock, menús): mismo lienzo de 100 × 100. <paramref name="fg"/> es el
    /// color del texto de la barra y <paramref name="accent"/> el del tema.
    /// </summary>
    public virtual void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark) =>
        dc.DrawGeometry(new SolidColorBrush(fg), null, Symbol(glyph, 96));

    /// <summary>Emblema del tema para el menú principal de la barra (lienzo 100 × 100). false = usa el logo de Azura.</summary>
    public virtual bool PaintEmblem(DrawingContext dc, Color fg, Color accent, bool dark) => false;

    /// <summary>Batería en un lienzo de 180 × 100 (nivel 0–1).</summary>
    public virtual void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark) =>
        BatteryShape(dc, level, charging, fg, LevelColor(level, charging, fg), 22, 2);

    /// <summary>Batería básica: cuerpo con borde, borne y relleno según el nivel; rayo si se está cargando.</summary>
    protected static void BatteryShape(DrawingContext dc, double level, bool charging, Color frame, Color fill, double radius, double inset)
    {
        var body = new Rect(4, 18, 150, 64);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(A(frame, 0.55)), 7), body, radius, radius);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(frame, 0.55)), null, new Rect(160, 38, 14, 24), 5, 5);
        double w = Math.Max(10, (150 - 14 - inset * 2) * Math.Clamp(level, 0, 1));
        dc.DrawRoundedRectangle(new SolidColorBrush(fill), null, new Rect(11 + inset, 25 + inset, w, 50 - inset * 2), radius * 0.6, radius * 0.6);
        if (charging) Bolt(dc, frame);
    }

    protected static void Bolt(DrawingContext dc, Color c)
    {
        var bolt = Geometry.Parse("M 88,8 L 58,54 L 80,54 L 70,92 L 104,42 L 82,42 L 94,8 Z");
        dc.DrawGeometry(new SolidColorBrush(c), new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), bolt);
    }

    /// <summary>Verde al cargar, rojo con poca batería; si no, el color dado.</summary>
    protected static Color LevelColor(double level, bool charging, Color normal) =>
        charging ? Color.FromRgb(0x30, 0xD1, 0x58) : level <= 0.2 ? Color.FromRgb(0xFF, 0x45, 0x3A) : normal;

    protected static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb(255, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    // ---------------------------------------------------------------- utilidades comunes
    protected static readonly Rect Box = new(0, 0, 100, 100);

    protected static Color Lighten(Color c, double t) =>
        Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
    protected static Color Darken(Color c, double t) =>
        Color.FromArgb(c.A, (byte)(c.R * (1 - t)), (byte)(c.G * (1 - t)), (byte)(c.B * (1 - t)));
    protected static Color A(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
    protected static Color Gray(Color c) { byte y = (byte)(0.3 * c.R + 0.59 * c.G + 0.11 * c.B); return Color.FromRgb(y, y, y); }

    protected static LinearGradientBrush Vertical(Color top, Color bottom) => new(top, bottom, 90);

    /// <summary>Símbolo como geometría vectorial, centrado en (50, 50) con el tamaño de letra pedido.</summary>
    protected static Geometry Symbol(string glyph, double em) => ThemeIcons.SymbolGeometry(glyph, em);
}

/// <summary>
/// Sistema central de íconos. Todos los componentes piden aquí sus íconos (directamente o con el control
/// <c>ThemeIcon</c>) y reciben los del paquete del tema activo; al cambiar de tema, de color o de modo se
/// vuelven a dibujar solos. Los dibujos son vectoriales y se guardan en memoria una sola vez por combinación.
/// </summary>
internal static class ThemeIcons
{
    static readonly Dictionary<UiDesign, IconPainter> Painters = new()
    {
        [UiDesign.Cumbre] = new CumbreIcons(),
        [UiDesign.Azura] = new AzuraIcons(),
        [UiDesign.Hud] = new HudIcons(),
        [UiDesign.Isla] = new IslaIcons(),
        [UiDesign.Nexus] = new NexusIcons(),
        [UiDesign.Mecha] = new MechaIcons(),
    };
    static readonly IconPainter Fallback = new AzuraIcons();
    static readonly Dictionary<string, ImageSource> Cache = new();
    static readonly Dictionary<(string, double), Geometry> Symbols = new();
    static FontFamily? _font;

    /// <summary>Cambió el tema, el color o el modo: los íconos visibles se vuelven a dibujar.</summary>
    public static event Action? Changed;

    public static void Register(UiDesign d, IconPainter p) { Painters[d] = p; Invalidate(); }

    public static void Invalidate()
    {
        Cache.Clear();
        Changed?.Invoke();
    }

    static Settings S => ((App)Application.Current).Settings;

#if DEBUG
    /// <summary>Pruebas: hoja con los íconos de cada paquete (filas: temas y modos; columnas: símbolos y estados).</summary>
    public static void Sheet(string path)
    {
        string[] glyphs = { "\uE771", "\uE790", "\uE737", "\uE91B", "\uE75B", "\uE80F", "\uE8A1", "\uF0E2", "\uEC50", "\uE767", "\uE713", "\uE701", "\uE702", "\uEA8F", "\uE916", "\uE896" };
        var states = new[] { IconState.Normal, IconState.Hover, IconState.Active, IconState.Disabled };
        const int cell = 56, pad = 10;
        int cols = glyphs.Length + states.Length, rows = Painters.Count * 2;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            int r = 0;
            foreach (var (d, painter) in Painters)
                foreach (bool dark in new[] { true, false })
                {
                    double y = r * (cell + pad) + pad;
                    dc.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(0x1E, 0x1E, 0x22) : Color.FromRgb(0xEE, 0xEE, 0xF2)), null, new Rect(0, y - pad / 2, cols * (cell + pad) + pad, cell + pad));
                    var accent = (Color)ColorConverter.ConvertFromString(ThemeProfiles.Get(d).Accent);
                    var s = new Settings { Design = d, Accent = ThemeProfiles.Get(d).Accent };
                    for (int c = 0; c < cols; c++)
                    {
                        string g = c < glyphs.Length ? glyphs[c] : glyphs[0];
                        var st = c < glyphs.Length ? IconState.Normal : states[c - glyphs.Length];
                        var hue = st == IconState.Disabled ? Color.FromRgb(0x8E, 0x8E, 0x93) : HueFor(s, g);
                        var dg = new DrawingGroup();
                        using (var ic = dg.Open()) painter.Paint(ic, g, hue, st, dark);
                        dc.PushTransform(new TranslateTransform(pad + c * (cell + pad), y));
                        dc.PushTransform(new ScaleTransform(cell / 100.0, cell / 100.0));
                        dc.DrawDrawing(dg);
                        dc.Pop(); dc.Pop();
                    }
                    r++;
                }
        }
        int w = cols * (cell + pad) + pad, h = rows * (cell + pad) + pad;
        // segunda hoja: lo de las barras (emblema, símbolos y batería al 15, 60 y 100 %, cargando)
        var dv2 = new DrawingVisual();
        string[] bar = { "\uE701", "\uE995", "\uE721", "\uE70E", "\uE839" };
        using (var dc = dv2.RenderOpen())
        {
            int r = 0;
            foreach (var (d, painter) in Painters)
            {
                double y = r * 40 + 6;
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x22)), null, new Rect(0, y - 6, 640, 40));
                var accent = (Color)ColorConverter.ConvertFromString(ThemeProfiles.Get(d).Accent);
                double x = 10;
                void Put(Action<DrawingContext> paint, double cw, double ch)
                {
                    var g = new DrawingGroup();
                    using (var c = g.Open()) paint(c);
                    dc.PushTransform(new TranslateTransform(x, y + 4));
                    dc.PushTransform(new ScaleTransform(20 / 100.0, 20 / 100.0));
                    dc.DrawDrawing(g);
                    dc.Pop(); dc.Pop();
                    x += cw * 0.2 + 14;
                }
                Put(c => { if (!painter.PaintEmblem(c, Colors.White, accent, true)) c.DrawEllipse(Brushes.Gray, null, new Point(50, 50), 30, 30); }, 100, 100);
                foreach (var g in bar) Put(c => painter.PaintSymbol(c, g, Colors.White, accent, true), 100, 100);
                foreach (var (lv, ch) in new[] { (0.15, false), (0.6, false), (1.0, false), (0.6, true) }) Put(c => painter.PaintBattery(c, lv, ch, Colors.White, accent, true), 180, 100);
                r++;
            }
        }
        var bmp2 = new System.Windows.Media.Imaging.RenderTargetBitmap(640 * 2, (Painters.Count * 40 + 6) * 2, 192, 192, PixelFormats.Pbgra32);
        bmp2.Render(dv2);
        var enc2 = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc2.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp2));
        using (var f2 = System.IO.File.Create(System.IO.Path.ChangeExtension(path, ".barras.png"))) enc2.Save(f2);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }
#endif

    /// <summary>Ícono del tema activo para un símbolo. <paramref name="hue"/> fuerza un color (p. ej. rojo de alerta).</summary>
    public static ImageSource Get(string glyph, IconState st = IconState.Normal, Color? hue = null)
    {
        var s = S;
        bool dark = s.IsDarkNow();
        // Cyan Nexus: sin colores cálidos ni multicolor; solo se respeta un color forzado de alerta (rojo)
        // Neo Mecha: igual, la paleta es fría (cian tecnológico) y el rojo energético queda para alertas y pilotos
        if (hue is { } h && s.Design is UiDesign.Nexus or UiDesign.Mecha && !(h.R > 0xC0 && h.G < 0x70 && h.B < 0x90)) hue = null;
        var color = hue ?? HueFor(s, glyph);
        string key = $"{s.Design}|{glyph}|{st}|{color}|{dark}";
        if (Cache.TryGetValue(key, out var img)) return img;
        var painter = Painters.TryGetValue(s.Design, out var p) ? p : Fallback;
        var dg = new DrawingGroup();
        using (var dc = dg.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 100, 100)); // lienzo fijo: todos miden lo mismo
            painter.Paint(dc, glyph, st == IconState.Disabled ? Color.FromRgb(0x8E, 0x8E, 0x93) : color, st, dark);
        }
        dg.Freeze();
        var di = new DrawingImage(dg);
        di.Freeze();
        if (Cache.Count > 600) Cache.Clear();
        return Cache[key] = di;
    }

    static IconPainter Current(Settings s) => Painters.TryGetValue(s.Design, out var p) ? p : Fallback;

    /// <summary>Símbolo suelto del tema activo (barra superior, dock) en el color de texto dado.</summary>
    public static ImageSource Symbol(string glyph, Color fg)
    {
        var s = S;
        bool dark = s.IsDarkNow();
        var accent = Design.AccentColor(s);
        string key = $"sym|{s.Design}|{glyph}|{fg}|{accent}|{dark}";
        if (Cache.TryGetValue(key, out var img)) return img;
        return Cache[key] = Freeze(dc => Current(s).PaintSymbol(dc, glyph, fg, accent, dark), 100, 100);
    }

    /// <summary>Emblema del tema activo para la barra superior, o null si el tema usa el logo de Azura.</summary>
    public static ImageSource? Emblem(Color fg)
    {
        var s = S;
        bool dark = s.IsDarkNow();
        var accent = Design.AccentColor(s);
        string key = $"emb|{s.Design}|{fg}|{accent}|{dark}";
        if (Cache.TryGetValue(key, out var img)) return img;
        bool drawn = false;
        var result = Freeze(dc => drawn = Current(s).PaintEmblem(dc, fg, accent, dark), 100, 100);
        return drawn ? Cache[key] = result : null;
    }

    /// <summary>Batería del tema activo (lienzo 180 × 100).</summary>
    public static ImageSource Battery(double level, bool charging, Color fg)
    {
        var s = S;
        bool dark = s.IsDarkNow();
        var accent = Design.AccentColor(s);
        string key = $"bat|{s.Design}|{Math.Round(level, 2)}|{charging}|{fg}|{accent}|{dark}";
        if (Cache.TryGetValue(key, out var img)) return img;
        return Cache[key] = Freeze(dc => Current(s).PaintBattery(dc, level, charging, fg, accent, dark), 180, 100);
    }

    static ImageSource Freeze(Action<DrawingContext> paint, double w, double h)
    {
        var dg = new DrawingGroup();
        using (var dc = dg.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            paint(dc);
        }
        dg.Freeze();
        var di = new DrawingImage(dg);
        di.Freeze();
        if (Cache.Count > 600) Cache.Clear();
        return di;
    }

    /// <summary>
    /// Color de cada símbolo. En Cumbre, como en los ajustes de Mac, cada función tiene su color (Wi-Fi azul,
    /// sonido rosa, batería verde…); los demás temas usan su propio color de énfasis como identidad.
    /// </summary>
    /// <summary>Color propio de un símbolo en Cumbre (null si no tiene uno asignado).</summary>
    public static Color? CumbreHue(string glyph) =>
        CumbreHues.TryGetValue(glyph, out var hex) ? (Color)ColorConverter.ConvertFromString(hex)
        : BarHues.TryGetValue(glyph, out var h2) ? (Color)ColorConverter.ConvertFromString(h2) : null;

    // símbolos de las barras que no están en los ajustes (volumen por nivel, red, búsqueda…)
    static readonly Dictionary<string, string> BarHues = new()
    {
        ["\uE995"] = "#FF375F", ["\uE994"] = "#FF375F", ["\uE993"] = "#FF375F", ["\uE992"] = "#FF375F", ["\uE74F"] = "#8E8E93",
        ["\uE839"] = "#0A84FF", ["\uE874"] = "#0A84FF", ["\uE873"] = "#0A84FF", ["\uE872"] = "#0A84FF", ["\uEB55"] = "#8E8E93",
        ["\uE721"] = "#5E5CE6", ["\uE70E"] = "#AEAEB2", ["\uE71D"] = "#5E5CE6", ["\uE7F8"] = "#30B0C7",
        ["\uE707"] = "#FF9F0A", ["\uE823"] = "#64D2FF", ["\uE8D6"] = "#FF375F",
    };

    public static Color HueFor(Settings s, string glyph)
    {
        if (s.Design != UiDesign.Cumbre) return Design.AccentColor(s);
        if (CumbreHue(glyph) is { } own) return own;
        string[] palette = { "#0A84FF", "#5E5CE6", "#FF9F0A", "#34C759", "#FF375F", "#64D2FF", "#AF52DE" };
        return (Color)ColorConverter.ConvertFromString(palette[(glyph.Length > 0 ? glyph[0] : 0) % palette.Length]);
    }

    static readonly Dictionary<string, string> CumbreHues = new()
    {
        ["\uE771"] = "#AF52DE", // temas / personalizar
        ["\uE790"] = "#3A3A3C", // apariencia
        ["\uE737"] = "#0A84FF", // ventanas
        ["\uE91B"] = "#32ADE6", // fondos
        ["\uE8B0"] = "#5E5CE6", // cursores
        ["\uE75B"] = "#1C1C1E", // dock
        ["\uE80F"] = "#FF9F0A", // inicio
        ["\uE8A1"] = "#5AC8FA", // barra superior
        ["\uF0E2"] = "#34C759", // widgets
        ["\uEC50"] = "#2F80ED", // explorador
        ["\uE8B7"] = "#2F80ED", // carpetas
        ["\uE767"] = "#FF2D55", // sonido
        ["\uE713"] = "#8E8E93", // general
        ["\uE701"] = "#0A84FF", // Wi-Fi
        ["\uE702"] = "#0A84FF", // Bluetooth
        ["\uE709"] = "#FF9F0A", // modo avión
        ["\uE793"] = "#3A3A3C", // modo oscuro
        ["\uE708"] = "#FF9F0A", // luz nocturna
        ["\uEBC0"] = "#34C759", // ahorro
        ["\uE776"] = "#0A84FF", // accesibilidad
        ["\uE704"] = "#34C759", // zona Wi-Fi
        ["\uEC15"] = "#5E5CE6", // proyectar
        ["\uE72E"] = "#8E8E93", // bloqueo
        ["\uE74C"] = "#5E5CE6", // íconos de apps
        ["\uE8D2"] = "#8E8E93", // tipografía
        ["\uF4A5"] = "#64D2FF", // transparencias
        ["\uE945"] = "#FF375F", // animaciones
        ["\uE8BB"] = "#FF453A", // botones de ventana
        ["\uE7FB"] = "#AF52DE", // marco
        ["\uE7C4"] = "#1C1C1E", // isla
        ["\uE916"] = "#FF9F0A", // temporizador
        ["\uEA8F"] = "#FF3B30", // notificaciones
        ["\uE896"] = "#0A84FF", // descargas
        ["\uE720"] = "#FF9F0A", // micrófono
        ["\uE714"] = "#34C759", // cámara
        ["\uE787"] = "#FF3B30", // calendario
        ["\uE8F2"] = "#BF5AF2", // IA
        ["\uE9D9"] = "#8E8E93", // rendimiento
        ["\uE121"] = "#FF9F0A", // reloj
        ["\uE753"] = "#32ADE6", // clima
        ["\uE7F4"] = "#5E5CE6", // monitor
        ["\uE850"] = "#34C759", // batería
        ["\uE83F"] = "#34C759", // batería
        ["\uE7E8"] = "#8E8E93", // energía
        ["\uE8E5"] = "#0A84FF", // abrir
        ["\uE718"] = "#FF9F0A", // anclar
        ["\uE77B"] = "#8E8E93", // cuenta
    };

    static readonly Dictionary<char, bool> Known = new();

    static bool HasSymbol(char c)
    {
        if (Known.TryGetValue(c, out var ok)) return ok;
        ok = false;
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            if (new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt) && gt.CharacterToGlyphMap.ContainsKey(c))
            { ok = true; break; }
        return Known[c] = ok;
    }

    /// <summary>Símbolo de la fuente de íconos del sistema convertido en geometría (vectorial, sin pixelar).</summary>
    internal static Geometry SymbolGeometry(string glyph, double em)
    {
        if (Symbols.TryGetValue((glyph, em), out var g)) return g;
        _font ??= (FontFamily)Application.Current.FindResource("Icons");
        // un símbolo que no está en la fuente de íconos saldría de otra fuente (letras sueltas): se usa uno neutro
        if (glyph.Length == 1 && !HasSymbol(glyph[0])) glyph = "\uE74C";
        var ft = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                   new Typeface(_font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), em, Brushes.Black, 1.0);
        var geo = ft.BuildGeometry(new Point(0, 0));
        var b = geo.Bounds;
        if (!b.IsEmpty)
        {
            // centrado óptico: el centro de la tinta en el centro del lienzo
            geo.Transform = new TranslateTransform(50 - (b.Left + b.Width / 2), 50 - (b.Top + b.Height / 2));
            geo = geo.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute);
        }
        geo.Freeze();
        return Symbols[(glyph, em)] = geo;
    }
}

// =====================================================================================================
/// <summary>
/// Acabado «cristal líquido» compartido por los íconos de Cumbre (ajustes, centro de control, widgets, barra y dock):
/// una ficha de vidrio esmerilado translúcido con sombra suave, luz ambiental del color del ícono debajo, refracción
/// en el canto inferior, reflejo especular arriba, destello y un borde de luz que recorre el contorno. El símbolo
/// conserva su propio color (con volumen y brillo), el cristal lo rodea sin taparlo.
/// </summary>
public static class LiquidGlass
{
    static Color W(byte a) => Color.FromArgb(a, 255, 255, 255);
    static Color A(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);
    static Brush V(Color top, Color bottom) => new LinearGradientBrush(top, bottom, 90);
    public static Color Lighten(Color c, double k) => Color.FromRgb((byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k));
    public static Color Darken(Color c, double k) => Color.FromRgb((byte)(c.R * (1 - k)), (byte)(c.G * (1 - k)), (byte)(c.B * (1 - k)));

    /// <summary>Sombra, luz ambiental y cuerpo de vidrio (tinte = color del ícono, cantidad 0–1).</summary>
    public static void Body(DrawingContext dc, Rect r, double rad, Color tint, double amount, bool dark, bool neutralBase = false)
    {
        // sombra suave en capas (sin desenfoque real: varias capas tenues)
        for (int i = 4; i >= 1; i--)
        {
            var sr = new Rect(r.X - i * 0.6, r.Y + 1.2 + i * 0.9, r.Width + i * 1.2, r.Height + i * 0.6);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)((dark ? 34 : 18) * (5 - i) / 4), 0, 0, 0x08)), null, sr, rad + i, rad + i);
        }
        // luz ambiental del color del ícono, que se derrama por debajo
        var amb = new RadialGradientBrush(A(tint, dark ? 0.55 : 0.4), A(tint, 0));
        dc.DrawEllipse(amb, null, new Point(r.X + r.Width / 2, r.Bottom - r.Height * 0.04), r.Width * 0.48, r.Height * 0.16);
        // base neutra (opcional): el fondo de detrás no tiñe el color (un naranja sobre azul se vería verde)
        if (neutralBase) dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xD9, 0x2A, 0x2A, 0x30)), null, r, rad, rad);
        // vidrio esmerilado + tinte (más denso abajo, donde el cristal es más grueso)
        dc.DrawRoundedRectangle(dark ? V(W(0x4A), W(0x24)) : V(W(0xF2), W(0xC4)), null, r, rad, rad);
        var tb = new RadialGradientBrush { GradientOrigin = new Point(0.5, 0.95), Center = new Point(0.5, 0.8), RadiusX = 0.85, RadiusY = 0.85 };
        tb.GradientStops.Add(new GradientStop(A(tint, amount), 0));
        tb.GradientStops.Add(new GradientStop(A(tint, amount * 0.35), 1));
        dc.DrawRoundedRectangle(tb, null, r, rad, rad);
        // refracción: el canto inferior concentra la luz del color
        var inset = new Rect(r.X + 2.2, r.Y + 2.2, r.Width - 4.4, r.Height - 4.4);
        dc.DrawRoundedRectangle(null, new Pen(V(A(tint, 0), A(Lighten(tint, 0.45), dark ? 0.65 : 0.5)), 3.2), inset, rad - 2, rad - 2);
    }

    /// <summary>Reflejo especular, destello y borde de luz (se dibuja encima del símbolo).</summary>
    public static void Finish(DrawingContext dc, Rect r, double rad, bool dark, bool bright = false)
    {
        var shape = new RectangleGeometry(r, rad, rad);
        // reflejo: casquete de luz en la parte de arriba
        var cap = new CombinedGeometry(GeometryCombineMode.Intersect, shape,
            new EllipseGeometry(new Point(r.X + r.Width * 0.5, r.Y + r.Height * 0.02), r.Width * 0.66, r.Height * 0.44));
        dc.DrawGeometry(V(W(dark ? (byte)0x50 : (byte)0x80), W(0)), null, cap);
        // destello arriba a la izquierda
        var glint = new RadialGradientBrush(W(0xE6), W(0));
        dc.PushTransform(new RotateTransform(-32, r.X + r.Width * 0.24, r.Y + r.Height * 0.15));
        dc.DrawEllipse(glint, null, new Point(r.X + r.Width * 0.24, r.Y + r.Height * 0.15), r.Width * 0.11, r.Height * 0.05);
        dc.Pop();
        // borde de luz: intenso arriba a la izquierda, se apaga en medio y vuelve abajo a la derecha (luz que atraviesa)
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rim.GradientStops.Add(new GradientStop(W(bright ? (byte)0xFF : (byte)0xE6), 0));
        rim.GradientStops.Add(new GradientStop(W(dark ? (byte)0x26 : (byte)0x40), 0.5));
        rim.GradientStops.Add(new GradientStop(W(bright ? (byte)0xC0 : (byte)0x8C), 1));
        dc.DrawRoundedRectangle(null, new Pen(rim, 1.7), new Rect(r.X + 0.85, r.Y + 0.85, r.Width - 1.7, r.Height - 1.7), rad - 0.85, rad - 0.85);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x40 : (byte)0x1A, 0, 0, 0x10)), 0.8), r, rad, rad);
    }

    /// <summary>Símbolo con su color: sombra, cuerpo con volumen (claro arriba, profundo abajo), trazo engrosado y brillo.</summary>
    public static void Symbol(DrawingContext dc, Geometry sym, Color hue, double weight = 2.2, bool white = false)
    {
        var deep = Darken(hue, 0.5);
        dc.PushTransform(new TranslateTransform(0, 1.8));
        dc.DrawGeometry(new SolidColorBrush(A(deep, white ? 0.5 : 0.32)), new Pen(new SolidColorBrush(A(deep, white ? 0.5 : 0.32)), weight), sym);
        dc.Pop();
        Brush body = white ? V(Colors.White, Color.FromRgb(0xEC, 0xF0, 0xF8)) : V(Lighten(hue, 0.25), Darken(hue, 0.12));
        dc.DrawGeometry(body, new Pen(body, weight) { LineJoin = PenLineJoin.Round }, sym);
        // brillo en la mitad de arriba del propio símbolo
        var b = sym.Bounds;
        dc.PushClip(sym.GetWidenedPathGeometry(new Pen(Brushes.Black, weight)));
        dc.DrawRectangle(V(W(0x8C), W(0)), null, new Rect(b.X - 2, b.Y - 2, b.Width + 4, b.Height * 0.5));
        dc.Pop();
    }
}

/// <summary>
/// Cumbre: íconos de colores con acabado de cristal líquido. Cada función tiene su color (Wi-Fi azul, sonido rosa,
/// widgets verde…); el símbolo lo conserva y una ficha de vidrio translúcido lo rodea. Activo: el cristal se llena
/// del color y el símbolo pasa a blanco.
/// </summary>
internal sealed class CumbreIcons : IconPainter
{
    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var r = new Rect(5, 4, 90, 90);
        bool active = st == IconState.Active, hover = st == IconState.Hover;
        // tonos casi negros (Apariencia, Dock, Isla): sobre fondo oscuro pasan a grafito claro para leerse
        double lum = (0.299 * hue.R + 0.587 * hue.G + 0.114 * hue.B) / 255;
        if (dark && lum < 0.38) hue = LiquidGlass.Lighten(hue, 0.62);
        LiquidGlass.Body(dc, r, 25, hue, active ? 0.88 : hover ? 0.32 : 0.22, dark);
        LiquidGlass.Symbol(dc, Symbol(glyph, 50), hue, 2.2, white: active);
        LiquidGlass.Finish(dc, r, 25, dark, bright: hover || active);
    }

    // barra superior: el mismo símbolo de color, compacto, con su brillo de cristal y un canto de luz
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark)
    {
        var hue = ThemeIcons.CumbreHue(glyph) ?? fg;
        if (dark) hue = LiquidGlass.Lighten(hue, 0.3); // sobre la barra oscura, un punto más luminoso para leerse a 14 px
        var sym = Symbol(glyph, 92);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x40 : (byte)0x26, hue.R, hue.G, hue.B)), 9) { LineJoin = PenLineJoin.Round }, sym);
        LiquidGlass.Symbol(dc, sym, hue, 4.5);
    }

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        // cápsula de cristal con relleno verde brillante (rojo con poca carga)
        var body = new Rect(4, 18, 150, 64);
        dc.DrawRoundedRectangle(dark ? Vertical(Color.FromArgb(0x40, 255, 255, 255), Color.FromArgb(0x18, 255, 255, 255)) : Vertical(Color.FromArgb(0xCC, 255, 255, 255), Color.FromArgb(0x80, 255, 255, 255)), null, body, 22, 22);
        dc.DrawRoundedRectangle(Vertical(Color.FromArgb(0xB0, 255, 255, 255), Color.FromArgb(0x50, 255, 255, 255)), null, new Rect(159, 37, 12, 26), 6, 6);
        var c = charging ? Color.FromRgb(0x34, 0xC7, 0x59) : level <= 0.2 ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0x34, 0xC7, 0x59);
        double w = Math.Max(14, 136 * Math.Clamp(level, 0, 1));
        var fill = new Rect(11, 25, w, 50);
        dc.DrawRoundedRectangle(Vertical(LiquidGlass.Lighten(c, 0.3), LiquidGlass.Darken(c, 0.12)), null, fill, 16, 16);
        dc.DrawRoundedRectangle(Vertical(Color.FromArgb(0x99, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)), null, new Rect(fill.X + 4, fill.Y + 2, Math.Max(6, w - 8), 20), 10, 10);
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0xE6, 255, 255, 255), 0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, 255, 255, 255), 0.5));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x90, 255, 255, 255), 1));
        dc.DrawRoundedRectangle(null, new Pen(rim, 4), body, 22, 22);
        if (dark == false) dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 2), body, 22, 22);
        if (charging) Bolt(dc, Colors.White);
    }
}

// =====================================================================================================
/// <summary>
/// Azura: gema de cristal redonda. Degradado radial del color de énfasis, reflejo brillante arriba, aro de luz,
/// símbolo blanco azulado y un halo cuando está activo.
/// </summary>
internal sealed class AzuraIcons : IconPainter
{
    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var c = new Point(50, 50);
        if (st is IconState.Active or IconState.Hover)
        {
            var halo = new RadialGradientBrush(A(hue, st == IconState.Active ? 0.55 : 0.35), A(hue, 0));
            dc.DrawEllipse(halo, null, c, 50, 50);
        }
        var body = new RadialGradientBrush { GradientOrigin = new Point(0.32, 0.25), Center = new Point(0.4, 0.35), RadiusX = 0.75, RadiusY = 0.75 };
        body.GradientStops.Add(new GradientStop(Lighten(hue, 0.5), 0));
        body.GradientStops.Add(new GradientStop(hue, 0.45));
        body.GradientStops.Add(new GradientStop(Darken(hue, 0.6), 1));
        dc.DrawEllipse(body, null, c, 42, 42);
        // reflejo de cristal
        dc.DrawEllipse(Vertical(Color.FromArgb(0x80, 255, 255, 255), Color.FromArgb(0x00, 255, 255, 255)), null, new Point(50, 30), 30, 17);
        // aro de luz
        dc.DrawEllipse(null, new Pen(Vertical(Color.FromArgb(0x99, 255, 255, 255), A(Lighten(hue, 0.3), 0.5)), 2), c, 42, 42);
        var sym = Symbol(glyph, 44);
        dc.PushTransform(new TranslateTransform(0, 1.5));
        dc.DrawGeometry(new SolidColorBrush(A(Darken(hue, 0.7), 0.45)), null, sym);
        dc.Pop();
        dc.DrawGeometry(Vertical(Colors.White, Color.FromRgb(0xD3, 0xE5, 0xFF)), null, sym);
    }

    // barra: símbolo de cristal (degradado del texto hacia el énfasis) con un halo suave del énfasis
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark)
    {
        var sym = Symbol(glyph, 96);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(accent, dark ? 0.28 : 0.18)), 9) { LineJoin = PenLineJoin.Round }, sym);
        dc.DrawGeometry(Vertical(fg, Mix(fg, Lighten(accent, dark ? 0.35 : 0), 0.55)), null, sym);
    }

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        var body = new Rect(4, 16, 152, 68);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(accent, 0.12)), new Pen(Vertical(A(fg, 0.8), A(accent, 0.7)), 6), body, 34, 34);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(accent, 0.7)), null, new Rect(162, 38, 12, 24), 6, 6);
        var c = LevelColor(level, charging, accent);
        double w = Math.Max(16, 136 * Math.Clamp(level, 0, 1));
        var fill = new LinearGradientBrush(Lighten(c, 0.45), c, 90);
        dc.DrawRoundedRectangle(fill, null, new Rect(12, 24, w, 52), 26, 26);
        dc.DrawRoundedRectangle(Vertical(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)), null, new Rect(16, 26, Math.Max(8, w - 8), 20), 10, 10);
        if (charging) Bolt(dc, Colors.White);
    }
}

// =====================================================================================================
/// <summary>
/// Neo Fluent (diseño interno «Hud»): fichas de cristal oscuro con las esquinas de Windows 11, un velo de luz
/// arriba, borde de 1 px más claro arriba que abajo y una luz ambiental azul → violeta en una esquina. El símbolo,
/// limpio y blanco con un leve degradado hacia el azul. Nada de contornos de neón.
/// </summary>
internal sealed class HudIcons : IconPainter
{
    static readonly Color Violet = Design.NeoViolet;

    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var r = new Rect(5, 5, 90, 90);
        bool on = st is IconState.Active or IconState.Hover;
        // sombra suave (profundidad)
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(dark ? (byte)0x55 : (byte)0x22, 0, 0, 0x10)), null, new Rect(6, 8, 88, 90), 24, 24);
        // cuerpo: acrílico azul noche (oscuro) o perla (claro)
        dc.DrawRoundedRectangle(dark ? Vertical(Color.FromRgb(0x26, 0x2D, 0x44), Color.FromRgb(0x14, 0x18, 0x28))
                                     : Vertical(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE8, 0xEC, 0xF6)), null, r, 24, 24);
        // luz ambiental del color de la función, abajo a la derecha, con un toque violeta
        var amb = new RadialGradientBrush { Center = new Point(0.85, 0.95), GradientOrigin = new Point(0.85, 0.95), RadiusX = 0.85, RadiusY = 0.85 };
        amb.GradientStops.Add(new GradientStop(A(hue, on ? 0.75 : 0.55), 0));
        amb.GradientStops.Add(new GradientStop(A(Violet, on ? 0.30 : 0.18), 0.5));
        amb.GradientStops.Add(new GradientStop(A(Violet, 0), 1));
        dc.PushClip(new RectangleGeometry(r, 24, 24));
        dc.DrawRectangle(amb, null, r);
        dc.Pop();
        // velo de luz arriba
        dc.DrawRoundedRectangle(Vertical(Color.FromArgb(dark ? (byte)0x22 : (byte)0x99, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)), null, new Rect(5, 5, 90, 44), 24, 24);
        // borde fino de Fluent
        dc.DrawRoundedRectangle(null, new Pen(Vertical(Color.FromArgb(dark ? (byte)0x55 : (byte)0xFF, 255, 255, 255), dark ? Color.FromArgb(0x14, 255, 255, 255) : Color.FromArgb(0x26, 0x0A, 0x10, 0x24)), 1.6), new Rect(5.8, 5.8, 88.4, 88.4), 23.2, 23.2);
        if (st == IconState.Active)
            dc.DrawRoundedRectangle(null, new Pen(new LinearGradientBrush(hue, Violet, 0), 2.6), new Rect(3, 3, 94, 94), 26, 26);
        var sym = Symbol(glyph, 46);
        if (dark) dc.DrawGeometry(Vertical(Colors.White, Mix(Colors.White, Lighten(hue, 0.35), 0.45)), null, sym);
        else dc.DrawGeometry(Vertical(Darken(hue, 0.15), Mix(Darken(hue, 0.25), Violet, 0.35)), null, sym);
    }

    // barra: símbolo limpio del color del texto, con un leve paso al azul en la parte baja
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark) =>
        dc.DrawGeometry(Vertical(fg, Mix(fg, dark ? Lighten(accent, 0.4) : accent, 0.35)), null, Symbol(glyph, 96));

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        // batería de Windows 11, redondeada, con relleno azul → violeta
        var body = new Rect(5, 20, 148, 60);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(A(fg, 0.55)), 6), body, 16, 16);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(fg, 0.55)), null, new Rect(159, 39, 11, 22), 5, 5);
        double w = Math.Max(12, 132 * Math.Clamp(level, 0, 1));
        Brush fill = charging ? new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58))
                   : level <= 0.2 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A))
                   : new LinearGradientBrush(dark ? Lighten(accent, 0.15) : accent, Violet, 0);
        dc.DrawRoundedRectangle(fill, null, new Rect(13, 28, w, 44), 10, 10);
        if (charging) Bolt(dc, fg);
    }

    // emblema: flor de luz de tres pétalos (el fondo del tema), azul → violeta
    public override bool PaintEmblem(DrawingContext dc, Color fg, Color accent, bool dark)
    {
        var a = dark ? Lighten(accent, 0.1) : accent;
        void Pet(double angle, Color c0, Color c1, double op)
        {
            dc.PushTransform(new RotateTransform(angle, 50, 86));
            dc.PushOpacity(op);
            dc.DrawGeometry(new LinearGradientBrush(c0, c1, 90), null, Geometry.Parse("M 50,86 C 30,66 32,30 50,8 C 68,30 70,66 50,86 Z"));
            dc.Pop(); dc.Pop();
        }
        Pet(-48, Violet, a, 0.85);
        Pet(48, Violet, a, 0.85);
        Pet(0, Lighten(a, 0.35), a, 1);
        return true;
    }
}

internal sealed class IslaIcons : IconPainter
{
    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var r = new Rect(5, 5, 90, 90);
        Color top = dark ? Color.FromRgb(0x3C, 0x3C, 0x45) : Color.FromRgb(0x4A, 0x4A, 0x54), bottom = dark ? Color.FromRgb(0x17, 0x17, 0x1C) : Color.FromRgb(0x24, 0x24, 0x2B);
        if (st == IconState.Hover) { top = Lighten(top, 0.1); bottom = Lighten(bottom, 0.08); }
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), null, new Rect(5, 7, 90, 90), 30, 30);
        dc.DrawRoundedRectangle(Vertical(top, bottom), null, r, 30, 30);
        dc.DrawRoundedRectangle(null, new Pen(Vertical(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x08, 255, 255, 255)), 1.5), r, 30, 30);
        var sym = Symbol(glyph, 50);
        dc.DrawGeometry(Vertical(Lighten(hue, 0.45), hue), null, sym);
        if (st == IconState.Active) dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(hue), 3.5), new Rect(2, 2, 96, 96), 33, 33);
    }

    // emblema: una isla (píldora) con un punto lavanda encendido
    public override bool PaintEmblem(DrawingContext dc, Color fg, Color accent, bool dark)
    {
        dc.DrawRoundedRectangle(Vertical(Color.FromRgb(0x3C, 0x3C, 0x45), Color.FromRgb(0x10, 0x10, 0x14)), new Pen(new SolidColorBrush(A(fg, 0.5)), 4), new Rect(4, 28, 92, 44), 22, 22);
        dc.DrawEllipse(Vertical(Lighten(accent, 0.4), accent), null, new Point(72, 50), 11, 11);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(fg, 0.85)), null, new Rect(20, 45, 34, 10), 5, 5);
        return true;
    }

    // barra: símbolo en dos tonos (texto arriba, lavanda abajo)
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark) =>
        dc.DrawGeometry(Vertical(fg, dark ? Lighten(accent, 0.2) : Darken(accent, 0.25)), null, Symbol(glyph, 96));

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        // píldora de la isla: totalmente redonda, relleno lavanda
        var body = new Rect(4, 18, 152, 64);
        dc.DrawRoundedRectangle(new SolidColorBrush(A(fg, 0.12)), new Pen(new SolidColorBrush(A(fg, 0.5)), 5), body, 32, 32);
        dc.DrawEllipse(new SolidColorBrush(A(fg, 0.5)), null, new Point(166, 50), 7, 9);
        var c = LevelColor(level, charging, dark ? accent : Darken(accent, 0.2));
        double w = Math.Max(20, 136 * Math.Clamp(level, 0, 1));
        dc.DrawRoundedRectangle(Vertical(Lighten(c, 0.3), c), null, new Rect(12, 26, w, 48), 24, 24);
        if (charging) Bolt(dc, Colors.White);
    }
}

/// <summary>
/// Cyan Nexus: placas biseladas de obsidiana y pizarra (cristal ahumado), borde de 1 px en azul hielo, dos marcas
/// cian en esquinas opuestas y el símbolo de trazo fino en hielo → cian. Sin sombras difusas ni neón.
/// </summary>
internal sealed class NexusIcons : IconPainter
{
    static Geometry Bevel(Rect r, double c)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(r.Left + c, r.Top), true, true);
            x.LineTo(new Point(r.Right - c, r.Top), true, false);
            x.LineTo(new Point(r.Right, r.Top + c), true, false);
            x.LineTo(new Point(r.Right, r.Bottom - c), true, false);
            x.LineTo(new Point(r.Right - c, r.Bottom), true, false);
            x.LineTo(new Point(r.Left + c, r.Bottom), true, false);
            x.LineTo(new Point(r.Left, r.Bottom - c), true, false);
            x.LineTo(new Point(r.Left, r.Top + c), true, false);
        }
        g.Freeze();
        return g;
    }

    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var ice = Design.NexusIce;
        var r = new Rect(6, 6, 88, 88);
        var shape = Bevel(r, 16);
        bool hover = st == IconState.Hover, on = st == IconState.Active;
        Color top = Color.FromRgb(0x18, 0x2E, 0x40), bottom = Color.FromRgb(0x0A, 0x12, 0x1A);
        if (hover) { top = Lighten(top, 0.08); bottom = Lighten(bottom, 0.05); }
        dc.DrawGeometry(Vertical(top, bottom), null, shape);
        // luz interior del color de la función, muy contenida, abajo
        var amb = new RadialGradientBrush { Center = new Point(0.5, 1.05), GradientOrigin = new Point(0.5, 1.05), RadiusX = 0.7, RadiusY = 0.6 };
        amb.GradientStops.Add(new GradientStop(A(hue, on ? 0.40 : hover ? 0.30 : 0.20), 0));
        amb.GradientStops.Add(new GradientStop(A(hue, 0), 1));
        dc.PushClip(shape);
        dc.DrawRectangle(amb, null, r);
        // malla técnica tenue dentro de la placa
        var grid = new Pen(new SolidColorBrush(A(ice, 0.05)), 1);
        for (double x = 20; x < 94; x += 14) dc.DrawLine(grid, new Point(x, 6), new Point(x, 94));
        for (double y = 20; y < 94; y += 14) dc.DrawLine(grid, new Point(6, y), new Point(94, y));
        dc.Pop();
        // borde fino en hielo, con más luz arriba
        dc.DrawGeometry(null, new Pen(Vertical(A(ice, on ? 0.9 : 0.42), A(ice, on ? 0.45 : 0.12)), on ? 2.2 : 1.6), shape);
        // marcas cian en esquinas opuestas (en los biseles)
        var mark = new Pen(new SolidColorBrush(A(hue, on ? 1 : 0.85)), 3) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        dc.DrawLine(mark, new Point(6.5, 21), new Point(21, 6.5));
        dc.DrawLine(mark, new Point(79, 93.5), new Point(93.5, 79));
        var sym = Symbol(glyph, 44);
        dc.DrawGeometry(Vertical(Mix(Design.NexusText, ice, 0.35), Lighten(hue, 0.1)), null, sym);
    }

    // barra: símbolo de trazo fino en blanco telemetría que baja a azul hielo
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark) =>
        dc.DrawGeometry(Vertical(fg, Mix(fg, Design.NexusIce, 0.55)), null, Symbol(glyph, 96));

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        // batería técnica: cuerpo recto biselado y relleno en celdas cian
        var body = new Rect(5, 20, 148, 60);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(fg, 0.6)), 6), Bevel(body, 10));
        dc.DrawRectangle(new SolidColorBrush(A(fg, 0.6)), null, new Rect(159, 38, 10, 24));
        var c = LevelColor(level, charging, accent);
        int cells = 6, lit = (int)Math.Ceiling(Math.Clamp(level, 0, 1) * cells - 0.01);
        double cw = (148 - 24 - (cells - 1) * 5) / (double)cells;
        for (int i = 0; i < cells; i++)
        {
            var cell = new Rect(17 + i * (cw + 5), 31, cw, 38);
            dc.DrawRectangle(new SolidColorBrush(i < Math.Max(1, lit) ? c : A(fg, 0.10)), null, cell);
        }
        if (charging) Bolt(dc, fg);
    }

    // emblema: el nodo del fondo (cuadrado biselado con un rombo en el centro)
    public override bool PaintEmblem(DrawingContext dc, Color fg, Color accent, bool dark)
    {
        var ice = Design.NexusIce;
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(ice, 0.95)), 7), Bevel(new Rect(14, 14, 72, 72), 22));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(ice, 0.35)), 4), Bevel(new Rect(2, 2, 96, 96), 30));
        var d = new StreamGeometry();
        using (var x = d.Open())
        {
            x.BeginFigure(new Point(50, 32), true, true);
            x.LineTo(new Point(68, 50), true, false);
            x.LineTo(new Point(50, 68), true, false);
            x.LineTo(new Point(32, 50), true, false);
        }
        d.Freeze();
        dc.DrawGeometry(new SolidColorBrush(accent), null, d);
        return true;
    }
}

/// <summary>
/// Neo Mecha (anime de acción): viñetas inclinadas de grafito con contorno negro grueso, una sombra dura desplazada
/// (sin desenfoque, como en el manga), un tajo rojo energético en diagonal en la esquina, trama de puntos y el
/// símbolo en blanco frío con un contragolpe rojo. Sin brillos.
/// </summary>
internal sealed class MechaIcons : IconPainter
{
    /// <summary>Viñeta inclinada (paralelogramo): el borde superior adelantado a la derecha.</summary>
    internal static Geometry Panel(Rect r, double slant)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(r.Left + slant, r.Top), true, true);
            x.LineTo(new Point(r.Right, r.Top), true, false);
            x.LineTo(new Point(r.Right - slant, r.Bottom), true, false);
            x.LineTo(new Point(r.Left, r.Bottom), true, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Trama de puntos (semitono) que se desvanece hacia el centro desde una esquina.</summary>
    internal static void Halftone(DrawingContext dc, Rect r, Color c, double alpha)
    {
        var br = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));
        br.Freeze();
        for (double y = r.Top + 3; y < r.Bottom; y += 7)
            for (double x = r.Left + 3; x < r.Right; x += 7)
            {
                double k = 1 - ((x - r.Left) / r.Width + (r.Bottom - y) / r.Height) / 1.2;
                if (k <= 0.05) continue;
                dc.DrawEllipse(br, null, new Point(x, y), 1.6 * k, 1.6 * k);
            }
    }

    public override void Paint(DrawingContext dc, string glyph, Color hue, IconState st, bool dark)
    {
        var red = Design.MechaRed;
        bool hover = st == IconState.Hover, on = st == IconState.Active;
        var r = new Rect(5, 8, 84, 80);
        var shape = Panel(r, 14);
        // sombra dura desplazada: acero en reposo, roja al pasar o activa
        dc.PushTransform(new TranslateTransform(6, 5));
        dc.DrawGeometry(new SolidColorBrush(on || hover ? red : Color.FromRgb(0x26, 0x3B, 0x4B)), null, shape);
        dc.Pop();
        dc.DrawGeometry(Vertical(Color.FromRgb(0x1E, 0x2A, 0x36), Design.MechaObsidian), new Pen(new SolidColorBrush(Color.FromRgb(0x03, 0x05, 0x08)), 3.4) { LineJoin = PenLineJoin.Miter }, shape);
        dc.PushClip(shape);
        Halftone(dc, new Rect(5, 52, 44, 36), Design.MechaWhite, 0.10);
        // tajo rojo en diagonal en la esquina superior derecha
        var slash = new StreamGeometry();
        using (var x = slash.Open())
        {
            x.BeginFigure(new Point(66, 8), true, true);
            x.LineTo(new Point(89, 8), true, false);
            x.LineTo(new Point(89, 14), true, false);
            x.LineTo(new Point(78, 30), true, false);
            x.LineTo(new Point(62, 30), true, false);
        }
        slash.Freeze();
        dc.DrawGeometry(new SolidColorBrush(red), null, slash);
        dc.Pop();
        // símbolo blanco con contragolpe (rojo si es la función activa; cian como contrapunto si no)
        var sym = Symbol(glyph, 44);
        dc.PushTransform(new TranslateTransform(2.5, 2.5));
        dc.DrawGeometry(new SolidColorBrush(on ? red : A(hue == red ? Design.MechaCyan : hue, 0.85)), null, sym);
        dc.Pop();
        dc.DrawGeometry(new SolidColorBrush(Design.MechaWhite), null, sym);
    }

    // barra: símbolo blanco frío, recto y limpio
    public override void PaintSymbol(DrawingContext dc, string glyph, Color fg, Color accent, bool dark) =>
        dc.DrawGeometry(new SolidColorBrush(fg), null, Symbol(glyph, 96));

    public override void PaintBattery(DrawingContext dc, double level, bool charging, Color fg, Color accent, bool dark)
    {
        // batería inclinada con barras de energía en diagonal (blanco; rojo energético cuando queda poca)
        var body = new Rect(8, 20, 144, 60);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(fg, 0.7)), 6) { LineJoin = PenLineJoin.Miter }, Panel(body, 12));
        dc.DrawRectangle(new SolidColorBrush(A(fg, 0.7)), null, new Rect(156, 38, 10, 24));
        double lv = Math.Clamp(level, 0, 1);
        var c = charging ? Design.MechaCyan : lv <= 0.2 ? Design.MechaRed : fg;
        int cells = 6, lit = (int)Math.Ceiling(lv * cells - 0.01);
        for (int i = 0; i < cells; i++)
            dc.DrawGeometry(new SolidColorBrush(i < Math.Max(1, lit) ? c : A(fg, 0.10)), null, Panel(new Rect(22 + i * 20, 31, 16, 38), 6));
        if (charging) Bolt(dc, fg);
    }

    // emblema: casco samurái de anime (cimera en V roja, visor blanco) dentro de un tajo
    public override bool PaintEmblem(DrawingContext dc, Color fg, Color accent, bool dark)
    {
        var w = Design.MechaWhite;
        var crest = new StreamGeometry();
        using (var x = crest.Open())
        {
            x.BeginFigure(new Point(4, 4), true, true);
            x.LineTo(new Point(50, 46), true, false);
            x.LineTo(new Point(96, 4), true, false);
            x.LineTo(new Point(82, 32), true, false);
            x.LineTo(new Point(50, 58), true, false);
            x.LineTo(new Point(18, 32), true, false);
        }
        crest.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Design.MechaRed), null, crest);
        var helm = new StreamGeometry();
        using (var x = helm.Open())
        {
            x.BeginFigure(new Point(20, 58), true, true);
            x.LineTo(new Point(80, 58), true, false);
            x.LineTo(new Point(90, 80), true, false);
            x.LineTo(new Point(62, 98), true, false);
            x.LineTo(new Point(38, 98), true, false);
            x.LineTo(new Point(10, 80), true, false);
        }
        helm.Freeze();
        dc.DrawGeometry(new SolidColorBrush(w), null, helm);
        // visor: corte en V negro
        var visor = new StreamGeometry();
        using (var x = visor.Open())
        {
            x.BeginFigure(new Point(22, 70), true, true);
            x.LineTo(new Point(50, 80), true, false);
            x.LineTo(new Point(78, 70), true, false);
            x.LineTo(new Point(74, 78), true, false);
            x.LineTo(new Point(50, 88), true, false);
            x.LineTo(new Point(26, 78), true, false);
        }
        visor.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Design.MechaObsidian), null, visor);
        return true;
    }
}
