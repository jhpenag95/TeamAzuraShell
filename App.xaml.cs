using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AzuraShell.Core;
using AzuraShell.UI;
using Forms = System.Windows.Forms;
using Media = System.Windows.Media;

namespace AzuraShell;

public partial class App : System.Windows.Application
{
    const string MutexName = "AzuraShell.Instance.v1";
    const string ShowEventName = "AzuraShell.Show.v1";
    const string ExitEventName = "AzuraShell.Exit.v1";

    Mutex? _mutex;
    EventWaitHandle? _showEvent, _exitEvent;
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };
    bool? _lastDark;
    /// <summary>Modo realmente aplicado ahora (incluye el elegido en Windows durante el modo automático).</summary>
#if DEBUG
    async Task CcProbe()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            foreach (var r in await Core.ControlCenter.Radios()) sb.AppendLine($"radio {r.Kind} {r.State} '{r.Name}'");
            sb.AppendLine($"acceso radios {Core.ControlCenter.Access}");
            sb.AppendLine($"modo avión (sistema) {Core.ControlCenter.AirplaneOn()}");
            var (nets, err) = await Core.ControlCenter.ScanWifi(rescan: true);
            sb.AppendLine($"wifi error={err} redes={nets.Count}");
            foreach (var n in nets.Take(8)) sb.AppendLine($"  {(n.Connected ? "*" : " ")} barras={n.Bars} seg={n.Secured} guardada={n.Saved} '{n.Ssid}'");
            foreach (var d in await Core.ControlCenter.PairedBluetooth()) sb.AppendLine($"bt {(d.Connected ? "conectado" : "desconectado")} le={d.LowEnergy} '{d.Name}'");
            var hs = Core.ControlCenter.Hotspot(); sb.AppendLine($"zona {hs.State} '{hs.Detail}'");
            foreach (var o in Core.ControlCenter.AudioOutputs()) sb.AppendLine($"audio {(o.Default ? "*" : " ")} '{o.Name}'");
            var def = Core.ControlCenter.AudioOutputs().FirstOrDefault(o => o.Default);
            if (def != null) sb.AppendLine($"fijar la misma salida: {Core.ControlCenter.SetDefaultOutput(def.Id) ?? "ok"}");
            var b = Core.ControlCenter.BatteryNow(); sb.AppendLine($"batería {b}");
            sb.AppendLine($"brillo {Core.QuickControls.GetBrightness()}");
        }
        catch (Exception ex) { sb.AppendLine("EXCEPCIÓN " + ex); }
        System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_cc.txt"), sb.ToString());
    }
