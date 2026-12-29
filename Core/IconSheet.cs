#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AzuraShell.Core;

/// <summary>Solo depuración: hoja con todos los íconos propios (Azura y HUD, varios tamaños).</summary>
internal static class IconSheet
{
    public static void Write(string path)
    {
        var keys = IconPack.ExplorerKeys.Concat(new[] { "explorer", "settings", "terminal", "notepad", "calculator", "store", "photos", "snip", "paint", "taskmgr" }).ToArray();
        var accent = ThemeService.ParseColor(Design.HudAccent);
        int cols = keys.Length, cell = 84;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x33)), null, new Rect(0, 0, cols * cell, 2 * (cell + 40) + 20));
            for (int row = 0; row < 2; row++)
            {
                bool hud = row == 1;
                for (int i = 0; i < cols; i++)
                {
                    double x = i * cell, y = row * (cell + 40) + 10;
                    dc.DrawImage(IconPack.Render(keys[i], hud, accent, 64), new Rect(x + 10, y, 64, 64));
                    dc.DrawImage(IconPack.Render(keys[i], hud, accent, 32), new Rect(x + 10, y + 70, 32, 32));
                    dc.DrawImage(IconPack.Render(keys[i], hud, accent, 16), new Rect(x + 50, y + 78, 16, 16));
                }
            }
        }
        var rtb = new RenderTargetBitmap(cols * cell, 2 * (cell + 40) + 20, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
#endif
