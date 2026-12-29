using System.IO;
using System.Windows;
using System.Windows.Media;

namespace AzuraShell.Core;

/// <summary>
/// Diseño general de Azura. "Azura" es el estilo de cristal redondeado de siempre. El diseño interno «Hud»
/// es hoy el tema **Neo Fluent** (futurismo premium): una evolución de Fluent de Windows 11 con superficies
/// Mica/Acrylic azul noche y grafito, bordes finos de luz, esquinas de Windows 11, luz ambiental azul
/// eléctrico y violeta muy contenida y Segoe UI Variable. (Se mantiene el nombre interno por compatibilidad
/// con la configuración guardada.)
/// </summary>
public static class Design
{
    public const string HudAccent = "#3D7BFF";   // Neo Fluent: azul eléctrico
    public static readonly Color NeoViolet = Color.FromRgb(0x8B, 0x5C, 0xF6); // luz ambiental secundaria
    public const string AzuraAccent = "#2F7BFF";
    public const string IslaAccent = "#A78BFA";
    public const string CumbreAccent = "#0A84FF";
    // Cyan Nexus: obsidiana abisal, pizarra translúcida, cian eléctrico, azul hielo neón y blanco telemetría
    public const string NexusAccent = "#38BDF8";
    public static readonly Color NexusAbyss = Color.FromRgb(0x0A, 0x10, 0x17);
    public static readonly Color NexusSlate = Color.FromRgb(0x12, 0x22, 0x2F);
    public static readonly Color NexusIce = Color.FromRgb(0x7D, 0xD3, 0xFC);
    public static readonly Color NexusText = Color.FromRgb(0xE2, 0xE8, 0xF0);
    // Neo Mecha: negro obsidiana, grafito mecánico, azul acero, cian tecnológico, ámbar industrial y blanco frío
    public const string MechaAccent = "#FF9A3C";   // ámbar industrial: el color principal del tema (luces de cabina, metal caliente)
    public static readonly Color MechaCyan = Color.FromRgb(0x55, 0xC7, 0xE8);
    public static readonly Color MechaObsidian = Color.FromRgb(0x0B, 0x11, 0x18);
    public static readonly Color MechaGraphite = Color.FromRgb(0x15, 0x1F, 0x29);
    public static readonly Color MechaSteel = Color.FromRgb(0x26, 0x3B, 0x4B);
    public static readonly Color MechaAmber = Color.FromRgb(0xFF, 0x9A, 0x3C);
    /// <summary>Solo para avisos (batería baja): el ámbar del tema no debe confundirse con una alerta.</summary>
    public static readonly Color MechaAlert = Color.FromRgb(0xE5, 0x48, 0x4D);
    public static readonly Color MechaWhite = Color.FromRgb(0xDC, 0xE7, 0xEF);
    const string InterUri = "pack://application:,,,/Assets/Fonts/";

    static readonly string[] PaletteKeys =
        { "Text", "SubText", "CardBg", "CardHover", "NavSelected", "ControlBg", "ControlBorder", "TrackOff", "MenuBg", "CardBorder" };

    public static bool IsHud(Settings s) => s.Design == UiDesign.Hud;
    public static bool IsIsla(Settings s) => s.Design == UiDesign.Isla;
    public static bool IsCumbre(Settings s) => s.Design == UiDesign.Cumbre;
    public static bool IsNexus(Settings s) => s.Design == UiDesign.Nexus;
    public static bool IsMecha(Settings s) => s.Design == UiDesign.Mecha;

    /// <summary>Nombre corto del estilo (íconos, carpetas de íconos del Explorador).</summary>
    public static string Style(Settings s) => s.Design switch { UiDesign.Hud => "hud", UiDesign.Isla => "isla", UiDesign.Cumbre => "cumbre", UiDesign.Nexus => "nexus", UiDesign.Mecha => "mecha", _ => "azura" };

    /// <summary>Esquina de DWM para las superficies de Azura (2 redondeada, 3 redondeada pequeña, 1 recta).</summary>
    public static int Corner(Settings s, int normal) => (IsNexus(s) || IsMecha(s)) && normal == 2 ? 3 : normal; // Nexus y Mecha: esquinas mínimas

    public static Color AccentColor(Settings s) => ThemeService.ParseColor(s.Accent);

