using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Mantiene al día el archivo del «tema actual» de Windows (normalmente
/// %LOCALAPPDATA%\Microsoft\Windows\Themes\Custom.theme, el que indica HKCU\...\Themes\CurrentTheme).
///
/// Por qué hace falta: Azura cambia cursores, fondo, modo y color escribiendo el registro y avisando a Windows,
/// pero Windows guarda además una copia de su tema en ese archivo y, al iniciar sesión, puede volver a aplicarlo.
/// Si el archivo se quedó con el tema anterior (p. ej. los cursores y el fondo de Cumbre), tras reiniciar o
/// apagar aparecían esos valores viejos en lugar de los del tema elegido.
///
/// Aquí solo se copian al archivo los valores que ya tiene el registro (lo que el usuario ve): cursores, fondo,
/// color y modo. Se usa la API de archivos INI de Windows, que conserva la codificación del archivo, y solo se
/// escribe lo que cambió. Antes de la primera escritura se guarda una copia del archivo original.
/// No se toca nunca un tema del sistema (C:\Windows\Resources\Themes): solo el tema propio del usuario.
/// </summary>
internal static class WindowsThemeFile
{
    const string ThemesKey = @"Software\Microsoft\Windows\CurrentVersion\Themes";
    static readonly object _lock = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetPrivateProfileStringW(string section, string key, string def, StringBuilder ret, int size, string file);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WritePrivateProfileStringW(string section, string key, string? value, string file);

    static readonly string[] CursorKeys =
    {
        "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No", "SizeNS", "SizeWE",
        "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person",
    };

    /// <summary>Copia del archivo original, antes de la primera escritura de Azura.</summary>
    public static string BackupPath => Path.Combine(Settings.Dir, "tema_windows_original.theme");

    /// <summary>El archivo del tema actual del usuario, o null si es un tema del sistema o no existe.</summary>
    public static string? UserThemeFile()
    {
        using var k = Registry.CurrentUser.OpenSubKey(ThemesKey);
        var raw = k?.GetValue("CurrentTheme") as string;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var path = Environment.ExpandEnvironmentVariables(raw);
        var userDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Themes");
        try { path = Path.GetFullPath(path); } catch { return null; }
        if (!path.StartsWith(userDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Escribe en el tema de Windows los cursores, el fondo, el color y el modo que tiene ahora el registro.
    /// Devuelve cuántos valores cambió (0 si ya estaba al día o si no hay un tema propio que actualizar).
    /// </summary>
    public static int Sync()
    {
        lock (_lock)
        {
            try
            {
                var file = UserThemeFile();
                return file == null ? 0 : SyncFile(file);
            }
            catch (Exception ex) { App.Log(ex); return 0; }
        }
    }

    /// <summary>Lo mismo sobre un archivo concreto (también lo usan las pruebas, sobre una copia).</summary>
    internal static int SyncFile(string file)
    {
        lock (_lock)
        {
            try
            {
                var wanted = Wanted(file);
                var changes = wanted.Where(w => Read(file, w.Section, w.Key) != w.Value).ToList();
                if (changes.Count == 0) return 0;
                if (!File.Exists(BackupPath)) { Directory.CreateDirectory(Settings.Dir); File.Copy(file, BackupPath); }
                foreach (var (section, key, value) in changes) WritePrivateProfileStringW(section, key, value, file);
                WritePrivateProfileStringW(null!, null!, null, file); // vacía la caché de la API de INI al disco
                return changes.Count;
            }
            catch (Exception ex) { App.Log(ex); return 0; }
        }
    }

    /// <summary>Valores del registro tal como deben quedar en el archivo del tema.</summary>
    static List<(string Section, string Key, string Value)> Wanted(string file)
    {
        var list = new List<(string, string, string)>();

        using (var c = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors"))
            if (c != null)
            {
                foreach (var key in CursorKeys)
                    if (c.GetValue(key) is string v) list.Add((@"Control Panel\Cursors", key, v));
                if (c.GetValue("") is string scheme) list.Add((@"Control Panel\Cursors", "DefaultValue", scheme));
            }

        using (var d = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
        {
            if (d?.GetValue("WallPaper") is string wp && wp.Length > 0 && File.Exists(wp))
            {
                list.Add((@"Control Panel\Desktop", "Wallpaper", wp));
                // la hora del archivo: si no coincide, Windows cree que el fondo cambió y lo vuelve a procesar
                list.Add((@"Control Panel\Desktop", "WallpaperWriteTime", File.GetLastWriteTimeUtc(wp).ToFileTimeUtc().ToString()));
            }
            if (d?.GetValue("AutoColorization") is string auto) list.Add(("VisualStyles", "AutoColorization", auto));
        }

        using (var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
            if (dwm?.GetValue("ColorizationColor") is int col) list.Add(("VisualStyles", "ColorizationColor", $"0X{(uint)col:X8}"));

        using (var p = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            if (p?.GetValue("SystemUsesLightTheme") is int sys) list.Add(("VisualStyles", "SystemMode", sys == 0 ? "Dark" : "Light"));
            if (p?.GetValue("AppsUseLightTheme") is int app) list.Add(("VisualStyles", "AppMode", app == 0 ? "Dark" : "Light"));
        }
        // sonidos: el esquema y cada evento que el archivo ya trae (no se añaden secciones nuevas)
        using (var schemes = Registry.CurrentUser.OpenSubKey(@"AppEvents\Schemes"))
            if (schemes?.GetValue("") is string key && key.Length > 0)
            {
                using var names = Registry.CurrentUser.OpenSubKey(@"AppEvents\Schemes\Names\" + key);
                if (names?.GetValue("") is string display && display.Length > 0 && !display.StartsWith("@")) list.Add(("Sounds", "SchemeName", display));
            }
        foreach (var section in SectionNames(file).Where(n => n.StartsWith(@"AppEvents\Schemes\Apps\", StringComparison.OrdinalIgnoreCase)))
        {
            using var ev = Registry.CurrentUser.OpenSubKey(section + @"\.Current");
            if (ev?.GetValue("") is string wav) list.Add((section, "DefaultValue", wav));
        }
        return list;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPrivateProfileSectionNamesW(char[] buffer, int size, string file);

    static IEnumerable<string> SectionNames(string file)
    {
        var buf = new char[256 * 1024];
        int n = GetPrivateProfileSectionNamesW(buf, buf.Length, file);
        return n <= 0 ? Array.Empty<string>() : new string(buf, 0, n).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    static string Read(string file, string section, string key)
    {
        var sb = new StringBuilder(1024);
        GetPrivateProfileStringW(section, key, "\u0001", sb, sb.Capacity, file);
        return sb.ToString();
    }
}
