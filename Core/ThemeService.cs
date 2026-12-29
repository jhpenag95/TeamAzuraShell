using System.IO;
using Microsoft.Win32;
using Media = System.Windows.Media;

namespace AzuraShell.Core;

/// <summary>Modo claro/oscuro, color de énfasis, transparencias, fondos, cursores e inicio con Windows.</summary>
internal static class ThemeService
{
    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    const string DwmKey = @"Software\Microsoft\Windows\DWM";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // ---------------------------------------------------------------- modo
    public static bool SystemIsDark()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Personalize);
        return (k?.GetValue("AppsUseLightTheme") as int? ?? 1) == 0;
    }

    /// <summary>Devuelve true si tuvo que cambiar algo (false: ya estaba así).</summary>
    public static bool SetDarkMode(bool dark)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Personalize);
        int v = dark ? 0 : 1;
        if ((k.GetValue("AppsUseLightTheme") as int?) == v && (k.GetValue("SystemUsesLightTheme") as int?) == v) return false;
        k.SetValue("AppsUseLightTheme", v, RegistryValueKind.DWord);
        k.SetValue("SystemUsesLightTheme", v, RegistryValueKind.DWord);
        Native.BroadcastSettingChange("ImmersiveColorSet");
        return true;
    }

    /// <summary>Devuelve true si tuvo que cambiar algo (false: ya estaba así).</summary>
    public static bool SetSystemTransparency(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Personalize);
        if ((k.GetValue("EnableTransparency") as int?) == (on ? 1 : 0)) return false; // ya está así: sin avisar a todas las ventanas
        k.SetValue("EnableTransparency", on ? 1 : 0, RegistryValueKind.DWord);
        Native.BroadcastSettingChange("ImmersiveColorSet");
        return true;
    }

    // ---------------------------------------------------------------- color de énfasis
    public static Media.Color ParseColor(string hex)
    {
        try { return (Media.Color)Media.ColorConverter.ConvertFromString(hex); }
        catch { return Media.Color.FromRgb(0x2F, 0x7B, 0xFF); }
    }

    /// <summary>Devuelve true si tuvo que cambiar algo (false: ya estaba así).</summary>
    public static bool SetAccent(Media.Color c, bool onTitleBars)
    {
        // Paleta de 8 tonos que usa Windows: claro3, claro2, claro1, énfasis, oscuro1, oscuro2, oscuro3, gris
        var shades = new[] { Shade(c, 0.45), Shade(c, 0.30), Shade(c, 0.15), c, Shade(c, -0.15), Shade(c, -0.30), Shade(c, -0.45),
                             Media.Color.FromRgb(0x69, 0x79, 0x7E) };
        var palette = new byte[32];
        for (int i = 0; i < 8; i++)
        {
            palette[i * 4] = shades[i].R; palette[i * 4 + 1] = shades[i].G; palette[i * 4 + 2] = shades[i].B; palette[i * 4 + 3] = 0;
        }
        // ya aplicado (lo normal al iniciar sesión): no se reescribe ni se obliga a todas las ventanas a repintarse
        if (Same(AccentKey, "AccentPalette", palette) && Same(AccentKey, "AccentColorMenu", Abgr(shades[3])) &&
            Same(AccentKey, "StartColorMenu", Abgr(shades[5])) && Same(DwmKey, "AccentColor", Abgr(c)) &&
            Same(DwmKey, "ColorizationColor", Argb(c, 0xC4)) && Same(DwmKey, "ColorizationAfterglow", Argb(c, 0xC4)) &&
            Same(DwmKey, "ColorPrevalence", onTitleBars ? 1 : 0) && Same(@"Control Panel\Desktop", "AutoColorization", "0"))
            return false;
        using (var k = Registry.CurrentUser.CreateSubKey(AccentKey))
        {
            k.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
            k.SetValue("AccentColorMenu", Abgr(shades[3]), RegistryValueKind.DWord);
            k.SetValue("StartColorMenu", Abgr(shades[5]), RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(DwmKey))
        {
            k.SetValue("AccentColor", Abgr(c), RegistryValueKind.DWord);
            k.SetValue("ColorizationColor", Argb(c, 0xC4), RegistryValueKind.DWord);
            k.SetValue("ColorizationAfterglow", Argb(c, 0xC4), RegistryValueKind.DWord);
            k.SetValue("ColorPrevalence", onTitleBars ? 1 : 0, RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
            k.SetValue("AutoColorization", "0");
        Native.BroadcastSettingChange("ImmersiveColorSet");
        return true;
    }

    static bool Same(string key, string name, object want)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        var v = k?.GetValue(name);
        return v switch
        {
            byte[] b when want is byte[] w => b.AsSpan().SequenceEqual(w),
            int i when want is int w => i == w,
            string t when want is string w => t == w,
            _ => false,
        };
    }

    static int Abgr(Media.Color c) => unchecked((int)(0xFF000000u | ((uint)c.B << 16) | ((uint)c.G << 8) | c.R));
    static int Argb(Media.Color c, byte a) => unchecked((int)(((uint)a << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B));

    /// <summary>amount &gt; 0 aclara, &lt; 0 oscurece.</summary>
    public static Media.Color Shade(Media.Color c, double amount)
    {
        byte F(byte v) => (byte)Math.Clamp(amount >= 0 ? v + (255 - v) * amount : v * (1 + amount), 0, 255);
        return Media.Color.FromRgb(F(c.R), F(c.G), F(c.B));
    }

    // ---------------------------------------------------------------- fondo
    /// <summary>force: repinta aunque sea el mismo archivo (p. ej. tras quitar un fondo de video).</summary>
    public static void SetWallpaper(string path, bool force = false)
    {
        if (!File.Exists(path)) return;
        using (var k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
        {
            k.SetValue("WallpaperStyle", "10"); // rellenar
            k.SetValue("TileWallpaper", "0");
        }
        Task.Run(() => Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE));
    }

    public static string? CurrentWallpaper()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        return k?.GetValue("WallPaper") as string;
    }

    // ---------------------------------------------------------------- cursores
    static readonly (string Reg, string File)[] CursorMap =
    {
        ("Arrow", "Azura_Pointer.cur"), ("Help", "Azura_Help.cur"), ("AppStarting", "Azura_Working.ani"),
        ("Wait", "Azura_Busy.ani"), ("Crosshair", "Azura_Precision.cur"), ("IBeam", "Azura_Text.cur"),
        ("NWPen", "Azura_Handwriting.cur"), ("No", "Azura_Unavailable.cur"), ("SizeNS", "Azura_Vertical.cur"),
        ("SizeWE", "Azura_Horizontal.cur"), ("SizeNWSE", "Azura_Diagonal1.cur"), ("SizeNESW", "Azura_Diagonal2.cur"),
        ("SizeAll", "Azura_Move.cur"), ("UpArrow", "Azura_Alternate.cur"), ("Hand", "Azura_Link.cur"),
        ("Pin", "Azura_Location.cur"), ("Person", "Azura_Person.cur"),
    };

    /// <summary>variant: "Oscuro", "Claro" o null para los cursores de Windows.</summary>
    public static bool SetCursors(string? variant)
    {
        // el mismo esquema ya puesto y sin archivos nuevos: recargarlos solo costaría tiempo y un aviso global
        if (!Assets.CursorFilesUpdated && CursorsAlready(variant)) return false;
        using (var k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors"))
        {
            if (variant == null)
            {
                k.SetValue("", "Windows Default");
                foreach (var (reg, _) in CursorMap) k.SetValue(reg, "", RegistryValueKind.ExpandString);
                k.SetValue("Scheme Source", 2, RegistryValueKind.DWord);
            }
            else
            {
                var dir = Assets.Cursors(variant);
                k.SetValue("", "Azura " + variant);
                foreach (var (reg, file) in CursorMap) k.SetValue(reg, Path.Combine(dir, file), RegistryValueKind.ExpandString);
                k.SetValue("Scheme Source", 1, RegistryValueKind.DWord);
                using var schemes = Registry.CurrentUser.CreateSubKey(@"Control Panel\Cursors\Schemes");
                schemes.SetValue("Azura " + variant, string.Join(",", CursorMap.Select(m => Path.Combine(dir, m.File))), RegistryValueKind.ExpandString);
            }
        }
        Native.SystemParametersInfoPtr(Native.SPI_SETCURSORS, 0, IntPtr.Zero, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE);
        Assets.CursorFilesUpdated = false; // ya cargados: las comprobaciones siguientes pueden saltárselos
        return true;
    }

    static bool CursorsAlready(string? variant)
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
        if (k == null) return false;
        if (variant == null) return (k.GetValue("") as string) == "Windows Default" && CursorMap.All(m => (k.GetValue(m.Reg, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string) == "");
        var dir = Assets.Cursors(variant);
        return (k.GetValue("") as string) == "Azura " + variant &&
               CursorMap.All(m => string.Equals(k.GetValue(m.Reg, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, Path.Combine(dir, m.File), StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- inicio con Windows
    const string TaskName = "Azura Shell - inicio de sesión";

    /// <summary>
    /// Inicio con Windows mediante una tarea programada de inicio de sesión del propio usuario (sin administrador):
    /// arranca en cuanto se inicia la sesión, mientras que Windows lanza las entradas de la clave Run tarde y de a una
    /// (medido: 40 s después del inicio de sesión). Prioridad normal, sin límite de tiempo, también con batería, y una
    /// sola instancia. Si la tarea no se puede crear, se usa la clave Run como antes.
    /// </summary>
    public static void SetStartup(bool on)
    {
        if (on)
        {
            if (RegisterTask()) RemoveRun(); else SetRun();
        }
        else
        {
            RemoveRun();
            try { Schtasks($"/Delete /TN \"{TaskName}\" /F"); } catch { }
        }
    }

    /// <summary>Con «Iniciar con Windows» activado: deja la tarea al día (ruta del .exe) y migra la entrada antigua de Run.</summary>
    public static void EnsureStartup()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            bool hasRun = k?.GetValue("AzuraShell") != null;
            string xml = Schtasks($"/Query /TN \"{TaskName}\" /XML", out int code);
            bool ok = code == 0 && xml.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
            if (ok && !hasRun) return;
            SetStartup(true);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static void SetRun()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.SetValue("AzuraShell", $"\"{Environment.ProcessPath}\" --bandeja");
    }

    static void RemoveRun()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.DeleteValue("AzuraShell", false);
    }

    static bool RegisterTask()
    {
        try
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent();
            string sid = user.User!.Value, exe = System.Security.SecurityElement.Escape(Environment.ProcessPath!)!;
            string xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Description>Aplica el tema de Azura Shell al iniciar sesión.</Description></RegistrationInfo>
                  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId></LogonTrigger></Triggers>
                  <Principals><Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <AllowHardTerminate>true</AllowHardTerminate>
                    <StartWhenAvailable>false</StartWhenAvailable>
                    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                    <AllowStartOnDemand>true</AllowStartOnDemand>
                    <Enabled>true</Enabled>
                    <Hidden>false</Hidden>
                    <RunOnlyIfIdle>false</RunOnlyIfIdle>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>4</Priority>
                  </Settings>
                  <Actions Context="Author"><Exec><Command>{exe}</Command><Arguments>--bandeja --inicio-sesion</Arguments></Exec></Actions>
                </Task>
                """;
            var file = Path.Combine(Path.GetTempPath(), "azura_tarea_inicio.xml");
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            try
            {
                Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", out int code);
                return code == 0;
            }
            finally { try { File.Delete(file); } catch { } }
        }
        catch (Exception ex) { App.Log(ex); return false; }
    }

    static string Schtasks(string args) => Schtasks(args, out _);

    static string Schtasks(string args, out int code)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        code = p.HasExited ? p.ExitCode : -1;
        return o;
    }

    // ---------------------------------------------------------------- aplicar todo
    public static void ApplyAll(Settings s)
    {
        bool dark = s.IsDarkNow();
        SetDarkMode(dark);
        SetSystemTransparency(s.SystemTransparency);
        SetAccent(ParseColor(s.Accent), s.AccentOnTitleBars);
        ApplyCursorsFor(s, dark);
    }

    /// <summary>Cursores según el modo (el fondo lo gestiona WallpaperService).</summary>
    /// <summary>Devuelve true si tuvo que cambiar algo (false: ya estaba así).</summary>
    public static bool ApplyCursorsFor(Settings s, bool dark)
    {
        return SetCursors(s.Cursors switch
        {
            CursorScheme.Windows => null,
            CursorScheme.AzuraOscuro => "Oscuro",
            CursorScheme.AzuraClaro => "Claro",
            CursorScheme.SegunModo => dark ? "Oscuro" : "Claro",
            var pack => pack.ToString(), // Neon, Aurora, Cristal, Grafito, Coral, Cumbre, Nexus, Mecha (carpeta del mismo nombre)
        });
    }
}