#endif

    internal bool DarkNow => _lastDark ?? Settings.IsDarkNow(); // modo elegido en Windows mientras Azura está en automático

    internal Settings Settings { get; private set; } = new();
    internal WindowEffects Effects { get; private set; } = null!;
    internal WallpaperService Wallpapers { get; private set; } = null!;
    internal DockController Dock { get; private set; } = null!;
    internal UI.Launcher? Launcher { get; private set; }
    readonly List<UI.TopBar> _topBars = new();
    UI.AccentFrameController? _accentFrame;
    UI.CaptionButtonsController? _captionButtons;

    internal void RaiseAccentFrame() => _accentFrame?.Raise();

    /// <summary>Volver a crear los botones desde cero (cambió qué ventanas se cubren).</summary>
    internal void RebuildCaptionButtons()
    {
        try { _captionButtons?.Dispose(); } catch { }
        _captionButtons = null;
        ApplyCaptionButtons();
    }

    /// <summary>Botones de ventana propios: existen solo con efectos activos y un diseño distinto del nativo.</summary>
    internal void ApplyCaptionButtons()
    {
        try
        {
            bool want = Settings.WindowEffects && Settings.CaptionButtons != CaptionStyle.Nativos;
            if (!want) { _captionButtons?.Dispose(); _captionButtons = null; return; }
            if (_captionButtons == null) _captionButtons = new UI.CaptionButtonsController(this);
            else _captionButtons.Refresh();
        }
        catch (Exception ex) { Log(ex); }
    }

    UI.WindowAnimations? _winAnim;
    UI.Island? _island;
    UI.DesktopWidgets? _widgets;

    /// <summary>Widgets de escritorio: solo con el tema aplicado y si están activados.</summary>
    internal void ApplyWidgets()
    {
        try
        {
            bool want = Settings.ThemeActive && Settings.WidgetsEnabled && Settings.Widgets.Count > 0;
            if (!want) { _widgets?.CloseAll(); return; }
            _widgets ??= new UI.DesktopWidgets(this);
            _widgets.Apply();
        }
        catch (Exception ex) { Log(ex); }
    }

    /// <summary>Explorador estilo Finder: vista rápida y ajustes reversibles.</summary>
    internal void ApplyExplorer()
    {
        try
        {
            if (Settings.ThemeActive && Settings.QuickLook) UI.QuickLook.Start(this); else UI.QuickLook.Stop();
            Core.ExplorerTweaks.Sync(Settings);
            Core.SoundScheme.Sync(Settings);
            SyncLockScreenSoon();
        }
        catch (Exception ex) { Log(ex); }
    }

    System.Windows.Threading.DispatcherTimer? _lockTimer;

    /// <summary>La pantalla de bloqueo sigue al fondo; se espera a que el fondo nuevo quede puesto.</summary>
    internal void SyncLockScreenSoon()
    {
        if (_lockTimer == null)
        {
            _lockTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _lockTimer.Tick += async (_, _) => { _lockTimer.Stop(); await Core.LockScreenImage.Sync(Settings); };
        }
        _lockTimer.Stop();
        _lockTimer.Start();
    }

    internal void ResetWidgetPositions() => _widgets?.ResetPositions();
    internal void ShowPanel(string page) => OpenSettings(page);
    internal void RefreshPanelWidgets() => _window?.LoadWidgetValues();

    /// <summary>Isla dinámica: en todos los temas (pieza global), si está activada.</summary>
    internal void ApplyIsland()
    {
        ApplyWidgets(); // se llama en los mismos puntos (tema, diseño, quitar/aplicar el tema)
        ApplyExplorer();
        ApplyIslandOnly();
    }

    internal void ReloadIslandSources() => _island?.ReloadSources();

    internal void ApplyIslandOnly()
    {
        try
        {
            bool want = Settings.ThemeActive && Settings.IslandEnabled;
            if (!want) { _island?.Close(); _island = null; return; }
            if (_island != null) { _island.Restyle(); return; }
            if (Settings.TopBarShowAi) Core.AiUsage.Start(Dispatcher);
            _island = new UI.Island(this);
            _island.Show();
        }
        catch (Exception ex) { Log(ex); _island = null; }
    }

    /// <summary>Animaciones de ventanas según el tema: existen solo si están activadas.</summary>
    internal void ApplyWindowAnimations()
    {
        try
        {
            if (!Settings.WindowAnimations || !Settings.ThemeActive) { _winAnim?.Dispose(); _winAnim = null; return; }
            _winAnim ??= new UI.WindowAnimations(this);
        }
        catch (Exception ex) { Log(ex); }
    }

    /// <summary>Marco luminoso de la ventana activa: existe solo si el estilo elegido lo usa.</summary>
    internal void ApplyAccentFrame()
    {
        try
        {
            if (Settings.TitleAccentStyle == TitleAccent.Neutro) { _accentFrame?.Dispose(); _accentFrame = null; return; }
            if (_accentFrame == null) _accentFrame = new UI.AccentFrameController(this);
            else _accentFrame.ApplyColors();
        }
        catch (Exception ex) { Log(ex); }
    }
    readonly DispatcherTimer _displayDebounce = new() { Interval = TimeSpan.FromSeconds(1.5) };
    internal void ForEachTopBar(Action<UI.TopBar> a) { foreach (var b in _topBars.ToList()) a(b); }
    WinKeyHook? _winHook;
    internal bool Exiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--video"))
        {
            // proceso auxiliar del fondo de video: sin ventanas WPF, así WPF no inicia Direct3D
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            try { new VideoWallpaper(e.Args).Run(this); }
            catch (Exception ex) { Log(ex); Shutdown(); }
            return;
        }

        if (e.Args.Length >= 1 && e.Args[0] == "--limpiar-iconos")
        {
            // desinstalador (y reparación): devuelve los íconos de Windows aunque falte el respaldo
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            int fixedCount = 0;
            try { Core.ExplorerIcons.RemoveUser(); fixedCount = 1; } catch (Exception ex) { Log(ex); }
            Shutdown(fixedCount > 0 ? 0 : 1);
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--iconos-sistema")
        {
            // proceso con permisos de administrador: íconos de todas las carpetas y unidades
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            Shutdown(Core.ExplorerIcons.ElevatedMain(e.Args));
            return;
        }
#if DEBUG
#if DEBUG
        if (e.Args.Length >= 2 && e.Args[0] == "--prueba-iconos")
        {
            base.OnStartup(e);
            Core.ThemeIcons.Sheet(e.Args[1]);
            Shutdown();
            return;
        }
#endif
        if (e.Args.Length >= 2 && e.Args[0] == "--prueba-perfiles")
        {
            // pruebas de la lógica de perfiles sobre ajustes en memoria: no toca Windows ni settings.json
            base.OnStartup(e);
            File.WriteAllText(e.Args[1], ThemeProfilesTest.Run());
            Shutdown();
            return;
        }
#if DEBUG
        if (e.Args.Contains("--prueba-guardar-sin-leer"))
        {
            // como el guardián: intenta guardar sin haber leído la configuración (no debe escribir nada)
            base.OnStartup(e);
            try { Settings.Save(); } catch { }
            Shutdown();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--prueba-persistencia")
        {
            // persistencia del tema en una carpeta temporal: no toca settings.json ni aplica nada a Windows
            base.OnStartup(e);
            File.WriteAllText(e.Args[1], Core.PersistenceTest.Run());
            Shutdown();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--prueba-actualizacion")
        {
            // firma, contenido, versiones y SHA-256 con una clave temporal; «--en-vivo» además consulta GitHub
            base.OnStartup(e);
            File.WriteAllText(e.Args[1], Core.UpdateTest.Run(e.Args.Contains("--en-vivo")));
            Shutdown();
            return;
        }
#endif
        if (e.Args.Length >= 2 && e.Args[0] == "--muestra-dock")
        {
            // las apps fijadas del dock en cada tema (solo dibuja: no aplica ni guarda nada)
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            if (e.Args.Length >= 3 && e.Args[2] == "mecha") Core.DockSheet.WriteMecha(e.Args[1]);
            else Core.DockSheet.Write(e.Args[1]);
            Shutdown();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--muestra-iconos")
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);
            Core.IconSheet.Write(e.Args[1]);
            Shutdown();
            return;
        }
#endif
        if (e.Args.Contains("--guardian"))
        {
            // guardián del dock: si la app principal muere sin limpiar, devuelve la barra de tareas de Windows
            base.OnStartup(e);
            RunGuardian(e.Args);
            return;
        }

        // una sola instancia: si ya está abierta, se le pide que muestre su ventana
        bool exitCmd = e.Args.Contains("--salir");
        if (e.Args.Contains("--restaurar"))
        {
            // emergencia: quitar transparencias de todas las ventanas aunque la app se haya cerrado mal
            try { EventWaitHandle.OpenExisting(ExitEventName).Set(); Thread.Sleep(800); } catch { }
            WindowEffects.RestoreEverything();
            DockController.RecoverIfDirty();
            UI.CaptionButtonsController.RecoverFromFile();
            Core.NativeBanners.Release();
            Shutdown();
            return;
        }

        Core.Boot.Mark("inicio de Main");
        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first && !exitCmd)
        {
            // si la instancia anterior terminó mal, su bloqueo queda "abandonado": esta instancia lo toma
            try { first = _mutex.WaitOne(0); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first || exitCmd)
        {
            // un segundo arranque automático (p. ej. la tarea de inicio y una entrada antigua de Run) no abre la ventana:
            // ya hay una instancia aplicando el tema, así que este proceso se cierra sin hacer nada más
            bool silent = !exitCmd && e.Args.Contains("--bandeja");
            if (!silent) try { EventWaitHandle.OpenExisting(exitCmd ? ExitEventName : ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
#if DEBUG
        // pruebas: abrir el panel de la bandeja sin usar el ratón
        var trayTest = new EventWaitHandle(false, EventResetMode.AutoReset, "AzuraShell.PruebaBandeja");
        new Thread(() => { while (trayTest.WaitOne()) Dispatcher.BeginInvoke(() =>
        {
            var which = File.Exists(Path.Combine(Path.GetTempPath(), "azura_panel.txt")) ? File.ReadAllText(Path.Combine(Path.GetTempPath(), "azura_panel.txt")).Trim() : "bandeja";
            bool below = Environment.GetEnvironmentVariable("AZURA_ARRIBA") == "1" || which.EndsWith("-arriba");
            if (which.StartsWith("rapida")) UI.QuickPanel.Toggle(below);
            else if (which.StartsWith("inicio")) { Launcher ??= new UI.Launcher(this); Launcher.Test(which); }
            else if (which.StartsWith("notif")) UI.NotifyPanel.Toggle(below);
            else if (which == "reaplicar-iconos") { var st = Settings; Task.Run(() => { Core.ExplorerIcons.ApplyUser(st); if (st.IconPackSystem) Core.ExplorerIcons.RunElevated(true, st); }); }
            else if (which == "quitar-iconos") Task.Run(() => { Core.ExplorerIcons.RemoveUser(); Core.ExplorerIcons.Refresh(); });
            else if (which == "isla-abrir") _island?.TestExpand(true);
            else if (which == "isla-cerrar") _island?.TestExpand(false);
            else if (which == "isla-aviso") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Notification, Glyph = "\uEA8F", Title = "Aviso de prueba", Detail = "Así se ve una notificación en la isla", Tint = System.Windows.Media.Color.FromRgb(0x0A, 0x84, 0xFF) });
#if DEBUG
            else if (which.StartsWith("ventana-min:")) Core.Shell.Minimize((IntPtr)long.Parse(which["ventana-min:".Length..]));
            else if (which.StartsWith("ventana-act:")) Core.Shell.Activate((IntPtr)long.Parse(which["ventana-act:".Length..]));
            else if (which == "cc-estado") _ = CcProbe();
            else if (which.StartsWith("ajustes:")) OpenSettings(which["ajustes:".Length..]);
            else if (which.StartsWith("diseno:"))
            {
                // pruebas: solo en memoria, la piel de Azura de otro tema (sin fondo, cursores ni cambios en Windows)
                Settings.AllowDesignPreview = true;
                Settings.Design = Enum.Parse<Core.UiDesign>(which["diseno:".Length..]);
                Settings.Accent = Core.ThemeProfiles.Get(Settings.Design).Accent;
                UpdateUiAccent();
                StopTopBar(); StartTopBar();
                ApplyDesign(false);
                ApplyIsland();
                _widgets?.Restyle();
                Core.ThemeIcons.Invalidate();
            }
            else if (which == "terminal-json")
                System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_terminal.json"), Core.TerminalTheme.Json(Settings));
            else if (which.StartsWith("cc-seccion:")) UI.QuickPanel.TestSection(which["cc-seccion:".Length..]);
            else if (which.StartsWith("cc-orden:")) UI.QuickPanel.TestToggle(which["cc-orden:".Length..]);
            else if (which.StartsWith("dock-clic:")) Dock?.TestClick(which["dock-clic:".Length..]);
            else if (which == "dock-estado") System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_dock_estado.txt"), Dock?.TestState() ?? "sin dock");
            else if (which == "dock-auto") System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_dock_auto.txt"), Dock?.TestAutoHide() ?? "sin dock");
            else if (which.StartsWith("dock-borde:")) { var a = which.Split(':'); Dock?.TestEdge(a[1] == "dentro", a[2] == "zona"); }
            else if (which.StartsWith("dock-opcion:")) { var a = which.Split(':'); typeof(Core.Settings).GetProperty(a[1])!.SetValue(Settings, a[1] == "DockAutoHideDelay" ? int.Parse(a[2]) : a[2] == "1"); Dock?.Refresh(); }
            else if (which == "isla-alerta") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Alert, Glyph = "\uE7BA", Title = "Alerta de prueba", Detail = "Tiene prioridad sobre los demás avisos", Tint = System.Windows.Media.Color.FromRgb(0xFF, 0x45, 0x3A) });
            else if (which == "isla-estado") System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_isla_estado.txt"), _island?.TestState() ?? "sin isla");
            else if (which.StartsWith("isla-piel:")) _island?.TestSkin(Enum.Parse<Core.UiDesign>(which["isla-piel:".Length..]));
            else if (which.StartsWith("isla-bateria:")) { var a = which.Split(':'); var st = Enum.Parse<Core.PowerState>(a[1]); int pct = int.Parse(a[2]); var prev = Core.BatteryInfo.Read(); Core.BatteryInfo.Fake = new Core.BatteryInfo.Reading(st, pct, st == Core.PowerState.Charging ? TimeSpan.FromMinutes(48) : st == Core.PowerState.Battery ? TimeSpan.FromMinutes(205) : null); Core.BatteryInfo.Raise(); if (a.Length < 4) Core.PowerSource.Post(Core.BatteryInfo.Fake, prev.Online ? pct : Math.Max(0, pct - 35)); }
            else if (which == "isla-bateria-real") { Core.BatteryInfo.Fake = null; Core.BatteryInfo.Raise(); }
            else if (which.StartsWith("isla-volumen:")) { var a = which.Split(':'); float v = int.Parse(a[1]) / 100f; Core.Audio.TestNotify(v, a.Length > 2); }
            else if (which == "isla-pomodoro") Core.IslandTimers.StartPomodoro();
            else if (which == "isla-pomodoro-fase") Core.IslandTimers.NextPhase(announce: true);
            else if (which == "isla-pomodoro-pausa") Core.IslandTimers.TogglePomodoro();
            else if (which == "isla-pomodoro-fin") Core.IslandTimers.StopPomodoro();
            else if (which == "isla-usb") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Device, Glyph = "\uE88E", Title = "Memoria USB de prueba", Detail = "Dispositivo USB conectado", Tint = System.Windows.Media.Color.FromRgb(0x0A, 0x84, 0xFF), Duration = TimeSpan.FromSeconds(3) });
            else if (which == "isla-red-sin") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Network, Group = "net", Glyph = "\uE871", Title = "Sin acceso a Internet", Detail = "Conectado a Red de prueba, pero sin Internet", Tint = System.Windows.Media.Color.FromRgb(0xFF, 0x9F, 0x0A), Duration = TimeSpan.FromSeconds(5) });
            else if (which == "isla-red-ok") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Network, Group = "net", Glyph = "\uE701", Title = "Internet recuperado", Detail = "Red de prueba", Tint = System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58), Duration = TimeSpan.FromSeconds(3) });
            else if (which == "isla-notif-larga") Core.IslandHub.Post(new Core.Activity { Kind = Core.ActivityKind.Notification, Glyph = "\uEA8F", Title = "Mensaje largo de prueba", Detail = "Este texto es lo bastante largo para no caber en una sola línea del aviso, así que al pasar el cursor la isla se amplía para leerlo entero sin abrir la app.", Short = "Prueba", Tint = System.Windows.Media.Color.FromRgb(0x0A, 0x84, 0xFF), Duration = TimeSpan.FromSeconds(8) });
            else if (which == "isla-ampliar") _island?.TestOpenBanner();
            else if (which.StartsWith("isla-saltar:")) _island?.TestSeek(double.Parse(which["isla-saltar:".Length..], System.Globalization.CultureInfo.InvariantCulture));
            else if (which == "isla-pp") Core.MediaSession.PlayPause();
            else if (which == "isla-sig") Core.MediaSession.Next();
            else if (which == "isla-ant") Core.MediaSession.Previous();
            else if (which == "isla-fuentes") _island?.ReloadSources();
            else if (which.StartsWith("isla-func:")) { var a = which.Split(':'); typeof(Core.Settings).GetProperty(a[1])!.SetValue(Settings, a[2] == "1"); ReloadIslandSources(); }
