using System.IO;

namespace AzuraShell.Core;

/// <summary>Cada pieza que un tema puede traer. Cada una se activa y desactiva por separado.</summary>
public enum ThemePart
{
    Ventanas, Botones, Marco, Animaciones, Transparencias, Tipografia, Fondo, Cursores,
    IconosApps, IconosExplorador, Dock, BarraSuperior, Isla, Inicio, Widgets, Explorador, Sonidos, Bloqueo,
    Terminal,
}

public enum PartStatus { Pendiente, Aplicando, Listo, Apagado, Aviso, Error }

public sealed record PartResult(ThemePart Part, PartStatus Status, string Message);

/// <summary>Lo que el usuario cambió de un tema (solo lo que difiere del perfil). Se respeta al volver a aplicarlo.</summary>
public sealed class ThemePrefs
{
    public Dictionary<ThemePart, bool> Parts { get; set; } = new();
    public CursorScheme? Cursors { get; set; }
    public WallpaperKind? WallpaperKind { get; set; }
    public string? WallpaperDark { get; set; }
    public string? WallpaperLight { get; set; }
    public CaptionStyle? Caption { get; set; }
    public TitleAccent? Frame { get; set; }
    public bool SystemIcons { get; set; }      // todas las carpetas (con permiso de administrador)

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Parts.Count == 0 && Cursors == null && WallpaperKind == null && WallpaperDark == null && Caption == null && Frame == null;
    [System.Text.Json.Serialization.JsonIgnore]
    public int Changes => Parts.Count + (Cursors != null ? 1 : 0) + (WallpaperKind != null || WallpaperDark != null ? 1 : 0) + (Caption != null ? 1 : 0) + (Frame != null ? 1 : 0);
}

/// <summary>Una pieza del tema: nombre, explicación, dónde se ajusta y cómo se lee y se escribe en los ajustes.</summary>
public sealed class PartInfo
{
    public ThemePart Part { get; init; }
    public string Name { get; init; } = "";
    public string Desc { get; init; } = "";
    public string Glyph { get; init; } = "\uE790";
    /// <summary>Página del panel con los ajustes finos (null = no tiene).</summary>
    public string? Page { get; init; }
    /// <summary>Piezas que deben estar activas para que esta funcione.</summary>
    public ThemePart[] Needs { get; init; } = Array.Empty<ThemePart>();
    /// <summary>
    /// Pieza global: la traen todos los temas y su estado es uno solo para todos (no se guarda por tema ni lo
    /// cambia aplicar otro tema). Encenderla o apagarla vale para todos los temas.
    /// </summary>
    public bool Global { get; init; }
    public Func<Settings, bool> Get { get; init; } = _ => false;
    public Action<Settings, ThemeProfile, bool> Set { get; init; } = (_, _, _) => { };
}

/// <summary>
/// Perfil de un tema: qué piezas trae, cuáles vienen encendidas, sus recursos (color, fondo, cursores,
/// botones, marco, tipografía, sonidos, widgets) y su descripción. Para añadir un tema nuevo basta con
/// un valor nuevo en <see cref="UiDesign"/>, su paleta en <see cref="Design"/> y un perfil aquí.
/// </summary>
public sealed class ThemeProfile
{
    public UiDesign Design { get; init; }
    public string Name { get; init; } = "";
    public string Tagline { get; init; } = "";
    public string Description { get; init; } = "";
    public string Accent { get; init; } = "#2F7BFF";
    public string Wallpaper { get; init; } = "Flujo";
    public CursorScheme Cursors { get; init; }
    public CaptionStyle Caption { get; init; }
    public TitleAccent Frame { get; init; }
    public string Font { get; init; } = "Segoe UI Variable";
    public string SoundPack { get; init; } = "Azura";
    public string Animations { get; init; } = "";
    public ThemePart[] Parts { get; init; } = Array.Empty<ThemePart>();
    public ThemePart[] DefaultOff { get; init; } = Array.Empty<ThemePart>();
    public WidgetKind[] Widgets { get; init; } = Array.Empty<WidgetKind>();

