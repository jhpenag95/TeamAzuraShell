using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Íconos de Azura en el Explorador de archivos. Todo cambio guarda antes el valor original para
/// poder deshacerlo exactamente:
///  · Sin administrador (registro del usuario + desktop.ini de las carpetas personales): Este equipo,
///    Papelera, Inicio, Galería y Escritorio, Documentos, Descargas, Imágenes, Música y Videos.
///  · Con administrador (registro del equipo): todas las carpetas y las unidades de disco.
/// </summary>
internal static class ExplorerIcons
{
    static string UserDir => Path.Combine(Settings.Dir, "Iconos");
    static string UserBackup => Path.Combine(Settings.Dir, "iconos-respaldo.json");
    public static string SystemDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AzuraShell", "Iconos");
    static string SystemBackup => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AzuraShell", "iconos-respaldo.json");

    // elementos del shell (registro del usuario: HKCU\Software\Classes\CLSID\{…}\DefaultIcon)
    static readonly (string clsid, string icon)[] ShellItems =
    {
        ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "thispc"),
        ("{645FF040-5081-101B-9F08-00AA002F954E}", "trash"),
        ("{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", "home"),
        ("{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", "gallery"),
        ("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", "desktop"),
        ("{d3162b92-9365-467a-956b-92703aca08af}", "documents"),
        ("{088e3905-0323-4b02-9826-5d99428e115f}", "downloads"),
        ("{24ad3ad4-a569-4530-98e1-ab02f9417aa8}", "pictures"),
        ("{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}", "music"),
        ("{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}", "videos"),
    };

    // carpetas personales (su desktop.ini define el ícono que se ve al abrir C:\Users\…)
    static readonly (Guid id, string icon)[] KnownFolders =
    {
        (new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "desktop"),
        (new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), "documents"),
        (new("374DE290-123F-4565-9164-39C4925E467B"), "downloads"),
        (new("33E28130-4E1E-4676-835A-98395C3BC3BB"), "pictures"),
        (new("4BD8D571-6D19-48D3-BE97-422220080E43"), "music"),
        (new("18989B1D-99B5-455E-841C-AB7376CEB06F"), "videos"),
    };

    sealed class Backup
    {
        public List<string> CreatedKeys { get; set; } = new();               // claves que no existían (se borran al deshacer si quedan vacías)
        public Dictionary<string, string?> Registry { get; set; } = new();   // "ruta|valor" → valor anterior (null = no existía)
        public Dictionary<string, string?> DesktopIni { get; set; } = new(); // carpeta → contenido anterior (null = no existía)
        public List<string> ReadOnlyAdded { get; set; } = new();              // carpetas a las que Azura puso "solo lectura" (necesario para desktop.ini)
    }

    // ---------------------------------------------------------------- variantes por tema
    /// <summary>
    /// Cada tema (diseño + color) tiene su propia carpeta de íconos. Al cambiar de tema cambia la ruta,
    /// así el Explorador no sigue mostrando los íconos anteriores que guarda en su memoria.
    /// </summary>
    public static string Variant(Settings s)
    {
        var c = Design.AccentColor(s);
        return Design.Style(s) + "-" + $"{c.R:x2}{c.G:x2}{c.B:x2}";
    }

    /// <summary>Escribe los íconos del tema en baseDirariante (si no estaban) y devuelve esa carpeta.</summary>
    static string WriteVariant(string baseDir, Settings s)
    {
        string dir = Path.Combine(baseDir, Variant(s));
        bool complete = Directory.Exists(dir) && IconPack.ExplorerKeys.All(k => File.Exists(Path.Combine(dir, k + ".ico")));
        if (!complete)
        {
            Directory.CreateDirectory(dir);
            IconPack.WriteExplorerIcons(dir, Design.IsHud(s), Design.AccentColor(s), Design.IsIsla(s), Design.IsCumbre(s), Design.IsNexus(s), Design.IsMecha(s));
        }
        return dir;
    }

    /// <summary>Borra las variantes de otros temas (y los íconos sueltos de versiones anteriores).</summary>
    static void CleanOther(string baseDir, string keep)
    {
        try
        {
            foreach (var d in Directory.GetDirectories(baseDir))
                if (!string.Equals(Path.GetFileName(d), keep, StringComparison.OrdinalIgnoreCase)) { try { Directory.Delete(d, true); } catch { } }
            foreach (var f in Directory.GetFiles(baseDir, "*.ico")) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    // ---------------------------------------------------------------- sin administrador
    static readonly object _gate = new();
    static FileSystemWatcher? _desktopWatch;
    static string? _variantDir;

    public static void ApplyUser(Settings s)
    {
        lock (_gate) ApplyUserLocked(s);
        WatchDesktop();
    }

    static void ApplyUserLocked(Settings s)
    {
        Directory.CreateDirectory(UserDir);
        string dir0 = WriteVariant(UserDir, s);
        var b = Load(UserBackup) ?? new Backup();
        foreach (var (clsid, icon) in ShellItems)
        {
            string key = $@"Software\Classes\CLSID\{clsid}\DefaultIcon";
            string file = Path.Combine(dir0, icon + ".ico");
            if (icon == "trash")
            {
                SetUser(b, key, "", Path.Combine(dir0, "trash.ico") + ",0");
                SetUser(b, key, "empty", Path.Combine(dir0, "trash.ico") + ",0");
                SetUser(b, key, "full", Path.Combine(dir0, "trash-full.ico") + ",0");
            }
            else SetUser(b, key, "", file + ",0");
        }
        foreach (var (id, icon) in KnownFolders)
        {
            string? dir = KnownFolderPath(id) ?? FallbackPath(icon);
            if (dir == null || !Directory.Exists(dir)) continue;
            SetDesktopIni(b, dir, Path.Combine(dir0, icon + ".ico") + ",0");
        }
        // carpetas del escritorio: a tamaño grande Windows 11 dibuja una miniatura amarilla propia que ignora
        // el ícono general de carpeta; con su propio ícono asignado muestra el de Azura
        try
        {
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            foreach (var d in Directory.GetDirectories(desk)) TagDesktopFolder(b, d, dir0);
        }
        catch { }
        _variantDir = dir0;
        Save(UserBackup, b);
        CleanOther(UserDir, Path.GetFileName(dir0));
        Refresh();
    }

    /// <summary>Da a una carpeta del escritorio el ícono de carpeta del tema (salvo que tenga uno propio del usuario).</summary>
    static bool TagDesktopFolder(Backup b, string d, string dir0)
    {
        try
        {
            if (!Directory.Exists(d)) return false;
            var attr = File.GetAttributes(d);
            if ((attr & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) return false;
            string ini = Path.Combine(d, "desktop.ini");
            if (!b.DesktopIni.ContainsKey(d) && File.Exists(ini))
            {
                // si el usuario ya le puso un ícono propio, se respeta
                string txt = File.ReadAllText(ini);
                if (System.Text.RegularExpressions.Regex.IsMatch(txt, @"^\s*(IconResource|IconFile)\s*=", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
            }
            SetDesktopIni(b, d, Path.Combine(dir0, "folder.ico") + ",0");
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Las carpetas nuevas del escritorio reciben el ícono del tema al crearlas (o al traerlas desde otro sitio).
    /// Sin administrador Windows no deja cambiar el ícono general de carpeta, y además en el escritorio, a tamaño
    /// grande, Windows 11 dibuja su miniatura amarilla aunque ese ícono general esté cambiado.
    /// Solo escucha avisos del sistema de archivos: no revisa nada periódicamente.
    /// </summary>
    static void WatchDesktop()
    {
        lock (_gate)
        {
            if (_desktopWatch != null || _variantDir == null) return;
            try
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!Directory.Exists(desk)) return;
                var w = new FileSystemWatcher(desk) { NotifyFilter = NotifyFilters.DirectoryName, IncludeSubdirectories = false, InternalBufferSize = 8192 };
                w.Created += (_, e) => OnDesktopFolder(e.FullPath, null);
                w.Renamed += (_, e) => OnDesktopFolder(e.FullPath, e.OldFullPath);
                w.EnableRaisingEvents = true;
                _desktopWatch = w;
            }
            catch { }
        }
    }

    static void StopWatchDesktop()
    {
        lock (_gate) { try { _desktopWatch?.Dispose(); } catch { } _desktopWatch = null; _variantDir = null; }
    }

    static void OnDesktopFolder(string path, string? oldPath)
    {
        // un instante de margen: la carpeta recién creada (o movida) termina de asentarse
        Task.Delay(300).ContinueWith(_ =>
        {
            try
            {
                lock (_gate)
                {
                    if (_desktopWatch == null || _variantDir == null || !Directory.Exists(path)) return;
                    var b = Load(UserBackup) ?? new Backup();
                    if (oldPath != null && b.DesktopIni.Remove(oldPath, out var prev))
                    {
                        // renombrada: su desktop.ini viajó con ella; el respaldo sigue la nueva ruta
                        b.DesktopIni[path] = prev;
                        if (b.ReadOnlyAdded.Remove(oldPath)) b.ReadOnlyAdded.Add(path);
                        Save(UserBackup, b);
                        return;
                    }
                    if (b.DesktopIni.ContainsKey(path) || !TagDesktopFolder(b, path, _variantDir)) return;
                    Save(UserBackup, b);
                }
                SHChangeNotifyPath(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 | 0x2000 /* SHCNF_PATHW | FLUSHNOWAIT */, path, IntPtr.Zero);
            }
            catch { }
        });
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHChangeNotify")] static extern void SHChangeNotifyPath(int eventId, uint flags, string item1, IntPtr item2);

    public static void RemoveUser()
    {
        StopWatchDesktop();
        lock (_gate) { RemoveUserLocked(); Purge(); }
        Refresh();
    }

    // íconos originales de Windows de las carpetas personales (los mismos que su DefaultIcon del equipo)
    static readonly Dictionary<string, string> WindowsFolderIcon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["desktop"] = @"%SystemRoot%\system32\imageres.dll,-183",
        ["documents"] = @"%SystemRoot%\system32\imageres.dll,-112",
        ["downloads"] = @"%SystemRoot%\system32\imageres.dll,-184",
        ["pictures"] = @"%SystemRoot%\system32\imageres.dll,-113",
        ["music"] = @"%SystemRoot%\system32\imageres.dll,-108",
        ["videos"] = @"%SystemRoot%\system32\imageres.dll,-189",
    };

    static bool PointsToAzura(string? v) =>
        v != null && v.IndexOf(@"\AzuraShell\Iconos\", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// Limpieza que no depende del respaldo: quita del registro del usuario y de los desktop.ini todo ícono que apunte
    /// a la carpeta de íconos de Azura. En las carpetas personales vuelve el ícono original de Windows; en las demás
    /// se quita la línea (y el desktop.ini si queda vacío). Sirve aunque el respaldo se haya perdido o no coincida
    /// (p. ej. al desinstalar), para que Windows nunca quede con íconos en blanco. Devuelve cuántos cambios hizo.
    /// </summary>
    public static int Purge()
    {
        int n = 0;
        foreach (var (clsid, _) in ShellItems)
        {
            string cls = $@"Software\Classes\CLSID\{clsid}";
            try
            {
                using (var di = Registry.CurrentUser.OpenSubKey(cls + @"\DefaultIcon", true))
                {
                    if (di == null) continue;
                    foreach (var name in di.GetValueNames())
                        if (PointsToAzura(di.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)) { di.DeleteValue(name, false); n++; }
                }
                DeleteKeyIfEmpty(cls + @"\DefaultIcon");
                DeleteKeyIfEmpty(cls);
            }
            catch { }
        }
        var folders = new List<(string dir, string? icon)>();
        foreach (var (id, icon) in KnownFolders)
            if ((KnownFolderPath(id) ?? FallbackPath(icon)) is { } kd) folders.Add((kd, icon));
        try
        {
            foreach (var d in Directory.GetDirectories(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))) folders.Add((d, null));
        }
        catch { }
        if (Load(UserBackup) is { } b) foreach (var d in b.DesktopIni.Keys) folders.Add((d, null));
        foreach (var (dir, icon) in folders.DistinctBy(f => f.dir.ToLowerInvariant())) n += PurgeDesktopIni(dir, icon);
        return n;
    }

    static int PurgeDesktopIni(string dir, string? knownIcon)
    {
        try
        {
            string ini = Path.Combine(dir, "desktop.ini");
            if (!File.Exists(ini)) return 0;
            string txt = File.ReadAllText(ini);
            if (!PointsToAzura(txt)) return 0;
            var lines = txt.Replace("\r\n", "\n").Split('\n').ToList();
            string? original = knownIcon != null && WindowsFolderIcon.TryGetValue(knownIcon, out var o) ? o : null;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var l = lines[i].TrimStart();
                if (!(l.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase) || l.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase)) || !PointsToAzura(l)) continue;
                if (original != null && l.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase)) lines[i] = "IconResource=" + original;
                else lines.RemoveAt(i);
            }
            File.SetAttributes(ini, FileAttributes.Normal);
            bool empty = lines.All(l => string.IsNullOrWhiteSpace(l) || l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase));
            if (empty && knownIcon == null)
            {
                // solo tenía el ícono de Azura: se borra y la carpeta deja de ser "personalizada"
                File.Delete(ini);
                var da = File.GetAttributes(dir);
                if ((da & FileAttributes.ReadOnly) != 0) File.SetAttributes(dir, da & ~FileAttributes.ReadOnly);
            }
            else
            {
                File.WriteAllText(ini, string.Join("\r\n", lines).TrimEnd() + "\r\n", System.Text.Encoding.Unicode);
                File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
            }
            SHChangeNotifyPath(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 | 0x2000, dir, IntPtr.Zero);
            return 1;
        }
        catch { return 0; }
    }

    static void DeleteKeyIfEmpty(string path)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(path))
            if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
        try { Registry.CurrentUser.DeleteSubKey(path, false); } catch { }
    }

    static void RemoveUserLocked()
    {
        var b = Load(UserBackup);
        if (b == null) return;
        foreach (var (k, old) in b.Registry)
        {
            int bar = k.LastIndexOf('|');
            string path = k[..bar], name = k[(bar + 1)..];
            try
            {
                if (old == null)
                {
                    using var rk = Registry.CurrentUser.OpenSubKey(path, true);
                    rk?.DeleteValue(name, false);
                    // si la clave quedó vacía y la creamos nosotros, se borra
                    if (rk != null && rk.ValueCount == 0 && rk.SubKeyCount == 0)
                    {
                        rk.Close();
                        Registry.CurrentUser.DeleteSubKey(path, false);
                        var parent = path[..path.LastIndexOf('\\')];
                        using var pk = Registry.CurrentUser.OpenSubKey(parent);
                        if (pk != null && pk.ValueCount == 0 && pk.SubKeyCount == 0) { pk.Close(); Registry.CurrentUser.DeleteSubKey(parent, false); }
                    }
                }
                else
                {
                    using var rk = Registry.CurrentUser.CreateSubKey(path, true);
                    rk.SetValue(name, old, RegistryValueKind.ExpandString);
                }
            }
            catch { }
        }
        foreach (var (dir, old) in b.DesktopIni)
        {
            try
            {
                string ini = Path.Combine(dir, "desktop.ini");
                if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                if (old == null) { if (File.Exists(ini)) File.Delete(ini); }
                else
                {
                    File.WriteAllText(ini, old, System.Text.Encoding.Unicode);
                    File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                }
            }
            catch { }
        }
        foreach (var dir in b.ReadOnlyAdded)
        {
            try { if (Directory.Exists(dir)) File.SetAttributes(dir, File.GetAttributes(dir) & ~FileAttributes.ReadOnly); } catch { }
        }
        try { File.Delete(UserBackup); } catch { }
        Refresh();
    }

    static void SetUser(Backup b, string path, string name, string value)
    {
        string k = path + "|" + name;
        using var rk = Registry.CurrentUser.CreateSubKey(path, true);
        if (!b.Registry.ContainsKey(k)) b.Registry[k] = rk.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        rk.SetValue(name, value, RegistryValueKind.ExpandString);
    }

    static void SetDesktopIni(Backup b, string dir, string iconRes)
    {
        try
        {
            string ini = Path.Combine(dir, "desktop.ini");
            string? old = File.Exists(ini) ? File.ReadAllText(ini) : null;
            if (!b.DesktopIni.ContainsKey(dir)) b.DesktopIni[dir] = old;
            var lines = (old ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            int sec = lines.FindIndex(l => l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase));
            if (sec < 0) { lines.Insert(0, "[.ShellClassInfo]"); sec = 0; }
            int at = lines.FindIndex(sec + 1, l => l.TrimStart().StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase));
            if (at >= 0) lines[at] = "IconResource=" + iconRes;
            else lines.Insert(sec + 1, "IconResource=" + iconRes);
            if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
            File.WriteAllText(ini, string.Join("\r\n", lines).TrimEnd() + "\r\n", System.Text.Encoding.Unicode);
            File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
            // la carpeta necesita el atributo de solo lectura o sistema para que Windows lea su desktop.ini
            var da = File.GetAttributes(dir);
            if ((da & (FileAttributes.ReadOnly | FileAttributes.System)) == 0)
            {
                File.SetAttributes(dir, da | FileAttributes.ReadOnly);
                if (!b.ReadOnlyAdded.Contains(dir)) b.ReadOnlyAdded.Add(dir);
            }
        }
        catch { }
    }

    // ---------------------------------------------------------------- con administrador
    const string ShellIconsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";
    const string DriveIconsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons";

    /// <summary>Pide permiso de administrador y aplica (o quita) los íconos de todas las carpetas y unidades.</summary>
    public static bool RunElevated(bool apply, Settings s)
    {
        // Ya no se aplican íconos a nivel de equipo: exigía abrir a todos los usuarios una clave del registro del equipo
        // y una carpeta de ProgramData. Solo queda «quitar», para limpiar equipos donde se aplicaron antes.
        if (apply) return false;
        try
        {
            string src = Path.Combine(Path.GetTempPath(), "AzuraIconos");
            if (apply)
            {
                if (Directory.Exists(src)) Directory.Delete(src, true);
                IconPack.WriteExplorerIcons(src, Design.IsHud(s), Design.AccentColor(s), Design.IsIsla(s), Design.IsCumbre(s), Design.IsNexus(s), Design.IsMecha(s));
            }
            var psi = new ProcessStartInfo(Environment.ProcessPath!, apply ? $"--iconos-sistema aplicar \"{src}\" {Variant(s)}" : "--iconos-sistema quitar")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(30000);
            bool ok = p.ExitCode == 0;
            if (ok) Refresh();
            return ok;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // el usuario no aceptó el permiso
        catch { return false; }
    }

    /// <summary>
    /// Al cambiar de tema: la carpeta de íconos del equipo y sus claves del registro quedaron con permiso
    /// para el usuario al aplicarlos, así que se actualizan sin volver a pedir administrador.
    /// </summary>
    public static bool TryUpdateSystemFiles(Settings s)
    {
        return false; // íconos de equipo retirados (ver RunElevated)
#pragma warning disable CS0162
        try
        {
            if (!SystemApplied || !Directory.Exists(SystemDir)) return false;
            string dir = WriteVariant(SystemDir, s);
            using (var k = Registry.LocalMachine.OpenSubKey(ShellIconsKey, true))
            {
                if (k == null) return false;
                k.SetValue("3", Path.Combine(dir, "folder.ico") + ",0", RegistryValueKind.ExpandString);
                k.SetValue("4", Path.Combine(dir, "folder-open.ico") + ",0", RegistryValueKind.ExpandString);
                k.SetValue("8", Path.Combine(dir, "drive.ico") + ",0", RegistryValueKind.ExpandString);
            }
            using (var k = Registry.LocalMachine.OpenSubKey($@"{DriveIconsKey}\{SystemDrive}\DefaultIcon", true))
                k?.SetValue("", Path.Combine(dir, "drive-system.ico") + ",0", RegistryValueKind.ExpandString);
            CleanOther(SystemDir, Path.GetFileName(dir));
            Refresh();
            return true;
        }
        catch { return false; }
#pragma warning restore CS0162
    }

    static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory)![..1];

    /// <summary>
    /// Quita el permiso que versiones anteriores daban a todos los usuarios sobre esa clave del registro del equipo,
    /// para dejar su seguridad como la trae Windows.
    /// </summary>
    static void RevokeUsers(string path)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadKey);
            if (k == null) return;
            var sec = k.GetAccessControl();
            sec.RemoveAccessRuleSpecific(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                RegistryRights.SetValue | RegistryRights.QueryValues, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            k.SetAccessControl(sec);
        }
        catch { }
    }

    /// <summary>Ya no se usa: daba a todos los usuarios permiso para cambiar esa clave del equipo.</summary>
    [Obsolete("Reduce la seguridad del registro del equipo: no usar.")]
    static void AllowUsers(string path)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadKey | RegistryRights.SetValue);
            if (k == null) return;
            var sec = k.GetAccessControl();
            sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                RegistryRights.SetValue | RegistryRights.QueryValues, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            k.SetAccessControl(sec);
        }
        catch { }
    }

    /// <summary>Lo ejecuta el proceso con permisos de administrador.</summary>
    public static int ElevatedMain(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[1] == "aplicar")
                return 1; // retirado: no se vuelven a abrir permisos del equipo
            if (false)
            {
#pragma warning disable CS0162, CS0618
                Directory.CreateDirectory(SystemDir);
                // los usuarios pueden actualizar estos íconos después (al cambiar de diseño) sin volver a pedir permiso
                var sec = new DirectoryInfo(SystemDir).GetAccessControl();
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(SystemDir).SetAccessControl(sec);
                string variant = args.Length >= 4 ? args[3] : "azura";
                string dir = Path.Combine(SystemDir, variant);
                Directory.CreateDirectory(dir);
                foreach (var f in Directory.GetFiles(args[2], "*.ico")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);

                var b = Load(SystemBackup) ?? new Backup();
                SetMachine(b, ShellIconsKey, "3", Path.Combine(dir, "folder.ico") + ",0");
                SetMachine(b, ShellIconsKey, "4", Path.Combine(dir, "folder-open.ico") + ",0");
                SetMachine(b, ShellIconsKey, "8", Path.Combine(dir, "drive.ico") + ",0");
                SetMachine(b, $@"{DriveIconsKey}\{SystemDrive}\DefaultIcon", "", Path.Combine(dir, "drive-system.ico") + ",0");
                Save(SystemBackup, b);
                AllowUsers(ShellIconsKey);
                AllowUsers($@"{DriveIconsKey}\{SystemDrive}\DefaultIcon");
                CleanOther(SystemDir, variant);
#pragma warning restore CS0162, CS0618
            }
            else if (args.Length >= 2 && args[1] == "quitar")
            {
                RevokeUsers(ShellIconsKey);
                RevokeUsers($@"{DriveIconsKey}\{SystemDrive}\DefaultIcon");
                var b = Load(SystemBackup);
                if (b != null)
                {
                    foreach (var (k, old) in b.Registry)
                    {
                        int bar = k.LastIndexOf('|');
                        string path = k[..bar], name = k[(bar + 1)..];
                        try
                        {
                            using var rk = Registry.LocalMachine.OpenSubKey(path, true);
                            if (rk == null) continue;
                            if (old == null) rk.DeleteValue(name, false);
                            else rk.SetValue(name, old, RegistryValueKind.ExpandString);
                            bool empty = rk.ValueCount == 0 && rk.SubKeyCount == 0;
                            rk.Close();
                            if (empty && old == null && path.StartsWith(DriveIconsKey + "\\"))
                            {
                                Registry.LocalMachine.DeleteSubKey(path, false);
                                var parent = path[..path.LastIndexOf('\\')];
                                using var pk = Registry.LocalMachine.OpenSubKey(parent);
                                if (pk != null && pk.ValueCount == 0 && pk.SubKeyCount == 0) { pk.Close(); Registry.LocalMachine.DeleteSubKey(parent, false); }
                            }
                        }
                        catch { }
                    }
                    // claves creadas por Azura que quedaron vacías (de la más profunda a la menos)
                    foreach (var path in b.CreatedKeys.OrderByDescending(p => p.Length))
                    {
                        try
                        {
                            using var rk = Registry.LocalMachine.OpenSubKey(path);
                            if (rk != null && rk.ValueCount == 0 && rk.SubKeyCount == 0) { rk.Close(); Registry.LocalMachine.DeleteSubKey(path, false); }
                        }
                        catch { }
                    }
                    try { File.Delete(SystemBackup); } catch { }
                }
                try { if (Directory.Exists(SystemDir)) Directory.Delete(SystemDir, true); } catch { }
            }
            Refresh();
            return 0;
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "azura-iconos-error.txt"), ex + "\n"); } catch { }
            return 1;
        }
    }

    static void SetMachine(Backup b, string path, string name, string value)
    {
        string k = path + "|" + name;
        if (!b.Registry.Keys.Any(x => x.StartsWith(path + "|")))
        {
            // anotar las claves que no existían (incluidos los niveles intermedios) para borrarlas al deshacer
            for (string p = path; p.Length > ShellIconsKey.Length - 12 && p.Contains('\\'); p = p[..p.LastIndexOf('\\')])
            {
                using var ex = Registry.LocalMachine.OpenSubKey(p);
                if (ex != null) break;
                if (!b.CreatedKeys.Contains(p)) b.CreatedKeys.Add(p);
            }
        }
        using var rk = Registry.LocalMachine.CreateSubKey(path, true);
        if (!b.Registry.ContainsKey(k)) b.Registry[k] = rk.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        rk.SetValue(name, value, RegistryValueKind.ExpandString);
    }

    public static bool SystemApplied => File.Exists(SystemBackup);

    // ---------------------------------------------------------------- utilidades
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>Si Windows no da la ruta de una carpeta personal (pasa con algunas), se busca por la vía clásica.</summary>
    static string? FallbackPath(string icon)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string p = icon switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "downloads" => Path.Combine(home, "Downloads"),
            _ => "",
        };
        if (string.IsNullOrEmpty(p) || !Directory.Exists(p))
            p = Path.Combine(home, icon switch { "desktop" => "Desktop", "documents" => "Documents", "pictures" => "Pictures", "music" => "Music", "videos" => "Videos", _ => "Downloads" });
        return Directory.Exists(p) ? p : null;
    }

    static string? KnownFolderPath(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
    }

    /// <summary>
    /// Reinicia el Explorador vaciando sus memorias de íconos y de miniaturas: las carpetas grandes
    /// (escritorio, vista de íconos grandes) usan miniaturas guardadas que no se renuevan solo con reiniciar.
    /// Windows vuelve a crear esas memorias al arrancar.
    /// </summary>
    public static void RestartExplorerClean()
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { if (p.SessionId == session) { p.Kill(); p.WaitForExit(5000); } } catch { }
        }
        Thread.Sleep(800);
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");
        try
        {
            foreach (var f in Directory.GetFiles(cache, "iconcache_*.db").Concat(Directory.GetFiles(cache, "thumbcache_*.db")))
            {
                try { File.Delete(f); } catch { } // si alguna está en uso, se deja
            }
        }
        catch { }
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconCache.db")); } catch { }
        if (Process.GetProcessesByName("explorer").All(p => p.SessionId != session))
        {
            string exp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            // el escritorio nunca debe quedar con permisos de administrador
            if (admin) Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "runas.exe"), $"/trustlevel:0x20000 \"{exp}\"") { UseShellExecute = false, CreateNoWindow = true });
            else Process.Start(new ProcessStartInfo(exp) { UseShellExecute = true });
        }
    }

    /// <summary>Pide al Explorador que vuelva a leer los íconos.</summary>
    public static void Refresh()
    {
        try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x1000 /* SHCNF_FLUSH */, IntPtr.Zero, IntPtr.Zero); } catch { }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ie4uinit.exe"), "-show")
            { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(8000);
        }
        catch { }
    }

    static Backup? Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Backup>(File.ReadAllText(path)) : null; }
        catch { return null; }
    }

    static void Save(string path, Backup b)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
    }
}
