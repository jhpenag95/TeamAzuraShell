using System.Windows;
using System.Windows.Media;

namespace AzuraShell.Core;

/// <summary>
/// Íconos ilustrados de Neo Mecha: una cápsula de armadura (bisel de metal grafito pulido, cara de cristal ahumado,
/// esquina achaflanada, luz de borde cian y un pequeño LED ámbar) con iluminación y volumen.
///
/// - Apps de marca: su logo real, a color, con volumen (sombra de contacto, luz superior y reflejo cian abajo):
///   Chrome sigue pareciendo Chrome. Los logos no se redibujan (derechos de marca).
/// - Apps de Windows: ilustraciones propias en 3D que conservan su identidad (carpeta amarilla del Explorador,
///   engranaje de Configuración, consola, bloc, calculadora, monitor de rendimiento, papelera de metal).
/// - Explorador: carpetas de metal con frente de cristal ahumado y canto cian; unidades como módulos SSD en 3D.
/// - Barra, controles y menús: la misma cápsula con el símbolo en relieve y estados (normal, hover, activo).
///
/// Todo es vectorial en un lienzo de 100 × 100: se ve nítido en cualquier tamaño y escala de pantalla. A tamaños
/// pequeños (weight &gt; 1.2) se quitan los detalles finos para que se lea.
/// </summary>
internal static class MechaKit
{
    static readonly Color Cyan = Color.FromRgb(0x55, 0xC7, 0xE8);
    static readonly Color Amber = Color.FromRgb(0xFF, 0x9A, 0x3C);
    static readonly Color Ink = Color.FromRgb(0x04, 0x07, 0x0B);
    static readonly Color Cold = Color.FromRgb(0xDC, 0xE7, 0xEF);

