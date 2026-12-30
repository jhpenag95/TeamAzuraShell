using System.IO;
using AzuraShell.Core;

namespace AzuraShell;

/// <summary>
/// Motor central de temas: aplica un perfil completo pieza por pieza (informando el progreso y el
/// resultado de cada una), enciende o apaga piezas sueltas sin tocar las demás y restablece un tema.
/// Cada pieza usa el mismo código que su página de ajustes: no hay un sistema paralelo.
/// </summary>
public partial class App
{
    internal bool ApplyingTheme { get; private set; }

    /// <summary>Aplica el tema completo. progress recibe el estado de cada pieza (en el hilo de la interfaz).</summary>
    /// <summary>
    /// Primer inicio (recién instalado): los ajustes de fábrica marcan el tema como activo, pero con sus piezas
    /// apagadas. Se aplica como un tema nuevo (no activo), para que esas piezas apagadas no se tomen por
    /// preferencias del usuario y el tema quede completo.
    /// </summary>
    internal Task<List<PartResult>> ApplyThemeFresh(UiDesign d, Action<PartResult>? progress = null)
    {
        Settings.ThemeActive = false;
        return ApplyTheme(d, progress, userChoice: false);
    }

    /// <param name="userChoice">false solo para el tema de instalación: no cuenta como elección del usuario.</param>
    internal async Task<List<PartResult>> ApplyTheme(UiDesign d, Action<PartResult>? progress = null, bool userChoice = true)
    {
        var results = new List<PartResult>();
        if (ApplyingTheme) return results;
        ApplyingTheme = true;
        try
        {
            var s = Settings;
            bool fromOff = !s.ThemeActive;
            var before = ThemeProfiles.Infos.ToDictionary(i => i.Part, i => !fromOff && i.Get(s));
            ThemeProfiles.Remember(s); // lo personalizado del tema que se deja (o del mismo, si se vuelve a aplicar)
            var prefs = ThemeProfiles.Peek(s, d);
            bool wantSystemIcons = (prefs?.SystemIcons == true || (fromOff && s.BeforeWindows?.IconSystem == true)) && !s.IconPackSystem;
            ThemeProfiles.Package(s, d);
            s.ThemeActive = true;
            if (userChoice) s.LastTheme = d; // la preferencia del usuario: se guarda al instante y manda en cada arranque
            else if (s.LastTheme != null && s.LastTheme != d) s.LastTheme = null; // nunca queda un elegido distinto del aplicado
            s.BeforeWindows = null;
            s.Save();
            Core.Boot.Note(userChoice ? $"tema elegido por el usuario y guardado: {ThemeProfiles.Get(d).Name}" : $"tema de instalación: {ThemeProfiles.Get(d).Name}");
            var p = ThemeProfiles.Get(d);
            foreach (var part in p.Parts) progress?.Invoke(new PartResult(part, PartStatus.Pendiente, ""));

            // base: modo, color de énfasis y superficies de Azura con el diseño nuevo
            _lastDark = null;
            ApplyMode(force: true);
            ThemeService.SetAccent(ThemeService.ParseColor(s.Accent), false);
            UpdateUiAccent();
            ApplyDesign(explorerIcons: false);

            foreach (var part in p.Parts)
            {
                progress?.Invoke(new PartResult(part, PartStatus.Aplicando, "Aplicando…"));
                await Task.Yield(); // deja que la interfaz muestre el avance
                PartResult r;
                try { r = await RunPart(part, ThemeProfiles.Info(part).Get(s), wantSystemIcons, before[part]); }
                catch (Exception ex) { Log(ex); r = new PartResult(part, PartStatus.Error, "No se pudo aplicar: " + ex.Message); }
                results.Add(r);
                progress?.Invoke(r);
            }
            // piezas que el tema nuevo no trae (isla, marco): se apagan las que dejó el tema anterior
            if (!p.Has(ThemePart.Isla)) ApplyIslandOnly();
            if (!p.Has(ThemePart.Marco)) { Effects.Refresh(s); ApplyAccentFrame(); }
            if (!p.Has(ThemePart.Terminal)) TerminalTheme.Sync(s); // la consola de Neo Mecha se quita al cambiar de tema
            s.Save();
        }
        finally { ApplyingTheme = false; }
        return results;
    }

