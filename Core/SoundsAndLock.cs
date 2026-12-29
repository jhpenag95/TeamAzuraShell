using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Esquema de sonidos del tema, registrado como un esquema normal de Windows (HKCU\AppEvents) con sus propios
/// archivos WAV. Antes del primer cambio se guarda el esquema y cada sonido que se toca, y todo vuelve al quitar
/// el tema o al apagar la opción. No toca el sonido de inicio de Windows (no es personalizable).
/// </summary>
internal static class SoundScheme
{
    const string Root = @"AppEvents\Schemes";
    static readonly (string App, string Event, string File)[] Map =
    {
        (".Default", ".Default", "toque"),
        (".Default", "SystemAsterisk", "cristal"),
        (".Default", "SystemExclamation", "aviso"),
        (".Default", "SystemHand", "error"),
        (".Default", "SystemNotification", "burbuja"),
        (".Default", "SystemQuestion", "pregunta"),
        (".Default", "Notification.Default", "notificacion"),
        (".Default", "Notification.Reminder", "recordatorio"),
        (".Default", "Notification.IM", "mensaje"),
        (".Default", "Notification.SMS", "mensaje"),
        (".Default", "Notification.Mail", "correo"),
        (".Default", "MailBeep", "correo"),
        (".Default", "DeviceConnect", "conectar"),
        (".Default", "DeviceDisconnect", "desconectar"),
        (".Default", "DeviceFail", "fallo-dispositivo"),
        (".Default", "LowBatteryAlarm", "bateria-baja"),
        (".Default", "CriticalBatteryAlarm", "bateria-critica"),
        (".Default", "WindowsUAC", "permiso"),
        (".Default", "WindowsUnlock", "desbloqueo"),
        ("Explorer", "EmptyRecycleBin", "papelera"),
    };

    /// <summary>Nombre visible de cada sonido (para la página de ajustes).</summary>
    public static readonly (string File, string Name)[] Catalog =
    {
        ("notificacion", "Notificación"), ("toque", "Sonido predeterminado"), ("cristal", "Información"), ("aviso", "Advertencia"),
        ("error", "Error"), ("pregunta", "Pregunta"), ("recordatorio", "Recordatorio"), ("mensaje", "Mensaje"), ("correo", "Correo"),
        ("conectar", "Conectar dispositivo"), ("desconectar", "Desconectar dispositivo"), ("bateria-baja", "Batería baja"),
        ("permiso", "Permiso de administrador"), ("papelera", "Vaciar la papelera"), ("desbloqueo", "Desbloquear"),
    };

    sealed class Backup { public string? Scheme { get; set; } public Dictionary<string, string?> Values { get; set; } = new(); }
    static string BackupFile => Path.Combine(Settings.Dir, "sonidos_original.json");

    public static string PackFor(Settings s) => ThemeProfiles.Get(s.Design).SoundPack;

    /// <summary>Motivo del último fallo (null si todo fue bien).</summary>
    public static string? LastError { get; private set; }
    static string SchemeKey(string pack) => ".Azura" + pack;
    public static string FileOf(string pack, string name) => Path.Combine(Assets.Root, "Sounds", pack, name + ".wav");

    public static void Sync(Settings s)
    {
        try
        {
            LastError = null;
            if (s.ThemeActive && s.ThemeSounds) Apply(PackFor(s));
            else Restore();
        }
        catch (Exception ex) { App.Log(ex); LastError = ex.Message; }
    }

    static void Apply(string pack)
    {
        string key = SchemeKey(pack);
        using (var root = Registry.CurrentUser.CreateSubKey(Root))
            if (root.GetValue("") as string == key && File.Exists(BackupFile)) return; // ya aplicado
        if (!File.Exists(FileOf(pack, "toque"))) { LastError = "faltan los archivos de sonido del paquete"; return; } // sonidos no extraídos todavía
        TakeBackup();
        using (var names = Registry.CurrentUser.CreateSubKey($@"{Root}\Names\{key}"))
            names.SetValue("", "Azura " + pack);
        foreach (var (app, ev, file) in Map)
        {
            string path = FileOf(pack, file);
            using var evKey = Registry.CurrentUser.OpenSubKey($@"{Root}\Apps\{app}\{ev}", true);
            if (evKey == null) continue; // evento que esta versión de Windows no tiene
            using (var sch = evKey.CreateSubKey(key)) sch.SetValue("", path);
            using (var cur = evKey.CreateSubKey(".Current")) cur.SetValue("", path);
        }
        using (var root = Registry.CurrentUser.CreateSubKey(Root)) root.SetValue("", key);
    }

