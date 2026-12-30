using System.IO;
using System.Text.Json;

namespace AzuraShell.Core;

public enum ThemeMode { Oscuro, Claro, Automatico }
/// <summary>Estilo general de las ventanas (preajustes de la página Ventanas).</summary>
public enum WindowLook { Personalizado, Glass, Mac }

/// <summary>Diseño de los botones minimizar / maximizar / cerrar.</summary>
public enum CaptionStyle { Nativos, Azura, Cristal, Semaforo, Hud }

/// <summary>Diseño general de Azura (dock, barra superior, Inicio, panel y botones).</summary>
public enum UiDesign { Azura, Hud, Isla, Cumbre, Nexus, Mecha }

public enum Backdrop { Ninguno = 1, Mica = 2, Acrylic = 3, MicaAlt = 4 }
public enum CursorScheme { Windows, AzuraOscuro, AzuraClaro, SegunModo, Neon, Aurora, Cristal, Grafito, Coral, Cumbre, Nexus, Mecha }
public enum WallpaperKind { Imagen, Presentacion, Video }
public enum SlideSource { MisImagenes, Azura, Todas }

public class AzuraFeatures
{
    public bool Dock { get; set; }
    public bool TopBar { get; set; }
    public bool Start { get; set; }
    public bool WindowEffects { get; set; }
    public TitleAccent TitleAccentStyle { get; set; }
    public CursorScheme Cursors { get; set; }
    public bool IconApps { get; set; }
    public bool IconExplorer { get; set; }
    public bool IconSystem { get; set; }
}

public class AppRule
{
    public string Process { get; set; } = "";
    public bool Excluded { get; set; }
    public int Opacity { get; set; } = 90;
}

/// <summary>App fijada en el dock: un acceso directo, un .exe o "shell:AppsFolder\AUMID".</summary>
public class PinnedApp
{
    public string Target { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Aumid { get; set; }
    public string? ExePath { get; set; }

    /// <summary>¿Este grupo de ventanas abiertas corresponde a esta app fijada?</summary>
    internal bool Matches(AppGroup g) =>
        (Aumid != null && string.Equals(Aumid, g.Aumid, StringComparison.OrdinalIgnoreCase)) ||
        (ExePath != null && string.Equals(ExePath, g.ExePath, StringComparison.OrdinalIgnoreCase) && (Aumid == null || g.Aumid == null));
}

/// <summary>Cómo se marca la ventana activa con el color de énfasis.</summary>
public enum TitleAccent { Neutro, Borde, Tinte }

public class Settings
{
    // Apariencia
    public ThemeMode Mode { get; set; } = ThemeMode.Oscuro;
    public UiDesign Design { get; set; } = UiDesign.Nexus; // tema de fábrica (recién instalado): Cyan Nexus
    /// <summary>Color de énfasis que había antes de pasar al HUD (se recupera al volver a Azura).</summary>
    public string? AccentBeforeHud { get; set; }   // color de énfasis elegido para el tema Azura
    public string? AccentHud { get; set; }         // color de énfasis elegido para el tema HUD
    public string? AccentIsla { get; set; }        // color de énfasis elegido para el tema Isla
    public string? AccentCumbre { get; set; }      // color de énfasis elegido para el tema Cumbre
    public string? AccentNexus { get; set; }       // color de énfasis elegido para el tema Cyan Nexus
    public string? AccentMecha { get; set; }       // color de énfasis elegido para el tema Neo Mecha
    public bool ThemeTerminal { get; set; } = true; // consola del tema en Windows Terminal (Neo Mecha)
    public bool IslandEnabled { get; set; } = true; // isla superior del tema Isla
    // funciones de la isla (cada una se puede apagar por separado; apagada, su fuente ni siquiera se crea)
    public bool IslandMedia { get; set; } = true;          // centro multimedia: progreso, saltar, aviso de canción nueva
    public bool IslandBattery { get; set; } = true;        // animación de carga y avisos del cargador
    public bool IslandVolume { get; set; } = true;         // nivel al cambiar el volumen y salida de audio
    public bool IslandNetwork { get; set; } = true;        // Wi-Fi, cable e Internet perdido o recuperado
    public bool IslandDevices { get; set; } = true;        // USB y Bluetooth conectados o desconectados
    public bool IslandNotifications { get; set; } = true;  // notificaciones de Windows
    public bool IslandDownloads { get; set; } = true;      // descargas en curso y terminadas