    public bool Has(ThemePart p) => Parts.Contains(p);
    public bool DefaultOn(ThemePart p) => Has(p) && !DefaultOff.Contains(p);

    public string WallpaperFile(bool dark) => Path.Combine(Assets.Wallpapers, $"Azura-{Wallpaper}-{(dark ? "Oscuro" : "Claro")}.jpg");
}

public static class ThemeProfiles
{
    // piezas comunes a todos los temas
    static readonly ThemePart[] Common =
    {
        ThemePart.Ventanas, ThemePart.Botones, ThemePart.Animaciones, ThemePart.Transparencias, ThemePart.Fondo, ThemePart.Cursores,
        // los íconos de carpetas y del panel del Explorador ya no los cambia ningún tema (decisión del usuario, 29-12-2026)
        ThemePart.IconosApps, ThemePart.Dock, ThemePart.BarraSuperior, ThemePart.Isla, ThemePart.Inicio,
        ThemePart.Widgets, ThemePart.Explorador, ThemePart.Sonidos, ThemePart.Bloqueo,
    };

    static ThemePart[] With(params ThemePart[] extra) => Common.Concat(extra).OrderBy(p => (int)p).ToArray();

    public static readonly ThemeProfile[] All =
    {
        new()
        {
            Design = UiDesign.Cumbre, Name = "Cumbre", Tagline = "Escritorio estilo Mac",
            Description = "Vidrio neutro translúcido, tipografía Inter, barra de menú plana, botones semáforo, cursores de flecha negra, íconos en squircle, carpetas celestes, widgets en el escritorio, vista rápida con Espacio, sonidos suaves y minimizar con efecto genio.",
            Accent = Design.CumbreAccent, Wallpaper = "Cumbre", Cursors = CursorScheme.Cumbre, Caption = CaptionStyle.Semaforo,
            Frame = TitleAccent.Neutro, Font = "Inter", SoundPack = "Cumbre", Animations = "zoom de cristal y efecto genio",
            Parts = With(ThemePart.Tipografia),
            Widgets = new[] { WidgetKind.Reloj, WidgetKind.Calendario, WidgetKind.Clima, WidgetKind.Sistema },
        },
        new()
        {
            Design = UiDesign.Azura, Name = "Azura", Tagline = "Cristal azul redondeado",
            Description = "El tema original: cristal azul, fondo «Flujo», cursores Azura que cambian con el modo, botones Azura, marco con barra tintada en la ventana activa y el dock, la barra superior, el Inicio y los íconos de Azura.",
            Accent = Design.AzuraAccent, Wallpaper = "Flujo", Cursors = CursorScheme.SegunModo, Caption = CaptionStyle.Azura,
            Frame = TitleAccent.Tinte, SoundPack = "Azura", Animations = "aro de cristal luminoso",
            Parts = With(ThemePart.Marco), DefaultOff = new[] { ThemePart.Widgets },
            Widgets = new[] { WidgetKind.RelojDigital, WidgetKind.Calendario, WidgetKind.Sistema },
        },
        new()
        {
            Design = UiDesign.Hud, Name = "Neo Fluent", Tagline = "Futurismo premium",
            Description = "Una evolución futurista de Windows 11: superficies Mica y Acrylic en azul noche y grafito, bordes finos de luz, esquinas de Windows 11, luz ambiental azul eléctrico y violeta muy contenida, Segoe UI Variable, fondo «Neo Fluent», cursores Aurora, botones de ventana Fluent, íconos de cristal oscuro y animaciones fluidas.",
            Accent = Design.HudAccent, Wallpaper = "NeoFluent", Cursors = CursorScheme.Aurora, Caption = CaptionStyle.Hud,
            Frame = TitleAccent.Borde, Font = "Segoe UI Variable", SoundPack = "Azura", Animations = "deslizamiento fluido con luz ambiental",
            Parts = With(ThemePart.Marco), DefaultOff = new[] { ThemePart.Widgets },
            Widgets = new[] { WidgetKind.RelojDigital, WidgetKind.Sistema, WidgetKind.Info },
        },
        new()
        {
            Design = UiDesign.Isla, Name = "Isla", Tagline = "Grafito con isla dinámica",
            Description = "Grafito y negro con detalles lavanda: una isla negra arriba al centro que se despliega con la música, la hora, la batería y la IA; fondo «Neón», cursores Cristal, botones semáforo, dock tipo píldora y ventanas que nacen de la isla.",
            Accent = Design.IslaAccent, Wallpaper = "Neon", Cursors = CursorScheme.Cristal, Caption = CaptionStyle.Semaforo,
            Frame = TitleAccent.Neutro, SoundPack = "Azura", Animations = "ventanas que nacen de la isla",
            Parts = With(), DefaultOff = new[] { ThemePart.Widgets },
            Widgets = new[] { WidgetKind.Reloj, WidgetKind.Clima, WidgetKind.Bateria },
        },
        new()
        {
            Design = UiDesign.Nexus, Name = "Cyan Nexus", Tagline = "Sistema de control futurista",
            Description = "Obsidiana abisal y pizarra translúcida con acentos cian eléctrico: superficies de cristal ahumado, bordes biselados con líneas finas de azul hielo, íconos de trazo fino, encabezados en Space Grotesk y datos en JetBrains Mono, fondo «Nexus» con malla en perspectiva, cursores en dardo angular y animaciones precisas con un barrido de luz discreto. Siempre oscuro.",
            Accent = Design.NexusAccent, Wallpaper = "Nexus", Cursors = CursorScheme.Nexus, Caption = CaptionStyle.Hud,
            Frame = TitleAccent.Borde, Font = "Space Grotesk · JetBrains Mono", SoundPack = "Azura", Animations = "marco biselado con barrido de luz cian",
            Parts = With(ThemePart.Marco, ThemePart.Tipografia), DefaultOff = new[] { ThemePart.Widgets },
            Widgets = new[] { WidgetKind.RelojDigital, WidgetKind.Sistema, WidgetKind.Clima, WidgetKind.Calendario },
        },
        new()
        {
            Design = UiDesign.Mecha, Name = "Neo Mecha", Tagline = "Anime de acción y samurái mecánico",
            Description = "Como una portada de anime: un samurái mecánico ante un sol ámbar, líneas de enfoque y una ciudad bajo la lluvia. Ámbar industrial como protagonista y cian de contrapunto sobre grafito y negro obsidiana; íconos ilustrados de metal y cristal, tajos en diagonal; encabezados en Rajdhani, datos en JetBrains Mono, cursores de tajo, consola de combate en Windows Terminal y animaciones de impacto. Siempre oscuro.",
            Accent = Design.MechaAccent, Wallpaper = "Mecha", Cursors = CursorScheme.Mecha, Caption = CaptionStyle.Hud,
            Frame = TitleAccent.Borde, Font = "Rajdhani · JetBrains Mono", SoundPack = "Azura", Animations = "tajo diagonal e impacto de viñeta",
            Parts = With(ThemePart.Marco, ThemePart.Tipografia, ThemePart.Terminal), DefaultOff = new[] { ThemePart.Widgets },
            Widgets = new[] { WidgetKind.RelojDigital, WidgetKind.Sistema, WidgetKind.Clima, WidgetKind.Calendario },
        },
    };

