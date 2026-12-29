using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AzuraShell.Core;

/// <summary>
/// Consola del tema en Windows Terminal (Neo Mecha). Se usa un «fragmento» de Windows Terminal: un archivo JSON propio
/// en %LOCALAPPDATA%\Microsoft\Windows Terminal\Fragments\AzuraShell que añade el esquema de colores «Neo Mecha»,
/// un perfil «Neo Mecha» (consola de combate con datos del equipo) y viste los perfiles de PowerShell y Símbolo del
/// sistema con ese esquema. No se toca el settings.json de Windows Terminal: borrar el fragmento lo deja como estaba
/// (lo que el usuario haya puesto en sus propios perfiles siempre manda sobre el fragmento).
/// </summary>
internal static class TerminalTheme
{
    public static string? LastError { get; private set; }

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows Terminal", "Fragments", "AzuraShell");
    static string FragmentFile => Path.Combine(Dir, "neo-mecha.json");
    static string IconFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AzuraShell", "terminal", "neo-mecha.png");

    const string ProfileGuid = "{6f3a2c1e-8b4d-4e57-9a1c-4d2e8b7f5a10}";
    const string PowerShellGuid = "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}";
    const string CmdGuid = "{0caa0dad-35be-5f56-a8ff-afceeeaa6101}";

    /// <summary>¿Está Windows Terminal en el equipo? (sin él, la pieza solo avisa)</summary>
    public static bool Installed =>
        Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe")) ||
        Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe"));

    public static bool Present => File.Exists(FragmentFile);

    /// <summary>Pone o quita la consola según el tema aplicado y la pieza «Consola del tema».</summary>
    public static void Sync(Settings s)
    {
        LastError = null;
        bool want = s.ThemeActive && s.Design == UiDesign.Mecha && s.ThemeTerminal;
        try
        {
            if (want) Write(s); else Remove();
        }
        catch (Exception ex) { LastError = ex.Message; }
    }

    public static void Remove()
    {
        if (File.Exists(FragmentFile)) File.Delete(FragmentFile);
        if (Directory.Exists(Dir) && !Directory.EnumerateFileSystemEntries(Dir).Any()) Directory.Delete(Dir);
    }

    static void Write(Settings s)
    {
        var json = Json(s);
        Directory.CreateDirectory(Dir);
        var tmp = FragmentFile + ".tmp";
        File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
        File.Move(tmp, FragmentFile, true);
    }

    /// <summary>El fragmento tal como se escribiría (pruebas: se puede revisar sin tocar Windows Terminal).</summary>
    internal static string Json(Settings s)
    {
        var accent = Design.AccentColor(s);
        string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        string ac = Hex(accent);
        string? icon = null;
        try { icon = WriteIcon(accent); } catch { }

        var scheme = new Dictionary<string, string>
        {
            ["name"] = "Neo Mecha",
            ["background"] = "#0B1118", ["foreground"] = "#DCE7EF", ["cursorColor"] = ac, ["selectionBackground"] = "#5A1F2B",
            // ANSI: tonos fríos y apagados; el rojo energético para errores; amarillo y verde moderados (semántica de las apps)
            ["black"] = "#0B1118", ["red"] = "#F05268", ["green"] = "#5CCB9E", ["yellow"] = "#D9B96A",
            ["blue"] = "#4F8FCF", ["purple"] = "#8F86D6", ["cyan"] = "#55C7E8", ["white"] = "#C4D2DD",
            ["brightBlack"] = "#4A6072", ["brightRed"] = "#FF7488", ["brightGreen"] = "#83DDB8", ["brightYellow"] = "#EBD08F",
            ["brightBlue"] = "#7DB0E6", ["brightPurple"] = "#B0A8EA", ["brightCyan"] = "#8FDDF2", ["brightWhite"] = "#F2F7FB",
        };
        var font = new Dictionary<string, object> { ["face"] = "Cascadia Mono", ["size"] = 11 };
        var look = new Dictionary<string, object>
        {
            ["colorScheme"] = "Neo Mecha", ["font"] = font, ["cursorShape"] = "filledBox", ["padding"] = "12, 10",
        };
        var profile = new Dictionary<string, object>(look)
        {
            ["guid"] = ProfileGuid, ["name"] = "Neo Mecha", ["commandline"] = "powershell.exe -NoLogo -NoExit -Command \"" + Banner + "\"",
            ["startingDirectory"] = "%USERPROFILE%", ["tabColor"] = "#151F29", ["hidden"] = false,
        };
        if (icon != null) profile["icon"] = icon;
        var doc = new Dictionary<string, object>
        {
            ["profiles"] = new object[]
            {
                profile,
                new Dictionary<string, object>(look) { ["updates"] = PowerShellGuid },
                new Dictionary<string, object>(look) { ["updates"] = CmdGuid },
            },
            ["schemes"] = new object[] { scheme },
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// Consola de combate: titular rojo, datos del equipo en columnas, separadores y un indicador rojo en el símbolo del
    /// sistema. Va como -Command (sin archivos .ps1: no depende de la directiva de ejecución ni la cambia).
    /// Sin comillas dobles dentro, para que la línea de comandos se lea igual en todas partes.
    /// </summary>
    const string Banner =
        "$e=[char]27;$c=$e+'[38;2;240;82;104m';$r=$e+'[38;2;85;199;232m';$w=$e+'[38;2;220;231;239m';$d=$e+'[38;2;94;122;142m';$z=$e+'[0m';" +
        "$os=Get-CimInstance Win32_OperatingSystem;$cpu=(Get-CimInstance Win32_Processor|Select-Object -First 1).Name.Trim();" +
        "$up=(Get-Date)-$os.LastBootUpTime;$used=[math]::Round(($os.TotalVisibleMemorySize-$os.FreePhysicalMemory)/1MB,1);$tot=[math]::Round($os.TotalVisibleMemorySize/1MB,1);" +
        "$free=[math]::Round((Get-PSDrive C).Free/1GB);$line=$d+('─'*46)+$z;" +
        "function L($k,$v){Write-Host ('  '+$c+$k.PadRight(9)+$d+'│ '+$w+$v+$z)};" +
        "Write-Host '';Write-Host ($e+'[48;2;240;82;104m'+$e+'[38;2;11;17;24m'+' ▶ NEO MECHA '+$z+$r+' ╱╱ '+$w+'CONSOLA DE COMBATE'+$z);Write-Host $line;" +
        "L 'EQUIPO' $env:COMPUTERNAME;L 'SISTEMA' $os.Caption;L 'NÚCLEO' $cpu;" +
        "L 'MEMORIA' (''+$used+' / '+$tot+' GB');L 'DISCO C:' (''+$free+' GB libres');L 'ACTIVO' ('{0} d  {1} h  {2} min' -f $up.Days,$up.Hours,$up.Minutes);" +
        "Write-Host $line;Write-Host '';" +
        "function global:prompt{$c+'▶ '+$w+(Get-Location).Path+$r+' ╱ '+$z}";

    /// <summary>Ícono de la pestaña: el emblema del tema (casco samurái geométrico) en PNG.</summary>
    static string WriteIcon(Color accent)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(0.64, 0.64));
            new MechaIcons().PaintEmblem(dc, Design.MechaWhite, accent, true);
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(IconFile)!);
        using (var f = File.Create(IconFile)) enc.Save(f);
        return IconFile;
    }
}
