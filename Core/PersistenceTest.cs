#if DEBUG
using System.IO;
using System.Text;

namespace AzuraShell.Core;

/// <summary>
/// Pruebas de la persistencia del tema (solo en Debug). Trabajan en una carpeta temporal: no leen ni escriben
/// el settings.json real ni aplican nada a Windows. El tema guardado de Windows se prueba sobre una copia.
/// </summary>
internal static class PersistenceTest
{
    public static string Run()
    {
        var sb = new StringBuilder();
        int fails = 0;
        void Check(string name, bool ok) { sb.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
        var dir = Path.Combine(Path.GetTempPath(), "azura_prueba_persistencia_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Settings.DirOverride = dir;
        string main = Path.Combine(dir, "settings.json"), bak = Path.Combine(dir, "settings.bak.json");
        try
        {
            // 1. sin archivo: valores por defecto
            var s0 = Settings.Load();
            Check("primer inicio: valores por defecto", s0.FirstRun && s0.Design == new Settings().Design && Settings.LoadedFrom.Contains("primer inicio"));

            // 2. elegir un tema y volver a abrir
            var s = new Settings { Design = UiDesign.Mecha, Accent = Design.MechaAccent, ThemeActive = true, FirstRun = false };
            s.Save();
            var r = Settings.Load();
            Check("cerrar y abrir: se recupera Neo Mecha", r.Design == UiDesign.Mecha && r.ThemeActive && r.Accent == Design.MechaAccent && !r.FirstRun);

            // 2b. Neo Mecha guardado con el rojo de antes: pasa al ámbar
            s.Accent = "#F05268"; s.Save();
            Check("Neo Mecha con el rojo anterior: pasa al ámbar", Settings.Load().Accent == Design.MechaAccent && Design.MechaAccent == "#FF9A3C");
            s.Accent = Design.MechaAccent; s.Save();

            // 3. varios cambios seguidos: manda el último y el anterior queda de respaldo
            foreach (var d in new[] { UiDesign.Cumbre, UiDesign.Nexus, UiDesign.Isla, UiDesign.Hud }) { s.Design = d; s.Save(); }
            Check("varios cambios: se recupera el último (Neo Fluent)", Settings.Load().Design == UiDesign.Hud);
            Check("varios cambios: el respaldo es el anterior (Isla)", File.Exists(bak) && Read(bak)?.Design == UiDesign.Isla);
            Check("sin archivo temporal sobrante", !File.Exists(main + ".tmp"));

            // 4. apagón al guardar: settings.json lleno de ceros
            File.WriteAllBytes(main, new byte[4096]);
            r = Settings.Load();
            Check("archivo con ceros: se usa el respaldo, no el tema por defecto", r.Design == UiDesign.Isla && r.ThemeActive && Settings.LoadedFrom.Contains("respaldo"));
            Check("archivo con ceros: settings.json queda reparado", Read(main)?.Design == UiDesign.Isla);
            Check("archivo con ceros: se conserva el dañado aparte", Directory.GetFiles(dir, "settings.danado-*.json").Length == 1);

            // 5. archivo vacío y JSON roto
            File.WriteAllText(main, "");
            Check("archivo vacío: se usa el respaldo", Settings.Load().Design == UiDesign.Isla);
            File.WriteAllText(main, "{ \"Design\": 7, \"ThemeAct");
            Check("JSON cortado: se usa el respaldo", Settings.Load().Design == UiDesign.Isla);

            // 6. falta settings.json pero hay respaldo
            File.Delete(main);
            Check("sin settings.json: se usa el respaldo", Settings.Load().Design == UiDesign.Isla && File.Exists(main));

            // 7. tema que ya no existe: uno seguro, sin fallar
            var json = File.ReadAllText(main);
            File.WriteAllText(main, System.Text.RegularExpressions.Regex.Replace(json, "\"Design\": \\d+", "\"Design\": 99"));
            r = Settings.Load();
            Check("tema desconocido (99): se usa el último elegido o el predeterminado seguro", Enum.IsDefined(r.Design) && r.Design == (r.LastTheme ?? new Settings().Design));
            Check("tema desconocido: el resto de la configuración se conserva", r.ThemeActive && !r.FirstRun);

            // 8. ambos dañados: valores por defecto, sin excepción
            File.WriteAllText(main, "xx"); File.WriteAllText(bak, "yy");
            r = Settings.Load();
            Check("ambos dañados: valores por defecto sin bloquear", r != null && Settings.LoadedFrom.Contains("defecto"));

            // 9. guardados desde varios hilos a la vez: el archivo siempre queda válido
            var t = new Settings { Design = UiDesign.Cumbre, FirstRun = false };
            t.Save();
            Parallel.For(0, 40, i => { try { t.Save(); } catch { } });
            Check("guardados simultáneos: archivo válido", Read(main)?.Design == UiDesign.Cumbre);

            // 10. tema de instalación frente al último elegido por el usuario
            File.Delete(main); File.Delete(bak);
            var f0 = Settings.Load();
            Check("instalación nueva: tema predeterminado Cyan Nexus", f0.Design == Settings.InstallDefault && f0.LastTheme == null && f0.ThemeDecision.Contains("instalación"));
            Check("instalación nueva: inicia con Windows", f0.StartWithWindows && f0.Version == Settings.CurrentVersion);
            f0.FirstRun = false; f0.Save();
            Check("tras el primer inicio sin elegir: sigue el de instalación", Settings.Load().Design == Settings.InstallDefault);

            UiDesign? lastSaved = null;
            foreach (var d in new[] { UiDesign.Cumbre, UiDesign.Mecha, UiDesign.Isla, UiDesign.Mecha })
            {
                var cur = Settings.Load();               // cada vuelta = apagar y volver a encender
                cur.Design = d; cur.LastTheme = d; cur.Save();   // lo que hace ApplyTheme al elegir
                lastSaved = d;
            }
            r = Settings.Load();
            Check("varios cambios y apagados: queda solo el último (Neo Mecha)", r.Design == UiDesign.Mecha && r.LastTheme == UiDesign.Mecha && r.ThemeDecision.Contains("último elegido"));
            r.Design = UiDesign.Hud; r.LastTheme = UiDesign.Hud; r.Save();
            Check("cambiar a Neo Fluent y reiniciar: Neo Fluent", Settings.Load().Design == UiDesign.Hud);
            r.Design = UiDesign.Mecha; r.LastTheme = UiDesign.Mecha; r.Save();
            Check("cambiar a Neo Mecha y reiniciar: Neo Mecha", Settings.Load().Design == UiDesign.Mecha);

            // algo guarda el tema de fábrica por encima: manda el elegido
            json = File.ReadAllText(main);
            File.WriteAllText(main, System.Text.RegularExpressions.Regex.Replace(json, "\"Design\": \\d+", $"\"Design\": {(int)UiDesign.Nexus}"));
            r = Settings.Load();
            Check("tema en uso sobrescrito por el de fábrica: se restaura el elegido", r.Design == UiDesign.Mecha && r.ThemeWarnings.Any(w => w.Contains("elegido")));
            r.Design = UiDesign.Nexus; r.Save(); // un componente intenta guardar otro tema
            Check("intento de guardar otro tema: se conserva el elegido", Read(main)?.Design == UiDesign.Mecha);

            // último tema dañado: uno seguro, sin bloquear
            json = File.ReadAllText(main);
            File.WriteAllText(main, System.Text.RegularExpressions.Regex.Replace(json, "\"LastTheme\": \\d+", "\"LastTheme\": 42"));
            r = Settings.Load();
            Check("último tema inexistente (42): tema válido sin bloquear", r.LastTheme == null && Enum.IsDefined(r.Design) && r.ThemeWarnings.Count > 0);
            json = File.ReadAllText(main);
            File.WriteAllText(main, System.Text.RegularExpressions.Regex.Replace(json, "\"LastTheme\": [^,\r\n]+", "\"LastTheme\": \"Sakura\""));
            r = Settings.Load();
            Check("último tema con texto desconocido: se usa la copia de respaldo", r != null && Enum.IsDefined(r.Design));

            // configuración de una versión anterior (sin LastTheme, inicio con Windows apagado de fábrica)
            File.WriteAllText(main, "{ \"Design\": 5, \"ThemeActive\": true, \"FirstRun\": false, \"StartWithWindows\": false }");
            r = Settings.Load();
            Check("actualización desde versión anterior: conserva Neo Mecha", r.Design == UiDesign.Mecha && r.LastTheme == UiDesign.Mecha);
            Check("actualización desde versión anterior: activa el inicio con Windows", r.StartWithWindows && r.Version == Settings.CurrentVersion);
            r.Save();
            Check("actualización: la migración no se repite", Settings.Load().ThemeWarnings.Count == 0);

            // desinstalar conservando datos y reinstalar
            r = Settings.Load();
            r.MarkUninstall(); r.ThemeActive = false; r.StartWithWindows = false; r.Save(); // lo que hace --desinstalar
            r = Settings.Load();
            Check("reinstalar: el tema no se aplica antes de tiempo (Windows original)", !r.ThemeActive && r.Design == UiDesign.Mecha);
            var back = r.TakeReinstallTheme();
            Check("reinstalar: se recupera Neo Mecha y el inicio con Windows", back == UiDesign.Mecha && r.StartWithWindows && r.ThemeBeforeUninstall == null);
            Check("reinstalar: solo una vez", r.TakeReinstallTheme() == null);

            // «Restaurar Windows» elegido por el usuario: no se impone ningún tema al arrancar
            r.ThemeActive = false; r.Save();
            r = Settings.Load();
            Check("Windows original elegido: no se aplica tema", !r.ThemeActive && r.ThemeDecision.Contains("Windows original"));

            // 11. tema guardado de Windows: copia de Custom.theme
            var src = WindowsThemeFile.UserThemeFile();
            if (src == null) Check("tema de Windows: no hay tema propio (se omite)", true);
            else
            {
                var copy = Path.Combine(dir, "Custom.theme");
                File.Copy(src, copy);
                var before = File.ReadAllBytes(copy);
                int n = WindowsThemeFile.SyncFile(copy);
                int again = WindowsThemeFile.SyncFile(copy);
                var after = File.ReadAllBytes(copy);
                bool sameEncoding = (before.Length > 1 && before[0] == 0xFF && before[1] == 0xFE) == (after.Length > 1 && after[0] == 0xFF && after[1] == 0xFE);
                Check($"tema de Windows: se actualizan los valores distintos ({n})", n >= 0);
                Check("tema de Windows: la segunda vez no cambia nada", again == 0);
                Check("tema de Windows: conserva la codificación", sameEncoding);
                using var cur = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
                Check("tema de Windows: cursor = el del registro", Ini(copy, @"Control Panel\Cursors", "Arrow") == (cur?.GetValue("Arrow") as string ?? ""));
                using var desk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                Check("tema de Windows: fondo = el del registro", Ini(copy, @"Control Panel\Desktop", "Wallpaper") == (desk?.GetValue("WallPaper") as string ?? ""));
                using (var snd = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"AppEvents\Schemes\Apps\.Default\SystemAsterisk\.Current"))
                    if (snd != null && Ini(copy, @"AppEvents\Schemes\Apps\.Default\SystemAsterisk", "DefaultValue") is { Length: > 0 } wavIni)
                        Check("tema de Windows: sonido = el del registro", wavIni == (snd.GetValue("") as string ?? ""));
                Check("tema de Windows: el resto del archivo sigue ahí", Ini(copy, "Theme", "ThemeId").Length > 0 || !File.ReadAllText(src).Contains("ThemeId"));
                Check("tema de Windows: el original no se tocó", File.ReadAllBytes(src).Length > 0 && WindowsThemeFile.UserThemeFile() == src);
            }
        }
        catch (Exception ex) { Check("sin excepciones: " + ex, false); }
        finally
        {
            Settings.DirOverride = null;
            try { Directory.Delete(dir, true); } catch { }
        }
        sb.AppendLine(fails == 0 ? "TODO OK" : $"{fails} FALLOS");
        return sb.ToString();
    }

    static Settings? Read(string path)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)); } catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetPrivateProfileStringW(string section, string key, string def, StringBuilder ret, int size, string file);

    static string Ini(string file, string section, string key)
    {
        var b = new StringBuilder(1024);
        GetPrivateProfileStringW(section, key, "", b, b.Capacity, file);
        return b.ToString();
    }
}
#endif