#endif
            else if (which == "isla-timer") Core.IslandTimers.StartTimer(TimeSpan.FromMinutes(1));
            else if (which == "isla-timer-fin") Core.IslandTimers.CancelTimer();
            else if (which.StartsWith("vista-rapida:")) UI.QuickLook.TestOpen(which["vista-rapida:".Length..]);
            else if (which == "vista-rapida-cerrar") UI.QuickLook.TestClose();
            else if (which == "vista-rapida-captura") UI.QuickLook.TestCapture(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_ql.png"));
            else if (which == "widgets-captura") _widgets?.CaptureForTests(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "azura_widgets"));
            else if (which.StartsWith("widgets-tam:")) _widgets?.TestSize(Enum.Parse<Core.WidgetSize>(which["widgets-tam:".Length..]));
            else if (which == "widgets-clima") _ = Core.Weather.Refresh(Settings, force: true);
            else if (which.StartsWith("barra-menu:")) _topBars.FirstOrDefault()?.TestOpenMenu(int.Parse(which["barra-menu:".Length..]));
            else if (which == "ia") { UI.AiPanel.KeepOpenForTests = true; _topBars.FirstOrDefault()?.OpenAiPassive(); }
            else if (which == "borrar-notif") _ = Core.Notifications.ClearAll();
            else if (which == "reiniciar-explorador") Task.Run(Core.ExplorerIcons.RestartExplorerClean);
            else Dock?.PeekTray(below);
        }); }) { IsBackground = true }.Start();