    public static ThemeProfile Get(UiDesign d) => All.FirstOrDefault(p => p.Design == d) ?? All[0];

    public static readonly PartInfo[] Infos =
    {
        new() { Part = ThemePart.Ventanas, Name = "Efectos en ventanas", Glyph = "\uE737", Page = "ventanas",
                Desc = "Vidrio translúcido y transparencia en las ventanas de las apps.",
                Get = s => s.WindowEffects, Set = (s, _, on) => s.WindowEffects = on },
        new() { Part = ThemePart.Botones, Name = "Botones de ventana", Glyph = "\uE8BB", Page = "ventanas", Needs = new[] { ThemePart.Ventanas },
                Desc = "Minimizar, maximizar y cerrar con el diseño del tema.",
                Get = s => s.CaptionButtons != CaptionStyle.Nativos,
                Set = (s, p, on) => s.CaptionButtons = on ? Peek(s, p.Design)?.Caption ?? p.Caption : CaptionStyle.Nativos },
        new() { Part = ThemePart.Marco, Name = "Marco de la ventana activa", Glyph = "\uE7FB", Page = "apariencia",
                Desc = "Un marco del color de énfasis distingue la ventana en la que trabajas.",
                Get = s => s.TitleAccentStyle != TitleAccent.Neutro,
                Set = (s, p, on) => s.TitleAccentStyle = on ? Peek(s, p.Design)?.Frame ?? p.Frame : TitleAccent.Neutro },
        new() { Part = ThemePart.Animaciones, Name = "Animaciones de ventanas", Glyph = "\uE945", Page = "ventanas",
                Desc = "Abrir, cerrar, minimizar y restaurar con la animación propia del tema.",
                Get = s => s.WindowAnimations, Set = (s, _, on) => s.WindowAnimations = on },
        new() { Part = ThemePart.Transparencias, Name = "Transparencias", Glyph = "\uF4A5", Page = "apariencia",
                Desc = "Vidrio en el dock, la barra, el Inicio, los menús y las apps de Windows.",
                Get = s => s.SystemTransparency, Set = (s, _, on) => s.SystemTransparency = on },
        new() { Part = ThemePart.Tipografia, Name = "Tipografía del tema", Glyph = "\uE8D2",
                Desc = "Letra propia del tema en el dock, la barra, el Inicio, los widgets y estos ajustes.",
                Get = s => s.ThemeFonts, Set = (s, _, on) => s.ThemeFonts = on },
        new() { Part = ThemePart.Fondo, Name = "Fondo de pantalla", Glyph = "\uE91B", Page = "fondos",
                Desc = "Fondo del tema, en versión clara y oscura según el modo.",
                Get = s => s.ThemeWallpaper, Set = (s, _, on) => s.ThemeWallpaper = on },
        new() { Part = ThemePart.Cursores, Name = "Cursores", Glyph = "\uE8B0", Page = "cursores",
                Desc = "Paquete de punteros del tema.",
                Get = s => s.ThemeCursors, Set = (s, _, on) => s.ThemeCursors = on },
        new() { Part = ThemePart.IconosApps, Name = "Íconos de apps", Glyph = "\uE74C", Page = "apariencia",
                Desc = "Íconos propios en el dock y el Inicio.",
                Get = s => s.IconPackApps, Set = (s, _, on) => s.IconPackApps = on },
        new() { Part = ThemePart.IconosExplorador, Name = "Íconos de carpetas", Glyph = "\uE8B7", Page = "apariencia",
                Desc = "Carpetas personales, Este equipo y la Papelera con los íconos del tema.",
                Get = s => s.IconPackExplorer, Set = (s, _, on) => s.IconPackExplorer = on },
        new() { Part = ThemePart.Dock, Name = "Dock", Glyph = "\uE75B", Page = "dock",
                Desc = "Barra de apps abajo con lupa; oculta la barra de tareas de Windows.",
                Get = s => s.DockEnabled, Set = (s, _, on) => s.DockEnabled = on },
        new() { Part = ThemePart.BarraSuperior, Name = "Barra superior", Glyph = "\uE8A1", Page = "barra",
                Desc = "Barra de menú arriba con la app activa, la hora, los controles y la IA.",
                Get = s => s.TopBarEnabled, Set = (s, _, on) => s.TopBarEnabled = on },
        new() { Part = ThemePart.Isla, Name = "Isla dinámica", Glyph = "\uE7C4", Page = "barra", Global = true,
                Desc = "Arriba al centro en todos los temas: música, notificaciones, descargas, temporizador, batería, red, Bluetooth, micrófono y cámara en uso y alertas. Vale para todos los temas a la vez.",
                Get = s => s.IslandEnabled, Set = (s, _, on) => s.IslandEnabled = on },
        new() { Part = ThemePart.Inicio, Name = "Inicio", Glyph = "\uE80F", Page = "inicio",
                Desc = "Lanzador de apps propio con la tecla Windows.",
                Get = s => s.StartEnabled, Set = (s, _, on) => s.StartEnabled = on },
        new() { Part = ThemePart.Widgets, Name = "Widgets de escritorio", Glyph = "\uF0E2", Page = "widgets",
                Desc = "Reloj, calendario, clima y monitor del sistema sobre el fondo.",
                Get = s => s.WidgetsEnabled,
                Set = (s, p, on) =>
                {
                    s.WidgetsEnabled = on;
                    if (on && s.Widgets.Count == 0) foreach (var k in p.Widgets) s.Widgets.Add(new WidgetConfig { Kind = k });
                } },
        new() { Part = ThemePart.Explorador, Name = "Explorador estilo Finder", Glyph = "\uEC50", Page = "explorador",
                Desc = "Vista rápida con la barra espaciadora y ajustes del Explorador.",
                Get = s => s.QuickLook, Set = (s, _, on) => s.QuickLook = on },
        new() { Part = ThemePart.Sonidos, Name = "Sonidos del sistema", Glyph = "\uE767", Page = "sonidos",
                Desc = "Avisos, errores, notificaciones y dispositivos con sonidos propios.",
                Get = s => s.ThemeSounds, Set = (s, _, on) => s.ThemeSounds = on },
        new() { Part = ThemePart.Terminal, Name = "Consola del tema", Glyph = "\uE756",
                Desc = "Windows Terminal con la paleta del tema, una consola de combate con datos del equipo y letra monoespaciada. Se quita al cambiar de tema.",
                Get = s => s.ThemeTerminal, Set = (s, _, on) => s.ThemeTerminal = on },
        new() { Part = ThemePart.Bloqueo, Name = "Pantalla de bloqueo", Glyph = "\uE72E", Page = "sonidos",
                Desc = "La pantalla de bloqueo usa el fondo del tema.",
                Get = s => s.ThemeLockScreen, Set = (s, _, on) => s.ThemeLockScreen = on },
    };