    // ---------------------------------------------------------------- utilidades
    static Color A(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);
    static Color Rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);

    static LinearGradientBrush V(params (Color c, double o)[] stops) => Grad(new Point(0, 0), new Point(0, 1), stops);
    static LinearGradientBrush H(params (Color c, double o)[] stops) => Grad(new Point(0, 0), new Point(1, 0), stops);

    static LinearGradientBrush Grad(Point a, Point b, params (Color c, double o)[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = a, EndPoint = b };
        foreach (var (c, o) in stops) g.GradientStops.Add(new GradientStop(c, o));
        g.Freeze();
        return g;
    }

    static Geometry P(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    static Pen Stroke(Brush b, double w) => new(b, w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    /// <summary>Rectángulo redondeado con la esquina superior derecha achaflanada (placa de armadura).</summary>
    internal static Geometry Capsule(Rect r, double rad, double chamfer)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            var s = new Size(rad, rad);
            x.BeginFigure(new Point(r.Left + rad, r.Top), true, true);
            x.LineTo(new Point(r.Right - chamfer, r.Top), true, true);
            x.LineTo(new Point(r.Right, r.Top + chamfer), true, true);
            x.LineTo(new Point(r.Right, r.Bottom - rad), true, true);
            x.ArcTo(new Point(r.Right - rad, r.Bottom), s, 0, false, SweepDirection.Clockwise, true, true);
            x.LineTo(new Point(r.Left + rad, r.Bottom), true, true);
            x.ArcTo(new Point(r.Left, r.Bottom - rad), s, 0, false, SweepDirection.Clockwise, true, true);
            x.LineTo(new Point(r.Left, r.Top + rad), true, true);
            x.ArcTo(new Point(r.Left + rad, r.Top), s, 0, false, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Sombra suave sin efectos (capas con poca opacidad): barata y nítida en cualquier tamaño.</summary>
    static void SoftShadow(DrawingContext dc, Geometry shape, double dy, double alpha)
    {
        for (int i = 4; i >= 1; i--)
        {
            dc.PushTransform(new TranslateTransform(0, dy + i * 0.7));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(A(Colors.Black, alpha / 4)), i * 1.6), shape);
            dc.DrawGeometry(new SolidColorBrush(A(Colors.Black, alpha / 4)), null, shape);
            dc.Pop();
        }
    }

    /// <summary>Sombra de contacto elíptica bajo un objeto ilustrado.</summary>
    static void Contact(DrawingContext dc, double cx, double cy, double rx, double ry, double alpha = 0.5)
    {
        var b = new RadialGradientBrush(A(Colors.Black, alpha), A(Colors.Black, 0));
        b.Freeze();
        dc.DrawEllipse(b, null, new Point(cx, cy), rx, ry);
    }

    // ---------------------------------------------------------------- cápsula
    static readonly Rect Outer = new(8, 7, 84, 85);

    /// <summary>Cápsula de armadura. state: 0 normal, 1 hover, 2 activo, 3 desactivado.</summary>
    internal static void Tile(DrawingContext dc, double weight, int state = 0)
    {
        bool detail = weight <= 1.2, hover = state == 1, on = state == 2;
        var outer = Capsule(Outer, 19, 15);
        var face = Capsule(new Rect(Outer.X + 4.2, Outer.Y + 4.2, Outer.Width - 8.4, Outer.Height - 8.4), 15, 12);

        SoftShadow(dc, outer, 2.2, 0.55);
        // bisel: metal grafito pulido, con la luz arriba
        dc.DrawGeometry(V((Rgb(0x7A, 0x8E, 0x9E), 0), (Rgb(0x34, 0x44, 0x51), 0.30), (Rgb(0x16, 0x1F, 0x28), 0.72), (Rgb(0x0A, 0x0F, 0x14), 1)),
            new Pen(new SolidColorBrush(Ink), 1.1), outer);
        dc.DrawGeometry(null, new Pen(V((A(Colors.White, 0.55), 0), (A(Colors.White, 0), 0.45)), 1.1), outer);

        // cara: cristal ahumado iluminado desde arriba a la izquierda
        var faceBrush = new RadialGradientBrush
        {
            Center = new Point(0.40, 0.18), GradientOrigin = new Point(0.40, 0.18), RadiusX = 1.05, RadiusY = 1.0,
            GradientStops =
            {
                new GradientStop(hover || on ? Rgb(0x2F, 0x52, 0x6C) : Rgb(0x25, 0x40, 0x56), 0),
                new GradientStop(Rgb(0x12, 0x20, 0x2C), 0.52),
                new GradientStop(Rgb(0x07, 0x0C, 0x12), 1),
            },
        };
        faceBrush.Freeze();
        dc.DrawGeometry(faceBrush, null, face);
        dc.PushClip(face);
        if (detail)
        {
            // líneas de panel y rejilla de ventilación, casi invisibles
            var panel = new Pen(new SolidColorBrush(A(Cyan, 0.10)), 0.8);
            dc.DrawLine(panel, new Point(12, 74), new Point(88, 74));
            var vent = new Pen(new SolidColorBrush(A(Cold, 0.16)), 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < 3; i++) dc.DrawLine(vent, new Point(17 + i * 4.5, 80), new Point(17 + i * 4.5, 85));
        }
        if (on)
        {
            var glow = new RadialGradientBrush(A(Cyan, 0.30), A(Cyan, 0));
            glow.Freeze();
            dc.DrawEllipse(glow, null, new Point(50, 56), 40, 34);
        }
        // brillo superior del cristal
        dc.DrawEllipse(V((A(Colors.White, hover ? 0.20 : 0.14), 0), (A(Colors.White, 0), 1)), null, new Point(44, 12), 56, 30);
        dc.Pop();
        // luz de borde: cian desde abajo a la izquierda (más fuerte al pasar el ratón o activa)
        double rim = hover || on ? 1.0 : 0.75;
        dc.DrawGeometry(null, new Pen(Grad(new Point(0, 1), new Point(0.7, 0.3), (A(Cyan, rim), 0), (A(Cyan, rim * 0.35), 0.45), (A(Cyan, 0), 1)), hover || on ? 1.9 : 1.4), face);
        // chaflán: filo ámbar en el corte de la armadura
        dc.DrawLine(new Pen(new SolidColorBrush(A(Amber, on ? 1 : 0.85)), detail ? 1.6 : 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            new Point(Outer.Right - 15 + 2.5, Outer.Top + 1.2), new Point(Outer.Right - 1.2, Outer.Top + 15 - 2.5));
        if (detail)
        {
            // LED de estado: tenue en reposo, encendido si está activo
            if (on || hover)
            {
                var halo = new RadialGradientBrush(A(Amber, on ? 0.55 : 0.30), A(Amber, 0));
                halo.Freeze();
                dc.DrawEllipse(halo, null, new Point(78, 84), 8, 5);
            }
            dc.DrawRoundedRectangle(new SolidColorBrush(on ? Amber : A(Amber, hover ? 0.85 : 0.55)), null, new Rect(73, 83, 10, 2.6), 1.3, 1.3);
        }
    }

    // ---------------------------------------------------------------- logos de marca con volumen
    /// <summary>
    /// Logo real a color con volumen: sombra de contacto (silueta), luz superior y reflejo cian en el canto inferior,
    /// aplicados solo sobre la forma del logo.
    /// </summary>
    internal static void Logo(DrawingContext dc, ImageSource logo, ImageSource silhouette, Rect r, double weight)
    {
        dc.PushOpacity(0.62);
        dc.DrawImage(silhouette, new Rect(r.X + 0.6, r.Y + 3.2, r.Width, r.Height));
        dc.Pop();
        dc.DrawImage(logo, r);
        if (weight > 1.2) return;
        var mask = new ImageBrush(logo);
        mask.Freeze();
        dc.PushOpacityMask(mask);
        dc.DrawRectangle(V((A(Colors.White, 0.34), 0), (A(Colors.White, 0.06), 0.42), (A(Colors.White, 0), 0.6), (A(Cyan, 0), 0.78), (A(Cyan, 0.30), 1)), null, r);
        dc.Pop();
    }

    // ---------------------------------------------------------------- render por clave
    /// <summary>Apps de Windows que tienen ilustración propia (las demás usan su logo real en la cápsula).</summary>
    internal static bool Illustrated(string key) => key is "explorer" or "settings" or "terminal" or "notepad" or "calculator" or "taskmgr" or "trash" or "trash-full";

    internal static void Render(DrawingContext dc, string key, double weight)
    {
        if (key.StartsWith("folder") || key is "desktop" or "documents" or "downloads" or "pictures" or "music" or "videos")
        {
            Folder(dc, key, weight);
            return;
        }
        if (key is "drive" or "drive-system") { Drive(dc, key == "drive-system", weight); return; }
        if (key == "thispc") { Tile(dc, weight); Monitor(dc, weight, pc: true); return; }
        Tile(dc, weight);
        switch (key)
        {
            case "explorer": ExplorerArt(dc, weight); break;
            case "settings": GearArt(dc, weight); break;
            case "terminal": Monitor(dc, weight, pc: false); break;
            case "notepad": NotepadArt(dc, weight); break;
            case "calculator": CalculatorArt(dc, weight); break;
            case "taskmgr": ChartArt(dc, weight); break;
            case "trash": BinArt(dc, weight, full: false); break;
            case "trash-full": BinArt(dc, weight, full: true); break;
            default: Emboss(dc, key, weight, 0.56); break;
        }
    }

    /// <summary>Símbolo de línea en relieve: sombra, resplandor cian tenue y trazo blanco frío.</summary>
    static void Emboss(DrawingContext dc, string key, double weight, double scale, double cx = 50, double cy = 50)
    {
        void At(Action draw, double dy)
        {
            dc.PushTransform(new TranslateTransform(cx, cy + dy));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.PushTransform(new TranslateTransform(-50, -50));
            draw();
            dc.Pop(); dc.Pop(); dc.Pop();
        }
        double w = 7.2 * weight;
        At(() => IconPack.Glyph(dc, key, A(Colors.Black, 0.6), w, false), 3.2);
        if (weight <= 1.2) At(() => IconPack.Glyph(dc, key, A(Cyan, 0.28), w * 1.9, false), 0);
        At(() => IconPack.Glyph(dc, key, Cold, w, false), 0);
    }

    // ---------------------------------------------------------------- ilustraciones de apps de Windows
    static void ExplorerArt(DrawingContext dc, double weight)
    {
        Contact(dc, 51, 79, 30, 4.5);
        // carpeta amarilla de Windows, en 3D: fondo, hojas y frente con luz
        dc.DrawGeometry(V((Rgb(0xC2, 0x82, 0x14), 0), (Rgb(0xA5, 0x66, 0x0C), 1)), new Pen(new SolidColorBrush(A(Rgb(0x5A, 0x34, 0x02), 0.8)), 1),
            P("M20,30 Q20,27 23,27 L39,27 Q41,27 42.5,28.5 L46,32 L78,32 Q81,32 81,35 L81,72 L20,72 Z"));
        dc.DrawRoundedRectangle(V((Colors.White, 0), (Rgb(0xD9, 0xE3, 0xEA), 1)), null, new Rect(26, 33, 46, 26), 2, 2);
        dc.DrawRoundedRectangle(V((Rgb(0xE9, 0xF6, 0xFC), 0), (Rgb(0xB9, 0xDD, 0xEE), 1)), null, new Rect(30, 36, 44, 24), 2, 2);
        var front = P("M17,45 Q17,42 20,42 L81,42 Q84,42 83.6,45 L80.5,73 Q80,76 77,76 L23,76 Q20,76 19.6,73 Z");
        dc.DrawGeometry(V((Rgb(0xFF, 0xE0, 0x7A), 0), (Rgb(0xFB, 0xC1, 0x3C), 0.45), (Rgb(0xE5, 0x96, 0x1C), 1)),
            new Pen(new SolidColorBrush(A(Rgb(0x6E, 0x40, 0x04), 0.75)), 1), front);
        dc.DrawLine(new Pen(new SolidColorBrush(A(Colors.White, 0.75)), 1.3), new Point(21, 43.6), new Point(80, 43.6));
        if (weight <= 1.2)
            dc.DrawRoundedRectangle(V((A(Rgb(0x9C, 0x5C, 0x08), 0.55), 0), (A(Rgb(0x9C, 0x5C, 0x08), 0.25), 1)), null, new Rect(40, 55, 21, 4), 2, 2);
    }

    static void GearArt(DrawingContext dc, double weight)
    {
        var gear = IconPack.Gear(new Point(50, 50), 31, 24, 9);
        dc.PushTransform(new TranslateTransform(0.5, 3.5));
        dc.DrawGeometry(new SolidColorBrush(A(Colors.Black, 0.55)), null, gear);
        dc.Pop();
        dc.DrawGeometry(V((Rgb(0xF1, 0xF7, 0xFB), 0), (Rgb(0xA9, 0xBA, 0xC7), 0.45), (Rgb(0x55, 0x69, 0x79), 1)), new Pen(new SolidColorBrush(Rgb(0x1A, 0x25, 0x30)), 1.3), gear);
        // aro interior mecanizado
        dc.DrawEllipse(V((Rgb(0x6B, 0x7E, 0x8D), 0), (Rgb(0xD5, 0xE1, 0xEA), 1)), new Pen(new SolidColorBrush(Rgb(0x1A, 0x25, 0x30)), 1), new Point(50, 50), 17, 17);
        dc.DrawEllipse(new RadialGradientBrush(Rgb(0x14, 0x22, 0x2E), Rgb(0x05, 0x09, 0x0D)), new Pen(new SolidColorBrush(Cyan), weight <= 1.2 ? 2.4 : 3), new Point(50, 50), 11, 11);
        dc.DrawEllipse(new SolidColorBrush(Amber), null, new Point(50, 50), 3.4, 3.4);
        if (weight <= 1.2) dc.DrawEllipse(null, new Pen(V((A(Colors.White, 0.8), 0), (A(Colors.White, 0), 0.5)), 1.2), new Point(50, 50), 28.5, 28.5);
    }

    /// <summary>Monitor: la consola (pc=false: «&gt;_» sobre negro) o «Este equipo» (pc=true: con pie y paisaje).</summary>
    static void Monitor(DrawingContext dc, double weight, bool pc)
    {
        Contact(dc, 50, pc ? 81 : 76, 30, 4);
        var body = new Rect(17, pc ? 22 : 24, 66, pc ? 44 : 50);
        if (pc)
        {
            dc.DrawGeometry(V((Rgb(0x8C, 0x9F, 0xAD), 0), (Rgb(0x3A, 0x4A, 0x57), 1)), null, P("M44,66 L56,66 L59,77 L41,77 Z"));
            dc.DrawRoundedRectangle(V((Rgb(0xB8, 0xC7, 0xD2), 0), (Rgb(0x4E, 0x60, 0x6E), 1)), null, new Rect(34, 76, 32, 4), 2, 2);
        }
        dc.DrawRoundedRectangle(V((Rgb(0x8A, 0x9C, 0xAA), 0), (Rgb(0x2B, 0x38, 0x43), 0.5), (Rgb(0x12, 0x19, 0x20), 1)), new Pen(new SolidColorBrush(Ink), 1), body, 6, 6);
        var screen = new Rect(body.X + 4, body.Y + 4, body.Width - 8, body.Height - 8);
        if (pc)
            dc.DrawRoundedRectangle(V((Rgb(0x2E, 0x7F, 0xC4), 0), (Rgb(0x55, 0xC7, 0xE8), 0.55), (Rgb(0x0E, 0x2A, 0x44), 1)), null, screen, 3, 3);
        else
        {
            dc.DrawRoundedRectangle(V((Rgb(0x0E, 0x18, 0x21), 0), (Rgb(0x03, 0x06, 0x09), 1)), null, screen, 3, 3);
            // barra de título con dos luces
            dc.DrawRectangle(new SolidColorBrush(A(Cold, 0.08)), null, new Rect(screen.X, screen.Y, screen.Width, 6));
            dc.DrawEllipse(new SolidColorBrush(Amber), null, new Point(screen.X + 5, screen.Y + 3), 1.6, 1.6);
            dc.DrawEllipse(new SolidColorBrush(Cyan), null, new Point(screen.X + 10, screen.Y + 3), 1.6, 1.6);
            var c = Stroke(new SolidColorBrush(Cyan), 4.6 * Math.Min(weight, 1.4));
            dc.DrawGeometry(null, c, P("M29,42 L39,50 L29,58"));
            dc.DrawLine(Stroke(new SolidColorBrush(Cold), 4.6 * Math.Min(weight, 1.4)), new Point(45, 59), new Point(63, 59));
        }
        if (weight <= 1.2)
        {
            if (pc) dc.DrawGeometry(new SolidColorBrush(A(Rgb(0x0B, 0x1E, 0x30), 0.85)), null, P("M21,62 L38,48 L50,56 L64,44 L79,58 L79,62 Z"));
            // reflejo en diagonal del cristal
            dc.PushClip(new RectangleGeometry(screen, 3, 3));
            dc.DrawGeometry(new SolidColorBrush(A(Colors.White, 0.07)), null, P($"M{screen.X},{screen.Y} L{screen.X + 30},{screen.Y} L{screen.X + 12},{screen.Bottom} L{screen.X},{screen.Bottom} Z"));
            dc.Pop();
        }
    }

    static void NotepadArt(DrawingContext dc, double weight)
    {
        Contact(dc, 51, 82, 24, 4);
        var page = new Rect(27, 22, 46, 58);
        dc.DrawRoundedRectangle(V((Colors.White, 0), (Rgb(0xD3, 0xE0, 0xEA), 1)), new Pen(new SolidColorBrush(A(Ink, 0.5)), 0.8), page, 5, 5);
        // tapa azul del bloc
        dc.PushClip(new RectangleGeometry(page, 5, 5));
        dc.DrawRectangle(V((Rgb(0x5C, 0xB8, 0xF2), 0), (Rgb(0x1E, 0x6F, 0xC0), 1)), null, new Rect(page.X, page.Y, page.Width, 14));
        dc.Pop();
        // anillas
        for (int i = 0; i < 5; i++)
            dc.DrawRoundedRectangle(H((Rgb(0x55, 0x66, 0x74), 0), (Rgb(0xE4, 0xEC, 0xF2), 0.5), (Rgb(0x55, 0x66, 0x74), 1)), null, new Rect(32 + i * 8, 18, 4, 9), 2, 2);
        var line = new Pen(new SolidColorBrush(A(Rgb(0x1E, 0x6F, 0xC0), 0.45)), 2 * Math.Min(weight, 1.4));
        for (int i = 0; i < 4; i++) dc.DrawLine(line, new Point(34, 46 + i * 8), new Point(i == 3 ? 54 : 66, 46 + i * 8));
    }

    static void CalculatorArt(DrawingContext dc, double weight)
    {
        Contact(dc, 50, 83, 22, 4);
        var body = new Rect(27, 16, 46, 66);
        dc.DrawRoundedRectangle(V((Rgb(0x55, 0x66, 0x74), 0), (Rgb(0x23, 0x2E, 0x38), 0.4), (Rgb(0x11, 0x17, 0x1D), 1)), new Pen(new SolidColorBrush(Ink), 1), body, 7, 7);
        dc.DrawRoundedRectangle(V((Rgb(0x0A, 0x1C, 0x26), 0), (Rgb(0x10, 0x2C, 0x3A), 1)), new Pen(new SolidColorBrush(A(Cyan, 0.5)), 0.8), new Rect(32, 22, 36, 13), 3, 3);
        dc.DrawLine(Stroke(new SolidColorBrush(Cyan), 2.6), new Point(48, 28.5), new Point(63, 28.5));
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 3; c++)
            {
                bool eq = r == 3 && c == 2;
                var key = new Rect(32 + c * 12.5, 40 + r * 9.6, 10.5, 7.4);
                dc.DrawRoundedRectangle(eq ? V((Rgb(0xFF, 0xC0, 0x78), 0), (Rgb(0xD9, 0x6E, 0x14), 1)) : V((Rgb(0x9A, 0xAC, 0xBA), 0), (Rgb(0x52, 0x63, 0x71), 1)), null, key, 2.2, 2.2);
            }
    }

    static void ChartArt(DrawingContext dc, double weight)
    {
        Contact(dc, 50, 79, 30, 4);
        var body = new Rect(17, 24, 66, 50);
        dc.DrawRoundedRectangle(V((Rgb(0x8A, 0x9C, 0xAA), 0), (Rgb(0x2B, 0x38, 0x43), 0.5), (Rgb(0x12, 0x19, 0x20), 1)), new Pen(new SolidColorBrush(Ink), 1), body, 6, 6);
        var screen = new Rect(21, 28, 58, 42);
        dc.DrawRoundedRectangle(V((Rgb(0x0E, 0x18, 0x21), 0), (Rgb(0x03, 0x06, 0x09), 1)), null, screen, 3, 3);
        if (weight <= 1.2)
        {
            var grid = new Pen(new SolidColorBrush(A(Cyan, 0.12)), 0.7);
            for (int i = 1; i < 4; i++) dc.DrawLine(grid, new Point(screen.X, screen.Y + i * 10.5), new Point(screen.Right, screen.Y + i * 10.5));
        }
        dc.PushClip(new RectangleGeometry(screen, 3, 3));
        dc.DrawGeometry(V((A(Cyan, 0.45), 0), (A(Cyan, 0), 1)), null, P("M21,62 L31,55 L40,58 L50,44 L58,50 L66,36 L79,46 L79,70 L21,70 Z"));
        dc.Pop();
        dc.DrawGeometry(null, Stroke(new SolidColorBrush(Cyan), 2.8 * Math.Min(weight, 1.4)), P("M22,62 L31,55 L40,58 L50,44 L58,50 L66,36 L78,46"));
        dc.DrawEllipse(new SolidColorBrush(Amber), new Pen(new SolidColorBrush(Cold), 1), new Point(66, 36), 3.2, 3.2);
    }

    static void BinArt(DrawingContext dc, double weight, bool full)
    {
        Contact(dc, 50, 82, 22, 4);
        // cuerpo cilíndrico de metal cepillado
        var metal = H((Rgb(0x3E, 0x4E, 0x5B), 0), (Rgb(0xC9, 0xD6, 0xE0), 0.32), (Rgb(0x8A, 0x9C, 0xAA), 0.6), (Rgb(0x2C, 0x39, 0x44), 1));
        if (full)
        {
            dc.DrawGeometry(V((Colors.White, 0), (Rgb(0xC9, 0xD8, 0xE3), 1)), new Pen(new SolidColorBrush(A(Ink, 0.4)), 0.8), P("M36,36 L44,20 L54,30 L62,18 L68,36 Z"));
            dc.DrawRoundedRectangle(V((Rgb(0x9C, 0xD9, 0xF0), 0), (Rgb(0x4F, 0x9A, 0xBD), 1)), null, new Rect(50, 22, 12, 14), 2, 2);
        }
        dc.DrawGeometry(metal, new Pen(new SolidColorBrush(Ink), 1), P("M31,38 L69,38 L64.5,80 Q64,82 62,82 L38,82 Q36,82 35.5,80 Z"));
        var rib = new Pen(new SolidColorBrush(A(Rgb(0x1A, 0x25, 0x30), 0.55)), 2.2 * Math.Min(weight, 1.3)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        foreach (var x in new[] { 42.0, 50, 58 }) dc.DrawLine(rib, new Point(x, 45), new Point(x + (x - 50) * 0.08, 75));
        // tapa (inclinada si está llena) con asa
        dc.PushTransform(new RotateTransform(full ? -9 : 0, 50, 36));
        dc.DrawRoundedRectangle(V((Rgb(0xE6, 0xEE, 0xF4), 0), (Rgb(0x6E, 0x80, 0x8E), 1)), new Pen(new SolidColorBrush(Ink), 1), new Rect(27, 31, 46, 7), 3, 3);
        dc.DrawGeometry(null, Stroke(new SolidColorBrush(Rgb(0x6E, 0x80, 0x8E)), 2.4), P("M43,31 L43,27 Q43,25 45,25 L55,25 Q57,25 57,27 L57,31"));
        dc.Pop();
    }

    // ---------------------------------------------------------------- Explorador: carpetas y unidades
    static void Folder(DrawingContext dc, string key, double weight)
    {
        bool open = key == "folder-open", detail = weight <= 1.2;
        string? emblem = key is "folder" or "folder-open" ? null : key;
        Contact(dc, 50, 85, 36, 5, 0.55);
        // fondo de metal grafito con pestaña y su marca ámbar
        dc.DrawGeometry(V((Rgb(0x8A, 0x9E, 0xAD), 0), (Rgb(0x4A, 0x5D, 0x6C), 0.4), (Rgb(0x22, 0x2E, 0x39), 1)), new Pen(new SolidColorBrush(Ink), 1.1),
            P("M12,24 Q12,20 16,20 L38,20 Q40.5,20 42,22 L46,27 L84,27 Q88,27 88,31 L88,80 L12,80 Z"));
        dc.DrawRoundedRectangle(new SolidColorBrush(Amber), null, new Rect(17, 22.5, 17, 2.6), 1.3, 1.3);
        // hojas
        dc.DrawRoundedRectangle(V((Rgb(0xEC, 0xF2, 0xF6), 0), (Rgb(0xA9, 0xBA, 0xC7), 1)), null, new Rect(19, open ? 28 : 31, 60, 30), 2, 2);
        if (detail) dc.DrawRoundedRectangle(V((Rgb(0xD5, 0xEE, 0xF8), 0), (Rgb(0x8C, 0xBF, 0xD6), 1)), null, new Rect(24, open ? 32 : 35, 58, 28), 2, 2);
        // frente de cristal ahumado con canto cian
        var front = open
            ? P("M18,46 Q18.4,43 21.5,43 L91,43 Q94,43 93.2,46 L86,81 Q85.4,84 82.4,84 L11.6,84 Q8.6,84 9.3,81 Z")
            : P("M9,44 Q9,40 13,40 L87,40 Q91,40 91,44 L91,80 Q91,84 87,84 L13,84 Q9,84 9,80 Z");
        dc.DrawGeometry(V((Rgb(0x48, 0x72, 0x90), 0), (Rgb(0x22, 0x3B, 0x4F), 0.35), (Rgb(0x10, 0x1C, 0x27), 0.75), (Rgb(0x08, 0x0F, 0x16), 1)), new Pen(new SolidColorBrush(Ink), 1.1), front);
        dc.PushClip(front);
        dc.DrawEllipse(V((A(Colors.White, 0.24), 0), (A(Colors.White, 0), 1)), null, new Point(40, 40), 64, 15);
        // reflejo cian en el borde inferior del cristal
        dc.DrawEllipse(V((A(Cyan, 0), 0), (A(Cyan, 0.22), 1)), null, new Point(50, 86), 46, 9);
        dc.Pop();
        dc.DrawGeometry(null, new Pen(Grad(new Point(0, 0), new Point(0, 1), (A(Cyan, 0.95), 0), (A(Cyan, 0.15), 0.25), (A(Cyan, 0), 0.6), (A(Cyan, 0.4), 1)), 1.5), front);
        if (emblem != null) Emboss(dc, emblem, weight * 1.15, 0.36, open ? 52 : 50, 63);
        else if (detail)
        {
            // placa de identificación en el frente
            dc.DrawRoundedRectangle(new SolidColorBrush(A(Cold, 0.14)), new Pen(new SolidColorBrush(A(Cyan, 0.35)), 0.8), new Rect(38, 68, 24, 6), 2, 2);
        }
    }

    static void Drive(DrawingContext dc, bool system, double weight)
    {
        Contact(dc, 50, 82, 40, 5, 0.55);
        // módulo SSD en perspectiva: cara superior, frontal y lateral (más grueso para leerse bien)
        dc.DrawGeometry(V((Rgb(0xB4, 0xC5, 0xD1), 0), (Rgb(0x6A, 0x7D, 0x8C), 1)), new Pen(new SolidColorBrush(Ink), 1), P("M8,40 L58,25 L92,36 L42,51 Z"));
        dc.DrawGeometry(V((Rgb(0x32, 0x42, 0x4F), 0), (Rgb(0x10, 0x17, 0x1E), 1)), new Pen(new SolidColorBrush(Ink), 1), P("M8,40 L42,51 L42,77 L8,66 Z"));
        dc.DrawGeometry(V((Rgb(0x46, 0x59, 0x68), 0), (Rgb(0x1A, 0x24, 0x2D), 1)), new Pen(new SolidColorBrush(Ink), 1), P("M42,51 L92,36 L92,62 L42,77 Z"));
        // rejilla, franja de actividad cian y etiqueta
        var vent = new Pen(new SolidColorBrush(A(Colors.Black, 0.45)), 1.4);
        for (int i = 0; i < 4; i++) dc.DrawLine(vent, new Point(13 + i * 6, 49 + i * 1.9), new Point(13 + i * 6, 61 + i * 1.9));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Cyan), 2.4), P("M48,66 L86,54.6"));
        dc.DrawGeometry(new SolidColorBrush(A(Ink, 0.30)), null, P("M28,38 L56,29.6 L70,34 L42,42.4 Z"));
        if (system)
        {
            // unidad del sistema: placa ámbar y luz encendida
            dc.DrawGeometry(new SolidColorBrush(Amber), null, P("M50,58 L62,54.4 L62,58.4 L50,62 Z"));
            var halo = new RadialGradientBrush(A(Amber, 0.6), A(Amber, 0));
            halo.Freeze();
            dc.DrawEllipse(halo, null, new Point(86, 46), 6, 6);
        }
        dc.DrawEllipse(new SolidColorBrush(system ? Amber : Cyan), null, new Point(86, 46), 2, 2);
        if (weight <= 1.2) dc.DrawLine(new Pen(new SolidColorBrush(A(Colors.White, 0.6)), 1), new Point(9, 39.6), new Point(57.6, 25));
    }

    // ---------------------------------------------------------------- controles (barra, centro de control, menús)
    /// <summary>Cápsula con un símbolo en relieve: sombra, cara iluminada y, activo, en cian.</summary>
    internal static void SymbolTile(DrawingContext dc, Geometry sym, int state)
    {
        Tile(dc, 1, state);
        dc.PushTransform(new TranslateTransform(0, 2.6));
        dc.DrawGeometry(new SolidColorBrush(A(Colors.Black, 0.6)), null, sym);
        dc.Pop();
        dc.DrawGeometry(state == 2 ? V((Colors.White, 0), (Cyan, 1)) : V((Colors.White, 0), (Rgb(0xA9, 0xBD, 0xCC), 1)), null, sym);
    }
}
