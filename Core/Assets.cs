using System.IO;
using System.Reflection;

namespace AzuraShell.Core;

/// <summary>Extrae los fondos y cursores incluidos en el .exe a %LOCALAPPDATA%\AzuraShell y gestiona "Mis imágenes".</summary>
internal static class Assets
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzuraShell");
    public static string Wallpapers => Path.Combine(Root, "Wallpapers");
    public static string UserWallpapers => Path.Combine(Root, "MisFondos");
    public static string Videos => Path.Combine(Root, "Videos");

    public static IEnumerable<string> AzuraVideos() => Directory.Exists(Videos)
        ? Directory.EnumerateFiles(Videos, "*.mp4").OrderBy(f => f) : Enumerable.Empty<string>();
    public static string Cursors(string variant) => Path.Combine(Root, "Cursors", variant);

    public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
    public static readonly string[] VideoExt = { ".mp4", ".mkv", ".mov", ".wmv", ".avi", ".webm", ".m4v" };

    /// <summary>Se escribió algún cursor nuevo en este arranque (hay que recargarlos aunque el registro no cambie).</summary>
    public static bool CursorFilesUpdated { get; internal set; }

    /// <summary>
    /// Fondos cuyo archivo cambió en esta versión (mismo nombre, imagen nueva): hay que volver a ponerlos aunque la ruta
    /// sea la misma, porque Windows muestra su copia del fondo anterior.
    /// </summary>
    internal static readonly HashSet<string> UpdatedWallpapers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copia fondos, videos, sonidos y cursores incluidos en el .exe. Si ya se copiaron con esta misma compilación
    /// (marca con su identificador) no se vuelve a leer nada: al iniciar sesión el disco está ocupado y releer
    /// decenas de MB retrasaría el tema.
    /// </summary>
    public static void Extract()
    {
        var asm = Assembly.GetExecutingAssembly();
        string stamp = Path.Combine(Root, "version.txt"), build = asm.ManifestModule.ModuleVersionId.ToString();
        try
        {
            if (File.Exists(stamp) && File.ReadAllText(stamp) == build && Directory.Exists(Wallpapers) && Directory.Exists(Path.Combine(Root, "Cursors")))
            {
                Directory.CreateDirectory(UserWallpapers);
                return;
            }
        }
        catch { }
        bool complete = true;
        var embeddedWalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in asm.GetManifestResourceNames())
        {
            string? target = null;
            if (name.StartsWith("wall/"))
            {
                target = Path.Combine(Wallpapers, name[5..]);
                embeddedWalls.Add(target);
            }
            else if (name.StartsWith("vid/")) target = Path.Combine(Videos, name[4..]);
            else if (name.StartsWith("snd/"))
            {
                var parts = name.Split('/');
                target = Path.Combine(Root, "Sounds", parts[1], parts[2]);
            }
            else if (name.StartsWith("cur/"))
            {
                var parts = name.Split('/');
                target = Path.Combine(Cursors(parts[1]), parts[2]);
            }
            if (target == null) continue;
            using var s = asm.GetManifestResourceStream(name)!;
            // mismo tamaño = mismo archivo, salvo los cursores: con las mismas medidas un diseño nuevo pesa lo mismo,
            // así que se compara el contenido (son pequeños)
            if (File.Exists(target) && new FileInfo(target).Length == s.Length && (!name.StartsWith("cur/") || SameBytes(target, s))) continue;
            s.Position = 0;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                using var f = File.Create(target);
                s.CopyTo(f);
                if (name.StartsWith("cur/")) CursorFilesUpdated = true;
                if (name.StartsWith("wall/")) UpdatedWallpapers.Add(target);
            }
            catch (IOException) { complete = false; } // en uso: se actualizará en el próximo inicio
        }
        // quitar fondos de versiones anteriores de Azura (solo de su carpeta propia)
        foreach (var f in Directory.EnumerateFiles(Wallpapers))
            if (!embeddedWalls.Contains(f)) try { File.Delete(f); } catch { }
        Directory.CreateDirectory(UserWallpapers);
        if (complete) try { File.WriteAllText(stamp, build); } catch { }
    }

    static bool SameBytes(string file, Stream s)
    {
        try
        {
            var a = File.ReadAllBytes(file);
            var b = new byte[s.Length];
            s.Position = 0;
            s.ReadExactly(b);
            return a.AsSpan().SequenceEqual(b);
        }
        catch { return false; }
    }

    static IEnumerable<string> ImagesIn(string dir) => Directory.Exists(dir)
        ? Directory.EnumerateFiles(dir).Where(f => ImageExt.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f)
        : Enumerable.Empty<string>();

    public static IEnumerable<string> AzuraWallpapers() => ImagesIn(Wallpapers);

    public static IEnumerable<string> UserImages(Settings s) =>
        ImagesIn(UserWallpapers).Concat(s.WallpaperFolders.SelectMany(ImagesIn)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Copia imágenes elegidas por el usuario a su carpeta "MisFondos" (así no dependen del original).</summary>
    public static void ImportImages(IEnumerable<string> files)
    {
        Directory.CreateDirectory(UserWallpapers);
        foreach (var f in files)
        {
            var dest = Path.Combine(UserWallpapers, Path.GetFileName(f));
            for (int i = 2; File.Exists(dest); i++)
                dest = Path.Combine(UserWallpapers, $"{Path.GetFileNameWithoutExtension(f)} ({i}){Path.GetExtension(f)}");
            File.Copy(f, dest);
        }
    }

    public static bool IsUserCopy(string path) =>
        Path.GetDirectoryName(path)?.Equals(UserWallpapers, StringComparison.OrdinalIgnoreCase) == true;

    public static string DefaultWallpaper(bool dark) => Path.Combine(Wallpapers, dark ? "Azura-Neon-Oscuro.jpg" : "Azura-Flujo-Claro.jpg");
}