    static void TakeBackup()
    {
        if (File.Exists(BackupFile)) return;
        var b = new Backup();
        using (var root = Registry.CurrentUser.OpenSubKey(Root)) b.Scheme = root?.GetValue("") as string;
        foreach (var (app, ev, _) in Map)
        {
            using var cur = Registry.CurrentUser.OpenSubKey($@"{Root}\Apps\{app}\{ev}\.Current");
            b.Values[$"{app}|{ev}"] = cur?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        Directory.CreateDirectory(Settings.Dir);
        File.WriteAllText(BackupFile, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Devuelve los sonidos y el esquema que había antes de Azura.</summary>
    public static void Restore()
    {
        if (!File.Exists(BackupFile)) return;
        var b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupFile)) ?? new Backup();
        foreach (var (app, ev, _) in Map)
        {
            using var evKey = Registry.CurrentUser.OpenSubKey($@"{Root}\Apps\{app}\{ev}", true);
            if (evKey == null) continue;
            b.Values.TryGetValue($"{app}|{ev}", out var orig);
            using (var cur = evKey.CreateSubKey(".Current"))
                if (orig != null) cur.SetValue("", orig, orig.Contains('%') ? RegistryValueKind.ExpandString : RegistryValueKind.String);
                else cur.SetValue("", "");
            foreach (var pack in new[] { "Cumbre", "Azura" }) try { evKey.DeleteSubKeyTree(SchemeKey(pack), false); } catch { }
        }
        foreach (var pack in new[] { "Cumbre", "Azura" }) try { Registry.CurrentUser.DeleteSubKeyTree($@"{Root}\Names\{SchemeKey(pack)}", false); } catch { }
        using (var root = Registry.CurrentUser.CreateSubKey(Root)) root.SetValue("", b.Scheme ?? ".Default");
        File.Delete(BackupFile);
    }

    /// <summary>Reproduce un sonido del paquete (vista previa en los ajustes).</summary>
    public static void Preview(string pack, string name)
    {
        try { new System.Media.SoundPlayer(FileOf(pack, name)).Play(); } catch (Exception ex) { App.Log(ex); }
    }
}

/// <summary>
/// Pantalla de bloqueo con el fondo del tema, mediante la API oficial de Windows (LockScreen.SetImageFileAsync).
/// Antes del primer cambio se guarda una copia de la imagen que había y si estaba activo "Windows destacado".
/// La pantalla de inicio de sesión usa la misma imagen si Windows lo tiene activado (opción de fábrica).
/// No se toca nada de la autenticación.
/// </summary>
internal static class LockScreenImage
{
    const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    sealed class Backup { public string? ImageCopy { get; set; } public int? Rotating { get; set; } public int? Overlay { get; set; } }
    static string BackupFile => Path.Combine(Settings.Dir, "bloqueo_original.json");
    static bool _busy;

    /// <summary>Motivo del último fallo (null si todo fue bien).</summary>
    public static string? LastError { get; private set; }

    public static async Task Sync(Settings s)
    {
        if (_busy) return;
        _busy = true;
        LastError = null;
        try
        {
            if (s.ThemeActive && s.ThemeLockScreen)
            {
                string? img = CurrentWallpaper();
                if (img == null) LastError = "el fondo actual no es una imagen (video o color): se mantiene la imagen de bloqueo";
                if (img == null || string.Equals(img, s.LockAppliedImage, StringComparison.OrdinalIgnoreCase) && File.Exists(BackupFile)) return;
                await TakeBackup();
                var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(img);
                await global::Windows.System.UserProfile.LockScreen.SetImageFileAsync(file);
                s.LockAppliedImage = img;
                s.Save();
            }
            else if (File.Exists(BackupFile)) { await Restore(); s.LockAppliedImage = null; s.Save(); }
        }
        catch (Exception ex) { App.Log(ex); LastError = ex.Message; }
        finally { _busy = false; }
    }

    /// <summary>Imagen del fondo actual (si es un video, la imagen fija del tema).</summary>
    static string? CurrentWallpaper()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        var p = k?.GetValue("WallPaper") as string;
        if (!string.IsNullOrEmpty(p) && File.Exists(p) && Assets.ImageExt.Contains(Path.GetExtension(p).ToLowerInvariant())) return p;
        return null;
    }

    static async Task TakeBackup()
    {
        if (File.Exists(BackupFile)) return;
        var b = new Backup();
        using (var k = Registry.CurrentUser.OpenSubKey(Cdm))
        {
            b.Rotating = k?.GetValue("RotatingLockScreenEnabled") as int?;
            b.Overlay = k?.GetValue("RotatingLockScreenOverlayEnabled") as int?;
        }
        try
        {
            using var src = global::Windows.System.UserProfile.LockScreen.GetImageStream();
            if (src != null)
            {
                using var net = src.AsStreamForRead();
                var head = new byte[4];
                var ms = new MemoryStream();
                await net.CopyToAsync(ms);
                ms.Position = 0; ms.Read(head, 0, 4);
                string ext = head[0] == 0x89 && head[1] == 0x50 ? ".png" : head[0] == 0x42 && head[1] == 0x4D ? ".bmp" : ".jpg";
                b.ImageCopy = Path.Combine(Settings.Dir, "bloqueo_original" + ext);
                Directory.CreateDirectory(Settings.Dir);
                await File.WriteAllBytesAsync(b.ImageCopy, ms.ToArray());
            }
        }
        catch (Exception ex) { App.Log(ex); }
        File.WriteAllText(BackupFile, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static async Task Restore()
    {
        if (!File.Exists(BackupFile)) return;
        var b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupFile)) ?? new Backup();
        try
        {
            if (b.ImageCopy != null && File.Exists(b.ImageCopy))
            {
                var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(b.ImageCopy);
                await global::Windows.System.UserProfile.LockScreen.SetImageFileAsync(file);
            }
            if (b.Rotating == 1)
                using (var k = Registry.CurrentUser.CreateSubKey(Cdm))
                {
                    k.SetValue("RotatingLockScreenEnabled", 1, RegistryValueKind.DWord);
                    if (b.Overlay is int o) k.SetValue("RotatingLockScreenOverlayEnabled", o, RegistryValueKind.DWord);
                }
        }
        catch (Exception ex) { App.Log(ex); return; } // se deja la copia para reintentar
        File.Delete(BackupFile);
        // la copia de la imagen se conserva: Windows la sigue usando como imagen de bloqueo
    }
}
