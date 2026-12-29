#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AzuraShell.Core;

/// <summary>Solo depuración: las apps fijadas del dock tal como se ven en cada tema (una fila por tema).</summary>
internal static class DockSheet
{
    public static void Write(string path, int size = 64)
    {
        var real = Settings.Load();
        var pins = real.Pinned.ToList();
        var designs = new[] { UiDesign.Cumbre, UiDesign.Azura, UiDesign.Hud, UiDesign.Isla, UiDesign.Nexus, UiDesign.Mecha };
        int cell = size + 16, label = 110, w = label + pins.Count * cell, h = (designs.Length + 1) * cell + 10;
        var dv = new DrawingVisual();
        var tf = new Typeface("Segoe UI");
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2C)), null, new Rect(0, 0, w, h));
            void Label(string t, double y) => dc.DrawText(new FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 13, Brushes.White, 1), new Point(8, y + size / 2.0 - 8));
            Label("Original", 5);
            for (int i = 0; i < pins.Count; i++)
                if (Shell.Icon(pins[i].Target) is { } o) dc.DrawImage(o, new Rect(label + i * cell, 5, size, size));
            for (int r = 0; r < designs.Length; r++)
            {
                var s = new Settings { Design = designs[r], Accent = ThemeProfiles.Get(designs[r]).Accent, IconPackApps = true };
                IconPack.ClearCache();
                double y = (r + 1) * cell + 5;
                Label(ThemeProfiles.Get(designs[r]).Name, y);
                for (int i = 0; i < pins.Count; i++)
                {
                    var p = pins[i];
                    var img = IconPack.ForApp(s, p.Aumid, p.ExePath, p.Target, Shell.Icon(p.Target), 96);
                    if (img != null) dc.DrawImage(img, new Rect(label + i * cell, y, size, size));
                }
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>Neo Mecha: íconos propios (apps de Windows, carpetas, unidades) a 96/48/32/16 y controles en sus estados.</summary>
    public static void WriteMecha(string path)
    {
        var keys = new[] { "explorer", "settings", "terminal", "notepad", "calculator", "taskmgr", "trash", "trash-full", "thispc", "home", "gallery" }
            .Concat(IconPack.ExplorerKeys.Where(k => k is not ("thispc" or "trash" or "trash-full" or "home" or "gallery"))).ToArray();
        int cell = 104, w = keys.Length * cell, h = 4 * 112 + 130;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x14, 0x1A, 0x22)), null, new Rect(0, 0, w, h));
            int y = 6;
            foreach (int size in new[] { 96, 48, 32, 16 })
            {
                for (int i = 0; i < keys.Length; i++)
                    dc.DrawImage(IconPack.Render(keys[i], false, Design.AccentColor(new Settings { Accent = Design.MechaAccent }), size, mecha: true), new Rect(i * cell + 4, y, size, size));
                y += 112;
            }
            var glyphs = new[] { "\uE701", "\uE702", "\uE767", "\uE706", "\uE708", "\uF0E2", "\uE713", "\uE720" };
            var painter = new MechaIcons();
            int x = 4;
            foreach (var g in glyphs)
                foreach (var st in new[] { IconState.Normal, IconState.Hover, IconState.Active })
                {
                    dc.PushTransform(new TranslateTransform(x, y));
                    dc.PushTransform(new ScaleTransform(0.56, 0.56));
                    painter.Paint(dc, g, Design.MechaCyan, st, true);
                    dc.Pop(); dc.Pop();
                    x += 60;
                }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
#endif
