using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace AzuraShell.Core;

/// <summary>Nivel de transparencia de las superficies de Azura (dock, barra superior, Inicio, ajustes).</summary>
public enum GlassLevel { Sutil, Media, Alta }

/// <summary>
/// Vidrio de las ventanas de Azura. El acrílico moderno de DWM (SYSTEMBACKDROP) solo se ve en la ventana
/// ACTIVA: el dock y la barra superior nunca se activan y quedaban grises y sólidos. El desenfoque
/// por "accent policy" se ve siempre, activa o no; el color lo pone la capa de tinte de WPF encima.
/// </summary>
internal static class Glass
{
    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy { public int State, Flags, Gradient, Animation; }

    [StructLayout(LayoutKind.Sequential)]
    struct WinCompAttrData { public int Attribute; public IntPtr Data; public int Size; }

    [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref WinCompAttrData d);

    const int WCA_ACCENT_POLICY = 19;
    const int ACCENT_DISABLED = 0, ACCENT_ENABLE_BLURBEHIND = 3;

    /// <summary>Quita el desenfoque por acento (cuando la ventana usa <see cref="BackdropBlur"/>).</summary>
    internal static void DisableAccent(IntPtr h) => SetAccent(h, ACCENT_DISABLED);

    static void SetAccent(IntPtr h, int state)
    {
        var policy = new AccentPolicy { State = state, Flags = 0, Gradient = 0 };
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, p, false);
            var d = new WinCompAttrData { Attribute = WCA_ACCENT_POLICY, Data = p, Size = size };
            SetWindowCompositionAttribute(h, ref d);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    /// <summary>Aplica el vidrio (o el fondo sólido si las transparencias están apagadas) a una ventana de Azura.</summary>
    public static void Apply(IntPtr h, Settings s, int corner)
    {
        if (h == IntPtr.Zero) return;
        var m = new Native.MARGINS(-1);
        Native.DwmExtendFrameIntoClientArea(h, ref m);
        Native.SetDwm(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, s.IsDarkNow() ? 1 : 0);
        Native.SetDwm(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, Design.Corner(s, corner));
        // HUD: sin el borde gris de Windows 11, que tapaba el marco de visor (esquinas resaltadas)
        Native.SetDwmColor(h, 34 /* DWMWA_BORDER_COLOR */, 0xFFFFFFFFu /* DEFAULT: el borde fino de Windows 11 */);
        Native.SetDwm(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, 1); // sin acrílico de DWM: lo reemplaza el desenfoque
        SetAccent(h, s.SystemTransparency ? ACCENT_ENABLE_BLURBEHIND : ACCENT_DISABLED);
    }

    /// <summary>Sin desenfoque ni marco: ventana totalmente transparente (barra de menú de Cumbre, como en Tahoe).</summary>
    public static void ApplyClear(IntPtr h, Settings s)
    {
        if (h == IntPtr.Zero) return;
        var m = new Native.MARGINS(-1);
        Native.DwmExtendFrameIntoClientArea(h, ref m);
        Native.SetDwm(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, 1);
        Native.SetDwmColor(h, 34 /* DWMWA_BORDER_COLOR */, 0xFFFFFFFEu /* sin borde */);
        Native.SetDwm(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, 1);
        SetAccent(h, ACCENT_DISABLED);
    }

    /// <summary>
    /// Ajusta la opacidad de los tintes del tema según el nivel elegido (o los vuelve sólidos).
    /// Se llama después de cargar el diccionario de tema claro u oscuro.
    /// </summary>
    public static void UpdateTints(ResourceDictionary app, Settings s)
    {
        // opacidad del tinte por nivel: menos tinte = se ve más lo que hay detrás (desenfocado)
        (double win, double side, double bar, double dock, double frost) a = s.GlassLevel switch
        {
            GlassLevel.Sutil => (0.80, 0.45, 0.62, 0.60, 0.05),
            GlassLevel.Alta => (0.38, 0.10, 0.18, 0.16, 0.12),
            _ => (0.60, 0.25, 0.40, 0.36, 0.08),
        };
        bool on = s.SystemTransparency;
        // Cyan Nexus: cristal ahumado, nunca tan claro que pierda el contraste sobre ventanas o fondos claros
        if (Design.IsNexus(s) || Design.IsMecha(s)) a = (Math.Max(a.win, 0.78), Math.Max(a.side, 0.55), Math.Max(a.bar, 0.72), Math.Max(a.dock, 0.80), 0.04);
        if (!on) a = (1, 1, 1, 1, 0);
        bool dark = s.IsDarkNow();
        var baseWin = dark ? Color.FromRgb(0x0A, 0x15, 0x30) : Color.FromRgb(0xF2, 0xF6, 0xFD);
        var baseSide = dark ? Color.FromRgb(0x0A, 0x15, 0x30) : Color.FromRgb(0xE6, 0xEE, 0xFA);
        var baseDock = dark ? Color.FromRgb(0x16, 0x22, 0x40) : Color.FromRgb(0xF2, 0xF6, 0xFD);
        if (Design.IsHud(s)) (baseWin, baseSide, baseDock) = Design.HudBases(dark);
        else if (Design.IsIsla(s)) (baseWin, baseSide, baseDock) = Design.IslaBases(dark);
        else if (Design.IsCumbre(s)) (baseWin, baseSide, baseDock) = Design.CumbreBases(dark);
        else if (Design.IsNexus(s)) (baseWin, baseSide, baseDock) = Design.NexusBases();
        else if (Design.IsMecha(s)) (baseWin, baseSide, baseDock) = Design.MechaBases();
        app["WindowTint"] = Brush(baseWin, a.win);
        app["SidebarTint"] = on ? Brush(baseSide, a.side) : Brush(Design.IsHud(s) || Design.IsIsla(s) || Design.IsCumbre(s) || Design.IsNexus(s) || Design.IsMecha(s) ? baseSide : dark ? Color.FromRgb(0x10, 0x1C, 0x3A) : Color.FromRgb(0xE6, 0xEE, 0xFA), 1);
        var chrome = Design.Chrome(s, dark); // material de la barra, compartido con la isla dinámica
        app["TopBarTint"] = Brush(chrome.Tint, chrome.Clear ? 0 : chrome.TintAlpha);
        app["DockTint"] = Brush(baseDock, a.dock);

        // efecto vidrio esmerilado: velo claro arriba que se desvanece + borde de luz (más fuerte arriba)
        var white = Colors.White;
        var frost = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        frost.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a.frost * 255 * (dark ? 1.6 : 1)), 255, 255, 255), 0));
        frost.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a.frost * 255 * (dark ? 0.5 : 0.3)), 255, 255, 255), 0.55));
        frost.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        frost.Freeze();
        app["GlassFrost"] = on ? frost : Brushes.Transparent;
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        edge.GradientStops.Add(new GradientStop(dark ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0xCC, 255, 255, 255), 0));
        edge.GradientStops.Add(new GradientStop(dark ? Color.FromArgb(0x1A, 255, 255, 255) : Color.FromArgb(0x26, 0x0F, 0x25, 0x57), 1));
        edge.Freeze();
        app["GlassEdge"] = edge;
        app["GlassLine"] = Brush(dark ? white : Color.FromRgb(0x0F, 0x25, 0x57), dark ? 0.14 : 0.12);
        Design.Apply(app, s, dark);
        Design.MenuMetrics(app, s, dark); // después de la paleta: usa sus colores
    }

    static SolidColorBrush Brush(Color c, double alpha)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
}
