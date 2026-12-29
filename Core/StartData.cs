using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>Categorías de «Todas las apps».</summary>
internal enum AppCategory { Productividad, Internet, Multimedia, Desarrollo, Sistema, Otras }

/// <summary>Uso de una app: cuántas veces y cuándo se abrió por última vez.</summary>
internal sealed record AppUsage(LaunchItem Item, int Count, DateTime Last);

/// <summary>Uso propio del Inicio de Azura (se suma al historial de Windows).</summary>
public class StartUse
{
    public string Target { get; set; } = "";
    public int Count { get; set; }
    public DateTime Last { get; set; }
}

/// <summary>
/// Datos del Inicio: categoría de cada app, apps recientes y más usadas y páginas de Configuración para la
/// búsqueda. El uso sale del propio historial de Windows (UserAssist, el mismo que alimenta «Más usadas» del
/// Inicio de Windows; solo se lee) más los inicios hechos desde Azura.
/// </summary>
internal static class StartData
{
    // ---------------------------------------------------------------- categorías
    static readonly (AppCategory Cat, string[] Keys)[] Rules =
    {
        (AppCategory.Desarrollo, new[] { "visual studio", "vs code", "code", "terminal", "powershell", "cmd", "símbolo del sistema", "command prompt",
            "git", "github", "python", "node", "nodejs", "android studio", "intellij", "pycharm", "webstorm", "rider", "clion", "jetbrains", "docker",
            "wsl", "ubuntu", "debian", "kali", "sql", "postman", "claude", "cursor", "sublime", "notepad++", "windsurf", "unity", "godot", "dotnet",
            "java", "developer", "dev home", "devhome", "insomnia", "putty", "winscp", "wireshark", "arduino", "anaconda", "jupyter", "ollama" }),
        (AppCategory.Internet, new[] { "edge", "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "tor browser", "navegador", "browser",
            "outlook", "mail", "correo", "thunderbird", "teams", "zoom", "discord", "telegram", "whatsapp", "skype", "slack", "signal", "messenger",
            "onedrive", "dropbox", "google drive", "mega", "qbittorrent", "utorrent", "filezilla", "anydesk", "teamviewer", "escritorio remoto",
            "remote desktop", "mstsc", "vpn", "protonvpn", "nordvpn", "instagram", "facebook", "tiktok", "x.com", "twitter", "linkedin" }),
        (AppCategory.Multimedia, new[] { "photos", "fotos", "media player", "reproductor", "music", "música", "spotify", "vlc", "video", "vídeo",
            "películas", "movies", "cámara", "camera", "paint", "clipchamp", "obs", "audacity", "gimp", "photoshop", "lightroom", "premiere",
            "davinci", "capcut", "recortes", "snipping", "screensketch", "grabadora", "sound recorder", "netflix", "prime video", "disney", "xbox",
            "steam", "battle.net", "epic games", "game", "games", "juego", "juegos", "solitaire", "blender", "krita", "inkscape", "handbrake",
            "itunes", "apple music", "tidal", "deezer", "twitch", "youtube", "foobar", "winamp", "kdenlive", "shotcut", "audible", "ea app",
            "ubisoft", "gog galaxy", "riot", "minecraft", "roblox", "canva", "figma", "affinity" }),
        (AppCategory.Productividad, new[] { "word", "excel", "powerpoint", "onenote", "office", "microsoft 365", "access", "publisher", "visio",
            "project", "notepad", "bloc de notas", "calculadora", "calculator", "calendar", "calendario", "to do", "todo", "notion", "obsidian",
            "evernote", "acrobat", "pdf", "reloj", "clock", "alarmas", "sticky", "notas", "notes", "libreoffice", "copilot", "chatgpt", "trello",
            "asana", "zotero", "wordpad", "kindle", "traductor", "translator", "escáner", "scanner", "fax", "journal", "whiteboard", "planner",
            "loop", "keep", "ticktick", "todoist", "miro", "gemini", "perplexity" }),
        (AppCategory.Sistema, new[] { "configuración", "settings", "panel de control", "control panel", "explorador", "explorer", "administrador",
            "manager", "herramientas", "tools", "seguridad", "security", "defender", "store", "tienda", "regedit", "registro", "intel", "nvidia",
            "realtek", "amd", "dolby", "recovery", "recuperación", "backup", "copia de seguridad", "azura", "windows", "system", "sistema",
            "monitor", "limpieza", "cleanup", "desfragmentar", "defrag", "firewall", "update", "actualización", "quick assist", "asistencia",
            "obtener ayuda", "get help", "consejos", "tips", "narrador", "narrator", "lupa", "magnifier", "teclado", "keyboard", "mapa de caracteres",
            "character map", "odbc", "iscsi", "servicios", "services", "visor de eventos", "event viewer", "rendimiento", "performance",
            "impresión", "printer", "hp", "epson", "canon", "logitech", "razer", "corsair", "asus", "lenovo", "dell", "msi", "acer", "bluetooth",
            "phone link", "vínculo móvil", "winget", "7-zip", "winrar", "everything", "powertoys", "ccleaner", "malwarebytes", "antivirus",
            "avast", "norton", "mcafee", "kaspersky", "driver", "controlador", "disco", "disk", "mobile", "família", "familia", "family" }),
    };