    public static PartInfo Info(ThemePart p) => Infos.First(i => i.Part == p);

    public static ThemePrefs? Peek(Settings s, UiDesign d) => s.ThemePrefs.TryGetValue(d, out var p) ? p : null;

    public static ThemePrefs Prefs(Settings s, UiDesign d)
    {
        if (!s.ThemePrefs.TryGetValue(d, out var p)) s.ThemePrefs[d] = p = new ThemePrefs();
        return p;
    }

    /// <summary>¿Esta pieza queda encendida para este tema? (perfil + lo que el usuario cambió).</summary>
    public static bool Wanted(Settings s, ThemeProfile p, ThemePart part) =>
        p.Has(part) && (Info(part).Global ? Info(part).Get(s) : s.ThemePrefs.TryGetValue(p.Design, out var pr) && pr.Parts.TryGetValue(part, out var on) ? on : p.DefaultOn(part));

    /// <summary>Guarda lo que difiere del perfil en el tema actual (se llama antes de cambiar de tema o quitarlo).</summary>
    public static void Remember(Settings s)
    {
        if (!s.ThemeActive) return;
        var p = Get(s.Design);
        var pr = Prefs(s, p.Design);
        foreach (var part in p.Parts.Where(x => !Info(x).Global))
        {
            bool cur = Info(part).Get(s);
            if (cur == p.DefaultOn(part)) pr.Parts.Remove(part); else pr.Parts[part] = cur;
        }
        pr.Cursors = s.Cursors != p.Cursors && s.Cursors != CursorScheme.Windows ? s.Cursors : null;
        bool ownWall = s.WallpaperKind != Core.WallpaperKind.Imagen
                       || !string.Equals(s.WallpaperDark, p.WallpaperFile(true), StringComparison.OrdinalIgnoreCase)
                       || !string.Equals(s.WallpaperLight, p.WallpaperFile(false), StringComparison.OrdinalIgnoreCase);
        pr.WallpaperKind = ownWall ? s.WallpaperKind : null;
        pr.WallpaperDark = ownWall ? s.WallpaperDark : null;
        pr.WallpaperLight = ownWall ? s.WallpaperLight : null;
        pr.Caption = s.CaptionButtons != CaptionStyle.Nativos && s.CaptionButtons != p.Caption ? s.CaptionButtons : null;
        pr.Frame = p.Has(ThemePart.Marco) && s.TitleAccentStyle != TitleAccent.Neutro && s.TitleAccentStyle != p.Frame ? s.TitleAccentStyle : null;
        pr.SystemIcons = s.IconPackSystem;
        if (pr.IsEmpty && !pr.SystemIcons) s.ThemePrefs.Remove(p.Design);
    }

