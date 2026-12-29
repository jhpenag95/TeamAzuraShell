using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Quién muestra cada notificación. Con un tema activo y la isla a cargo de las notificaciones, Windows deja de
/// mostrar su banner (el mismo ajuste que «Mostrar banners de notificación» de cada app en Configuración →
/// Sistema → Notificaciones) y la notificación sigue llegando al centro de notificaciones, de donde la isla la lee:
/// así cada aviso se ve una sola vez, con el diseño del tema, sin ocultar ni tapar nada en pantalla.
///
/// Se guarda el valor original de cada app antes de cambiarlo (banners_originales.json) y se devuelve tal cual al
/// apagar el tema o la isla, al salir de Azura, con «--restaurar» y al arrancar si quedó a medias.
/// Las apps que el usuario ya tenía sin banner no se tocan (ni se copian a la isla), y las de seguridad, llamadas y
/// alarmas siguen siendo de Windows: sus botones (contestar, posponer, revisar una amenaza) solo existen allí.
/// </summary>
internal static class NativeBanners
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    const string Value = "ShowBanner";

    /// <summary>Notificaciones que siguen siendo de Windows: seguridad, actualizaciones, llamadas y alarmas.</summary>
    static readonly string[] KeepNative =
    {
        "Windows.Defender", "Microsoft.Windows.SecHealthUI", "Windows.SystemToast.SecurityAndMaintenance",
        "Windows.SystemToast.WindowsUpdate", "Windows.SystemToast.Winlogon", "Windows.SystemToast.Credential",
        "Microsoft.Windows.Defender", "YourPhoneCalling", "Microsoft.WindowsAlarms", "Microsoft.Windows.Alarms",
        "Windows.SystemToast.Calling", "MSTeams", "Microsoft.Teams",
    };

    sealed class Backup { public Dictionary<string, int?> Original { get; set; } = new(StringComparer.OrdinalIgnoreCase); }

    static readonly object _lock = new();
    static Backup? _backup;          // lo que Azura cambió (y cómo estaba); null = Windows muestra sus banners
    static string FilePath => Path.Combine(Settings.Dir, "banners_originales.json");

    /// <summary>¿La isla está a cargo de las notificaciones (y Windows sin banners)?</summary>
    public static bool Active { get { lock (_lock) return _backup != null; } }

    public static bool IsKeptNative(string? aumid) =>
        aumid != null && KeepNative.Any(k => aumid.Contains(k, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// ¿Esta notificación es de la isla? Solo si Windows no mostró su banner por obra de Azura. Las que Windows sí
    /// mostró (app nueva en su primera notificación, seguridad, apps sin banner por decisión del usuario) no se copian:
    /// así nunca se ven dos veces.
    /// </summary>
    public static bool OwnedByIsland(string? aumid)
    {
        if (aumid == null) return false;
        lock (_lock) return _backup != null && _backup.Original.ContainsKey(aumid);
    }

    /// <summary>La isla se hace cargo: quita el banner de Windows a cada app (guardando cómo estaba).</summary>
    public static void Take()
    {
        lock (_lock)
        {
            _backup ??= Load() ?? new Backup();
            foreach (var aumid in AppKeys()) Adopt(aumid, save: false);
            Save();
        }
    }

    /// <summary>App que aún no tenía ajustes (su primera notificación ya la mostró Windows): desde ahora, la isla.</summary>
    public static void Adopt(string aumid) { lock (_lock) { if (_backup != null) Adopt(aumid, save: true); } }

    static void Adopt(string aumid, bool save)
    {
        if (_backup!.Original.ContainsKey(aumid) || IsKeptNative(aumid)) return;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Root + "\\" + aumid, writable: true);
            if (k == null) return;
            if ((k.GetValue("Enabled") as int?) == 0) return;   // notificaciones apagadas: no llegan ni al centro
            int? orig = k.GetValue(Value) as int?;
            if (orig == 0) return;                               // el usuario ya le quitó el banner: se respeta
            _backup.Original[aumid] = orig;
            if (save) Save();                                    // primero la copia, después el cambio
            k.SetValue(Value, 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Windows vuelve a mostrar sus banners, exactamente como estaban.</summary>
    public static void Release()
    {
        lock (_lock)
        {
            var b = _backup ?? Load();
            _backup = null;
            if (b == null) return;
            foreach (var (aumid, orig) in b.Original)
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(Root + "\\" + aumid, writable: true);
                    if (k == null) continue;
                    if (orig is { } v) k.SetValue(Value, v, RegistryValueKind.DWord); else k.DeleteValue(Value, false);
                }
                catch (Exception ex) { App.Log(ex); }
            }
            try { File.Delete(FilePath); } catch { }
        }
    }

    /// <summary>Cada app con ajustes de notificación (su AUMID puede tener «\», que en el registro son subclaves).</summary>
    static IEnumerable<string> AppKeys()
    {
        var list = new List<string>();
        using var root = Registry.CurrentUser.OpenSubKey(Root);
        if (root == null) return list;
        void Walk(RegistryKey k, string path, int depth)
        {
            var subs = k.GetSubKeyNames();
            if (path != "" && (k.ValueCount > 0 || subs.Length == 0)) list.Add(path);
            if (depth > 6) return;
            foreach (var s in subs)
            {
                try { using var c = k.OpenSubKey(s); if (c != null) Walk(c, path == "" ? s : path + "\\" + s, depth + 1); }
                catch { }
            }
        }
        Walk(root, "", 0);
        return list;
    }

    static Backup? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Backup>(File.ReadAllText(FilePath)) : null; }
        catch { return null; }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_backup, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