    /// <summary>
    /// Material de la barra superior de cada tema: la identidad que comparten la barra y la isla dinámica.
    /// La barra lo dibuja tal cual (tinte sobre el desenfoque + velo en degradado + luz); la isla deriva de él
    /// (<see cref="IslandLook(Settings, bool)"/>), así que al cambiar de tema o de modo los dos cambian juntos.
    /// </summary>
    /// <param name="Tint">Tinte base de la barra (TopBarTint) y su opacidad (según el nivel de vidrio; 0 en Cumbre).</param>
    /// <param name="VeilTop">Velo de la barra arriba (con su opacidad).</param>
    /// <param name="VeilBottom">Velo de la barra abajo.</param>
    /// <param name="Glow">Luz del tema sobre la barra (Neo Fluent: azul → violeta desde el centro); null = ninguna.</param>
    /// <param name="Line">Color del canto (la línea de luz de la barra), sin opacidad.</param>
    /// <param name="Clear">Barra sin desenfoque (Cumbre: transparente como en Tahoe).</param>
    /// <param name="BarHeight">Alto de la barra (DIP).</param>
    public sealed record ChromeLook(Color Tint, double TintAlpha, Color VeilTop, Color VeilBottom, Brush? Glow, Color Line, bool Clear, double BarHeight)
    {
        /// <summary>Color que se ve en la barra a esa altura (0 arriba, 1 abajo): el velo sobre el tinte.</summary>
        public Color Tone(double t)
        {
            Color v = Lerp(VeilTop, VeilBottom, t);
            double au = v.A / 255.0, al = TintAlpha, A = au + al * (1 - au);
            if (A <= 0.001) return Color.FromArgb(0, v.R, v.G, v.B);
            byte Ch(byte u, byte l) => (byte)Math.Round((u * au + l * al * (1 - au)) / A);
            return Color.FromArgb((byte)Math.Round(A * 255), Ch(v.R, Tint.R), Ch(v.G, Tint.G), Ch(v.B, Tint.B));
        }

        /// <summary>Velo de la barra como pincel vertical.</summary>
        public Brush Veil() { var g = new LinearGradientBrush(VeilTop, VeilBottom, 90); g.Freeze(); return g; }
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>Base del tinte de ventanas y barra de cada tema (la misma que usa Glass.UpdateTints).</summary>
    public static Color WinBase(Settings s, bool dark) =>
        IsHud(s) ? HudBases(dark).win : IsIsla(s) ? IslaBases(dark).win : IsCumbre(s) ? CumbreBases(dark).win : IsNexus(s) ? NexusBases().win : IsMecha(s) ? MechaBases().win
        : dark ? Color.FromRgb(0x0A, 0x15, 0x30) : Color.FromRgb(0xF2, 0xF6, 0xFD);

    /// <summary>Opacidad del tinte de la barra según el nivel de vidrio (1 sin transparencias).</summary>
    public static double BarTintAlpha(Settings s) => !s.SystemTransparency ? 1 : IsNexus(s) || IsMecha(s) ? (s.GlassLevel == GlassLevel.Sutil ? 0.86 : 0.74) : s.GlassLevel switch
    {
        GlassLevel.Sutil => 0.62,
        GlassLevel.Alta => 0.18,
        _ => 0.40,
    };

