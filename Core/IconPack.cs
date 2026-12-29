using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AzuraShell.Core;

/// <summary>
/// Íconos propios de Azura, dibujados por código (diseños originales) en dos estilos:
/// Azura (placas de cristal azul redondeadas, símbolo blanco) y HUD (placas oscuras de esquinas
/// cortadas con contorno y símbolo del color de énfasis). Las apps de marca no se redibujan:
/// su logo original se coloca dentro de una placa del mismo estilo.
/// </summary>
internal static class IconPack
{
    // ---------------------------------------------------------------- qué ícono corresponde
    /// <summary>Ícono propio para una app de Windows, o null si es otra app (de marca o desconocida).</summary>
    public static string? KeyFor(string? aumid, string? exePath, string? target)
    {
        string a = (aumid ?? "").ToLowerInvariant();
        string exe = System.IO.Path.GetFileName(exePath ?? "").ToLowerInvariant();
        string t = (target ?? "").ToLowerInvariant();
        if (t.Contains("645ff040-5081-101b-9f08-00aa002f954e")) return "trash";
        if (a == "microsoft.windows.explorer" || exe == "explorer.exe") return "explorer";
        if (a.Contains("immersivecontrolpanel") || exe == "systemsettings.exe") return "settings";
        if (a.Contains("windowsterminal") || exe is "wt.exe" or "windowsterminal.exe" or "cmd.exe" or "powershell.exe" or "pwsh.exe") return "terminal";
        if (a.Contains("windowsnotepad") || exe == "notepad.exe") return "notepad";
        if (a.Contains("windowscalculator") || exe is "calc.exe" or "calculatorapp.exe") return "calculator";
        if (a.Contains("windowsstore") || exe == "winstore.app.exe") return "store";
        if (a.Contains("microsoft.windows.photos") || exe == "photos.exe") return "photos";
        if (a.Contains("screensketch") || exe == "snippingtool.exe") return "snip";
        if (a.Contains("microsoft.paint") || exe == "mspaint.exe") return "paint";
        if (exe == "taskmgr.exe" || a.Contains("taskmanager")) return "taskmgr";
        if (exe == "control.exe") return "settings";
        return null;
    }

    // ---------------------------------------------------------------- para el dock y el Inicio
    static readonly Dictionary<string, ImageSource> Cache = new();

    /// <summary>Ícono para mostrar en Azura: propio si la app es de Windows, el original en placa si no.</summary>
    public static ImageSource? ForApp(Settings s, string? aumid, string? exePath, string? target, ImageSource? original, int size = 96)
    {
        if (!s.IconPackApps) return original;
        string style = Design.Style(s);
        bool isla = Design.IsIsla(s), cumbre = Design.IsCumbre(s), nexus = Design.IsNexus(s), mecha = Design.IsMecha(s);
        var key = KeyFor(aumid, exePath, target);
        string ck = $"{style}|{s.Accent}|{key ?? "plate:" + (aumid ?? exePath ?? target)}|{size}";
        if (Cache.TryGetValue(ck, out var hit)) return hit;
        ImageSource? img = key != null ? Render(key, Design.IsHud(s), Design.AccentColor(s), size, isla, cumbre, nexus, mecha)
                         : original != null ? Plate(original, Design.IsHud(s), Design.AccentColor(s), size, isla, cumbre, nexus, mecha) : null;
        if (img != null) Cache[ck] = img;
        return img ?? original;
    }

    public static void ClearCache() => Cache.Clear();

    // ---------------------------------------------------------------- archivos .ico (Explorador)
    /// <summary>Íconos que usa el Explorador.</summary>
    public static readonly string[] ExplorerKeys =
    {
        "folder", "folder-open", "desktop", "documents", "downloads", "pictures", "music", "videos",
        "thispc", "drive", "drive-system", "trash", "trash-full", "home", "gallery",
    };

    static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    /// <summary>Escribe todos los .ico del Explorador en una carpeta.</summary>
    public static void WriteExplorerIcons(string dir, bool hud, Color accent, bool isla = false, bool cumbre = false, bool nexus = false, bool mecha = false)
    {
        Directory.CreateDirectory(dir);
        foreach (var k in ExplorerKeys) WriteIco(System.IO.Path.Combine(dir, k + ".ico"), k, hud, accent, isla, cumbre, nexus, mecha);
    }