#endif
        new Thread(() =>
        {
            var handles = new WaitHandle[] { _showEvent, _exitEvent };
            while (true)
            {
                int i = WaitHandle.WaitAny(handles);
                Dispatcher.BeginInvoke(i == 0 ? ShowWindow : ExitApp);
                if (i == 1) break;
            }
        }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => { Log(ex.ExceptionObject as Exception); SafeRestore(); };

        // Dibujo por software: la interfaz es estática y así se ahorran ~150 MB que reserva el driver de Direct3D.
        if (Environment.GetEnvironmentVariable("AZURA_GPU") != "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        base.OnStartup(e);
        _isMain = true;
        Settings = Settings.Load();
        Core.Boot.Mark($"ajustes ({Settings.LoadedFrom}): " + (Settings.ThemeActive ? $"tema {ThemeProfiles.Get(Settings.Design).Name}, {(Settings.IsDarkNow() ? "oscuro" : "claro")}" : "sin tema"));
        Core.Boot.Mark("tema guardado encontrado: " + (Settings.LastTheme is { } lt ? ThemeProfiles.Get(lt).Name : "ninguno elegido todavía"));
        foreach (var w in Settings.ThemeWarnings) Core.Boot.Mark("aviso: " + w);
        Core.Boot.Mark("tema prioritario: " + Settings.ThemeDecision);
        try { Assets.Extract(); } catch (Exception ex) { Log(ex); }
        Core.Boot.Mark("recursos");

        // copia de cómo está Windows antes de que Azura cambie nada (para "Restaurar Windows")
        if (Settings.FirstRun && !Core.OriginalState.Exists) try { Core.OriginalState.Take(); } catch (Exception ex) { Log(ex); }
        bool firstRun = Settings.FirstRun;
        if (Settings.FirstRun)
        {
            Settings.FirstRun = false;
            Settings.Save();
        }
        // reinstalación que conservó la configuración: vuelve el tema que estaba aplicado al desinstalar
        UiDesign? reinstallTheme = null;
        if (!e.Args.Contains("--desinstalar") && Settings.ThemeBeforeUninstall != null)
        {
            reinstallTheme = Settings.TakeReinstallTheme();
            Settings.Save();
            Core.Boot.Mark("reinstalación: se recupera " + (reinstallTheme is { } rt ? ThemeProfiles.Get(rt).Name : "(tema no válido: queda el de Windows)"));
        }

        Effects = new WindowEffects(Settings);
        Wallpapers = new WallpaperService(Settings);
        // el último tema, al instante: modo, cursores, fondo, transparencia y énfasis (solo se escribe y se avisa a
        // Windows lo que no esté ya así: al iniciar sesión suele estar todo igual que al cerrarla)
        ApplyMode(force: true);
        Core.Boot.Mark("modo, cursores y fondo");
        if (Settings.ThemeActive) Core.Boot.Mark($"tema aplicado: {ThemeProfiles.Get(Settings.Design).Name}");
        if (Settings.ThemeActive)
        {
            ThemeService.SetSystemTransparency(Settings.SystemTransparency);
            ThemeService.SetAccent(ThemeService.ParseColor(Settings.Accent), Settings.AccentOnTitleBars);
        }
        UpdateUiAccent();
        Core.Boot.Mark("transparencia y énfasis");
        if (Settings.AccentOnTitleBars)
        {
            Settings.AccentOnTitleBars = false;
            Settings.TitleAccentStyle = TitleAccent.Tinte;
            Settings.Save();
            ThemeService.SetAccent(ThemeService.ParseColor(Settings.Accent), false);
        }
        Dock = new DockController(this);
        if (e.Args.Contains("--desinstalar"))
        {
            // lo lanza el desinstalador (con Azura ya cerrada): deja Windows como estaba antes de Azura, quita el
            // inicio con Windows y termina, sin abrir ninguna ventana. La configuración se conserva por si se reinstala.
            Dispatcher.BeginInvoke(async () =>
            {
                // la configuración se conserva: se anota el tema y el inicio con Windows para recuperarlos al reinstalar
                Settings.MarkUninstall();
                try { Settings.Save(); } catch { }
                try { await RestoreWindows(); } catch (Exception ex) { Log(ex); }
                try { ThemeService.SetStartup(false); } catch (Exception ex) { Log(ex); }
                try { DockController.RecoverIfDirty(); } catch { }
                Settings.StartWithWindows = false;
                try { Settings.Save(); } catch { }
                Shutdown();
            });
            return;
        }
        _displayDebounce.Tick += (_, _) => RebuildTopBars();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        _clock.Tick += (_, _) => ApplyMode(force: false);
        // el modo cambiado desde la Configuración de Windows también lo sigue Azura (isla, barras, widgets…)
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color or Microsoft.Win32.UserPreferenceCategory.VisualStyle)
                Dispatcher.BeginInvoke(FollowWindowsMode, DispatcherPriority.Background);
        };
        _clock.Start();
        if (!e.Args.Contains("--bandeja")) ShowWindow();

        // Fase 1, lo principal (dock, barra superior, isla), en cuanto el Explorador tiene su barra: al iniciar sesión
        // Azura puede arrancar antes que él. Fase 2, lo secundario, de a una pieza por vez cuando la pantalla ya se
        // dibujó, para que nada quede a medias ni retrase lo que se ve primero.
        var bootArgs = string.Join(" ", e.Args);
        WhenShellReady(() =>
        {
            Core.Boot.Mark("Explorador listo");
            DockController.RecoverIfDirty();
            if (Settings.DockEnabled) StartDock();
            Core.Boot.Mark("dock");
            ApplyStartSettings();
            if (Settings.TopBarEnabled) StartTopBar();
            Core.Boot.Mark("barra superior");
            ApplyIslandOnly();
            Core.Boot.Mark("isla");
            Later(() => { if (WindowEffects.Needed(Settings)) Effects.Start(); }, "efectos de ventana");
            Later(ApplyAccentFrame, "marco de énfasis");
            Later(ApplyWindowAnimations, "animaciones");
            Later(ApplyCaptionButtons, "botones de ventana");
            Later(CreateTray, "ícono de bandeja");
            Later(ApplyWidgets, "widgets");
            Later(ApplyExplorer, "Explorador");
            // inicio automático: Windows termina de cargar su propio tema después de que Azura arranca y puede
            // volver a poner valores viejos; la guardia comprueba y corrige durante el primer minuto
            if (e.Args.Contains("--bandeja")) StartBootGuard();
            else Later(() => SyncWindowsThemeSoon(), "tema de Windows");
            Later(() =>
            {
                // los temas ya no cambian los íconos de carpetas ni del panel del Explorador: si una versión anterior
                // los dejó puestos, se devuelven los de Windows (desde el respaldo exacto) una sola vez
                if (Settings.IconPackExplorer)
                {
                    Settings.IconPackExplorer = false;
                    Settings.Save();
                    Task.Run(() => { try { Core.ExplorerIcons.RemoveUser(); } catch (Exception ex) { Log(ex); } });
                }
                else if (!Settings.IconPackSystem)
                    Task.Run(() => { try { if (Core.ExplorerIcons.Purge() > 0) Core.ExplorerIcons.Refresh(); } catch (Exception ex) { Log(ex); } });
                // sin isla a cargo de las notificaciones: si quedó algo de una sesión anterior, Windows recupera sus banners
                if (!(Settings.ThemeActive && Settings.IslandEnabled && Settings.IslandNotifications)) Task.Run(Core.NativeBanners.Release);
                // consola del tema (Neo Mecha): al actualizar Azura, el fragmento de Windows Terminal toma los colores nuevos
                try { TerminalTheme.Sync(Settings); } catch (Exception ex) { Log(ex); }
                // inicio con Windows: tarea de inicio de sesión (sin la espera de la clave Run); migra la anterior
                if (Settings.StartWithWindows) Task.Run(ThemeService.EnsureStartup);
                // una sola vez, tras una semana de uso: una invitación amable a apoyar el proyecto
                SupportReminderOnce();
                // actualizaciones: solo se consulta (una vez al día, si está activado); instalar siempre lo decide el usuario
                StartUpdateChecks();
                // precarga la lista de apps para que el primer Inicio abra al instante
                if (Settings.StartEnabled) _ = Task.Delay(3000).ContinueWith(_ => AppCatalog.LoadAsync());
            }, "tareas de fondo");
            // primer inicio (recién instalado): la configuración de fábrica marca el tema como activo, pero sus piezas
            // (dock, barra, íconos, cursores…) solo se encienden al aplicarlo; se aplica completo, como al elegirlo
            if (firstRun && Settings.ThemeActive)
                Later(() => _ = ApplyThemeFirstRun(), "tema completo (primer inicio)");
            else if (reinstallTheme is { } again)
                Later(() => _ = ApplyThemeAfterReinstall(again), "tema completo (reinstalación)");
            Dispatcher.BeginInvoke(() => Core.Boot.Flush(bootArgs), DispatcherPriority.ApplicationIdle);
        });
        int pi = Array.IndexOf(e.Args, "--pagina");
        if (pi >= 0 && pi + 1 < e.Args.Length) _window?.ShowPage(e.Args[pi + 1]);
    }

    // ---------------------------------------------------------------- modo claro / oscuro
    /// <summary>
    /// El usuario cambió claro/oscuro en Windows (no Azura): Azura adopta ese modo. Con modo fijo se guarda como
    /// el nuevo modo; en automático vale hasta el siguiente cambio de horario.
    /// </summary>
    void FollowWindowsMode()
    {
        bool sys = ThemeService.SystemIsDark();
        if (_lastDark == null || sys == _lastDark) return;
        // al iniciar sesión es Windows quien cambia el modo (vuelve a cargar su tema guardado), no el usuario:
        // se mantiene el del tema de Azura en lugar de adoptarlo y guardarlo
        if (Settings.ThemeActive && InBootGuard) { EnforceTheme("cambio de modo de Windows al iniciar"); return; }
        if (Settings.ThemeActive)
        {
            if (Settings.Mode == Core.ThemeMode.Automatico) { Settings.ModeOverride = null; Settings.ModeOverride = (sys, Settings.IsDarkNow()); }
            else { Settings.Mode = sys ? Core.ThemeMode.Oscuro : Core.ThemeMode.Claro; Settings.Save(); }
        }
        ApplyMode(force: true);
    }

    internal void ApplyMode(bool force)
    {
        bool dark = Settings.IsDarkNow();
        if (!force && _lastDark == dark) return;
        bool changed = _lastDark != null && _lastDark != dark;
        _lastDark = dark;
        if (!Settings.ThemeActive) { SetUiTheme(dark); return; } // Windows restaurado: Azura solo sigue el modo de Windows
        ThemeService.SetDarkMode(dark);
        if (Settings.ThemeCursors) ThemeService.ApplyCursorsFor(Settings, dark);
        if (Settings.ThemeWallpaper) Wallpapers.Apply(Settings, dark, modeChanged: changed);
        SetUiTheme(dark);
        if (Effects.Running) Effects.ApplyToAll();
        SyncWindowsThemeSoon();
    }

    // ---------------------------------------------------------------- persistencia del tema en Windows
    readonly DispatcherTimer _themeFileSync = new() { Interval = TimeSpan.FromSeconds(4) };
    DateTime _guardUntil;
    bool InBootGuard => DateTime.Now < _guardUntil;

    /// <summary>
    /// Copia al tema guardado de Windows (Custom.theme) los cursores, fondo, color y modo actuales, unos segundos
    /// después del último cambio (el fondo se pone en segundo plano). Así, al reiniciar o apagar, Windows vuelve a
    /// cargar el tema de Azura y no el anterior.
    /// </summary>
    internal void SyncWindowsThemeSoon()
    {
        HookThemeFileSync();
        _themeFileSync.Stop();
        _themeFileSync.Start();
    }

    bool _themeFileHooked;
    void HookThemeFileSync()
    {
        if (_themeFileHooked) return;
        _themeFileHooked = true;
        _themeFileSync.Tick += (_, _) =>
        {
            _themeFileSync.Stop();
            Task.Run(() =>
            {
                int n = Core.WindowsThemeFile.Sync();
                if (n > 0) Core.Boot.Note($"tema de Windows actualizado ({n} valores)");
            });
        };
    }

    /// <summary>
    /// Guardia del inicio automático: durante el primer minuto tras iniciar sesión comprueba varias veces que modo,
    /// cursores, fondo, transparencia y color sigan siendo los del tema guardado y corrige lo que Windows haya cambiado.
    /// Solo lee el registro: si todo está en su sitio no escribe nada ni avisa a ninguna ventana.
    /// </summary>
    async Task ApplyThemeFirstRun()
    {
        try
        {
            var r = await ApplyThemeFresh(Settings.Design);
            Core.Boot.Note($"primer inicio: tema {ThemeProfiles.Get(Settings.Design).Name} aplicado ({r.Count(x => x.Status == PartStatus.Listo)} piezas listas)");
        }
        catch (Exception ex) { Log(ex); }
    }

    async Task ApplyThemeAfterReinstall(UiDesign d)
    {
        try
        {
            var r = await ApplyTheme(d);
            Core.Boot.Note($"reinstalación: tema {ThemeProfiles.Get(d).Name} aplicado ({r.Count(x => x.Status == PartStatus.Listo)} piezas listas)");
            if (Settings.StartWithWindows) await Task.Run(ThemeService.EnsureStartup);
        }
        catch (Exception ex) { Log(ex); Core.Boot.Note("reinstalación: error al aplicar el tema: " + ex.Message); }
    }

    // ---------------------------------------------------------------- actualizaciones (GitHub Releases)
    DispatcherTimer? _updateTimer;

    void StartUpdateChecks()
    {
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(3);
            if (!Settings.UpdateAutoCheck) return;
            if (Settings.UpdateLastCheck is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return;
            await CheckForUpdates(manual: false);
        };
        _updateTimer.Start();
    }

    /// <summary>Consulta la última versión. Devuelve el texto para la página General.</summary>
    internal async Task<string> CheckForUpdates(bool manual)
    {
        var cur = Core.Updater.Installed.ToString(3);
        try
        {
            var m = await Core.Updater.CheckAsync();
            Settings.UpdateLastCheck = DateTime.UtcNow;
            Settings.Save();
            if (m == null)
            {
                if (manual) Core.Boot.Note($"actualizaciones: {cur} es la última versión");
                return $"Versión instalada: {cur}. Ya tienes la última versión.";
            }
            Core.Boot.Note($"actualizaciones: versión {m.Version} disponible (manifiesto con firma válida)");
            if (!manual && Settings.UpdateNotified != m.Version && _tray != null)
            {
                Settings.UpdateNotified = m.Version;
                Settings.Save();
                _tray.BalloonTipClicked -= OnSupportBalloon;
                _tray.BalloonTipClicked -= OnUpdateBalloon;
                _tray.BalloonTipClicked += OnUpdateBalloon;
                _tray.ShowBalloonTip(10000, $"Azura Shell {m.Version} disponible", "Abre General → Actualizaciones para ver las novedades e instalarla.", Forms.ToolTipIcon.Info);
            }
            _window?.ShowUpdateState();
            return $"Versión instalada: {cur}. Hay una versión nueva.";
        }
        catch (Core.UpdateRejected ex)
        {
            Core.Boot.Note("actualizaciones: versión publicada rechazada: " + ex.Message);
            return $"Versión instalada: {cur}. Se encontró una versión publicada, pero no superó la verificación ({ex.Message}); no se ofrecerá.";
        }
        catch (Exception ex)
        {
            if (manual) Core.Boot.Note("actualizaciones: sin conexión: " + ex.Message);
            return $"Versión instalada: {cur}. No se pudo consultar GitHub (¿sin conexión?).";
        }
    }

    void OnUpdateBalloon(object? sender, EventArgs e) => OpenSettings("general");

    /// <summary>
    /// Invitación a apoyar el proyecto: un único aviso en la bandeja, a los 7 días de usar Azura (nunca más, aunque no
    /// se pulse). Al pulsarlo se abre la página «Apoya el proyecto»; no abre el navegador ni pide nada por sí solo.
    /// </summary>
    void SupportReminderOnce()
    {
        if (Settings.SupportPromptShown) return;
        if (Settings.FirstSeen == null) { Settings.FirstSeen = DateTime.UtcNow; Settings.Save(); return; }
        if (DateTime.UtcNow - Settings.FirstSeen.Value < TimeSpan.FromDays(7)) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_tray == null || Settings.SupportPromptShown) return;
            Settings.SupportPromptShown = true;
            Settings.Save();
            _tray.BalloonTipClicked -= OnUpdateBalloon;
            _tray.BalloonTipClicked -= OnSupportBalloon;
            _tray.BalloonTipClicked += OnSupportBalloon;
            _tray.ShowBalloonTip(10000, "¿Te gusta Azura Shell?", "Lo hace una sola persona en su tiempo libre. Si te ha gustado, descubre cómo apoyarlo o deja tu sugerencia.", Forms.ToolTipIcon.None);
        };
        t.Start();
    }

    void OnSupportBalloon(object? sender, EventArgs e) { if (_tray != null) _tray.BalloonTipClicked -= OnSupportBalloon; OpenSettings("apoyo"); }

    void StartBootGuard()
    {
        _guardUntil = DateTime.Now.AddSeconds(75);
        foreach (int sec in new[] { 2, 8, 20, 45, 70 })
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
            t.Tick += (_, _) => { t.Stop(); EnforceTheme($"+{sec} s"); };
            t.Start();
        }
    }

    /// <summary>Vuelve a poner lo que no coincida con el tema guardado. Devuelve qué tuvo que corregir.</summary>
    internal List<string> EnforceTheme(string when)
    {
        var fixes = new List<string>();
        var s = Settings;
        try
        {
            if (s.ThemeActive && !ApplyingTheme)
            {
                bool dark = s.IsDarkNow();
                if (ThemeService.SetDarkMode(dark)) fixes.Add("modo");
                if (s.ThemeCursors && ThemeService.ApplyCursorsFor(s, dark)) fixes.Add("cursores");
                if (s.ThemeWallpaper && s.WallpaperKind == WallpaperKind.Imagen)
                {
                    var wp = dark ? s.WallpaperDark : s.WallpaperLight;
                    if (wp != null && File.Exists(wp) && !string.Equals(wp, ThemeService.CurrentWallpaper(), StringComparison.OrdinalIgnoreCase))
                    {
                        ThemeService.SetWallpaper(wp);
                        fixes.Add("fondo");
                    }
                }
                if (ThemeService.SetSystemTransparency(s.SystemTransparency)) fixes.Add("transparencia");
                if (ThemeService.SetAccent(ThemeService.ParseColor(s.Accent), s.AccentOnTitleBars)) fixes.Add("color de énfasis");
                if (_lastDark != dark) { _lastDark = dark; SetUiTheme(dark); fixes.Add("interfaz de Azura"); }
            }
            int n = Core.WindowsThemeFile.Sync();
            if (n > 0) fixes.Add($"tema guardado de Windows ({n} valores)");
        }
        catch (Exception ex) { Log(ex); }
        Core.Boot.Note($"guardia {when}: " + (fixes.Count == 0 ? "todo como en el tema guardado" : "se corrigió " + string.Join(", ", fixes)));
        return fixes;
    }

    /// <summary>
    /// "Restaurar Windows": apaga todo lo de Azura (dock, barra, Inicio, efectos, íconos) y devuelve modo,
    /// transparencia, énfasis, fondo, cursores y efectos visuales a como estaban. Devuelve un resumen.
    /// </summary>
    internal async Task<string> RestoreWindows()
    {
        var s = Settings;
        bool systemIcons = s.IconPackSystem, hadExplorerIcons = s.IconPackExplorer || systemIcons;
        ThemeProfiles.Remember(s); // lo personalizado del tema se recupera al volver a aplicarlo
        s.ThemeActive = false;
        s.WindowEffects = false;
        s.TitleAccentStyle = TitleAccent.Neutro;
        s.AccentOnTitleBars = false;
        s.DockEnabled = false;
        s.TopBarEnabled = false;
        s.StartEnabled = false;
        s.IconPackApps = false;
        s.IconPackExplorer = false;
        s.Cursors = CursorScheme.Windows;
        s.Save();

        try { Effects.Refresh(s); } catch (Exception ex) { Log(ex); }
        TerminalTheme.Sync(s); // quita la consola del tema (Neo Mecha)
        ApplyAccentFrame();
        ApplyWindowAnimations();
        ApplyIsland();
        ApplyCaptionButtons();
        try { Wallpapers.Pause(); } catch (Exception ex) { Log(ex); }
        try { Dock.Stop(); Dock.RestoreTaskbar(); } catch (Exception ex) { Log(ex); }
        StopTopBar();
        ApplyStartSettings();
        try { AppCatalog.ResetIcons(); } catch { }

        bool iconsOk = true;
        // siempre: aunque los ajustes digan que no había íconos (o falte el respaldo), no deben quedar íconos de Azura
        await Task.Run(() => { try { Core.ExplorerIcons.RemoveUser(); } catch (Exception ex) { Log(ex); } });
        if (hadExplorerIcons)
            await Task.Run(() =>
            {
                try { Core.ExplorerIcons.RemoveUser(); } catch (Exception ex) { Log(ex); }
                if (systemIcons) iconsOk = Core.ExplorerIcons.RunElevated(false, s); // pide permiso de administrador
            });
        if (systemIcons && iconsOk) s.IconPackSystem = false;

        bool hadCopy = await Task.Run(Core.OriginalState.Restore);
        if (!hadCopy) try { Core.OriginalState.Take(); } catch { } // a partir de ahora, esto es "como estaba Windows"
        s.Save();
        _lastDark = null;
        ApplyMode(force: true);
        SyncWindowsThemeSoon(); // el tema guardado de Windows también vuelve a lo restaurado
        if (hadExplorerIcons) try { Core.ExplorerIcons.Refresh(); } catch { }

        var msg = hadCopy ? "Windows quedó como estaba antes de Azura." : "Windows quedó con sus valores de fábrica (modo claro, énfasis azul, fondo y cursores de Windows).";
        if (systemIcons && !iconsOk) msg += " Los íconos de todas las carpetas no se quitaron porque no se dio el permiso de administrador.";
        return msg;
    }

    internal void StartDock()
    {
        try { Dock.Start(); }
        catch (Exception ex) { Log(ex); try { Dock.Stop(); } catch { } }
    }

    /// <summary>Aplica si el Inicio de Azura está activo y si se abre con la tecla Windows.</summary>
    internal void ApplyStartSettings()
    {
        bool hook = Settings.StartEnabled && Settings.StartWinKey;
        if (hook)
        {
            _winHook ??= new WinKeyHook(() => Dispatcher.BeginInvoke(ToggleStart));
            _winHook.Enabled = true;
            _winHook.Start();
        }
        else if (_winHook != null) _winHook.Enabled = false;
        if (!Settings.StartEnabled && Launcher is { IsVisible: true }) Launcher.Hide();
    }

    /// <summary>Una barra superior en cada pantalla (como en Mac).</summary>
    internal void StartTopBar()
    {
        if (_topBars.Count > 0) return;
        try
        {
            var mons = UI.TopBar.Monitors();
            for (int i = 0; i < mons.Count; i++)
            {
                var bar = new UI.TopBar(this, mons[i], primary: i == 0, index: i);
                _topBars.Add(bar);
                bar.Show();
            }
        }
        catch (Exception ex) { Log(ex); StopTopBar(); }
        if (Settings.TopBarShowAi) Core.AiUsage.Start(Dispatcher);
    }

    internal void StopTopBar()
    {
        foreach (var b in _topBars.ToList()) { try { b.Close(); } catch { } }
        _topBars.Clear();
    }

    /// <summary>Al conectar, desconectar o reordenar pantallas, se rehacen las barras.</summary>
    void OnDisplaysChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(() => { _displayDebounce.Stop(); _displayDebounce.Start(); });

    void RebuildTopBars()
    {
        _displayDebounce.Stop();
        try { Dock?.OnDisplayChanged(); } catch (Exception ex) { Log(ex); }
        if (!Settings.TopBarEnabled) return;
        if (_topBars.Count == UI.TopBar.Monitors().Count) { ForEachTopBar(b => b.ApplyGlass()); return; } // misma cantidad: solo recolocar
        StopTopBar();
        StartTopBar();
    }

    internal void ToggleStart()
    {
        if (!Settings.StartEnabled) { Shell.WinKey(); return; }
        try
        {
            Launcher ??= new UI.Launcher(this);
            Launcher.Toggle();
        }
        catch (Exception ex) { Log(ex); }
    }

    internal void OpenSettings(string page)
    {
        ShowWindow();
        _window?.ShowPage(page);
    }

    // ---- un solo guardián compartido (dock y botones de ventana): se crea con el primero que lo pide
    static System.Diagnostics.Process? _guardianProc;
    static int _guardianUsers;

    internal static void AcquireGuardian()
    {
        _guardianUsers++;
        try
        {
            if (_guardianProc is { HasExited: false }) return;
            _guardianProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--guardian --padre {Environment.ProcessId}") { UseShellExecute = false });
        }
        catch { }
    }

    internal static void ReleaseGuardian()
    {
        if (--_guardianUsers > 0) return;
        _guardianUsers = 0;
        try { if (_guardianProc is { HasExited: false }) _guardianProc.Kill(); } catch { }
        _guardianProc = null;
    }

    static void RunGuardian(string[] args)
    {
        int i = Array.IndexOf(args, "--padre");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid)) { Current.Shutdown(); return; }
        new Thread(() =>
        {
            try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(); } catch { }
            Thread.Sleep(500);
            DockController.RecoverIfDirty(); // solo actúa si la app no limpió (cierre inesperado)
            UI.CaptionButtonsController.RecoverFromFile();
            Current.Dispatcher.BeginInvoke(() => Current.Shutdown());
        }) { IsBackground = true }.Start();
    }