    /// <summary>
    /// Enciende o apaga una pieza del tema. Si el tema mostrado no es el aplicado, solo se guarda la preferencia
    /// (se usará al aplicarlo). Nunca toca las demás piezas.
    /// </summary>
    internal async Task<PartResult> SetThemePart(UiDesign d, ThemePart part, bool on)
    {
        var s = Settings;
        var p = ThemeProfiles.Get(d);
        var info = ThemeProfiles.Info(part);
        bool live = s.ThemeActive && s.Design == d;
        if (info.Global)
        {
            // vale para todos los temas: se guarda una vez y, si hay un tema aplicado, se aplica ya
            info.Set(s, p, on);
            s.Save();
            if (!s.ThemeActive) return new PartResult(part, on ? PartStatus.Pendiente : PartStatus.Apagado, on ? "Se verá al aplicar un tema" : "");
            try { return await RunPart(part, on, systemIcons: false, wasOn: !on, single: true); }
            catch (Exception ex) { Log(ex); return new PartResult(part, PartStatus.Error, "No se pudo aplicar: " + ex.Message); }
        }
        if (!live)
        {
            var pr = ThemeProfiles.Prefs(s, d);
            if (on == p.DefaultOn(part)) pr.Parts.Remove(part); else pr.Parts[part] = on;
            if (pr.IsEmpty && !pr.SystemIcons) s.ThemePrefs.Remove(d);
            s.Save();
            return new PartResult(part, on ? PartStatus.Pendiente : PartStatus.Apagado,
                on == p.DefaultOn(part) ? "" : on ? "Activado por ti: se aplicará con el tema" : "Desactivado por ti: no se aplicará");
        }
        info.Set(s, p, on);
        ThemeProfiles.Remember(s);
        s.Save();
        try { return await RunPart(part, on, systemIcons: false, wasOn: !on, single: true); }
        catch (Exception ex) { Log(ex); return new PartResult(part, PartStatus.Error, "No se pudo aplicar: " + ex.Message); }
    }

    /// <summary>Borra lo personalizado del tema; si está aplicado, se vuelve a aplicar tal como viene.</summary>
    internal async Task<List<PartResult>> ResetTheme(UiDesign d, Action<PartResult>? progress = null)
    {
        var s = Settings;
        bool live = s.ThemeActive && s.Design == d;
        ThemeProfiles.Reset(s, d);
        if (!live) { s.Save(); return new(); }
        // se aplica con los valores del perfil: primero se marca como "no activo" para que no se recuerde lo actual
        s.ThemeActive = false;
        return await ApplyTheme(d, progress);
    }

    /// <summary>Estado actual de una pieza ya aplicada (para mostrarla en la página Temas).</summary>
    internal PartResult PartState(ThemePart part)
    {
        var s = Settings;
        bool on = ThemeProfiles.Info(part).Get(s);
        if (!on) return new(part, PartStatus.Apagado, "Desactivado");
        foreach (var need in ThemeProfiles.Info(part).Needs)
            if (!ThemeProfiles.Info(need).Get(s)) return new(part, PartStatus.Aviso, $"Necesita «{ThemeProfiles.Info(need).Name}»");
        return part switch
        {
            ThemePart.Dock when !Dock.Running => new(part, PartStatus.Error, "Activado, pero el dock no está funcionando"),
            ThemePart.BarraSuperior when _topBars.Count == 0 => new(part, PartStatus.Error, "Activado, pero la barra no está funcionando"),
            ThemePart.Widgets when s.Widgets.Count == 0 => new(part, PartStatus.Aviso, "No hay widgets elegidos"),
            ThemePart.Sonidos when SoundScheme.LastError != null => new(part, PartStatus.Aviso, SoundScheme.LastError),
            ThemePart.Bloqueo when LockScreenImage.LastError != null => new(part, PartStatus.Aviso, LockScreenImage.LastError),
            ThemePart.Terminal when TerminalTheme.LastError != null => new(part, PartStatus.Aviso, TerminalTheme.LastError),
            ThemePart.Terminal when !TerminalTheme.Installed => new(part, PartStatus.Aviso, "Windows Terminal no está instalado"),
            _ => new(part, PartStatus.Listo, "Activo"),
        };
    }

