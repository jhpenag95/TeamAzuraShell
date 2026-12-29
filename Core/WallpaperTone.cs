using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>Cómo es el fondo de pantalla detrás de un elemento: luminosidad (0–1), complejidad (0–1) y color dominante.</summary>
internal readonly record struct Tone(double Lum, double Complexity, Color Dominant, bool Known)
{
    public static readonly Tone Unknown = new(0.3, 0.5, Color.FromRgb(0x40, 0x50, 0x70), false);
}

/// <summary>
/// Lee el fondo de pantalla actual (una copia reducida, decodificada una vez por fondo y guardada en memoria: ~250 KB)
/// y mide la zona que queda detrás de un rectángulo de pantalla, según cómo coloca Windows la imagen (rellenar,
/// ajustar, expandir). No captura la pantalla: así no cuentan ventanas ni íconos que estén encima.
/// </summary>
internal static class WallpaperTone
{
    const int DecodeWidth = 480;
    static readonly object _lock = new();
    static string? _key;
    static byte[]? _px;
    static int _w, _h;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SystemParametersInfo(uint action, uint param, System.Text.StringBuilder value, uint winIni);

    /// <summary>Ruta del fondo y su fecha: cambia al cambiar el fondo (también en presentación).</summary>
    public static string? CurrentKey()
    {
        try
        {
            var sb = new System.Text.StringBuilder(520);
            if (!SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, 520, sb, 0)) return null;
            var path = sb.ToString();
            if (path.Length == 0 || !File.Exists(path)) return null;
            return path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch { return null; }
    }

    /// <summary>Tono del fondo detrás de <paramref name="screen"/> (píxeles físicos), en el monitor que lo contiene.</summary>
    public static Tone Sample(Rect screen)
    {
        try
        {
            var key = CurrentKey();
            if (key == null) return Tone.Unknown;
            byte[] px; int w, h;
            lock (_lock)
            {
                if (key != _key || _px == null) Load(key);
                if (_px == null) return Tone.Unknown;
                px = _px; w = _w; h = _h;
            }
            var mon = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle((int)screen.X, (int)screen.Y, Math.Max(1, (int)screen.Width), Math.Max(1, (int)screen.Height))).Bounds;
            // de la pantalla a la imagen según el estilo de Windows (Azura usa "rellenar")
            string style = "10";
            using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")) style = k?.GetValue("WallpaperStyle") as string ?? "10";
            double sx, sy;
            if (style == "2") { sx = (double)mon.Width / w; sy = (double)mon.Height / h; }            // expandir
            else { double s = style == "6" ? Math.Min((double)mon.Width / w, (double)mon.Height / h)   // ajustar
                                           : Math.Max((double)mon.Width / w, (double)mon.Height / h);  // rellenar (y el resto)
                   sx = sy = s; }
            double ox = (mon.Width - w * sx) / 2, oy = (mon.Height - h * sy) / 2;
            double x0 = (screen.Left - mon.Left - ox) / sx, x1 = (screen.Right - mon.Left - ox) / sx;
            double y0 = (screen.Top - mon.Top - oy) / sy, y1 = (screen.Bottom - mon.Top - oy) / sy;
            int ix0 = Math.Clamp((int)x0, 0, w - 1), ix1 = Math.Clamp((int)Math.Ceiling(x1), 1, w);
            int iy0 = Math.Clamp((int)y0, 0, h - 1), iy1 = Math.Clamp((int)Math.Ceiling(y1), 1, h);
            if (ix1 <= ix0 || iy1 <= iy0) return Tone.Unknown;

            // luminosidad media y su dispersión; color dominante = media ponderada por saturación (lo que da el tono)
            double sum = 0, sum2 = 0, n = 0, wr = 0, wg = 0, wb = 0, wsum = 0;
            int step = Math.Max(1, (int)Math.Sqrt((ix1 - ix0) * (iy1 - iy0) / 1600.0));
            for (int y = iy0; y < iy1; y += step)
                for (int x = ix0; x < ix1; x += step)
                {
                    int i = (y * w + x) * 4;
                    double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                    double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    sum += l; sum2 += l * l; n++;
                    double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
                    double sat = mx <= 0 ? 0 : (mx - mn) / mx, wt = 0.15 + sat;
                    wr += r * wt; wg += g * wt; wb += b * wt; wsum += wt;
                }
            if (n == 0) return Tone.Unknown;
            double mean = sum / n, std = Math.Sqrt(Math.Max(0, sum2 / n - mean * mean));
            var dom = Color.FromRgb((byte)(255 * wr / wsum), (byte)(255 * wg / wsum), (byte)(255 * wb / wsum));
            return new Tone(mean, Math.Clamp(std / 0.22, 0, 1), dom, true);
        }
        catch (Exception ex) { App.Log(ex); return Tone.Unknown; }
    }

    static void Load(string key)
    {
        _key = key; _px = null;
        var path = key[..key.LastIndexOf('|')];
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.DecodePixelWidth = DecodeWidth;
        bi.UriSource = new Uri(path);
        bi.EndInit();
        var src = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
        _w = src.PixelWidth; _h = src.PixelHeight;
        var px = new byte[_w * _h * 4];
        src.CopyPixels(px, _w * 4, 0);
        _px = px;
    }
}