    static void WriteIco(string path, string key, bool hud, Color accent, bool isla, bool cumbre, bool nexus, bool mecha)
    {
        var pngs = IcoSizes.Select(sz =>
        {
            var bmp = Render(key, hud, accent, sz, isla, cumbre, nexus, mecha);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return (sz, data: ms.ToArray());
        }).ToList();
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)pngs.Count);
            int offset = 6 + 16 * pngs.Count;
            foreach (var (sz, data) in pngs)
            {
                w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write(data.Length); w.Write(offset);
                offset += data.Length;
            }
            foreach (var (_, data) in pngs) w.Write(data);
        }
        File.Move(tmp, path, true);
    }

    // ---------------------------------------------------------------- dibujo
    /// <summary>Dibuja un ícono (cuadrícula de 100×100) al tamaño pedido.</summary>
    /// <summary>
    /// En HUD el color de énfasis puro sobre negro cansa la vista: se usa un tono hielo
    /// (mezclado con gris azulado claro y algo menos saturado), igual de reconocible.
    /// </summary>
    static Color Soft(Color a)
    {
        var ice = Color.FromRgb(0xC9, 0xDA, 0xE6);
        const double k = 0.55;
        return Color.FromRgb((byte)(a.R + (ice.R - a.R) * k), (byte)(a.G + (ice.G - a.G) * k), (byte)(a.B + (ice.B - a.B) * k));
    }

    static readonly Color HudFill = Color.FromRgb(0x0F, 0x1E, 0x2E);

    public static BitmapSource Render(string key, bool hud, Color accent, int size, bool isla = false, bool cumbre = false, bool nexus = false, bool mecha = false)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 100.0, size / 100.0));
            // a tamaños pequeños, trazos más gruesos para que se lean
            double weight = size <= 20 ? 1.7 : size <= 32 ? 1.35 : size <= 48 ? 1.12 : 1.0;
            if (mecha) MechaRender(dc, key, accent, weight);
            else if (nexus) NexusRender(dc, key, accent, weight);
            else if (hud) NeoRender(dc, key, accent, weight);
            else if (key.StartsWith("folder") || key is "desktop" or "documents" or "downloads" or "pictures" or "music" or "videos")
                if (cumbre) CumbreFolder(dc, key, weight); else if (isla) IslaFolder(dc, key, accent, weight); else DrawFolder(dc, key, hud, accent, weight);
            else if (key is "drive" or "drive-system")
                if (cumbre) CumbreDrive(dc, key == "drive-system", weight); else if (isla) IslaDrive(dc, key == "drive-system", accent, weight); else DrawDrive(dc, key == "drive-system", hud, accent, weight);
            else
                if (isla) IslaTile(dc, key, weight); else if (cumbre) CumbreGlassTile(dc, key, weight); else if (!hud) AzuraOrb(dc, key, accent, weight); else DrawTile(dc, key, hud, accent, weight);
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Logo original de una app dentro de una placa del estilo elegido.</summary>
    public static BitmapSource Plate(ImageSource logo, bool hud, Color accent, int size, bool isla = false, bool cumbre = false, bool nexus = false, bool mecha = false)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 100.0, size / 100.0));
            // el logo no se redibuja: en HUD e Isla solo se tiñe (en este equipo) con los colores del tema
            int px = Math.Clamp((int)(size * 0.6 * 2), 32, 160);
            if (mecha)
            {
                // Neo Mecha: viñeta inclinada; el logo en dos tonos (acero → blanco frío)
                MechaTile(dc, weight: 1);
                var duo = Duotone(logo, px, Color.FromRgb(0x3A, 0x4E, 0x5E), Design.MechaWhite, 0.30, Color.FromRgb(0xFF, 0xFF, 0xFF));
                dc.DrawImage(duo, new Rect(24, 25, 48, 48));
            }
            else if (nexus)
            {
                // Cyan Nexus: placa biselada de pizarra; el logo en dos tonos (abismo cian → hielo) con canto claro
                HudTile(dc, accent, HudFill, 1);
                dc.DrawImage(Duotone(logo, px, Color.FromRgb(0x0E, 0x4A, 0x6A), Color.FromRgb(0xD6, 0xF1, 0xFF), 0.32, Design.NexusIce), new Rect(24, 24, 52, 52));
            }
            else if (cumbre)
            {
                // cristal líquido teñido con el color propio del logo, que se ve entero y a color
                var r = new Rect(6, 5, 88, 88);
                LiquidGlass.Body(dc, r, 24, LogoColor(logo), 0.5, true, neutralBase: true);
                dc.DrawImage(logo, new Rect(22, 21, 56, 56));
                LiquidGlass.Finish(dc, r, 24, true);
            }
            else if (isla)
            {
                IslaPlate(dc);
                // dos tonos: lavanda del tema en las sombras, casi blanco en las luces, con canto claro
                dc.DrawImage(Duotone(logo, px, Mix(accent, Colors.Black, 0.1), Mix(accent, Colors.White, 0.85), 0.35, Color.FromRgb(0xF4, 0xF0, 0xFF)), new Rect(23, 23, 54, 54));
            }
            else if (hud)
            {
                // Neo Fluent: el logo a color sobre la ficha de cristal oscuro, como en Windows 11
                NeoPlate(dc, accent, accent);
                dc.DrawImage(logo, new Rect(23, 23, 54, 54));
            }
            else
            {
                // esfera azul profundo (la identidad de Azura), con el logo dentro del cristal
                var azure = Color.FromRgb(0x23, 0x4C, 0xB8);
                OrbBody(dc, azure);
                dc.DrawImage(logo, new Rect(25, 25, 50, 50));
                OrbGloss(dc, azure);
            }
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>
    /// Cyan Nexus: el lenguaje angular de línea fina (placas con esquinas cortadas, marcas cian en los cantos,
    /// carpetas y unidades biseladas) sobre pizarra y obsidiana.
    /// </summary>
    static void NexusRender(DrawingContext dc, string key, Color accent, double weight)
    {
        if (key.StartsWith("folder") || key is "desktop" or "documents" or "downloads" or "pictures" or "music" or "videos")
            DrawFolder(dc, key, true, accent, weight);
        else if (key is "drive" or "drive-system")
            DrawDrive(dc, key == "drive-system", true, accent, weight);
        else
            DrawTile(dc, key, true, accent, weight);
    }

    /// <summary>
    /// Neo Mecha (anime de acción): viñetas inclinadas con contorno negro grueso, sombra dura desplazada y un tajo
    /// rojo; las carpetas son carpetas inclinadas con la pestaña roja y trama de puntos; las unidades, bloques
    /// inclinados con barras de energía.
    /// </summary>
    static void MechaRender(DrawingContext dc, string key, Color accent, double weight)
    {
        if (key.StartsWith("folder") || key is "desktop" or "documents" or "downloads" or "pictures" or "music" or "videos")
            MechaFolder(dc, key, weight);
        else if (key is "drive" or "drive-system")
            MechaDrive(dc, key == "drive-system", weight);
        else
        {
            MechaTile(dc, weight);
            dc.PushTransform(new TranslateTransform(47, 49));
            dc.PushTransform(new ScaleTransform(0.62, 0.62));
            dc.PushTransform(new TranslateTransform(-50, -50));
            dc.PushTransform(new TranslateTransform(3.5, 3.5));
            Glyph(dc, key, Design.MechaRed, 6.8 * weight, true);   // contragolpe rojo
            dc.Pop();
            Glyph(dc, key, Design.MechaWhite, 6.8 * weight, true);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
    }

    static readonly Color Ink = Color.FromRgb(0x03, 0x05, 0x08);

    static void MechaTile(DrawingContext dc, double weight)
    {
        var shape = MechaIcons.Panel(new Rect(5, 8, 84, 80), 14);
        dc.PushTransform(new TranslateTransform(6, 5));
        dc.DrawGeometry(new SolidColorBrush(Design.MechaSteel), null, shape);
        dc.Pop();
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x1E, 0x2A, 0x36), Design.MechaObsidian, 90), new Pen(new SolidColorBrush(Ink), 3.4 * weight) { LineJoin = PenLineJoin.Miter }, shape);
        dc.PushClip(shape);
        MechaIcons.Halftone(dc, new Rect(5, 52, 44, 36), Design.MechaWhite, 0.10);
        dc.DrawGeometry(new SolidColorBrush(Design.MechaRed), null, Path("M66,8 L89,8 L89,14 L78,30 L62,30 Z"));
        dc.Pop();
    }

    static void MechaFolder(DrawingContext dc, string key, double weight)
    {
        bool open = key == "folder-open";
        string? emblem = key is "folder" or "folder-open" ? null : key;
        var ink = new Pen(new SolidColorBrush(Ink), 3.2 * weight) { LineJoin = PenLineJoin.Miter };
        // sombra dura
        var front = open ? Path("M20,42 L98,42 L84,88 L4,88 Z") : MechaIcons.Panel(new Rect(6, 38, 86, 50), 10);
        dc.PushTransform(new TranslateTransform(5, 4));
        dc.DrawGeometry(new SolidColorBrush(Design.MechaSteel), null, front);
        dc.Pop();
        // cuerpo trasero inclinado con la pestaña roja
        dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x14, 0x1D, 0x26)), ink, Path("M16,22 L44,22 L50,30 L96,30 L86,84 L6,84 Z"));
        dc.DrawGeometry(new SolidColorBrush(Design.MechaRed), ink, Path("M16,22 L44,22 L50,30 L14,30 Z"));
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x22, 0x30, 0x3D), Design.MechaObsidian, 90), ink, front);
        dc.PushClip(front);
        MechaIcons.Halftone(dc, new Rect(4, 58, 40, 30), Design.MechaWhite, 0.11);
        dc.Pop();
        if (emblem != null)
        {
            dc.PushTransform(new TranslateTransform(50, 64)); dc.PushTransform(new ScaleTransform(0.34, 0.34)); dc.PushTransform(new TranslateTransform(-50, -50));
            Glyph(dc, emblem, Design.MechaWhite, 9.5 * weight, true);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
        else
        {
            // líneas de velocidad en el frente
            var sp = new Pen(new SolidColorBrush(Design.WithA(Design.MechaWhite, 0.4)), 2.4 * weight);
            dc.DrawLine(sp, new Point(46, 62), new Point(78, 62));
            dc.DrawLine(sp, new Point(54, 70), new Point(76, 70));
        }
    }

    static void MechaDrive(DrawingContext dc, bool system, double weight)
    {
        var body = MechaIcons.Panel(new Rect(6, 28, 86, 46), 10);
        dc.PushTransform(new TranslateTransform(5, 4));
        dc.DrawGeometry(new SolidColorBrush(system ? Design.MechaRed : Design.MechaSteel), null, body);
        dc.Pop();
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x22, 0x30, 0x3D), Design.MechaObsidian, 90),
            new Pen(new SolidColorBrush(Ink), 3.2 * weight) { LineJoin = PenLineJoin.Miter }, body);
        for (int i = 0; i < 5; i++)
            dc.DrawGeometry(new SolidColorBrush(i < 3 ? Design.MechaWhite : Design.WithA(Design.MechaWhite, 0.18)), null, MechaIcons.Panel(new Rect(18 + i * 10, 44, 7, 16), 3));
        if (system) Diamond(dc, new Point(76, 52), 6, Design.MechaRed);
    }

    // ---- estilo Cumbre: cristal líquido con el símbolo de la app en su propio color
    static void CumbreGlassTile(DrawingContext dc, string key, double weight)
    {
        var (top, bottom) = AppColors(key);
        var hue = Mix(top, bottom, 0.35);
        if (key is "terminal") hue = Color.FromRgb(0x30, 0xD1, 0x58);       // la terminal, con su verde de consola
        else if (key is "settings" or "trash" or "trash-full") hue = Color.FromRgb(0x8E, 0x9A, 0xB0);
        var r = new Rect(6, 5, 88, 88);
        LiquidGlass.Body(dc, r, 24, hue, 0.36, true, neutralBase: true);
        dc.PushTransform(new TranslateTransform(50, 49));
        dc.PushTransform(new ScaleTransform(0.64, 0.64));
        dc.PushTransform(new TranslateTransform(-50, -50));
        dc.PushTransform(new TranslateTransform(0, 2.4));
        Glyph(dc, key, Design.WithA(LiquidGlass.Darken(hue, 0.55), 0.45), 7.4 * weight, false);
        dc.Pop();
        Glyph(dc, key, LiquidGlass.Lighten(hue, 0.18), 7.4 * weight, false);
        dc.Pop(); dc.Pop(); dc.Pop();
        LiquidGlass.Finish(dc, r, 24, true);
    }

    /// <summary>Color dominante de un logo (promedio de sus píxeles más saturados), para teñir su cristal.</summary>
    static Color LogoColor(ImageSource logo)
    {
        const int px = 24;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawImage(logo, new Rect(0, 0, px, px));
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var buf = new byte[px * px * 4];
        rtb.CopyPixels(buf, px * 4, 0);
        // tono dominante: histograma de tonos (12 sectores) ponderado por saturación; se promedia solo ese sector
        var bins = new double[12]; var sums = new double[12, 3];
        for (int i = 0; i < px * px; i++)
        {
            int a = buf[i * 4 + 3];
            if (a < 120) continue;
            double bb = Math.Min(255, buf[i * 4] * 255.0 / a), gg = Math.Min(255, buf[i * 4 + 1] * 255.0 / a), rr = Math.Min(255, buf[i * 4 + 2] * 255.0 / a);
            double max = Math.Max(rr, Math.Max(gg, bb)), min = Math.Min(rr, Math.Min(gg, bb)), d = max - min;
            if (d < 40) continue; // grises y blancos no cuentan
            double h = max == rr ? ((gg - bb) / d + 6) % 6 : max == gg ? (bb - rr) / d + 2 : (rr - gg) / d + 4;
            int k = Math.Clamp((int)(h * 2), 0, 11);
            double w = d * d;
            bins[k] += w; sums[k, 0] += rr * w; sums[k, 1] += gg * w; sums[k, 2] += bb * w;
        }
        int best = Array.IndexOf(bins, bins.Max());
        return bins[best] <= 0 ? Color.FromRgb(0x8E, 0x9A, 0xB0)
            : Color.FromRgb(Ch(sums[best, 0] / bins[best]), Ch(sums[best, 1] / bins[best]), Ch(sums[best, 2] / bins[best]));
        static byte Ch(double v) => (byte)Math.Clamp(v, 0, 255); // al quitar la premultiplicación puede pasar de 255
    }

    // ---- estilo Neo Fluent: fichas de cristal oscuro de Windows 11 con luz ambiental azul → violeta
    static void NeoPlate(DrawingContext dc, Color hue, Color accent)
    {
        var r = new Rect(6, 6, 88, 88);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x4D, 0, 0, 0x10)), null, new Rect(7, 9, 86, 88), 22, 22);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x2A, 0x31, 0x4A), Color.FromRgb(0x14, 0x18, 0x28), 90), null, r, 22, 22);
        var amb = new RadialGradientBrush { Center = new Point(0.85, 0.95), GradientOrigin = new Point(0.85, 0.95), RadiusX = 0.9, RadiusY = 0.9 };
        amb.GradientStops.Add(new GradientStop(Design.WithA(hue, 0.55), 0));
        amb.GradientStops.Add(new GradientStop(Design.WithA(Design.NeoViolet, 0.2), 0.5));
        amb.GradientStops.Add(new GradientStop(Design.WithA(Design.NeoViolet, 0), 1));
        dc.PushClip(new RectangleGeometry(r, 22, 22));
        dc.DrawRectangle(amb, null, r);
        dc.Pop();
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x26, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(6, 6, 88, 42), 22, 22);
        dc.DrawRoundedRectangle(null, new Pen(new LinearGradientBrush(Color.FromArgb(0x5C, 255, 255, 255), Color.FromArgb(0x14, 255, 255, 255), 90), 1.3), new Rect(6.65, 6.65, 86.7, 86.7), 21.4, 21.4);
    }

    static void NeoRender(DrawingContext dc, string key, Color accent, double weight)
    {
        var violet = Design.NeoViolet;
        if (key.StartsWith("folder") || key is "desktop" or "documents" or "downloads" or "pictures" or "music" or "videos")
        {
            // carpeta: pestaña grafito, hoja clara y frente de cristal azul → violeta
            bool open = key == "folder-open";
            string? emblem = key is "folder" or "folder-open" ? null : key;
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x3A, 0x42, 0x5E), Color.FromRgb(0x20, 0x26, 0x3A), 90), null,
                Path("M8,26 Q8,20 14,20 L36,20 Q40,20 43,23 L49,29 L86,29 Q92,29 92,35 L92,80 L8,80 Z"));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xF0, 0xF4, 0xF6, 0xFC)), null, new Rect(16, 32, 68, 30), 4, 4);
            var front = open
                ? Path("M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L90,82 Q89,88 83,88 L14,88 Q8,88 8,82 L8,48 Q8,42 16,42 Z")
                : Path("M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,82 Q92,88 86,88 L14,88 Q8,88 8,82 Z");
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            g.GradientStops.Add(new GradientStop(Mix(accent, Colors.White, 0.25), 0));
            g.GradientStops.Add(new GradientStop(accent, 0.5));
            g.GradientStops.Add(new GradientStop(violet, 1));
            dc.DrawGeometry(g, null, front);
            dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null,
                Path(open ? "M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L95,52 L10,52 L8,48 Q8,42 16,42 Z" : "M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,54 L8,54 Z"));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x59, 255, 255, 255)), 1.1), front);
            if (emblem != null)
            {
                dc.PushTransform(new TranslateTransform(50, 64)); dc.PushTransform(new ScaleTransform(0.38, 0.38)); dc.PushTransform(new TranslateTransform(-50, -50));
                Glyph(dc, emblem, Color.FromArgb(0xF5, 255, 255, 255), 9.5 * weight, false);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            return;
        }
        if (key is "drive" or "drive-system")
        {
            var body = new Rect(8, 30, 84, 44);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x3A, 0x41, 0x58), Color.FromRgb(0x1A, 0x1E, 0x2E), 90), null, body, 10, 10);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x38, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(8, 30, 84, 20), 10, 10);
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), 1.1), new Rect(8.5, 30.5, 83, 43), 9.5, 9.5);
            // barra de luz azul → violeta (la «actividad» del disco)
            dc.DrawRoundedRectangle(new LinearGradientBrush(accent, violet, 0), null, new Rect(16, 58, 46, 5), 2.5, 2.5);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97)), null, new Point(80, 60), 3.6, 3.6);
            if (key == "drive-system") Diamond(dc, new Point(80, 42), 5.5, Mix(accent, Colors.White, 0.3));
            return;
        }
        var (top, bottom) = AppColors(key);
        NeoPlate(dc, Mix(top, bottom, 0.3), accent);
        dc.PushTransform(new TranslateTransform(50, 50));
        dc.PushTransform(new ScaleTransform(0.62, 0.62));
        dc.PushTransform(new TranslateTransform(-50, -50));
        Glyph(dc, key, Colors.White, 6.6 * weight, false);
        dc.Pop(); dc.Pop(); dc.Pop();
    }

    // ---- estilo Azura: esferas de cristal (mismo lenguaje que sus íconos de la interfaz)
    static void OrbBody(DrawingContext dc, Color hue)
    {
        var c = new Point(50, 50);
        // halo del color de énfasis
        dc.DrawEllipse(new RadialGradientBrush(Design.WithA(hue, 0.45), Design.WithA(hue, 0)) { RadiusX = 0.5, RadiusY = 0.5 }, null, c, 50, 50);
        var body = new RadialGradientBrush { GradientOrigin = new Point(0.32, 0.25), Center = new Point(0.4, 0.35), RadiusX = 0.78, RadiusY = 0.78 };
        body.GradientStops.Add(new GradientStop(Mix(hue, Colors.White, 0.45), 0));
        body.GradientStops.Add(new GradientStop(hue, 0.45));
        body.GradientStops.Add(new GradientStop(Mix(hue, Colors.Black, 0.6), 1));
        dc.DrawEllipse(body, null, c, 42, 42);
    }

    static void OrbGloss(DrawingContext dc, Color hue)
    {
        var c = new Point(50, 50);
        dc.DrawEllipse(new LinearGradientBrush(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0x00, 255, 255, 255), 90), null, new Point(50, 28), 29, 15);
        dc.DrawEllipse(null, new Pen(new LinearGradientBrush(Color.FromArgb(0xA0, 255, 255, 255), Design.WithA(Mix(hue, Colors.White, 0.3), 0.5), 90), 1.8), c, 42, 42);
        // reflejo inferior (luz que atraviesa el cristal)
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0x40, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)), null, new Point(50, 80), 22, 8);
    }

    static void AzuraOrb(DrawingContext dc, string key, Color accent, double weight)
    {
        var (top, bottom) = AppColors(key);
        var hue = Mix(top, bottom, 0.4);
        OrbBody(dc, hue);
        dc.PushTransform(new TranslateTransform(50, 50));
        dc.PushTransform(new ScaleTransform(0.6, 0.6));
        dc.PushTransform(new TranslateTransform(-50, -50));
        Glyph(dc, key, Colors.White, 6.6 * weight, false);
        dc.Pop(); dc.Pop(); dc.Pop();
        OrbGloss(dc, hue);
    }

    static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>
    /// Tiñe un logo a dos tonos (sombras → <paramref name="dark"/>, luces → <paramref name="light"/>) conservando su forma
    /// y su transparencia. Se hace en memoria sobre el ícono instalado de la app: no se guarda ni se distribuye nada.
    /// </summary>
    static BitmapSource Duotone(ImageSource logo, int px, Color dark, Color light, double floor = 0.25, Color? edge = null, int edgeW = 1)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawImage(logo, new Rect(0, 0, px, px));
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var buf = new byte[px * px * 4];
        rtb.CopyPixels(buf, px * 4, 0);
        // contraste: se estira la luminancia entre la más oscura y la más clara del logo
        double lo = 1, hi = 0;
        var lum = new double[px * px];
        for (int i = 0; i < lum.Length; i++)
        {
            int a = buf[i * 4 + 3];
            if (a < 40) { lum[i] = -1; continue; }
            double b = buf[i * 4] * 255.0 / a, g = buf[i * 4 + 1] * 255.0 / a, r = buf[i * 4 + 2] * 255.0 / a;
            lum[i] = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            lo = Math.Min(lo, lum[i]); hi = Math.Max(hi, lum[i]);
        }
        double span = Math.Max(0.15, hi - lo);
        var alpha = new byte[px * px];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = buf[i * 4 + 3];
        for (int i = 0; i < lum.Length; i++)
        {
            int a = buf[i * 4 + 3];
            if (a == 0) continue;
            double l = lum[i] < 0 ? 1 : Math.Clamp((lum[i] - lo) / span, 0, 1);
            l = floor + (1 - floor) * l; // nunca del todo oscuro: el logo se lee sobre la placa
            // canto: píxel opaco junto a uno transparente (dibuja la silueta del logo)
            int x = i % px, y = i / px;
            bool isEdge = false;
            if (edge != null && a > 90)
                for (int d = 1; d <= edgeW && !isEdge; d++)
                    isEdge = x - d < 0 || y - d < 0 || x + d >= px || y + d >= px
                        || alpha[i - d] < 60 || alpha[i + d] < 60 || alpha[i - px * d] < 60 || alpha[i + px * d] < 60;
            var c = isEdge ? edge!.Value : Color.FromArgb((byte)(dark.A + (light.A - dark.A) * l),
                (byte)(dark.R + (light.R - dark.R) * l), (byte)(dark.G + (light.G - dark.G) * l), (byte)(dark.B + (light.B - dark.B) * l));
            double f = a / 255.0 * c.A / 255.0;
            buf[i * 4] = (byte)(c.B * f);
            buf[i * 4 + 1] = (byte)(c.G * f);
            buf[i * 4 + 2] = (byte)(c.R * f);
            buf[i * 4 + 3] = (byte)(255 * f);
        }
        var bmp = BitmapSource.Create(px, px, 96, 96, PixelFormats.Pbgra32, null, buf, px * 4);
        bmp.Freeze();
        return bmp;
    }

    // ---- paleta de cada app (estilo Azura): degradado de la placa
    static (Color top, Color bottom) AppColors(string key) => key switch
    {
        "explorer" => (Color.FromRgb(0x4F, 0x91, 0xFF), Color.FromRgb(0x1D, 0x4E, 0xD8)),
        "settings" => (Color.FromRgb(0x6B, 0x7C, 0xA8), Color.FromRgb(0x33, 0x40, 0x66)),
        "terminal" => (Color.FromRgb(0x2B, 0x35, 0x52), Color.FromRgb(0x0E, 0x14, 0x26)),
        "notepad" => (Color.FromRgb(0x3F, 0xC1, 0xE0), Color.FromRgb(0x14, 0x7A, 0xA8)),
        "calculator" => (Color.FromRgb(0x6D, 0x6B, 0xF5), Color.FromRgb(0x36, 0x2F, 0xB8)),
        "store" => (Color.FromRgb(0x9B, 0x6B, 0xFF), Color.FromRgb(0x5B, 0x2E, 0xC8)),
        "photos" => (Color.FromRgb(0xFF, 0x7A, 0xA8), Color.FromRgb(0xC0, 0x2E, 0x6E)),
        "snip" => (Color.FromRgb(0xFF, 0x6B, 0x8A), Color.FromRgb(0xB8, 0x24, 0x4A)),
        "paint" => (Color.FromRgb(0xFF, 0xA9, 0x4D), Color.FromRgb(0xD9, 0x5B, 0x12)),
        "taskmgr" => (Color.FromRgb(0x3D, 0xDC, 0x97), Color.FromRgb(0x10, 0x8F, 0x5C)),
        "trash" or "trash-full" => (Color.FromRgb(0x7E, 0x93, 0xB8), Color.FromRgb(0x3E, 0x4E, 0x70)),
        "thispc" or "home" or "gallery" => (Color.FromRgb(0x4F, 0x91, 0xFF), Color.FromRgb(0x1A, 0x3C, 0xA8)),
        _ => (Color.FromRgb(0x4F, 0x91, 0xFF), Color.FromRgb(0x1D, 0x4E, 0xD8)),
    };

    static void DrawTile(DrawingContext dc, string key, bool hud, Color accent, double weight)
    {
        Color glyph;
        if (hud)
        {
            HudTile(dc, accent, HudFill, weight);
            glyph = accent;
        }
        else
        {
            var (top, bottom) = AppColors(key);
            dc.DrawRoundedRectangle(new LinearGradientBrush(top, bottom, 90), null, new Rect(6, 6, 88, 88), 22, 22);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x38, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(6, 6, 88, 44), 22, 22);
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x4D, 255, 255, 255)), 1.1), new Rect(6.6, 6.6, 86.8, 86.8), 21.5, 21.5);
            glyph = Colors.White;
        }
        dc.PushTransform(new TranslateTransform(50, 50));
        dc.PushTransform(new ScaleTransform(0.74, 0.74));
        dc.PushTransform(new TranslateTransform(-50, -50));
        Glyph(dc, key, glyph, 6.2 * weight, hud);
        dc.Pop(); dc.Pop(); dc.Pop();
    }

    /// <summary>Placa HUD: esquinas cortadas, contorno tenue y esquinas brillantes.</summary>
    static void HudTile(DrawingContext dc, Color accent, Color fill, double weight)
    {
        var shape = Chamfer(new Rect(7, 7, 86, 86), 15);
        var bg = new LinearGradientBrush(Color.FromRgb((byte)(fill.R + 12), (byte)(fill.G + 20), (byte)(fill.B + 26)), Color.FromRgb((byte)(fill.R - 4), (byte)(fill.G - 6), (byte)(fill.B - 8)), 90);
        dc.DrawGeometry(bg, new Pen(new SolidColorBrush(Design.WithA(accent, 0.30)), 2.0 * weight), shape);
        var hi = new Pen(new SolidColorBrush(Design.WithA(accent, 0.62)), 2.6 * weight) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        dc.DrawLine(hi, new Point(22, 7), new Point(46, 7));
        dc.DrawLine(hi, new Point(54, 93), new Point(78, 93));
        dc.DrawLine(hi, new Point(93, 22), new Point(93, 40));
        dc.DrawLine(hi, new Point(7, 60), new Point(7, 78));
        // brillo interior tenue arriba
        dc.DrawGeometry(new LinearGradientBrush(Design.WithA(accent, 0.10), Design.WithA(accent, 0), 90), null, Chamfer(new Rect(9, 9, 82, 36), 13));
    }

    static Geometry Chamfer(Rect r, double c)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(r.Left + c, r.Top), true, true);
            x.LineTo(new Point(r.Right, r.Top), true, true);
            x.LineTo(new Point(r.Right, r.Bottom - c), true, true);
            x.LineTo(new Point(r.Right - c, r.Bottom), true, true);
            x.LineTo(new Point(r.Left, r.Bottom), true, true);
            x.LineTo(new Point(r.Left, r.Top + c), true, true);
        }
        g.Freeze();
        return g;
    }

    // ---- estilo Cumbre: carpetas celestes con emblema grabado, unidades plateadas, placas blancas
    static void CumbrePlate(DrawingContext dc)
    {
        var r = new Rect(6, 6, 88, 88);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE6, 0xE7, 0xEC), 90), null, r, 22, 22);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0, 0, 0)), 1.0), new Rect(6.5, 6.5, 87, 87), 21.5, 21.5);
    }

    static void CumbreFolder(DrawingContext dc, string key, double weight)
    {
        bool open = key == "folder-open";
        string? emblem = key is "folder" or "folder-open" ? null : key;
        // pestaña trasera
        var tab = Path("M8,24 Q8,18 14,18 L37,18 Q41,18 44,21.5 L48.5,26.5 L86,26.5 Q92,26.5 92,32.5 L92,80 L8,80 Z");
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x4E, 0x9F, 0xE0), Color.FromRgb(0x3C, 0x8A, 0xCF), 90), null, tab);
        // hoja
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xF7, 0xFA, 0xFD)), null, new Rect(15, 30, 70, 28), 3, 3);
        var frontGeo = open
            ? Path("M14,41 Q15,36 21,36 L92,36 Q98,36 96.5,42 L91,83 Q90,88 84,88 L14,88 Q8,88 8,82 L8,47 Q8,41 14,41 Z")
            : Path("M8,40 Q8,34 14,34 L86,34 Q92,34 92,40 L92,82 Q92,88 86,88 L14,88 Q8,88 8,82 Z");
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x9C, 0xD3, 0xF8), Color.FromRgb(0x6E, 0xB7, 0xF0), 90), null, frontGeo);
        // canto superior claro
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), 1.2), Path(open ? "M15,37.2 L92,37.2" : "M10,35.2 L90,35.2"));
        if (emblem != null)
        {
            // grabado: símbolo azul más oscuro con un leve brillo debajo
            dc.PushTransform(new TranslateTransform(50, 63)); dc.PushTransform(new ScaleTransform(0.38, 0.38)); dc.PushTransform(new TranslateTransform(-50, -50));
            dc.PushTransform(new TranslateTransform(0, 2.2));
            Glyph(dc, emblem, Color.FromArgb(0x80, 255, 255, 255), 9.5 * weight, false);
            dc.Pop();
            Glyph(dc, emblem, Color.FromRgb(0x3E, 0x8D, 0xD4), 9.5 * weight, false);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
    }

    static void CumbreDrive(DrawingContext dc, bool system, double weight)
    {
        var body = new Rect(8, 32, 84, 40);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0xF2, 0xF2, 0xF5), Color.FromRgb(0xB9, 0xBC, 0xC4), 90), null, body, 9, 9);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1.0), new Rect(8.5, 32.5, 83, 39), 8.5, 8.5);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255)), null, new Rect(12, 35, 76, 10), 5, 5);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59)), null, new Point(80, 62), 3.6, 3.6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), null, new Rect(16, 59, 40, 6), 3, 3);
        if (system) Diamond(dc, new Point(80, 47), 5.5, Color.FromRgb(0x0A, 0x84, 0xFF));
    }

    // ---- estilo Isla: placas de grafito con canto de luz; color solo en el símbolo
    static void IslaPlate(DrawingContext dc)
    {
        var r = new Rect(6, 6, 88, 88);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x3C, 0x3C, 0x41), Color.FromRgb(0x1A, 0x1A, 0x1D), 90), null, r, 24, 24);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x24, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(6, 6, 88, 40), 24, 24);
        var rim = new LinearGradientBrush(Color.FromArgb(0x5C, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90);
        dc.DrawRoundedRectangle(null, new Pen(rim, 1.2), new Rect(6.6, 6.6, 86.8, 86.8), 23.5, 23.5);
    }

    /// <summary>Tono del símbolo de cada app: su color propio, aclarado para leerse sobre grafito.</summary>
    static Color IslaGlyphColor(string key)
    {
        var (top, _) = AppColors(key);
        if (key is "terminal" or "settings" or "trash" or "trash-full") return Color.FromRgb(0xF2, 0xF2, 0xF5);
        const double k = 0.25;
        return Color.FromRgb((byte)(top.R + (255 - top.R) * k), (byte)(top.G + (255 - top.G) * k), (byte)(top.B + (255 - top.B) * k));
    }

    static void IslaTile(DrawingContext dc, string key, double weight)
    {
        IslaPlate(dc);
        dc.PushTransform(new TranslateTransform(50, 50));
        dc.PushTransform(new ScaleTransform(0.72, 0.72));
        dc.PushTransform(new TranslateTransform(-50, -50));
        Glyph(dc, key, IslaGlyphColor(key), 6.4 * weight, false);
        dc.Pop(); dc.Pop(); dc.Pop();
    }

    /// <summary>Carpeta Isla: pestaña de grafito y frente del color de énfasis, con canto de luz.</summary>
    static void IslaFolder(DrawingContext dc, string key, Color accent, double weight)
    {
        bool open = key == "folder-open";
        string? emblem = key is "folder" or "folder-open" ? null : key;
        var tab = Path("M8,26 Q8,20 14,20 L36,20 Q40,20 43,23 L49,29 L86,29 Q92,29 92,35 L92,80 L8,80 Z");
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x48, 0x48, 0x4E), Color.FromRgb(0x26, 0x26, 0x2A), 90), null, tab);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xF0, 0xF7, 0xF7, 0xFA)), null, new Rect(16, 32, 68, 30), 4, 4);
        var frontGeo = open
            ? Path("M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L90,82 Q89,88 83,88 L14,88 Q8,88 8,82 L8,48 Q8,42 16,42 Z")
            : Path("M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,82 Q92,88 86,88 L14,88 Q8,88 8,82 Z");
        var light = Color.FromRgb((byte)(accent.R + (255 - accent.R) * 0.28), (byte)(accent.G + (255 - accent.G) * 0.28), (byte)(accent.B + (255 - accent.B) * 0.28));
        var deep = Color.FromRgb((byte)(accent.R * 0.62), (byte)(accent.G * 0.62), (byte)(accent.B * 0.62));
        dc.DrawGeometry(new LinearGradientBrush(light, deep, 90), null, frontGeo);
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x4D, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null,
            Path(open ? "M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L95,52 L10,52 L8,48 Q8,42 16,42 Z" : "M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,54 L8,54 Z"));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x59, 255, 255, 255)), 1.1), frontGeo);
        if (emblem != null)
        {
            dc.PushTransform(new TranslateTransform(50, 64)); dc.PushTransform(new ScaleTransform(0.38, 0.38)); dc.PushTransform(new TranslateTransform(-50, -50));
            Glyph(dc, emblem, Color.FromArgb(0xF5, 255, 255, 255), 9.5 * weight, false);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
    }

    static void IslaDrive(DrawingContext dc, bool system, Color accent, double weight)
    {
        var body = new Rect(8, 30, 84, 44);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x4A, 0x4A, 0x50), Color.FromRgb(0x22, 0x22, 0x26), 90), null, body, 12, 12);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x3A, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(8, 30, 84, 20), 12, 12);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), 1.1), new Rect(8.5, 30.5, 83, 43), 11.5, 11.5);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x17)), null, new Rect(16, 56, 46, 8), 4, 4);
        dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(78, 60), 4.4, 4.4);
        if (system) Diamond(dc, new Point(78, 41), 6, Color.FromRgb(0xF2, 0xF2, 0xF5));
    }

    // ---- carpetas
    static void DrawFolder(DrawingContext dc, string key, bool hud, Color accent, double weight)
    {
        bool open = key == "folder-open";
        string? emblem = key is "folder" or "folder-open" ? null : key;
        if (hud)
        {
            var dark = HudFill;
            // pestaña y fondo
            var back = Path("M8,24 L36,24 L44,32 L92,32 L92,84 L8,84 Z");
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x12, 0x24, 0x36)), new Pen(new SolidColorBrush(Design.WithA(accent, 0.55)), 2.0 * weight), back);
            // frente con esquinas cortadas
            var front = open ? Path("M14,42 L96,42 L88,88 L18,88 L6,88 Z") : Chamfer(new Rect(8, 40, 84, 48), 10);
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x1A, 0x33, 0x4A), dark, 90), new Pen(new SolidColorBrush(Design.WithA(accent, 0.7)), 2.2 * weight), front);
            var hi = new Pen(new SolidColorBrush(Design.WithA(accent, 0.7)), 3.0 * weight);
            dc.DrawLine(hi, new Point(20, 40), new Point(44, 40));
            dc.DrawLine(hi, new Point(62, 88), new Point(82, 88));
            if (emblem != null)
            {
                dc.PushTransform(new TranslateTransform(50, 64)); dc.PushTransform(new ScaleTransform(0.36, 0.36)); dc.PushTransform(new TranslateTransform(-50, -50));
                Glyph(dc, emblem, accent, 9.5 * weight, true);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            else
            {
                // línea de datos: detalle técnico
                var dim = new Pen(new SolidColorBrush(Design.WithA(accent, 0.45)), 2.2 * weight);
                dc.DrawLine(dim, new Point(20, 76), new Point(42, 76));
                dc.DrawLine(dim, new Point(46, 76), new Point(52, 76));
            }
            return;
        }
        // Azura: carpeta de cristal azul
        var tab = Path("M8,26 Q8,20 14,20 L36,20 Q40,20 43,23 L49,29 L86,29 Q92,29 92,35 L92,80 L8,80 Z");
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x2A, 0x5B, 0xD8), Color.FromRgb(0x18, 0x36, 0x96), 90), null, tab);
        // hoja blanca asomando
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xE6, 0xF2, 0xF6, 0xFF)), null, new Rect(16, 32, 68, 30), 4, 4);
        var frontGeo = open
            ? Path("M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L90,82 Q89,88 83,88 L14,88 Q8,88 8,82 L8,48 Q8,42 16,42 Z")
            : Path("M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,82 Q92,88 86,88 L14,88 Q8,88 8,82 Z");
        dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x5E, 0x9B, 0xFF), Color.FromRgb(0x2F, 0x6B, 0xF2), 90), null, frontGeo);
        // brillo superior del frente
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x59, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null,
            Path(open ? "M16,42 Q17,38 22,38 L92,38 Q98,38 96,44 L95,52 L10,52 L8,48 Q8,42 16,42 Z" : "M8,44 Q8,38 14,38 L86,38 Q92,38 92,44 L92,54 L8,54 Z"));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)), 1.1), frontGeo);
        if (emblem != null)
        {
            dc.PushTransform(new TranslateTransform(50, 64)); dc.PushTransform(new ScaleTransform(0.38, 0.38)); dc.PushTransform(new TranslateTransform(-50, -50));
            Glyph(dc, emblem, Color.FromArgb(0xF2, 255, 255, 255), 9.5 * weight, false);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
    }

    // ---- unidades de disco
    static void DrawDrive(DrawingContext dc, bool system, bool hud, Color accent, double weight)
    {
        var body = new Rect(8, 30, 84, 44);
        if (hud)
        {
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x1A, 0x33, 0x4A), Color.FromRgb(0x05, 0x10, 0x1C), 90),
                new Pen(new SolidColorBrush(Design.WithA(accent, 0.7)), 2.2 * weight), Chamfer(body, 9));
            var hi = new Pen(new SolidColorBrush(Design.WithA(accent, 0.7)), 3.0 * weight);
            dc.DrawLine(hi, new Point(20, 30), new Point(40, 30));
            dc.DrawLine(hi, new Point(60, 74), new Point(80, 74));
            var dim = new Pen(new SolidColorBrush(Design.WithA(accent, 0.55)), 3 * weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < 4; i++) dc.DrawLine(dim, new Point(20 + i * 9, 52), new Point(20 + i * 9, 60));
            dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(78, 56), 4 * weight, 4 * weight);
            if (system) Diamond(dc, new Point(78, 41), 5.5, accent);
            return;
        }
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x8E, 0xA6, 0xD6), Color.FromRgb(0x46, 0x5A, 0x86), 90), null, body, 10, 10);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0x66, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(8, 30, 84, 20), 10, 10);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x24, 0x31, 0x52)), null, new Rect(16, 56, 46, 8), 4, 4);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97)), null, new Point(78, 60), 4.2, 4.2);
        if (system) Diamond(dc, new Point(78, 41), 6, Color.FromRgb(0x2F, 0x7B, 0xFF));
    }

    static void Diamond(DrawingContext dc, Point c, double r, Color col)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c.X - r, c.Y), true, true);
            x.LineTo(new Point(c.X, c.Y - r), true, true);
            x.LineTo(new Point(c.X + r, c.Y), true, true);
            x.LineTo(new Point(c.X, c.Y + r), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(new SolidColorBrush(col), null, g);
    }

    // ---- símbolos (cuadrícula de 100×100)
    static void Glyph(DrawingContext dc, string key, Color c, double w, bool hud)
    {
        var br = new SolidColorBrush(c);
        var pen = new Pen(br, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var soft = new SolidColorBrush(Color.FromArgb((byte)(c.A * 0.22), c.R, c.G, c.B));
        switch (key)
        {
            case "explorer":
                dc.DrawGeometry(soft, pen, Path("M18,30 L40,30 L46,37 L82,37 L82,74 L18,74 Z"));
                dc.DrawLine(pen, new Point(18, 47), new Point(82, 47));
                break;
            case "settings":
                dc.DrawGeometry(soft, pen, Gear(new Point(50, 50), 31, 23, 8));
                dc.DrawEllipse(null, pen, new Point(50, 50), 10, 10);
                break;
            case "terminal":
                dc.DrawRoundedRectangle(soft, pen, new Rect(16, 22, 68, 56), hud ? 2 : 8, hud ? 2 : 8);
                dc.DrawGeometry(null, pen, Path("M30,40 L42,50 L30,60"));
                dc.DrawLine(pen, new Point(48, 61), new Point(68, 61));
                break;
            case "notepad":
            case "documents":
                dc.DrawGeometry(soft, pen, Path("M28,16 L60,16 L74,30 L74,84 L28,84 Z"));
                dc.DrawGeometry(null, pen, Path("M60,16 L60,30 L74,30"));
                dc.DrawLine(pen, new Point(38, 46), new Point(64, 46));
                dc.DrawLine(pen, new Point(38, 58), new Point(64, 58));
                dc.DrawLine(pen, new Point(38, 70), new Point(54, 70));
                break;
            case "calculator":
                dc.DrawRoundedRectangle(soft, pen, new Rect(26, 14, 48, 72), hud ? 2 : 8, hud ? 2 : 8);
                dc.DrawRoundedRectangle(null, pen, new Rect(34, 24, 32, 12), 2, 2);
                for (int r = 0; r < 3; r++)
                    for (int col = 0; col < 3; col++)
                        dc.DrawEllipse(br, null, new Point(38 + col * 12, 50 + r * 11), w * 0.62, w * 0.62);
                break;
            case "store":
                dc.DrawRoundedRectangle(soft, pen, new Rect(22, 36, 56, 46), hud ? 2 : 6, hud ? 2 : 6);
                dc.DrawGeometry(null, pen, Path("M38,36 L38,30 Q38,18 50,18 Q62,18 62,30 L62,36"));
                break;
            case "photos":
            case "pictures":
            case "gallery":
                dc.DrawRoundedRectangle(soft, pen, new Rect(16, 24, 68, 52), hud ? 2 : 8, hud ? 2 : 8);
                dc.DrawGeometry(null, pen, Path("M20,70 L38,52 L50,64 L60,54 L80,72"));
                dc.DrawEllipse(br, null, new Point(64, 38), 5.5, 5.5);
                if (key == "gallery") dc.DrawLine(pen, new Point(24, 16), new Point(76, 16));
                break;
            case "snip":
                dc.DrawGeometry(null, pen, Path("M32,16 L32,68 L84,68"));
                dc.DrawGeometry(null, pen, Path("M16,32 L68,32 L68,84"));
                break;
            case "paint":
                dc.DrawGeometry(soft, pen, Path("M50,16 Q84,16 84,46 Q84,62 70,62 L62,62 Q54,62 56,70 Q60,84 46,84 Q16,82 16,50 Q16,16 50,16 Z"));
                dc.DrawEllipse(br, null, new Point(36, 40), 5, 5);
                dc.DrawEllipse(br, null, new Point(54, 32), 5, 5);
                dc.DrawEllipse(br, null, new Point(70, 44), 5, 5);
                break;
            case "taskmgr":
                dc.DrawRoundedRectangle(soft, pen, new Rect(14, 22, 72, 56), hud ? 2 : 8, hud ? 2 : 8);
                dc.DrawGeometry(null, pen, Path("M22,54 L36,54 L44,36 L54,68 L62,46 L78,46"));
                break;
            case "trash":
            case "trash-full":
                dc.DrawLine(pen, new Point(24, 30), new Point(76, 30));
                dc.DrawGeometry(null, pen, Path("M42,30 L42,22 L58,22 L58,30"));
                dc.DrawGeometry(soft, pen, Path("M30,34 L35,82 L65,82 L70,34"));
                dc.DrawLine(pen, new Point(44, 44), new Point(45, 72));
                dc.DrawLine(pen, new Point(56, 44), new Point(55, 72));
                if (key == "trash-full")
                {
                    dc.DrawGeometry(br, null, Path("M30,22 L44,10 L52,18 L64,8 L72,22 Z"));
                }
                break;
            case "desktop":
            case "thispc":
                dc.DrawRoundedRectangle(soft, pen, new Rect(14, 20, 72, 48), hud ? 2 : 7, hud ? 2 : 7);
                dc.DrawLine(pen, new Point(50, 68), new Point(50, 80));
                dc.DrawLine(pen, new Point(34, 82), new Point(66, 82));
                if (key == "thispc") dc.DrawRoundedRectangle(br, null, new Rect(40, 34, 20, 20), 3, 3);
                break;
            case "downloads":
                dc.DrawLine(pen, new Point(50, 16), new Point(50, 62));
                dc.DrawGeometry(null, pen, Path("M32,46 L50,64 L68,46"));
                dc.DrawGeometry(null, pen, Path("M20,66 L20,82 L80,82 L80,66"));
                break;
            case "music":
                dc.DrawLine(pen, new Point(62, 20), new Point(62, 68));
                dc.DrawGeometry(br, null, Path("M62,18 L80,26 L80,38 L62,30 Z"));
                dc.DrawEllipse(br, null, new Point(50, 70), 14, 11);
                break;
            case "videos":
                dc.DrawRoundedRectangle(soft, pen, new Rect(14, 24, 72, 52), hud ? 2 : 9, hud ? 2 : 9);
                dc.DrawGeometry(br, null, Path("M42,38 L42,62 L62,50 Z"));
                break;
            case "home":
                dc.DrawGeometry(soft, pen, Path("M18,48 L50,20 L82,48 L82,82 L18,82 Z"));
                dc.DrawGeometry(null, pen, Path("M42,82 L42,62 L58,62 L58,82"));
                break;
        }
    }

    static Geometry Gear(Point c, double outer, double inner, int teeth)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            int n = teeth * 4;
            for (int i = 0; i < n; i++)
            {
                double a = Math.PI * 2 * i / n - Math.PI / 2;
                double r = (i % 4) is 0 or 1 ? outer : inner;
                var p = new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r);
                if (i == 0) x.BeginFigure(p, true, true); else x.LineTo(p, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    static Geometry Path(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}