    // Perfiles de tema: lo que el usuario personalizó de cada tema (se respeta al volver a aplicarlo)
    public Dictionary<UiDesign, ThemePrefs> ThemePrefs { get; set; } = new();
    public bool ThemeFonts { get; set; } = true;      // tipografía propia del tema (Inter, Bahnschrift)
    public bool ThemeWallpaper { get; set; } = true;  // el tema pone su fondo
    public bool ThemeCursors { get; set; } = true;    // el tema pone sus cursores

    // Sonidos y pantalla de bloqueo
    public bool ThemeSounds { get; set; } = true;
    public bool ThemeLockScreen { get; set; } = true;
    public string? LockAppliedImage { get; set; }

    // Explorador (estilo Finder)
    public bool QuickLook { get; set; } = true;          // vista rápida con la barra espaciadora
    public int? ExplorerOpenAt { get; set; }              // null = como Windows; 1 Este equipo, 2 Inicio, 3 Descargas
    public bool ExplorerHideGallery { get; set; }
    public bool ExplorerLaunchToSaved { get; set; }       // se guardó el LaunchTo original
    public int? ExplorerLaunchToOriginal { get; set; }

    // Widgets de escritorio
    public bool WidgetsEnabled { get; set; }
    public List<WidgetConfig> Widgets { get; set; } = new();
    public double WidgetOpacity { get; set; } = 0.62;
    public bool WidgetsLocked { get; set; }
    public string? WeatherCity { get; set; }
    public string? WeatherResolved { get; set; }   // ciudad a la que corresponden las coordenadas guardadas
    public string? WeatherLabel { get; set; }
    public double? WeatherLat { get; set; }
    public double? WeatherLon { get; set; }
    public bool WeatherAuto { get; set; } = true;     // sin ciudad escrita: ubicación del equipo (con permiso de Windows)
    public double? WeatherAutoLat { get; set; }
    public double? WeatherAutoLon { get; set; }
    public string? WeatherAutoLabel { get; set; }
    public DateTime? WeatherAutoAt { get; set; }
    public bool WidgetsSnap { get; set; } = true;
    public bool WidgetsGrid2 { get; set; }            // ya se recolocaron en la rejilla de tamaños normalizados     // alinear al soltar (bordes, otros widgets y cuadrícula de 8 px)
    public int DarkFromHour { get; set; } = 19;
    public int LightFromHour { get; set; } = 7;
    public string Accent { get; set; } = "#2F7BFF";
    public bool SystemTransparency { get; set; } = true;
    public GlassLevel GlassLevel { get; set; } = GlassLevel.Media;
    public bool AccentOnTitleBars { get; set; }

    // Fondos
    public WallpaperKind WallpaperKind { get; set; } = WallpaperKind.Imagen;
    public string? WallpaperDark { get; set; }
    public string? WallpaperLight { get; set; }
    public bool WallpaperFollowsMode { get; set; } = true;
    public List<string> WallpaperFolders { get; set; } = new();

    // Presentación
    public int SlideshowMinutes { get; set; } = 15;
    public SlideSource SlideshowSource { get; set; } = SlideSource.MisImagenes;
    public bool SlideshowShuffle { get; set; } = true;

    // Video
    public string? VideoPath { get; set; }
    public List<string> RecentVideos { get; set; } = new();
    public bool VideoPauseWhenCovered { get; set; } = true;
    public bool VideoPauseOnBattery { get; set; } = true;
    public bool VideoSound { get; set; }

    // Íconos propios
    public bool IconPackApps { get; set; }        // dock e Inicio
    public bool IconPackExplorer { get; set; }    // carpetas personales, Este equipo, Papelera (sin administrador)
    public bool IconPackSystem { get; set; }      // todas las carpetas y unidades (con administrador)

    // Cursores
    public CursorScheme Cursors { get; set; } = CursorScheme.SegunModo;

    // Ventanas
    public bool WindowEffects { get; set; } = true;
    public bool WindowAnimations { get; set; } = true;
    public Backdrop Backdrop { get; set; } = Backdrop.Acrylic;
    public WindowLook WindowLook { get; set; } = WindowLook.Personalizado;
    public CaptionStyle CaptionButtons { get; set; } = CaptionStyle.Nativos;
    public bool CaptionPatchApps { get; set; }
    public bool GlassWholeWindow { get; set; }
    public int ActiveOpacity { get; set; } = 100;
    public int InactiveOpacity { get; set; } = 88;
    public bool TitleBarsFollowMode { get; set; } = true;
    public bool RoundCorners { get; set; } = true;
    public List<AppRule> Rules { get; set; } = new()
    {
        // apps donde la transparencia molesta o no funciona bien
        new AppRule { Process = "vlc", Excluded = true },
        new AppRule { Process = "mpc-hc64", Excluded = true },
        new AppRule { Process = "obs64", Excluded = true },
    };