    static readonly Dictionary<string, AppCategory> _catCache = new(StringComparer.OrdinalIgnoreCase);

    public static string CategoryName(AppCategory c) => c switch
    {
        AppCategory.Productividad => "Productividad", AppCategory.Internet => "Internet", AppCategory.Multimedia => "Multimedia",
        AppCategory.Desarrollo => "Desarrollo", AppCategory.Sistema => "Sistema", _ => "Otras",
    };

    public static string CategoryGlyph(AppCategory c) => c switch
    {
        AppCategory.Productividad => "\uE8A5", AppCategory.Internet => "\uE774", AppCategory.Multimedia => "\uE8B2",
        AppCategory.Desarrollo => "\uE943", AppCategory.Sistema => "\uE770", _ => "\uE712",
    };

    /// <summary>Categoría por palabras del nombre, del ejecutable y del identificador de la app.</summary>
    public static AppCategory Category(LaunchItem a)
    {
        if (_catCache.TryGetValue(a.Target, out var c)) return c;
        var text = (a.Name + " " + (a.ExePath != null ? Path.GetFileNameWithoutExtension(a.ExePath) : "") + " " + (a.Aumid ?? "")).ToLowerInvariant();
        var words = text.Split(new[] { ' ', '-', '_', '.', '!', '(', ')', '\\', ',', ':' }, StringSplitOptions.RemoveEmptyEntries);
        c = AppCategory.Otras;
        foreach (var (cat, keys) in Rules)
            if (keys.Any(k => k.Contains(' ') || k.Contains('.') || k.Contains('+') ? text.Contains(k) : words.Any(w => w == k || (k.Length >= 5 && w.StartsWith(k)))))
            { c = cat; break; }
        return _catCache[a.Target] = c;
    }

    // ---------------------------------------------------------------- uso
    static List<AppUsage>? _usage;
    static DateTime _usageAt;