    /// <summary>Material de la barra superior del tema y modo (ver <see cref="ChromeLook"/>).</summary>
    public static ChromeLook Chrome(Settings s, bool dark)
    {
        var ac = AccentColor(s);
        static Color C(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
        if (IsCumbre(s))
            // barra de menú transparente (sin tinte ni desenfoque): solo un velo que asegura la lectura
            return new ChromeLook(Colors.Black, 0, dark ? C(0x52, 0, 0, 0) : C(0x66, 0xFF, 0xFF, 0xFF), dark ? C(0x1C, 0, 0, 0) : C(0x26, 0xFF, 0xFF, 0xFF),
                null, dark ? Colors.White : Colors.Black, true, 26);
        var tint = WinBase(s, dark);
        double ta = BarTintAlpha(s);
        if (IsHud(s))
        {
            // luz ambiental azul y violeta muy tenue que baja desde el centro, sin líneas de neón
            var vi = NeoViolet;
            var g = new RadialGradientBrush { Center = new Point(0.5, -0.4), GradientOrigin = new Point(0.5, -0.4), RadiusX = 0.38, RadiusY = 1.9 };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x2A : (byte)0x18, ac.R, ac.G, ac.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x14 : (byte)0x0A, vi.R, vi.G, vi.B), 0.55));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, vi.R, vi.G, vi.B), 1));
            g.Freeze();
            return new ChromeLook(tint, ta, dark ? C(0xA6, 0x12, 0x16, 0x24) : C(0xB8, 0xF8, 0xF9, 0xFD), dark ? C(0xC0, 0x0C, 0x10, 0x1C) : C(0xC8, 0xEE, 0xF1, 0xF8),
                g, Lerp(ac, vi, 0.5), false, 32);
        }
        if (IsNexus(s))
        {
            // cristal ahumado de obsidiana; una luz cian muy contenida en el centro (donde se une la isla) y un
            // canto de azul hielo como línea de luz
            var g = new RadialGradientBrush { Center = new Point(0.5, 1.2), GradientOrigin = new Point(0.5, 1.2), RadiusX = 0.30, RadiusY = 1.6 };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x1C, ac.R, ac.G, ac.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, ac.R, ac.G, ac.B), 1));
            g.Freeze();
            return new ChromeLook(tint, ta, C(0xB8, 0x0A, 0x10, 0x17), C(0xCC, 0x0C, 0x15, 0x1E), g, NexusIce, false, 32);
        }
        if (IsMecha(s))
        {
            // barra de anime de acción: grafito casi opaco, una franja roja cortada en diagonal bajo el emblema y
            // un trazo cian que la sigue (como el titular de una viñeta); canto inferior rojo
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.35), MappingMode = BrushMappingMode.RelativeToBoundingBox };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, ac.R, ac.G, ac.B), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, ac.R, ac.G, ac.B), 0.022));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.022));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.027));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, MechaCyan.R, MechaCyan.G, MechaCyan.B), 0.027));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, MechaCyan.R, MechaCyan.G, MechaCyan.B), 0.030));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.030));
            g.Freeze();
            return new ChromeLook(tint, ta, C(0xD8, 0x0B, 0x11, 0x18), C(0xE4, 0x10, 0x16, 0x1E), g, ac, false, 32);
        }
        if (IsIsla(s))
            return new ChromeLook(tint, ta, dark ? C(0x99, 0x0E, 0x0E, 0x10) : C(0x8C, 0xFA, 0xFA, 0xFC), dark ? C(0x66, 0x0E, 0x0E, 0x10) : C(0x66, 0xF2, 0xF2, 0xF5),
                null, dark ? Colors.White : Colors.Black, false, 32);
        // Azura: vidrio azul profundo y uniforme
        return new ChromeLook(tint, ta, dark ? C(0x8C, 0x14, 0x22, 0x46) : C(0x90, 0xF4, 0xF7, 0xFD), dark ? C(0xB0, 0x0A, 0x12, 0x2A) : C(0xB4, 0xE6, 0xEC, 0xF8),
            null, dark ? Colors.White : Color.FromRgb(0x0F, 0x25, 0x57), false, 32);
    }

    /// <summary>Aspecto de la isla dinámica en cada tema (una sola isla para todos; solo cambia su piel).</summary>
    /// <param name="Surface">Superficie con vidrio: arriba el mismo tono que la barra y más densa hacia abajo (lectura).</param>
    /// <param name="Solid">Superficie sin desenfoque (transparencias apagadas o no disponibles): el mismo tono, opaco.</param>
    /// <param name="Edge">Canto de luz interior (la línea de luz de la barra; nunca un contorno ni una sombra por fuera).</param>
    /// <param name="Radius">Radio de las esquinas inferiores, el mismo en reposo, aviso y desplegada.</param>
    /// <param name="Light">Variante clara (misma forma, radio y canto; superficie y textos claros).</param>
    public sealed record IslandStyle(Brush Surface, Color Solid, Brush Edge, double Radius, bool Light = false)
    {
        /// <summary>Rebote al estirarse (0 = sin rebote): el carácter del movimiento del tema.</summary>
        public double Spring { get; init; } = 0.3;
        /// <summary>Color de las barras sin color propio (volumen, progreso de la música); null = el color del texto.</summary>
        public Color? Meter { get; init; }
        /// <summary>Reflejo o luz sobre la superficie (la misma luz que la barra); null = sin reflejo.</summary>
        public Brush? Sheen { get; init; }
        /// <summary>Material de vidrio: desenfoca lo que hay detrás (capa de composición de Windows, con bordes suavizados).</summary>
        public bool Glass { get; init; } = true;
    }

    /// <summary>
    /// Piel de la isla. Cada tema tiene una sola identidad con dos variantes: oscura (la de siempre) y clara
    /// (vidrio blanco o perla, canto de luz más marcado abajo y sombra suave), elegida por el modo actual.
    /// </summary>
    public static IslandStyle IslandLook(Settings s) => IslandLook(s, s.IsDarkNow());

    public static IslandStyle IslandLook(Settings s, bool dark)
    {
        var look = IslandSkin(s, dark);
        var ac = AccentColor(s);
        // movimiento y barras: Neo Fluent preciso y con el énfasis atenuado (sin saturación neón); Azura con su
        // énfasis; Cumbre e Isla con rebote suave y barras del color del texto, como el sistema de los teléfonos
        Color Soft(Color c, double k) { var g = dark ? 0xC8 : 0x50; return Color.FromRgb((byte)(c.R + (g - c.R) * k), (byte)(c.G + (g - c.G) * k), (byte)(c.B + (g - c.B) * k)); }
        return s.Design switch
        {
            UiDesign.Hud => look with { Spring = 0.12, Meter = Soft(ac, 0.28) },
            UiDesign.Nexus => look with { Spring = 0.05, Meter = ac }, // movimiento preciso, barras cian
            UiDesign.Mecha => look with { Spring = 0.10, Meter = ac },  // golpe de anime: entra rápido con un rebote corto
            UiDesign.Azura => look with { Spring = 0.24, Meter = Soft(ac, 0.10) },
            _ => look with { Spring = 0.32, Meter = null },
        };
    }

    /// <summary>
    /// Isla derivada del material de la barra (<see cref="Chrome"/>): misma paleta y mismo vidrio. Arriba, donde se
    /// junta con la barra, tiene el tono que muestra la barra; hacia abajo el mismo color se vuelve más denso para
    /// que el contenido se lea sobre cualquier ventana. Canto = la línea de luz de la barra; Neo Fluent repite su luz.
    /// </summary>
    static IslandStyle IslandSkin(Settings s, bool dark)
    {
        var c = Chrome(s, dark);
        var top = c.Tone(0.5);
        var bottom = c.Tone(1);
        // opacidades: arriba al menos la de un objeto distinguible; abajo la de lectura (algo más en claro)
        byte topA = (byte)Math.Max(top.A, dark ? 0x70 : 0x90), denseA = dark ? (byte)0xD2 : (byte)0xDE;
        var hue = Color.FromRgb(bottom.R, bottom.G, bottom.B);
        if (c.Clear) hue = dark ? Color.FromRgb(0x0A, 0x0A, 0x0C) : Color.FromRgb(0xFA, 0xFA, 0xFC); // velo neutro de Cumbre
        double fade = c.BarHeight + 26;
        var surface = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, fade) };
        surface.GradientStops.Add(new GradientStop(Color.FromArgb(topA, hue.R, hue.G, hue.B), 0));
        surface.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Max(topA, Math.Max(bottom.A, (byte)((topA + denseA) / 2))), hue.R, hue.G, hue.B), c.BarHeight / fade));
        surface.GradientStops.Add(new GradientStop(Color.FromArgb(denseA, hue.R, hue.G, hue.B), 1));
        surface.Freeze();
        var solid = Color.FromRgb(hue.R, hue.G, hue.B);
        // canto: la línea de luz de la barra, algo más presente (la isla es un objeto que cuelga de ella)
        var ln = c.Line;
        var edge = new LinearGradientBrush(Color.FromArgb(0, ln.R, ln.G, ln.B), Color.FromArgb(IsNexus(s) || IsMecha(s) ? (byte)0x8C : IsHud(s) ? (byte)(dark ? 0x70 : 0x5C) : dark ? (byte)0x34 : (byte)0x22, ln.R, ln.G, ln.B), 90);
        edge.Freeze();
        // reflejo: el velo esmerilado de la barra (blanco arriba que se desvanece); en Neo Fluent, su misma luz
        Brush sheen = c.Glow ?? new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(dark ? (byte)0x14 : (byte)0x70, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.55),
        }, 90).AsFrozen();
        double radius = IsMecha(s) ? 3 : IsNexus(s) ? 8 : IsHud(s) ? 12 : IsCumbre(s) || IsIsla(s) ? 20 : 16;
        return new IslandStyle(surface, solid, edge, radius, !dark) { Sheen = sheen };
    }

    /// <summary>Recursos de forma y decoración. Se llama al final de Glass.UpdateTints.</summary>
    public static void Apply(ResourceDictionary app, Settings s, bool dark)
    {
        bool hud = IsHud(s), isla = IsIsla(s), cumbre = IsCumbre(s), nexus = IsNexus(s), mecha = IsMecha(s);
        // ajustes: botones semáforo, o los de Windows 11 a la derecha en Neo Fluent, Cyan Nexus y Neo Mecha
        app["MacCaptionVis"] = hud || nexus || mecha ? Visibility.Collapsed : Visibility.Visible;
        app["FluentCaptionVis"] = hud || nexus || mecha ? Visibility.Visible : Visibility.Collapsed;
        // Neo Fluent: las medidas de Windows 11 (8 px superficies, 4–6 px controles), algo más generosas;
        // Cyan Nexus: geometría angular (esquinas casi rectas)
        app["RadiusL"] = new CornerRadius(mecha ? 2 : nexus ? 6 : hud ? 10 : isla ? 18 : cumbre ? 14 : 12);
        app["RadiusM"] = new CornerRadius(mecha ? 1 : nexus ? 4 : hud ? 7 : isla ? 12 : cumbre ? 9 : 8);
        app["RadiusS"] = new CornerRadius(mecha ? 0 : nexus ? 3 : hud ? 5 : isla ? 9 : cumbre ? 7 : 6);
        app["RadiusRound"] = new CornerRadius(mecha ? 2 : nexus ? 6 : 21);
        if (mecha && s.ThemeFonts)
        {
            // Rajdhani (encabezados técnicos), Segoe UI Variable (texto, máxima legibilidad) y JetBrains Mono (datos)
            app["Ui"] = new FontFamily("Segoe UI Variable Text, Segoe UI");
            app["UiDisplay"] = new FontFamily(new Uri(InterUri), "./#Rajdhani, Segoe UI Variable Display, Segoe UI");
            app["UiNum"] = new FontFamily(new Uri(InterUri), "./#JetBrains Mono, Segoe UI Variable Text, Segoe UI");
        }
        else if (nexus && s.ThemeFonts)
        {
            // Space Grotesk (encabezados) y JetBrains Mono (texto y datos), libres (SIL OFL), incluidas en Azura
            app["Ui"] = new FontFamily(new Uri(InterUri), "./#JetBrains Mono, Segoe UI Variable Text, Segoe UI");
            app["UiDisplay"] = new FontFamily(new Uri(InterUri), "./#Space Grotesk, Segoe UI Variable Display, Segoe UI");
            app["UiNum"] = new FontFamily(new Uri(InterUri), "./#JetBrains Mono, Segoe UI Variable Text, Segoe UI");
        }
        else if (cumbre && s.ThemeFonts)
        {
            // Inter (libre, SIL OFL), incluida en Azura: la más cercana a la tipografía de sistema de Mac
            app["Ui"] = new FontFamily(new Uri(InterUri), "./#Inter, Segoe UI Variable Text, Segoe UI");
            app["UiDisplay"] = new FontFamily(new Uri(InterUri), "./#Inter Display, ./#Inter, Segoe UI Variable Display, Segoe UI");
            app["UiNum"] = new FontFamily(new Uri(InterUri), "./#Inter, Segoe UI Variable Text, Segoe UI");
        }
        else
        {
            app["Ui"] = new FontFamily("Segoe UI Variable Text, Segoe UI");
            app["UiDisplay"] = new FontFamily("Segoe UI Variable Display, Segoe UI");
            app["UiNum"] = new FontFamily("Segoe UI Variable Text, Segoe UI");
        }
        if (isla) { IslaPalette(app, s, dark); return; }
        if (cumbre) { CumbrePalette(app, s, dark); return; }
        if (nexus) { NexusPalette(app, s); return; }
        if (mecha) { MechaPalette(app, s); return; }
        if (!hud)
        {
            app["HudGrid"] = Brushes.Transparent;
            // quitar la paleta HUD: vuelven a valer los colores del tema claro/oscuro
            foreach (var k in PaletteKeys) app.Remove(k);
            return;
        }

        NeoPalette(app, s, dark);
    }

    /// <summary>
    /// Neo Fluent: grafito azul noche neutro, capas con un velo blanco muy leve (como Mica/Acrylic), bordes de
    /// 1 px con luz arriba (el «stroke» de Fluent) y el color de énfasis reservado a lo activo. Sin cuadrículas,
    /// sin marcos de visor y sin neón.
    /// </summary>
    static void NeoPalette(ResourceDictionary app, Settings s, bool dark)
    {
        var ac = AccentColor(s);
        Color W(byte a) => Color.FromArgb(a, 0xFF, 0xFF, 0xFF);
        Color K(byte a) => Color.FromArgb(a, 0x0A, 0x10, 0x24);
        app["Text"] = Solid(dark ? Color.FromRgb(0xF2, 0xF4, 0xFA) : Color.FromRgb(0x0E, 0x12, 0x20));
        app["SubText"] = Solid(dark ? Color.FromRgb(0x9A, 0xA3, 0xBA) : Color.FromRgb(0x5B, 0x63, 0x78));
        app["CardBg"] = Solid(dark ? W(0x0B) : W(0xB3));
        app["CardHover"] = Solid(dark ? W(0x14) : W(0xE6));
        app["NavSelected"] = Solid(dark ? Color.FromArgb(0x24, ac.R, ac.G, ac.B) : Color.FromArgb(0x1C, ac.R, ac.G, ac.B));
        app["ControlBg"] = Solid(dark ? W(0x10) : W(0xD9));
        app["ControlBorder"] = Stroke(dark ? W(0x1F) : K(0x1A), dark ? W(0x0D) : K(0x2A));
        app["TrackOff"] = Solid(dark ? W(0x26) : K(0x26));
        app["MenuBg"] = Solid(dark ? Color.FromArgb(0xF2, 0x14, 0x18, 0x26) : Color.FromArgb(0xF5, 0xF9, 0xFA, 0xFD));
        app["CardBorder"] = Stroke(dark ? W(0x1A) : K(0x10), dark ? W(0x08) : K(0x1C));
        app["GlassEdge"] = Stroke(dark ? W(0x24) : W(0xCC), dark ? W(0x0A) : K(0x14));
        // separador de la barra superior: casi invisible, con un leve brillo azul → violeta en el centro
        var gl = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        gl.GradientStops.Add(new GradientStop(dark ? W(0x0A) : K(0x0C), 0));
        gl.GradientStops.Add(new GradientStop(WithA(ac, dark ? 0.28 : 0.2), 0.42));
        gl.GradientStops.Add(new GradientStop(WithA(NeoViolet, dark ? 0.28 : 0.2), 0.58));
        gl.GradientStops.Add(new GradientStop(dark ? W(0x0A) : K(0x0C), 1));
        gl.Freeze();
        app["GlassLine"] = gl;
        // velo acrílico muy suave arriba (profundidad sin brillo)
        app["GlassFrost"] = new LinearGradientBrush(dark ? W(0x0A) : W(0x40), dark ? W(0x00) : W(0x00), 90).AsFrozen();
        app["HudGrid"] = Brushes.Transparent;
    }

    /// <summary>
    /// Cyan Nexus: obsidiana abisal y pizarra translúcida (cristal ahumado), texto blanco telemetría, bordes de 1 px
    /// en azul hielo (más luz arriba), el cian eléctrico reservado a lo activo y una malla digital casi invisible
    /// como detalle ambiental. Siempre oscuro.
    /// </summary>
    static void NexusPalette(ResourceDictionary app, Settings s)
    {
        var ac = AccentColor(s);
        var ice = NexusIce;
        Color I(byte a) => Color.FromArgb(a, ice.R, ice.G, ice.B);
        Color Sl(byte a) => Color.FromArgb(a, 0x16, 0x2A, 0x3A);
        app["Text"] = Solid(NexusText);
        app["SubText"] = Solid(Color.FromRgb(0x8D, 0xA2, 0xB5));
        app["CardBg"] = Solid(Sl(0x73));
        app["CardHover"] = Solid(Color.FromArgb(0xA6, 0x1A, 0x33, 0x47));
        app["NavSelected"] = Solid(Color.FromArgb(0x2E, ac.R, ac.G, ac.B));
        app["ControlBg"] = Solid(Sl(0x99));
        app["ControlBorder"] = Stroke(I(0x3D), I(0x14));
        app["TrackOff"] = Solid(I(0x24));
        app["MenuBg"] = Solid(Color.FromArgb(0xF4, 0x0C, 0x16, 0x1F));
        app["CardBorder"] = Stroke(I(0x30), I(0x0E));
        app["GlassEdge"] = Stroke(I(0x4A), I(0x0C));
        // separador: hilo hielo que se enciende de cian en el centro
        var gl = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        gl.GradientStops.Add(new GradientStop(I(0x0C), 0));
        gl.GradientStops.Add(new GradientStop(WithA(ac, 0.5), 0.5));
        gl.GradientStops.Add(new GradientStop(I(0x0C), 1));
        gl.Freeze();
        app["GlassLine"] = gl;
        app["GlassFrost"] = new LinearGradientBrush(I(0x0E), I(0x00), 90).AsFrozen();
        app["HudGrid"] = Grid(ice, 0.028);
    }

    /// <summary>
    /// Neo Mecha (anime de acción): grafito sobre negro obsidiana y texto blanco frío; el rojo energético es el
    /// protagonista (selección, líneas, lo activo) y el cian tecnológico, el contrapunto. Bordes duros, cortes en
    /// diagonal y líneas de velocidad muy tenues de fondo, como en una viñeta de manga.
    /// </summary>
    static void MechaPalette(ResourceDictionary app, Settings s)
    {
        var ac = AccentColor(s);
        var st = MechaSteel;
        Color St(byte a) => Color.FromArgb(a, st.R, st.G, st.B);
        Color Gr(byte a) => Color.FromArgb(a, MechaGraphite.R, MechaGraphite.G, MechaGraphite.B);
        app["Text"] = Solid(MechaWhite);
        app["SubText"] = Solid(Color.FromRgb(0x92, 0xA2, 0xB0));
        app["CardBg"] = Solid(Gr(0xC0));
        app["CardHover"] = Solid(Color.FromArgb(0x26, ac.R, ac.G, ac.B));
        app["NavSelected"] = new LinearGradientBrush(new GradientStopCollection
        {
            new(WithA(ac, 0.42), 0), new(WithA(ac, 0.42), 0.035), new(WithA(ac, 0.16), 0.035), new(WithA(ac, 0.04), 1),
        }, 0).AsFrozen();
        app["ControlBg"] = Solid(Color.FromArgb(0x80, 0x0B, 0x11, 0x18));
        app["ControlBorder"] = Solid(St(0xFF));
        app["TrackOff"] = Solid(St(0xDD));
        app["MenuBg"] = Solid(Color.FromArgb(0xF7, 0x10, 0x16, 0x1E));
        app["CardBorder"] = Solid(Color.FromArgb(0xFF, 0x22, 0x31, 0x3E));
        app["GlassEdge"] = new LinearGradientBrush(WithA(ac, 0.75), St(0x30), new Point(0, 0), new Point(0.35, 1)).AsFrozen();
        // separador con un tajo: tramo rojo que acaba en corte, un hueco y un trazo cian corto
        var gl = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        gl.GradientStops.Add(new GradientStop(WithA(ac, 0.95), 0));
        gl.GradientStops.Add(new GradientStop(WithA(ac, 0.95), 0.14));
        gl.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.14));
        gl.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.16));
        gl.GradientStops.Add(new GradientStop(WithA(MechaCyan, 0.8), 0.16));
        gl.GradientStops.Add(new GradientStop(WithA(MechaCyan, 0.8), 0.19));
        gl.GradientStops.Add(new GradientStop(St(0x90), 0.19));
        gl.GradientStops.Add(new GradientStop(St(0x10), 1));
        gl.Freeze();
        app["GlassLine"] = gl;
        app["GlassFrost"] = new LinearGradientBrush(Color.FromArgb(0x0A, MechaWhite.R, MechaWhite.G, MechaWhite.B), Color.FromArgb(0, 0, 0, 0), 90).AsFrozen();
        app["HudGrid"] = SpeedLines(MechaWhite, 0.022);
    }

    /// <summary>Líneas de velocidad en diagonal (manga), en mosaico; casi invisibles.</summary>
    static DrawingBrush SpeedLines(Color c, double alpha)
    {
        const double cell = 120;
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        var pen = new Pen(Solid(WithA(c, alpha)), 1);
        var pen2 = new Pen(Solid(WithA(c, alpha * 0.6)), 1);
        g.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, cell), new Point(cell, 0))));
        g.Children.Add(new GeometryDrawing(null, pen2, new LineGeometry(new Point(38, cell), new Point(cell, 38))));
        g.Children.Add(new GeometryDrawing(null, pen2, new LineGeometry(new Point(0, 60), new Point(60, 0))));
        var brush = new DrawingBrush(g)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, cell, cell), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, cell, cell), ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>Bases de los tintes de Neo Mecha: grafito (ventanas), obsidiana (barra lateral) y grafito acerado (dock).</summary>
    public static (Color win, Color side, Color dock) MechaBases() =>
        (Color.FromRgb(0x13, 0x1C, 0x26), Color.FromRgb(0x0B, 0x11, 0x18), Color.FromRgb(0x15, 0x1F, 0x29));

    /// <summary>Bases de los tintes de Cyan Nexus: obsidiana (ventanas), abismo (barra lateral) y pizarra (dock).</summary>
    public static (Color win, Color side, Color dock) NexusBases() =>
        (Color.FromRgb(0x0C, 0x15, 0x1E), Color.FromRgb(0x0A, 0x10, 0x17), Color.FromRgb(0x10, 0x1E, 0x2A));

    /// <summary>Borde de 1 px de Fluent: más claro arriba que abajo.</summary>
    static Brush Stroke(Color top, Color bottom) => new LinearGradientBrush(top, bottom, 90).AsFrozen();

    static T AsFrozen<T>(this T f) where T : Freezable { f.Freeze(); return f; }

    /// <summary>
    /// Medidas y colores de los menús. Cumbre: como los menús de Mac (filas compactas de ~22 px, resaltado del
    /// color de énfasis con texto blanco, esquinas de 10 px, sin íconos, atajos en gris a la derecha).
    /// </summary>
    public static void MenuMetrics(ResourceDictionary app, Settings s, bool dark)
    {
        bool cumbre = IsCumbre(s);
        var l = (CornerRadius)app["RadiusL"];
        if (IsNexus(s) || IsMecha(s))
        {
            // Nexus y Mecha: filas con resalte cian tenue y una línea fina a la izquierda del elemento activo
            app["MenuRadius"] = l;
            app["MenuItemRadius"] = new CornerRadius(2);
            app["MenuItemPadding"] = new Thickness(8, 6, 14, 6);
            app["MenuIconWidth"] = new GridLength(28);
            app["MenuIconVisibility"] = Visibility.Visible;
            app["MenuMinWidth"] = 210.0;
            app["MenuSeparatorMargin"] = new Thickness(8, 4, 8, 4);
            app["MenuHighlight"] = Solid(WithA(AccentColor(s), 0.18));
            app["MenuHighlightText"] = app["Text"];
            app["MenuBorder"] = app["CardBorder"];
            return;
        }
        var sm = (CornerRadius)app["RadiusS"];
        app["MenuRadius"] = cumbre ? new CornerRadius(10) : l;
        app["MenuItemRadius"] = cumbre ? new CornerRadius(5) : sm;
        app["MenuItemPadding"] = cumbre ? new Thickness(6, 3, 10, 4) : new Thickness(8, 7, 14, 7);
        app["MenuIconWidth"] = new GridLength(cumbre ? 18 : 28);
        app["MenuIconVisibility"] = cumbre ? Visibility.Collapsed : Visibility.Visible;
        app["MenuMinWidth"] = cumbre ? 210.0 : 200.0;
        app["MenuSeparatorMargin"] = cumbre ? new Thickness(10, 5, 10, 5) : new Thickness(8, 4, 8, 4);
        app["MenuHighlight"] = cumbre ? Solid(AccentColor(s)) : app["CardHover"];
        app["MenuHighlightText"] = cumbre ? Brushes.White : app["Text"];
        app["MenuBorder"] = cumbre ? Solid(dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0, 0, 0)) : app["CardBorder"];
    }

    /// <summary>
    /// Isla: grafito neutro (sin tinte azul), superficies tipo píldora, bordes de luz muy finos y el color
    /// de énfasis solo en los detalles. En modo claro, blanco perla y gris cálido.
    /// </summary>
    static void IslaPalette(ResourceDictionary app, Settings s, bool dark)
    {
        app["HudGrid"] = Brushes.Transparent;
        Color W(byte a) => Color.FromArgb(a, 0xFF, 0xFF, 0xFF);
        Color K(byte a) => Color.FromArgb(a, 0x00, 0x00, 0x00);
        app["Text"] = Solid(dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F));
        app["SubText"] = Solid(dark ? Color.FromRgb(0xA1, 0xA1, 0xA8) : Color.FromRgb(0x6E, 0x6E, 0x73));
        app["CardBg"] = Solid(dark ? W(0x0D) : W(0xB8));
        app["CardHover"] = Solid(dark ? W(0x17) : W(0xF0));
        app["NavSelected"] = Solid(dark ? W(0x1F) : K(0x0F));
        app["ControlBg"] = Solid(dark ? W(0x12) : W(0xE6));
        app["ControlBorder"] = Solid(dark ? W(0x1C) : K(0x14));
        app["TrackOff"] = Solid(dark ? W(0x2E) : K(0x1F));
        app["MenuBg"] = Solid(dark ? Color.FromArgb(0xF5, 0x1C, 0x1C, 0x1E) : Color.FromArgb(0xF7, 0xFB, 0xFB, 0xFD));
        app["CardBorder"] = Solid(dark ? W(0x12) : K(0x0D));
        // un solo hilo de luz arriba (como el canto de un cristal), sin velo esmerilado azul
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        edge.GradientStops.Add(new GradientStop(dark ? W(0x40) : W(0xFF), 0));
        edge.GradientStops.Add(new GradientStop(dark ? W(0x0D) : K(0x10), 1));
        edge.Freeze();
        app["GlassEdge"] = edge;
        app["GlassLine"] = Solid(dark ? W(0x14) : K(0x12));
    }

    /// <summary>
    /// Cumbre: lenguaje de escritorio tipo Mac moderno. Vidrio neutro muy translúcido, texto casi negro o
    /// casi blanco, selección gris (no de color), el azul de sistema solo en controles activos y enlaces.
    /// </summary>
    static void CumbrePalette(ResourceDictionary app, Settings s, bool dark)
    {
        app["HudGrid"] = Brushes.Transparent;
        Color W(byte a) => Color.FromArgb(a, 0xFF, 0xFF, 0xFF);
        Color K(byte a) => Color.FromArgb(a, 0x00, 0x00, 0x00);
        app["Text"] = Solid(dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F));
        app["SubText"] = Solid(dark ? Color.FromRgb(0x98, 0x98, 0x9D) : Color.FromRgb(0x6E, 0x6E, 0x73));
        app["CardBg"] = Solid(dark ? W(0x0F) : W(0xCC));
        app["CardHover"] = Solid(dark ? W(0x1A) : W(0xF5));
        app["NavSelected"] = Solid(dark ? W(0x24) : K(0x12));
        app["ControlBg"] = Solid(dark ? W(0x14) : W(0xF0));
        app["ControlBorder"] = Solid(dark ? W(0x1A) : K(0x17));
        app["TrackOff"] = Solid(dark ? W(0x33) : K(0x1F));
        app["MenuBg"] = Solid(dark ? Color.FromArgb(0xF0, 0x2A, 0x2A, 0x2E) : Color.FromArgb(0xF5, 0xF6, 0xF6, 0xF8));
        app["CardBorder"] = Solid(dark ? W(0x10) : K(0x0D));
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        edge.GradientStops.Add(new GradientStop(dark ? W(0x38) : W(0xFF), 0));
        edge.GradientStops.Add(new GradientStop(dark ? W(0x0A) : K(0x12), 1));
        edge.Freeze();
        app["GlassEdge"] = edge;
        app["GlassLine"] = Solid(dark ? W(0x12) : K(0x10));
    }

    /// <summary>Bases de los tintes de Cumbre: gris cálido neutro (oscuro) o blanco nube (claro).</summary>
    public static (Color win, Color side, Color dock) CumbreBases(bool dark) => dark
        ? (Color.FromRgb(0x24, 0x24, 0x28), Color.FromRgb(0x1C, 0x1C, 0x20), Color.FromRgb(0x2E, 0x2E, 0x34))
        : (Color.FromRgb(0xF4, 0xF4, 0xF6), Color.FromRgb(0xE9, 0xE9, 0xED), Color.FromRgb(0xFA, 0xFA, 0xFC));

    /// <summary>Bases de los tintes de Isla: grafito (oscuro) o blanco perla (claro).</summary>
    public static (Color win, Color side, Color dock) IslaBases(bool dark) => dark
        ? (Color.FromRgb(0x1C, 0x1C, 0x1E), Color.FromRgb(0x16, 0x16, 0x18), Color.FromRgb(0x24, 0x24, 0x27))
        : (Color.FromRgb(0xF5, 0xF5, 0xF7), Color.FromRgb(0xEC, 0xEC, 0xEE), Color.FromRgb(0xF7, 0xF7, 0xF9));

    /// <summary>Base de los tintes de Neo Fluent: grafito azul noche (oscuro) o blanco perla azulado (claro).</summary>
    public static (Color win, Color side, Color dock) HudBases(bool dark) => dark
        // Neo Fluent: grafito azul noche (Mica oscura), la barra lateral un punto más profunda
        ? (Color.FromRgb(0x11, 0x15, 0x22), Color.FromRgb(0x0C, 0x10, 0x1C), Color.FromRgb(0x14, 0x18, 0x27))
        : (Color.FromRgb(0xF3, 0xF5, 0xFA), Color.FromRgb(0xEA, 0xEE, 0xF6), Color.FromRgb(0xF6, 0xF7, 0xFB));

    /// <summary>Pincel de borde: todo el marco tenue y un tramo brillante en cada esquina (fx, fy = fracción del lado).</summary>
    public static DrawingBrush Brackets(Color c, double dim, double bright, double fx, double fy)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Solid(WithA(c, dim)), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        var b = Solid(WithA(c, bright));
        foreach (var (x, y) in new[] { (0.0, 0.0), (1 - fx, 0.0), (0.0, 1 - fy), (1 - fx, 1 - fy) })
            g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(x, y, fx, fy))));
        var brush = new DrawingBrush(g) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 1, 1) };
        brush.Freeze();
        return brush;
    }

    /// <summary>Cuadrícula técnica muy tenue, con una pequeña cruz en cada cruce.</summary>
    static DrawingBrush Grid(Color c, double alpha)
    {
        const double cell = 32;
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        var line = Solid(WithA(c, alpha));
        g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, cell, 1))));
        g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, 1, cell))));
        var cross = Solid(WithA(c, Math.Min(1, alpha * 3.2)));
        g.Children.Add(new GeometryDrawing(cross, null, new RectangleGeometry(new Rect(-3, 0, 7, 1))));
        g.Children.Add(new GeometryDrawing(cross, null, new RectangleGeometry(new Rect(0, -3, 1, 7))));
        var brush = new DrawingBrush(g)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, cell, cell), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, cell, cell), ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    public static Color WithA(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);

    static Color Shade(Color c, double amount)
    {
        double f = 1 + amount;
        return Color.FromRgb((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255));
    }

    static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