    // Dock
    public bool DockEnabled { get; set; }
    public int DockIconSize { get; set; } = 48;
    public bool DockMagnify { get; set; } = true;
    public int DockMagnifyPercent { get; set; } = 150;
    public bool DockShowRunning { get; set; } = true;
    public bool DockShowSystem { get; set; } = true;
    public bool DockHideOnFullscreen { get; set; } = true;
    public bool DockReserveSpace { get; set; } = true;
    /// <summary>El dock se oculta cuando una ventana ocupa su espacio y aparece al llevar el cursor al borde.</summary>
    public bool DockAutoHide { get; set; } = true;
    /// <summary>Espera (ms) antes de ocultarse cuando el cursor sale del dock.</summary>
    public int DockAutoHideDelay { get; set; } = 500;
    public List<PinnedApp> Pinned { get; set; } = new();
    public bool PinnedImported { get; set; }
    public int SavedTaskbarState { get; set; } = -1;
    public int SavedMultiMonitorTaskbar { get; set; } = -1;

    // Inicio
    public bool StartEnabled { get; set; } = true;
    public bool StartWinKey { get; set; } = true;
    public List<PinnedApp> StartPinned { get; set; } = new();
    public bool StartPinsInit { get; set; }
    public List<StartUse> StartUsage { get; set; } = new();   // apps abiertas desde el Inicio (recientes y más usadas)

    // Efectos visuales: la combinación propia del usuario (para el botón "Personalizado")
    public Dictionary<string, bool>? FxCustom { get; set; }

    public TitleAccent TitleAccentStyle { get; set; } = TitleAccent.Neutro;

    // Barra superior
    public bool TopBarEnabled { get; set; }
    public bool TopBarShowTitle { get; set; } = true;
    public bool TopBarShowDate { get; set; } = true;
    public bool TopBarShowBatteryPercent { get; set; } = true;
    public bool TopBarHideOnFullscreen { get; set; } = true;
    public bool TopBarShowAi { get; set; } = true;

    // General
    public bool StartWithWindows { get; set; }
    public bool FirstRun { get; set; } = true;
    /// <summary>false después de "Restaurar Windows": Azura no vuelve a cambiar modo, énfasis, fondo ni cursores al arrancar.</summary>
    public bool ThemeActive { get; set; } = true;
    /// <summary>Lo que estaba activo antes de pasar a "Windows original", para devolverlo al volver a Azura.</summary>
    public AzuraFeatures? BeforeWindows { get; set; }

    // ---------------------------------------------------------------- persistencia
    public static string Dir => DirOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AzuraShell");
    /// <summary>Solo para las pruebas de persistencia (Debug): una carpeta temporal en lugar de la real.</summary>
    internal static string? DirOverride;
    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    static string BackupPath => Path.Combine(Dir, "settings.bak.json");

    /// <summary>Cómo se cargó la configuración en este arranque (para el registro de arranque).</summary>
    public static string LoadedFrom { get; private set; } = "";

    /// <summary>
    /// Lee la configuración. Si el archivo falta, está vacío o dañado (p. ej. un corte de luz justo al guardar),
    /// se usa la última copia buena (settings.bak.json) en lugar de los valores por defecto: así el tema elegido
    /// no se pierde ni se sobrescribe con el predeterminado. El archivo dañado se conserva aparte para revisarlo.
    /// </summary>
    /// <summary>
    /// Solo un proceso que leyó la configuración puede guardarla. Los procesos auxiliares (guardián del dock,
    /// «--salir», una segunda instancia) tienen en memoria los valores de fábrica: si guardaran, borrarían el tema
    /// del usuario (pasó al apagar el equipo: el guardián escribió los valores por defecto).
    /// </summary>
    static bool _loadedHere;

    public static Settings Load()
    {
        _loadedHere = true;
        if (TryRead(FilePath) is { } s) { LoadedFrom = "settings.json"; return Validate(s); }
        bool broken = File.Exists(FilePath);
        if (broken) try { File.Copy(FilePath, Path.Combine(Dir, $"settings.danado-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); } catch { }
        if (TryRead(BackupPath) is { } b)
        {
            LoadedFrom = broken ? "copia de respaldo (settings.json dañado)" : "copia de respaldo (faltaba settings.json)";
            App.Log(new InvalidDataException("settings.json " + (broken ? "dañado" : "ausente") + ": se recuperó la copia de respaldo"));
            var v = Validate(b);
            try { v.Save(); } catch { }
            return v;
        }
        LoadedFrom = broken ? "valores por defecto (settings.json dañado y sin copia)" : "valores por defecto (primer inicio)";
        return new Settings();
    }

    static Settings? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text) || text.TrimStart('\0', ' ', '\r', '\n', '\t').Length == 0) return null;
            return JsonSerializer.Deserialize<Settings>(text, Opts);
        }
        catch { return null; }
    }

