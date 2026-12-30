#if DEBUG
using System.Text;
using System.Text.Json;

namespace AzuraShell.Core;

/// <summary>Pruebas de la lógica de perfiles (solo en Debug, sobre un Settings en memoria).</summary>
internal static class ThemeProfilesTest
{
    public static string Run()
    {
        var sb = new StringBuilder();
        int fails = 0;
        void Check(string name, bool ok) { sb.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }

        var s = new Settings { ThemeActive = false };
        ThemeProfiles.Package(s, UiDesign.Cumbre); s.ThemeActive = true;
        var cumbre = ThemeProfiles.Get(UiDesign.Cumbre);
        Check("Cumbre: todas sus piezas encendidas", cumbre.Parts.All(p => ThemeProfiles.Info(p).Get(s)));
        Check("Cumbre: 4 widgets por defecto", s.Widgets.Count == 4);
        Check("Cumbre: cursores Cumbre", s.Cursors == CursorScheme.Cumbre);
        Check("Cumbre: botones semáforo", s.CaptionButtons == CaptionStyle.Semaforo);
        Check("Cumbre: marco neutro (no lo trae)", s.TitleAccentStyle == TitleAccent.Neutro);
        Check("Cumbre: color propio", s.Accent == Design.CumbreAccent);
        Check("Cumbre: fondo Cumbre", s.WallpaperDark!.EndsWith("Azura-Cumbre-Oscuro.jpg"));

        // el usuario apaga el dock, elige otros cursores y otro color
        s.DockEnabled = false; s.Cursors = CursorScheme.Neon; s.Accent = "#FF0000";
        ThemeProfiles.Remember(s);
        ThemeProfiles.Package(s, UiDesign.Azura);
        Check("Azura: dock encendido (preferencia de Cumbre no se mezcla)", s.DockEnabled);
        Check("Azura: widgets apagados por defecto", !s.WidgetsEnabled);
        Check("Azura: marco con barra tintada", s.TitleAccentStyle == TitleAccent.Tinte);
        Check("Azura: cursores según el modo", s.Cursors == CursorScheme.SegunModo);
        Check("Azura: color propio", s.Accent == Design.AzuraAccent);

        // Azura: apagar el marco y los botones
        s.TitleAccentStyle = TitleAccent.Neutro; s.CaptionButtons = CaptionStyle.Nativos;
        ThemeProfiles.Remember(s);
        ThemeProfiles.Package(s, UiDesign.Cumbre);
        Check("vuelta a Cumbre: dock sigue apagado", !s.DockEnabled);
        Check("vuelta a Cumbre: cursores Neón recordados", s.Cursors == CursorScheme.Neon);
        Check("vuelta a Cumbre: color recordado", s.Accent == "#FF0000");
        Check("vuelta a Cumbre: botones semáforo", s.CaptionButtons == CaptionStyle.Semaforo);
        Check("vuelta a Cumbre: el resto encendido", s.WidgetsEnabled && s.TopBarEnabled && s.ThemeSounds && s.QuickLook);

        ThemeProfiles.Remember(s);
        ThemeProfiles.Package(s, UiDesign.Azura);
        Check("vuelta a Azura: marco apagado recordado", s.TitleAccentStyle == TitleAccent.Neutro);
        Check("vuelta a Azura: botones nativos recordados", s.CaptionButtons == CaptionStyle.Nativos);
        ThemeProfiles.Remember(s);

        // guardar y cargar (diccionario con claves enum)
        var json = JsonSerializer.Serialize(s);
        var back = JsonSerializer.Deserialize<Settings>(json)!;
        Check("JSON: preferencias por tema se guardan", back.ThemePrefs.TryGetValue(UiDesign.Cumbre, out var pc) && pc.Parts.TryGetValue(ThemePart.Dock, out var d) && !d && pc.Cursors == CursorScheme.Neon);

        // restablecer Cumbre
        ThemeProfiles.Reset(s, UiDesign.Cumbre);
        ThemeProfiles.Package(s, UiDesign.Cumbre);
        Check("Restablecer Cumbre: dock encendido", s.DockEnabled);
        Check("Restablecer Cumbre: cursores Cumbre", s.Cursors == CursorScheme.Cumbre);
        Check("Restablecer Cumbre: color de fábrica", s.Accent == Design.CumbreAccent);
        Check("Restablecer Cumbre: Azura conserva lo suyo", ThemeProfiles.Peek(s, UiDesign.Azura) is { } pa && pa.Parts.ContainsKey(ThemePart.Marco));

        // sin cambios: no queda preferencia guardada
        var s2 = new Settings { ThemeActive = false };
        ThemeProfiles.Package(s2, UiDesign.Hud); s2.ThemeActive = true;
        ThemeProfiles.Remember(s2);
        Check("HUD sin cambios: sin preferencias", ThemeProfiles.Peek(s2, UiDesign.Hud) == null);
        Check("Neo Fluent: marco incluido, sin tipografía propia", !ThemeProfiles.Get(UiDesign.Hud).Has(ThemePart.Tipografia) && s2.TitleAccentStyle == TitleAccent.Borde);
        Check("Isla dinámica: global en todos los temas", ThemeProfiles.All.All(p => p.Has(ThemePart.Isla)) && ThemeProfiles.Info(ThemePart.Isla).Global);
        var s3 = new Settings { ThemeActive = false, IslandEnabled = false };
        ThemeProfiles.Package(s3, UiDesign.Cumbre); s3.ThemeActive = true; ThemeProfiles.Remember(s3);
        ThemeProfiles.Package(s3, UiDesign.Hud);
        Check("Isla dinámica: apagada sigue apagada al cambiar de tema", !s3.IslandEnabled && ThemeProfiles.Peek(s3, UiDesign.Cumbre) == null);

        // un fondo propio se recuerda por tema
        s2.WallpaperDark = @"C:\x\mio.jpg";
        ThemeProfiles.Remember(s2);
        ThemeProfiles.Package(s2, UiDesign.Isla);
        Check("Isla: fondo del tema", s2.WallpaperDark!.EndsWith("Azura-Neon-Oscuro.jpg"));
        ThemeProfiles.Remember(s2);
        ThemeProfiles.Package(s2, UiDesign.Hud);
        Check("vuelta a HUD: fondo propio recordado", s2.WallpaperDark == @"C:\x\mio.jpg");

        // Cyan Nexus: tema independiente, siempre oscuro, con su color, fondo, cursores y tipografía
        var n = new Settings { ThemeActive = false, Mode = ThemeMode.Claro };
        ThemeProfiles.Package(n, UiDesign.Cumbre); n.ThemeActive = true;
        n.Accent = "#FF0000"; // color propio en Cumbre
        ThemeProfiles.Remember(n);
        ThemeProfiles.Package(n, UiDesign.Nexus);
        var np = ThemeProfiles.Get(UiDesign.Nexus);
        Check("Nexus: perfil propio en el selector", np.Design == UiDesign.Nexus && np.Name == "Cyan Nexus" && ThemeProfiles.All.Count(p => p.Design == UiDesign.Nexus) == 1);
        Check("Nexus: cian eléctrico, fondo, cursores y botones propios", n.Accent == Design.NexusAccent && n.WallpaperDark!.EndsWith("Azura-Nexus-Oscuro.jpg") && n.Cursors == CursorScheme.Nexus && n.CaptionButtons == CaptionStyle.Hud);
        Check("Nexus: tipografía y marco como piezas", np.Has(ThemePart.Tipografia) && np.Has(ThemePart.Marco) && n.ThemeFonts && n.TitleAccentStyle == TitleAccent.Borde);
        Check("Nexus: siempre oscuro sin tocar el modo elegido", n.IsDarkNow() && n.Mode == ThemeMode.Claro);
        n.Accent = "#22AAFF"; // color propio en Nexus
        ThemeProfiles.Remember(n);
        ThemeProfiles.Package(n, UiDesign.Cumbre);
        Check("Nexus → Cumbre: vuelve el color y el modo claro de Cumbre", n.Accent == "#FF0000" && !n.IsDarkNow() && n.Design == UiDesign.Cumbre);
        ThemeProfiles.Remember(n);
        ThemeProfiles.Package(n, UiDesign.Nexus);
        Check("Cumbre → Nexus: se recuerda su color propio", n.Accent == "#22AAFF");
        ThemeProfiles.Remember(n);
        ThemeProfiles.Package(n, UiDesign.Azura);
        ThemeProfiles.Reset(n, UiDesign.Nexus);
        ThemeProfiles.Package(n, UiDesign.Nexus);
        Check("Restablecer Nexus: vuelve el cian de fábrica", n.Accent == Design.NexusAccent);
        Check("Los cuatro temas anteriores siguen en el selector", new[] { UiDesign.Cumbre, UiDesign.Azura, UiDesign.Hud, UiDesign.Isla }.All(d => ThemeProfiles.All.Any(p => p.Design == d)));
        var jsonN = JsonSerializer.Serialize(n);
        var back2 = JsonSerializer.Deserialize<Settings>(jsonN)!;
        Check("JSON: Nexus se guarda y se lee", back2.Design == UiDesign.Nexus && back2.Cursors == CursorScheme.Nexus);

        // Neo Mecha: tema independiente, siempre oscuro, con color, fondo, cursores, tipografía y consola propios
        var m = new Settings { ThemeActive = false, Mode = ThemeMode.Claro };
        ThemeProfiles.Package(m, UiDesign.Nexus); m.ThemeActive = true;
        m.Accent = "#22AAFF"; // color propio en Nexus
        ThemeProfiles.Remember(m);
        ThemeProfiles.Package(m, UiDesign.Mecha);
        var mp = ThemeProfiles.Get(UiDesign.Mecha);
        Check("Mecha: perfil propio en el selector", mp.Design == UiDesign.Mecha && mp.Name == "Neo Mecha" && ThemeProfiles.All.Count(p => p.Design == UiDesign.Mecha) == 1);
        Check("Mecha: ámbar industrial, fondo, cursores y botones propios", m.Accent == Design.MechaAccent && m.WallpaperDark!.EndsWith("Azura-Mecha-Oscuro.jpg") && m.Cursors == CursorScheme.Mecha && m.CaptionButtons == CaptionStyle.Hud);
        Check("Mecha: tipografía, marco y consola como piezas", mp.Has(ThemePart.Tipografia) && mp.Has(ThemePart.Marco) && mp.Has(ThemePart.Terminal) && m.ThemeFonts && m.ThemeTerminal);
        Check("Mecha: la consola solo la trae Neo Mecha", ThemeProfiles.All.Where(p => p.Has(ThemePart.Terminal)).Select(p => p.Design).SequenceEqual(new[] { UiDesign.Mecha }));
        Check("Mecha: siempre oscuro sin tocar el modo elegido", m.IsDarkNow() && m.Mode == ThemeMode.Claro);
        m.Accent = "#33CCEE";
        ThemeProfiles.Info(ThemePart.Terminal).Set(m, mp, false); // pieza apagada por el usuario (tema aplicado)
        ThemeProfiles.Remember(m);
        ThemeProfiles.Package(m, UiDesign.Nexus);
        Check("Mecha → Nexus: vuelve el color de Nexus", m.Accent == "#22AAFF" && m.Design == UiDesign.Nexus);
        ThemeProfiles.Remember(m);
        ThemeProfiles.Package(m, UiDesign.Mecha);
        Check("Nexus → Mecha: se recuerdan su color y su consola apagada", m.Accent == "#33CCEE" && !m.ThemeTerminal);
        ThemeProfiles.Remember(m);
        ThemeProfiles.Package(m, UiDesign.Azura);
        ThemeProfiles.Reset(m, UiDesign.Mecha);
        ThemeProfiles.Package(m, UiDesign.Mecha);
        Check("Restablecer Mecha: vuelven el ámbar de fábrica y la consola", m.Accent == Design.MechaAccent && m.ThemeTerminal);
        Check("Los cinco temas anteriores siguen en el selector", new[] { UiDesign.Cumbre, UiDesign.Azura, UiDesign.Hud, UiDesign.Isla, UiDesign.Nexus }.All(d => ThemeProfiles.All.Any(p => p.Design == d)));
        var jsonM = JsonSerializer.Serialize(m);
        var back3 = JsonSerializer.Deserialize<Settings>(jsonM)!;
        Check("JSON: Mecha se guarda y se lee", back3.Design == UiDesign.Mecha && back3.Cursors == CursorScheme.Mecha);

        // primer inicio: ajustes de fábrica (tema activo con piezas apagadas) → aplicar como tema nuevo lo deja completo
        var f = new Settings();
        f.ThemeActive = false; // lo que hace App.ApplyThemeFresh
        ThemeProfiles.Remember(f);
        ThemeProfiles.Package(f, f.Design);
        var fp = ThemeProfiles.Get(f.Design);
        Check("Primer inicio: el tema de fábrica queda con todas sus piezas", fp.Parts.Where(p => fp.DefaultOn(p)).All(p => ThemeProfiles.Info(p).Get(f)));
        Check("Primer inicio: dock y barra superior encendidos", f.DockEnabled && f.TopBarEnabled);
        // y el error que había: con el tema «activo», Remember guardaba las piezas apagadas como preferencias
        var g = new Settings();
        ThemeProfiles.Remember(g);
        ThemeProfiles.Package(g, g.Design);
        Check("Primer inicio (sin la corrección): el dock quedaba apagado", !g.DockEnabled);
        Check("Ningún tema cambia los íconos de carpetas", ThemeProfiles.All.All(p => !p.Has(ThemePart.IconosExplorador)));

        // ocultación automática del dock: una sola regla, igual en todos los temas
        var fab = new Settings();
        Check("Dock de fábrica: ocultación activada y se oculta con ventanas (antes la reserva de fábrica lo impedía)",
              fab.DockAutoHide && fab.DockReserveSpace && UI.DockController.HidesForWindows(fab) && !UI.DockController.ReservesSpace(fab));
        foreach (var (auto, reserve) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            var t = new Settings { DockAutoHide = auto, DockReserveSpace = reserve };
            bool hides = UI.DockController.HidesForWindows(t), reserves = UI.DockController.ReservesSpace(t);
            Check($"Dock ocultar={auto} reservar={reserve}: se oculta={hides}, reserva={reserves}",
                  hides == auto && reserves == (!auto && reserve) && !(hides && reserves));
        }
        foreach (var from in ThemeProfiles.All)
            foreach (var to in ThemeProfiles.All)
            {
                if (from.Design == to.Design) continue;
                foreach (bool auto in new[] { true, false })
                {
                    var t = new Settings { ThemeActive = false, DockAutoHide = auto, DockAutoHideDelay = 1300, DockReserveSpace = !auto, DockHideOnFullscreen = !auto };
                    ThemeProfiles.Package(t, from.Design); t.ThemeActive = true;
                    ThemeProfiles.Remember(t); ThemeProfiles.Package(t, to.Design);
                    if (t.DockAutoHide != auto || t.DockAutoHideDelay != 1300 || t.DockReserveSpace != !auto || t.DockHideOnFullscreen != !auto)
                    { Check($"Cambiar de {from.Name} a {to.Name} conserva la ocultación del dock ({auto})", false); goto dockDone; }
                }
            }
        Check($"Cambiar entre los {ThemeProfiles.All.Count()} temas (todas las parejas) conserva la ocultación del dock, su espera y sus opciones", true);
        dockDone:

        sb.AppendLine(fails == 0 ? "TODO OK" : $"{fails} FALLOS");
        return sb.ToString();
    }
}
#endif