    /// <summary>Uso de cada app instalada (historial de Windows + Azura). Hilo aparte: lee el registro.</summary>
    public static List<AppUsage> Usage(List<LaunchItem> apps, List<StartUse> own)
    {
        if (_usage != null && DateTime.Now - _usageAt < TimeSpan.FromSeconds(20)) return _usage;
        var byAumid = new Dictionary<string, LaunchItem>(StringComparer.OrdinalIgnoreCase);
        var byExe = new Dictionary<string, LaunchItem>(StringComparer.OrdinalIgnoreCase);
        var byTarget = new Dictionary<string, LaunchItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps)
        {
            if (a.Aumid != null) byAumid.TryAdd(a.Aumid, a);
            if (a.ExePath != null) byExe.TryAdd(a.ExePath, a);
            byTarget.TryAdd(a.Target, a);
        }
        var acc = new Dictionary<LaunchItem, (int n, DateTime t)>();
        void Add(LaunchItem it, int n, DateTime t)
        {
            acc.TryGetValue(it, out var cur);
            acc[it] = (cur.n + n, t > cur.t ? t : cur.t);
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count");
            if (key != null)
                foreach (var raw in key.GetValueNames())
                {
                    if (key.GetValue(raw) is not byte[] d || d.Length < 68) continue;
                    int n = BitConverter.ToInt32(d, 4);
                    long ft = BitConverter.ToInt64(d, 60);
                    if (n <= 0 || ft <= 0) continue;
                    var name = Rot13(raw);
                    LaunchItem? it = null;
                    if (name.Contains('\\'))
                    {
                        var exe = ResolveKnownFolder(name);
                        if (exe != null) byExe.TryGetValue(exe, out it);
                    }
                    else byAumid.TryGetValue(name, out it);
                    if (it != null) Add(it, n, DateTime.FromFileTime(ft));
                }
        }
        catch { }
        foreach (var u in own)
            if (byTarget.TryGetValue(u.Target, out var it)) Add(it, u.Count, u.Last);
        _usage = acc.Select(kv => new AppUsage(kv.Key, kv.Value.n, kv.Value.t)).ToList();
        _usageAt = DateTime.Now;
        return _usage;
    }

    public static void Invalidate() => _usage = null;

    /// <summary>Anota un inicio hecho desde Azura.</summary>
    public static void Record(Settings s, LaunchItem it)
    {
        if (it.Target.StartsWith("search-ms:") || it.Target.StartsWith("ms-settings:") || it.Target.StartsWith("azura:")) return;
        var u = s.StartUsage.FirstOrDefault(x => string.Equals(x.Target, it.Target, StringComparison.OrdinalIgnoreCase));
        if (u == null) s.StartUsage.Add(u = new StartUse { Target = it.Target });
        u.Count++;
        u.Last = DateTime.Now;
        if (s.StartUsage.Count > 80) s.StartUsage.Remove(s.StartUsage.OrderBy(x => x.Last).First());
        _usage = null;
    }

    static string Rot13(string s)
    {
        var c = s.ToCharArray();
        for (int i = 0; i < c.Length; i++)
        {
            char ch = c[i];
            if (ch is >= 'a' and <= 'z') c[i] = (char)('a' + (ch - 'a' + 13) % 26);
            else if (ch is >= 'A' and <= 'Z') c[i] = (char)('A' + (ch - 'A' + 13) % 26);
        }
        return new string(c);
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    static string? ResolveKnownFolder(string path)
    {
        if (path.StartsWith('{') && path.IndexOf('}') is int end and > 0 && Guid.TryParse(path[1..end], out var g))
        {
            if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out var p) != 0) return null;
            var root = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return root + path[(end + 1)..];
        }
        return path;
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "Ahora";
        if (d.TotalMinutes < 60) return $"Hace {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return $"Hace {(int)d.TotalHours} h";
        if (d.TotalDays < 2) return "Ayer";
        if (d.TotalDays < 7) return $"Hace {(int)d.TotalDays} días";
        return t.ToString("d MMM");
    }

    // ---------------------------------------------------------------- configuración (búsqueda)
    sealed record SettingPage(string Name, string Uri, string Glyph, string Keys);

    static readonly SettingPage[] Pages =
    {
        new("Wi-Fi", "ms-settings:network-wifi", "\uE701", "wifi red internet inalámbrica"),
        new("Bluetooth y dispositivos", "ms-settings:bluetooth", "\uE702", "bluetooth auriculares mouse dispositivos"),
        new("Pantalla", "ms-settings:display", "\uE7F4", "pantalla resolución brillo escala monitor hdr"),
        new("Sonido", "ms-settings:sound", "\uE767", "sonido volumen audio altavoces micrófono"),
        new("Fondo de escritorio", "ms-settings:personalization-background", "\uE771", "fondo wallpaper escritorio imagen"),
        new("Colores", "ms-settings:colors", "\uE790", "colores énfasis modo oscuro claro tema"),
        new("Temas de Azura", "azura:temas", "\uE771", "azura temas apariencia estilo diseño"),
        new("Notificaciones", "ms-settings:notifications", "\uE7E7", "notificaciones avisos no molestar"),
        new("Energía y batería", "ms-settings:powersleep", "\uE83F", "energía batería suspensión apagado ahorro"),
        new("Almacenamiento", "ms-settings:storagesense", "\uEDA2", "almacenamiento disco espacio liberar"),
        new("Aplicaciones instaladas", "ms-settings:appsfeatures", "\uE71D", "aplicaciones apps desinstalar programas"),
        new("Aplicaciones de arranque", "ms-settings:startupapps", "\uE7B5", "arranque inicio automático"),
        new("Windows Update", "ms-settings:windowsupdate", "\uE895", "actualizaciones update parches"),
        new("Privacidad y seguridad", "ms-settings:privacy", "\uE72E", "privacidad permisos cámara ubicación"),
        new("Seguridad de Windows", "windowsdefender:", "\uE83D", "seguridad antivirus defender virus firewall"),
        new("Tu información", "ms-settings:yourinfo", "\uE77B", "cuenta usuario perfil foto"),
        new("Opciones de inicio de sesión", "ms-settings:signinoptions", "\uE8D7", "contraseña pin huella hello inicio sesión"),
        new("Fecha y hora", "ms-settings:dateandtime", "\uE787", "fecha hora zona horaria reloj"),
        new("Idioma y región", "ms-settings:regionlanguage", "\uE8C1", "idioma región teclado formato"),
        new("Mouse", "ms-settings:mousetouchpad", "\uE962", "mouse ratón puntero panel táctil"),
        new("Escritura", "ms-settings:typing", "\uE765", "teclado escritura autocorrección"),
        new("Impresoras y escáneres", "ms-settings:printers", "\uE749", "impresora escáner imprimir"),
        new("VPN", "ms-settings:network-vpn", "\uE705", "vpn red privada"),
        new("Modo de juego", "ms-settings:gaming-gamemode", "\uE7FC", "juego juegos rendimiento xbox"),
        new("Accesibilidad", "ms-settings:easeofaccess", "\uE776", "accesibilidad lupa narrador contraste"),
        new("Multitarea", "ms-settings:multitasking", "\uE737", "multitarea ventanas acoplar escritorios"),
        new("Proyectar en otra pantalla", "ms-settings:project", "\uEBC6", "proyectar segunda pantalla duplicar"),
    };

    /// <summary>Páginas de Configuración que coinciden con la búsqueda.</summary>
    public static List<LaunchItem> SearchSettings(string q, int max = 4)
    {
        q = q.Trim();
        if (q.Length < 2) return new();
        var cmp = StringComparison.CurrentCultureIgnoreCase;
        return Pages
            .Select(p => (p, rank: p.Name.StartsWith(q, cmp) ? 0 : p.Name.Split(' ', '-').Any(w => w.StartsWith(q, cmp)) ? 1
                                  : p.Keys.Split(' ').Any(w => w.StartsWith(q, cmp)) ? 2 : p.Name.Contains(q, cmp) ? 3 : 9))
            .Where(x => x.rank < 9).OrderBy(x => x.rank).Take(max)
            .Select(x => new LaunchItem { Name = x.p.Name, Target = x.p.Uri, Detail = "Configuración", Glyph = x.p.Glyph })
            .ToList();
    }
}
