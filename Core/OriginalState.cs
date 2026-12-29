using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Copia de cómo estaba Windows antes de que Azura lo cambiara (modo, transparencia, color de énfasis,
/// fondo, cursores y efectos visuales), para poder dejarlo igual al restaurar. Se toma la primera vez que
/// Azura arranca y otra vez justo después de restaurar. Si no existe (instalaciones anteriores), se usan
/// los valores de fábrica de Windows 11.
/// </summary>
internal static class OriginalState
{
    sealed class Val { public string Key { get; set; } = ""; public string Name { get; set; } = ""; public string? Kind { get; set; } public string? Data { get; set; } }
    sealed class Snap
    {
        public DateTime Taken { get; set; }
        public List<Val> Values { get; set; } = new();
        public Dictionary<string, bool> Effects { get; set; } = new();
    }

    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    const string DwmKey = @"Software\Microsoft\Windows\DWM";
    const string DesktopKey = @"Control Panel\Desktop";
    const string CursorsKey = @"Control Panel\Cursors";
    const string FxKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";

    static readonly (string Key, string[] Names)[] Tracked =
    {
        (Personalize, new[] { "AppsUseLightTheme", "SystemUsesLightTheme", "EnableTransparency", "ColorPrevalence" }),
        (AccentKey, new[] { "AccentPalette", "AccentColorMenu", "StartColorMenu" }),
        (DwmKey, new[] { "AccentColor", "ColorizationColor", "ColorizationAfterglow", "ColorPrevalence" }),
        (DesktopKey, new[] { "AutoColorization", "WallPaper", "WallpaperStyle", "TileWallpaper" }),
        (FxKey, new[] { "VisualFXSetting" }),
    };

    static string FilePath => Path.Combine(Settings.Dir, "windows_original.json");
    public static bool Exists => File.Exists(FilePath);

    /// <summary>Guarda el estado actual de Windows como "original".</summary>
    public static void Take()
    {
        var s = new Snap { Taken = DateTime.Now };
        foreach (var (key, names) in Tracked) foreach (var n in names) s.Values.Add(Read(key, n));
        // todos los valores de cursores (incluido el nombre del esquema)
        using (var k = Registry.CurrentUser.OpenSubKey(CursorsKey))
            if (k != null) foreach (var n in k.GetValueNames()) s.Values.Add(Read(CursorsKey, n));
        foreach (var fx in VisualEffects.All) try { s.Effects[fx.Id] = fx.Get(); } catch { }
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
    }

    static Val Read(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        var v = new Val { Key = key, Name = name };
        if (k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } data) return v; // no existía
        var kind = k.GetValueKind(name);
        v.Kind = kind.ToString();
        v.Data = data switch
        {
            byte[] b => Convert.ToBase64String(b),
            int i => i.ToString(),
            long l => l.ToString(),
            string[] a => string.Join("\n", a),
            _ => data.ToString(),
        };
        return v;
    }

    static void Write(Val v)
    {
        using var k = Registry.CurrentUser.CreateSubKey(v.Key);
        if (v.Kind == null) { k.DeleteValue(v.Name, false); return; }
        var kind = Enum.Parse<RegistryValueKind>(v.Kind);
        object data = kind switch
        {
            RegistryValueKind.Binary => Convert.FromBase64String(v.Data ?? ""),
            RegistryValueKind.DWord => int.Parse(v.Data ?? "0"),
            RegistryValueKind.QWord => long.Parse(v.Data ?? "0"),
            RegistryValueKind.MultiString => (v.Data ?? "").Split('\n'),
            _ => v.Data ?? "",
        };
        k.SetValue(v.Name, data, kind);
    }

    /// <summary>Devuelve Windows a la copia guardada (o a los valores de fábrica). true si había copia.</summary>
    public static bool Restore()
    {
        Snap? s = null;
        try { if (Exists) s = JsonSerializer.Deserialize<Snap>(File.ReadAllText(FilePath)); } catch { }
        if (s == null) { Defaults(); return false; }

        foreach (var v in s.Values.Where(v => v.Key != CursorsKey)) try { Write(v); } catch { }
        // cursores: se borran los de Azura y se ponen los que había
        using (var k = Registry.CurrentUser.CreateSubKey(CursorsKey))
            foreach (var n in k.GetValueNames()) if (!s.Values.Any(v => v.Key == CursorsKey && v.Name == n)) try { k.DeleteValue(n, false); } catch { }
        foreach (var v in s.Values.Where(v => v.Key == CursorsKey)) try { Write(v); } catch { }
        foreach (var fx in VisualEffects.All)
            if (s.Effects.TryGetValue(fx.Id, out var on)) try { if (fx.Get() != on) fx.Set(on); } catch { }
        var fxMode = s.Values.FirstOrDefault(v => v.Key == FxKey);
        if (fxMode != null) try { Write(fxMode); } catch { }
        Announce(s.Values.FirstOrDefault(v => v.Key == DesktopKey && v.Name == "WallPaper")?.Data);
        return true;
    }

    /// <summary>Solo el fondo de antes de Azura (al apagar la pieza «Fondo» de un tema).</summary>
    public static void RestoreWallpaper()
    {
        var s = Load();
        if (s == null)
        {
            string wall = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Web\Wallpaper\Windows\img0.jpg");
            if (File.Exists(wall)) ThemeService.SetWallpaper(wall, force: true);
            return;
        }
        foreach (var v in s.Values.Where(v => v.Key == DesktopKey && v.Name is "WallpaperStyle" or "TileWallpaper")) try { Write(v); } catch { }
        var wp = s.Values.FirstOrDefault(v => v.Key == DesktopKey && v.Name == "WallPaper")?.Data;
        if (!string.IsNullOrEmpty(wp))
        {
            var path = Environment.ExpandEnvironmentVariables(wp);
            Task.Run(() => Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE));
        }
    }

    /// <summary>Solo los cursores de antes de Azura (al apagar la pieza «Cursores» de un tema).</summary>
    public static void RestoreCursors()
    {
        var s = Load();
        if (s == null) { ThemeService.SetCursors(null); return; }
        using (var k = Registry.CurrentUser.CreateSubKey(CursorsKey))
            foreach (var n in k.GetValueNames()) if (!s.Values.Any(v => v.Key == CursorsKey && v.Name == n)) try { k.DeleteValue(n, false); } catch { }
        foreach (var v in s.Values.Where(v => v.Key == CursorsKey)) try { Write(v); } catch { }
        Native.SystemParametersInfoPtr(Native.SPI_SETCURSORS, 0, IntPtr.Zero, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE);
    }

    static Snap? Load()
    {
        try { if (Exists) return JsonSerializer.Deserialize<Snap>(File.ReadAllText(FilePath)); } catch { }
        return null;
    }

    /// <summary>Valores de fábrica de Windows 11: modo claro, transparencia, énfasis azul, fondo y cursores de Windows (los efectos visuales se dejan como están).</summary>
    static void Defaults()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Personalize))
        {
            k.SetValue("AppsUseLightTheme", 1, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", 1, RegistryValueKind.DWord);
            k.SetValue("EnableTransparency", 1, RegistryValueKind.DWord);
            k.SetValue("ColorPrevalence", 0, RegistryValueKind.DWord);
        }
        // paleta del azul de Windows (#0078D4)
        byte[] palette = { 0x99, 0xEB, 0xFF, 0, 0x4C, 0xC2, 0xFF, 0, 0x00, 0x91, 0xF8, 0, 0x00, 0x78, 0xD4, 0,
                           0x00, 0x5A, 0x9E, 0, 0x00, 0x42, 0x75, 0, 0x00, 0x26, 0x42, 0, 0xF7, 0x63, 0x0C, 0 };
        using (var k = Registry.CurrentUser.CreateSubKey(AccentKey))
        {
            k.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
            k.SetValue("AccentColorMenu", unchecked((int)0xFFD47800), RegistryValueKind.DWord);
            k.SetValue("StartColorMenu", unchecked((int)0xFF9E5A00), RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(DwmKey))
        {
            k.SetValue("AccentColor", unchecked((int)0xFFD47800), RegistryValueKind.DWord);
            k.SetValue("ColorizationColor", unchecked((int)0xC40078D4), RegistryValueKind.DWord);
            k.SetValue("ColorizationAfterglow", unchecked((int)0xC40078D4), RegistryValueKind.DWord);
            k.SetValue("ColorPrevalence", 0, RegistryValueKind.DWord);
        }
        string wall = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Web\Wallpaper\Windows\img0.jpg");
        using (var k = Registry.CurrentUser.CreateSubKey(DesktopKey))
        {
            k.SetValue("AutoColorization", "0");
            k.SetValue("WallpaperStyle", "10");
            k.SetValue("TileWallpaper", "0");
        }
        ThemeService.SetCursors(null);
        // efectos visuales: sin copia no se sabe cómo estaban, así que no se tocan
        Announce(File.Exists(wall) ? wall : null);
    }

    /// <summary>Avisa a Windows de los cambios: colores, fondo y cursores se actualizan al instante.</summary>
    static void Announce(string? wallpaper)
    {
        Native.BroadcastSettingChange("ImmersiveColorSet");
        Native.BroadcastSettingChange("WindowsThemeElement");
        if (!string.IsNullOrEmpty(wallpaper))
        {
            var path = Environment.ExpandEnvironmentVariables(wallpaper);
            Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE);
        }
        Native.SystemParametersInfoPtr(Native.SPI_SETCURSORS, 0, IntPtr.Zero, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE);
    }
}