    /// <summary>
    /// Carga en los ajustes todo lo que trae el tema: color (el último elegido en ese tema), fondo, cursores,
    /// botones, marco, vidrio y el estado de cada pieza, respetando lo que el usuario personalizó.
    /// </summary>
    public static void Package(Settings s, UiDesign d)
    {
        // el color actual queda guardado para el tema que se deja
        if (s.ThemeActive)
        {
            if (s.Design == UiDesign.Hud) s.AccentHud = s.Accent;
            else if (s.Design == UiDesign.Isla) s.AccentIsla = s.Accent;
            else if (s.Design == UiDesign.Cumbre) s.AccentCumbre = s.Accent;
            else if (s.Design == UiDesign.Nexus) s.AccentNexus = s.Accent;
            else if (s.Design == UiDesign.Mecha) s.AccentMecha = s.Accent;
            else if (!string.Equals(s.Accent, Design.HudAccent, StringComparison.OrdinalIgnoreCase)) s.AccentBeforeHud = s.Accent;
        }
        var p = Get(d);
        var pr = s.ThemePrefs.TryGetValue(d, out var x) ? x : new ThemePrefs();
        s.Design = d;
        // el cian del antiguo «HUD futurista» no se hereda en Neo Fluent: vuelve el azul eléctrico del tema
        if (string.Equals(s.AccentHud, "#22D3EE", StringComparison.OrdinalIgnoreCase)) s.AccentHud = null;
        s.Accent = SavedAccent(s, d) ?? p.Accent;
        s.Cursors = pr.Cursors ?? p.Cursors;
        s.WindowLook = WindowLook.Personalizado;
        s.Backdrop = Backdrop.Acrylic;
        s.GlassLevel = GlassLevel.Media;
        s.WallpaperKind = pr.WallpaperKind ?? WallpaperKind.Imagen;
        s.WallpaperDark = pr.WallpaperDark ?? p.WallpaperFile(true);
        s.WallpaperLight = pr.WallpaperLight ?? p.WallpaperFile(false);
        s.WallpaperFollowsMode = true;
        foreach (var info in Infos)
            if (p.Has(info.Part) && !info.Global) info.Set(s, p, Wanted(s, p, info.Part));
        if (!p.Has(ThemePart.Marco)) s.TitleAccentStyle = p.Frame;
        if (!p.Has(ThemePart.Tipografia)) s.ThemeFonts = true; // sin letra propia: no hay nada que apagar
    }

    /// <summary>Vuelve el tema a su configuración de fábrica (borra lo personalizado, incluido el color).</summary>
    public static void Reset(Settings s, UiDesign d)
    {
        s.ThemePrefs.Remove(d);
        switch (d)
        {
            case UiDesign.Hud: s.AccentHud = null; break;
            case UiDesign.Isla: s.AccentIsla = null; break;
            case UiDesign.Cumbre: s.AccentCumbre = null; break;
            case UiDesign.Nexus: s.AccentNexus = null; break;
            case UiDesign.Mecha: s.AccentMecha = null; break;
            default: s.AccentBeforeHud = null; break;
        }
    }

    /// <summary>Último color de énfasis elegido en un tema (null = el del perfil).</summary>
    public static string? SavedAccent(Settings s, UiDesign d) => d switch
    {
        UiDesign.Hud => s.AccentHud, UiDesign.Isla => s.AccentIsla, UiDesign.Cumbre => s.AccentCumbre, UiDesign.Nexus => s.AccentNexus, UiDesign.Mecha => s.AccentMecha,
        _ => s.AccentBeforeHud,
    };
}