#if DEBUG
    /// <summary>Pruebas: modo claro u oscuro solo en memoria (sin tocar Windows).</summary>
    internal void TestDark(bool dark)
    {
        Settings.Mode = dark ? Core.ThemeMode.Oscuro : Core.ThemeMode.Claro;
        _lastDark = dark;
        SetUiTheme(dark);
    }
#endif

    void SetUiTheme(bool dark)
    {
        var dicts = Resources.MergedDictionaries;
        dicts[0] = new ResourceDictionary { Source = new Uri($"UI/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        Core.ThemeIcons.Invalidate(); // los íconos siguen al tema y al modo
        Glass.UpdateTints(Resources, Settings);
        _window?.ApplyGlass();
        Dock?.Refresh();
        Launcher?.ApplyGlass();
        ForEachTopBar(b => b.ApplyGlass());
        _accentFrame?.ApplyColors();
        _captionButtons?.Refresh();
        _widgets?.Restyle();
        _island?.Restyle(); // la isla tiene variante clara y oscura
        if (Settings.ThemeActive && Settings.ThemeLockScreen) SyncLockScreenSoon(); // cambió el modo: cambia el fondo
    }

    /// <summary>Diseño general cambiado (Azura / HUD): recursos, superficies y botones.</summary>
    internal void ApplyDesign(bool explorerIcons = true)
    {
        // la barra de Cumbre tiene otra disposición (barra de menú de Mac): se vuelve a crear
        if (_topBars.Count > 0 && _topBars[0].MacLayout != Design.IsCumbre(Settings)) { StopTopBar(); StartTopBar(); }
        SetUiTheme(Settings.IsDarkNow());
        RefreshAppIcons();
        if (!explorerIcons) { ForEachTopBar(b => b.UpdateOptions()); return; } // el motor de temas aplica el resto pieza por pieza
        ApplyIsland();
        ForEachTopBar(b => b.UpdateOptions());
        // los íconos del Explorador siguen el diseño (y en HUD, el color de énfasis)
        if (Settings.IconPackExplorer || Settings.IconPackSystem)
        {
            var s = Settings;
            Task.Run(() =>
            {
                if (s.IconPackExplorer) Core.ExplorerIcons.ApplyUser(s);
                if (s.IconPackSystem) Core.ExplorerIcons.TryUpdateSystemFiles(s);
            });
        }
    }

    /// <summary>Íconos del dock y del Inicio (propios o de Windows).</summary>
    internal void RefreshAppIcons()
    {
        Core.IconPack.ClearCache();
        Core.AppCatalog.ResetIcons();
        Dock?.Refresh();
    }

    /// <summary>Transparencias o nivel cambiados: tintes y vidrio de todas las superficies de Azura.</summary>
    internal void ApplyGlassAll()
    {
        Glass.UpdateTints(Resources, Settings);
        _window?.ApplyGlass();
        Dock?.Refresh();
        Launcher?.ApplyGlass();
        ForEachTopBar(b => b.ApplyGlass());
    }

    internal void UpdateUiAccent()
    {
        var c = ThemeService.ParseColor(Settings.Accent);
        Resources["Accent"] = new Media.SolidColorBrush(c);
        Resources["AccentHover"] = new Media.SolidColorBrush(ThemeService.Shade(c, 0.15));
        // texto sobre el énfasis: oscuro si el color es claro (cian de Cyan Nexus), blanco si no
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        Resources["OnAccent"] = new Media.SolidColorBrush(l > 0.36 ? Media.Color.FromRgb(0x06, 0x14, 0x22) : Media.Colors.White);
        Core.ThemeIcons.Invalidate(); // y al color de énfasis
    }

    // ---------------------------------------------------------------- ventana y bandeja
    void ShowWindow()
    {
        if (Exiting) return;
        if (_window == null)
        {
            _window = new MainWindow(this);
            // al cerrar la ventana se libera toda su memoria; la app sigue en la bandeja
            _window.Closed += (_, _) =>
            {
                _window = null;
                Dispatcher.BeginInvoke(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); Native.TrimWorkingSet(); },
                                       DispatcherPriority.ApplicationIdle);
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void CreateTray()
    {
        using var s = GetResourceStream(new Uri("pack://application:,,,/Assets/azura.ico"))!.Stream;
        _tray = new Forms.NotifyIcon { Icon = new Icon(s), Text = "Azura Shell", Visible = true };
        _tray.MouseClick += (_, ev) => { if (ev.Button == Forms.MouseButtons.Left) ShowWindow(); };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir Azura Shell", null, (_, _) => ShowWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        var dark = new Forms.ToolStripMenuItem("Modo oscuro", null, (_, _) => SetModeFromTray(ThemeMode.Oscuro));
        var light = new Forms.ToolStripMenuItem("Modo claro", null, (_, _) => SetModeFromTray(ThemeMode.Claro));
        var auto = new Forms.ToolStripMenuItem("Automático", null, (_, _) => SetModeFromTray(ThemeMode.Automatico));
        var fx = new Forms.ToolStripMenuItem("Efectos en ventanas", null, (_, _) =>
        {
            Settings.WindowEffects = !Settings.WindowEffects;
            Settings.Save();
            Effects.Refresh(Settings);
            _window?.ReloadFromSettings();
        });
        var next = new Forms.ToolStripMenuItem("Siguiente fondo", null, (_, _) => Wallpapers.NextSlide());
        menu.Items.AddRange(new Forms.ToolStripItem[] { dark, light, auto, new Forms.ToolStripSeparator(), fx, next, new Forms.ToolStripSeparator() });
        menu.Items.Add("♥  Apoyar Azura Shell", null, (_, _) => OpenSettings("apoyo"));
        menu.Items.Add("Enviar una sugerencia", null, (_, _) => Community.Open(Community.SuggestUrl));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => ExitApp());
        menu.Opening += (_, _) =>
        {
            dark.Checked = Settings.Mode == ThemeMode.Oscuro;
            light.Checked = Settings.Mode == ThemeMode.Claro;
            auto.Checked = Settings.Mode == ThemeMode.Automatico;
            fx.Checked = Settings.WindowEffects;
            next.Visible = Settings.WallpaperKind == WallpaperKind.Presentacion;
        };
        _tray.ContextMenuStrip = menu;
    }

    void SetModeFromTray(ThemeMode m)
    {
        Settings.Mode = m;
        Settings.ThemeActive = true; // elegir un modo desde la bandeja vuelve a activar el tema
        Settings.Save();
        ApplyMode(force: true);
        _window?.ReloadFromSettings();
    }

    internal void ExitApp()
    {
        Exiting = true;
        SafeRestore();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _window?.Close();
        Shutdown();
    }

    /// <summary>Una pieza secundaria del arranque: se aplica cuando la cola está libre (ya se dibujó lo anterior).</summary>
    void Later(Action a, string name) => Dispatcher.BeginInvoke(() =>
    {
        try { a(); } catch (Exception ex) { Log(ex); }
        Core.Boot.Mark(name);
    }, DispatcherPriority.Background);

    /// <summary>
    /// Ejecuta en cuanto existe la barra del Explorador (Shell_TrayWnd): el dock la oculta y la barra superior reserva
    /// su espacio con ella. Si el Explorador tarda (inicio de sesión lento, Explorador reiniciándose), se espera
    /// sin bloquear, comprobando cada 100 ms, hasta 60 s; después se sigue igual.
    /// </summary>
    void WhenShellReady(Action a)
    {
        if (Native.FindWindow("Shell_TrayWnd", null) != IntPtr.Zero) { a(); return; }
        var wait = System.Diagnostics.Stopwatch.StartNew();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) =>
        {
            if (Native.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero && wait.Elapsed.TotalSeconds < 60) return;
            t.Stop();
            // recién creada, la barra aún se está colocando: un instante más para que el Explorador termine
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait.Elapsed.TotalSeconds < 60 ? 400 : 0) };
            settle.Tick += (_, _) => { settle.Stop(); a(); };
            settle.Start();
        };
        t.Start();
    }

    bool _sessionEnding;
    bool _isMain; // instancia principal: la única que lee y guarda la configuración

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _sessionEnding = true;
        // al apagar, reiniciar o cerrar sesión: el último estado queda en disco y en el tema guardado de Windows,
        // que es lo que Windows vuelve a cargar en el próximo inicio. Solo la instancia principal (la que leyó la
        // configuración): el guardián del dock y los demás procesos auxiliares no guardan nada.
        if (_isMain)
        {
            try { Settings.Save(); } catch (Exception ex) { Log(ex); }
            try { Core.WindowsThemeFile.Sync(); } catch { }
        }
        base.OnSessionEnding(e);
    }

    void SafeRestore()
    {
        try { Effects?.Stop(); } catch { }
        try { Wallpapers?.Dispose(); } catch { }
        try { Dock?.Stop(); } catch { }
        try { _winHook?.Dispose(); } catch { }
        try { UI.QuickLook.Stop(); } catch { }
        try { _accentFrame?.Dispose(); _accentFrame = null; } catch { }
        try { _captionButtons?.Dispose(); _captionButtons = null; } catch { }
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged; StopTopBar(); } catch { }
        try { Core.AiUsage.Stop(); } catch { }
        // sin Azura no hay isla: Windows vuelve a mostrar sus banners (salvo al cerrar la sesión si Azura arranca
        // con Windows: así no hay un instante con banners duplicados en el próximo inicio)
        if (!_sessionEnding || !(Settings?.StartWithWindows ?? false)) try { Core.NativeBanners.Release(); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SafeRestore();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    internal static void Log(Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "errores.log"), $"[{DateTime.Now:s}] {ex}\n\n");
        }
        catch { }
    }
}