    /// <summary>Un tema o esquema guardado que ya no existe en esta versión: se cambia por uno seguro.</summary>
    static Settings Validate(Settings s)
    {
        var d = new Settings();
        if (!Enum.IsDefined(s.Design)) { App.Log(new InvalidDataException($"tema guardado desconocido ({(int)s.Design}): se usa {d.Design}")); s.Design = d.Design; s.Accent = d.Accent; }
        if (!Enum.IsDefined(s.Cursors)) s.Cursors = d.Cursors;
        if (!Enum.IsDefined(s.Mode)) s.Mode = d.Mode;
        if (!Enum.IsDefined(s.WallpaperKind)) s.WallpaperKind = d.WallpaperKind;
        if (string.IsNullOrWhiteSpace(s.Accent)) s.Accent = d.Accent;
        return Migrate(s);
    }

    static Settings Migrate(Settings s)
    {
        // el antiguo «HUD futurista» (cian) es hoy Neo Fluent (azul eléctrico)
        const string oldCyan = "#22D3EE";
        if (string.Equals(s.AccentHud, oldCyan, StringComparison.OrdinalIgnoreCase)) s.AccentHud = null;
        if (s.Design == UiDesign.Hud && string.Equals(s.Accent, oldCyan, StringComparison.OrdinalIgnoreCase)) s.Accent = AzuraShell.Core.Design.HudAccent;
        // el primer Neo Mecha usaba el cian como principal; hoy el principal es el rojo energético
        const string oldMecha = "#55C7E8";
        if (string.Equals(s.AccentMecha, oldMecha, StringComparison.OrdinalIgnoreCase)) s.AccentMecha = null;
        if (s.Design == UiDesign.Mecha && string.Equals(s.Accent, oldMecha, StringComparison.OrdinalIgnoreCase)) s.Accent = AzuraShell.Core.Design.MechaAccent;
        // después el principal fue el rojo energético; hoy es el ámbar industrial
        const string oldMechaRed = "#F05268";
        if (string.Equals(s.AccentMecha, oldMechaRed, StringComparison.OrdinalIgnoreCase)) s.AccentMecha = null;
        if (s.Design == UiDesign.Mecha && string.Equals(s.Accent, oldMechaRed, StringComparison.OrdinalIgnoreCase)) s.Accent = AzuraShell.Core.Design.MechaAccent;
        return s;
    }

    static readonly object _saveLock = new();

    /// <summary>
    /// Guarda al instante y de forma segura: se escribe un archivo temporal que se fuerza al disco (no queda en la
    /// caché si se corta la luz o se apaga el equipo) y luego se cambia por el actual en un solo paso, dejando el
    /// anterior como copia de respaldo.
    /// </summary>
    public void Save()
    {
        if (!_loadedHere && DirOverride == null) return;
        lock (_saveLock)
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Opts);
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                f.Write(bytes);
                f.Flush(true);
            }
            if (File.Exists(FilePath) && TryRead(FilePath) != null)
            {
                try { File.Replace(tmp, FilePath, BackupPath, true); return; }
                catch (IOException) { } // p. ej. el archivo está abierto por otro programa: se usa el camino simple
                catch (UnauthorizedAccessException) { }
            }
            File.Move(tmp, FilePath, true);
        }
    }

    public bool IsDarkNow()
    {
        if (!ThemeActive) return ThemeService.SystemIsDark(); // Windows restaurado: Azura sigue el modo de Windows
        if (Design is UiDesign.Nexus or UiDesign.Mecha) return true; // Cyan Nexus y Neo Mecha son solo oscuros (el modo elegido se conserva para los demás temas)
        if (Mode != ThemeMode.Automatico) return Mode == ThemeMode.Oscuro;
        int h = DateTime.Now.Hour;
        bool scheduled = LightFromHour < DarkFromHour ? !(h >= LightFromHour && h < DarkFromHour) : (h >= DarkFromHour && h < LightFromHour);
        // modo cambiado a mano en Windows: vale hasta el siguiente cambio del horario
        if (ModeOverride is { } o) { if (o.Scheduled == scheduled) return o.Dark; ModeOverride = null; }
        return scheduled;
    }

    /// <summary>Modo elegido en la Configuración de Windows mientras Azura está en automático (no se guarda).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public (bool Dark, bool Scheduled)? ModeOverride;
}