    /// <summary>Aplica una pieza con su estado actual y comprueba el resultado.</summary>
    async Task<PartResult> RunPart(ThemePart part, bool on, bool systemIcons, bool wasOn, bool single = false)
    {
        var s = Settings;
        PartResult Ok(string msg = "Aplicado") => new(part, on ? PartStatus.Listo : PartStatus.Apagado, on ? msg : "Desactivado");
        PartResult Warn(string msg) => new(part, PartStatus.Aviso, msg);

        foreach (var need in ThemeProfiles.Info(part).Needs)
            if (on && !ThemeProfiles.Info(need).Get(s))
            {
                if (single) ApplyCaptionButtons();
                return Warn($"Necesita «{ThemeProfiles.Info(need).Name}» activado");
            }

        switch (part)
        {
            case ThemePart.Ventanas:
                Effects.Refresh(s);
                if (single) ApplyCaptionButtons(); // los botones dependen de los efectos
                return Ok();

            case ThemePart.Botones:
                ApplyCaptionButtons();
                return Ok();

            case ThemePart.Marco:
                Effects.Refresh(s);
                ApplyAccentFrame();
                return Ok();

            case ThemePart.Animaciones:
                ApplyWindowAnimations();
                return Ok();

            case ThemePart.Transparencias:
                ThemeService.SetSystemTransparency(s.SystemTransparency);
                ApplyGlassAll();
                return Ok();

            case ThemePart.Tipografia:
                if (single) SetUiTheme(s.IsDarkNow());
                return Ok($"Aplicado: {ThemeProfiles.Get(s.Design).Font}");

            case ThemePart.Fondo:
                if (on)
                {
                    var wp = s.IsDarkNow() ? s.WallpaperDark : s.WallpaperLight;
                    if (single) Wallpapers.Apply(s, s.IsDarkNow(), modeChanged: true);
                    if (s.WallpaperKind == WallpaperKind.Imagen && (wp == null || !File.Exists(wp)))
                        return Warn("No se encontró la imagen del fondo; se usa el fondo de Azura por defecto");
                    if (single && s.ThemeLockScreen) SyncLockScreenSoon();
                    return Ok(s.WallpaperKind == WallpaperKind.Imagen ? "Aplicado: " + Path.GetFileNameWithoutExtension(wp) : "Aplicado: " + (s.WallpaperKind == WallpaperKind.Video ? "video" : "presentación"));
                }
                if (single || wasOn)
                {
                    Wallpapers.Pause();
                    OriginalState.RestoreWallpaper();
                    if (s.ThemeLockScreen) SyncLockScreenSoon();
                }
                return Ok();

            case ThemePart.Cursores:
                if (on)
                {
                    if (single) ThemeService.ApplyCursorsFor(s, s.IsDarkNow());
                    return s.Cursors == CursorScheme.Windows ? Ok("Aplicado: cursores de Windows") : Ok("Aplicado: " + CursorName(s.Cursors));
                }
                if (single || wasOn) OriginalState.RestoreCursors();
                return Ok();

            case ThemePart.IconosApps:
                RefreshAppIcons();
                return Ok();

            case ThemePart.IconosExplorador:
            {
                bool sysOk = true;
                bool wantSys = !on && s.IconPackSystem; // a nivel de equipo solo se quita (ya no se aplica)
                await Task.Run(() =>
                {
                    if (on) ExplorerIcons.ApplyUser(s); else ExplorerIcons.RemoveUser();
                    if (on && s.IconPackSystem) ExplorerIcons.TryUpdateSystemFiles(s);
                    if (wantSys) sysOk = ExplorerIcons.RunElevated(on, s); // pide permiso de administrador
                });
                if (wantSys && sysOk) s.IconPackSystem = on;
                s.Save();
                if (!sysOk)
                    return Warn(on ? "Carpetas personales listas; sin permiso de administrador, las demás carpetas siguen con el ícono de Windows"
                                   : "Carpetas personales restauradas; para devolver el resto, Windows necesita el permiso de administrador");
                return Ok(s.IconPackSystem ? "Aplicado en todas las carpetas y unidades" : "Aplicado en las carpetas personales");
            }

            case ThemePart.Dock:
                if (on && !Dock.Running) StartDock();
                else if (!on && Dock.Running) Dock.Stop();
                ForEachTopBar(b => b.UpdateOptions());
                return on && !Dock.Running ? new(part, PartStatus.Error, "No se pudo iniciar el dock (ver errores.log)") : Ok();

            case ThemePart.BarraSuperior:
                if (on && _topBars.Count == 0) StartTopBar();
                else if (!on) StopTopBar();
                Dock?.Refresh(); // en Cumbre el reloj y la bandeja pasan al dock si no hay barra
                return on && _topBars.Count == 0 ? new(part, PartStatus.Error, "No se pudo iniciar la barra superior (ver errores.log)") : Ok();

            case ThemePart.Isla:
                ApplyIslandOnly();
                return Ok();

            case ThemePart.Inicio:
                ApplyStartSettings();
                return Ok();

            case ThemePart.Widgets:
                ApplyWidgets();
                if (on && s.Widgets.Count == 0) return Warn("Elige qué widgets mostrar en la página Widgets");
                if (on && s.Widgets.Any(w => w.Kind == WidgetKind.Clima) && string.IsNullOrWhiteSpace(s.WeatherCity) && !s.WeatherAuto)
                    return Warn($"{s.Widgets.Count} widgets en el escritorio; escribe tu ciudad o activa la ubicación automática en Widgets");
                return Ok($"{s.Widgets.Count} widgets en el escritorio");

            case ThemePart.Explorador:
                if (s.ThemeActive && s.QuickLook) UI.QuickLook.Start(this); else UI.QuickLook.Stop();
                ExplorerTweaks.Sync(s);
                return Ok("Aplicado: vista rápida con Espacio");

            case ThemePart.Sonidos:
                SoundScheme.Sync(s);
                if (SoundScheme.LastError != null) return Warn("No se aplicaron: " + SoundScheme.LastError);
                return Ok($"Aplicado: paquete «{SoundScheme.PackFor(s)}»");

            case ThemePart.Terminal:
                TerminalTheme.Sync(s);
                if (TerminalTheme.LastError != null) return Warn("No se aplicó: " + TerminalTheme.LastError);
                if (on && !TerminalTheme.Installed) return Warn("Listo, pero Windows Terminal no está instalado (se instala gratis desde Microsoft Store)");
                return Ok("Aplicado: perfil «Neo Mecha» y colores en PowerShell y Símbolo del sistema (en ventanas nuevas de Terminal)");

            case ThemePart.Bloqueo:
            {
                // espera a que Windows termine de poner el fondo nuevo (la pantalla de bloqueo lo copia)
                var expected = s.IsDarkNow() ? s.WallpaperDark : s.WallpaperLight;
                for (int i = 0; on && s.ThemeWallpaper && i < 20 && !string.Equals(ThemeService.CurrentWallpaper(), expected, StringComparison.OrdinalIgnoreCase); i++)
                    await Task.Delay(200);
                await LockScreenImage.Sync(s);
                if (LockScreenImage.LastError != null) return Warn(LockScreenImage.LastError);
                return Ok(s.LockAppliedImage != null ? "Aplicado: " + Path.GetFileNameWithoutExtension(s.LockAppliedImage) : "Aplicado");
            }
        }
        return Ok();
    }

    static string CursorName(CursorScheme c) => c switch
    {
        CursorScheme.SegunModo => "Azura (según el modo)",
        CursorScheme.AzuraOscuro => "Azura oscuro",
        CursorScheme.AzuraClaro => "Azura claro",
        CursorScheme.Neon => "Neón",
        _ => c.ToString(),
    };
}
