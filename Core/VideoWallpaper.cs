using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AzuraShell.Core;

/// <summary>
/// Proceso auxiliar "AzuraShell.exe --video archivo": reproduce un video en bucle detrás de los íconos del escritorio.
/// Media Foundation decodifica con la GPU y dibuja directo en una ventana hija del escritorio (sin WPF).
/// Se pausa cuando una ventana tapa la pantalla o en batería, y se cierra si la app principal se cierra.
/// </summary>
internal sealed class VideoWallpaper
{
    public const string ExitEventName = "AzuraShell.VideoExit.v1";

    readonly string _path;
    readonly bool _pauseCovered, _pauseBattery, _sound;
    readonly int _parentPid;
    Forms.NativeWindow? _win;
    MfPlayer? _player;
    bool _playing;
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1.5) };

    public VideoWallpaper(string[] args)
    {
        _path = Arg(args, "--video") ?? "";
        _parentPid = int.TryParse(Arg(args, "--padre"), out var p) ? p : 0;
        _pauseCovered = args.Contains("--pausar-tapado");
        _pauseBattery = args.Contains("--pausar-bateria");
        _sound = args.Contains("--sonido");
    }

    static string? Arg(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    public void Run(Application app)
    {
        var workerw = DesktopLayer();
        var mon = Native.PrimaryMonitor();
        Native.GetWindowRect(workerw, out var pr);

        _win = new Forms.NativeWindow();
        _win.CreateHandle(new Forms.CreateParams
        {
            Caption = "AzuraVideoWallpaper", Parent = workerw,
            Style = 0x40000000 | 0x10000000 | 0x04000000 | 0x02000000, // CHILD | VISIBLE | CLIPSIBLINGS | CLIPCHILDREN
            X = mon.Left - pr.Left, Y = mon.Top - pr.Top, Width = mon.W, Height = mon.H,
        });

        try { _player = new MfPlayer(_path, _win.Handle, mon.W, mon.H, muted: !_sound); }
        catch (Exception ex) { Log("No se pudo reproducir: " + ex.Message); Stop(app); return; }
        _player.Failed += msg => { Log(msg); app.Dispatcher.BeginInvoke(() => Stop(app)); };
        _playing = true;

        _watch.Tick += (_, _) => Watch();
        _watch.Start();

        var exitEv = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        new Thread(() => { exitEv.WaitOne(); app.Dispatcher.BeginInvoke(() => Stop(app)); }) { IsBackground = true }.Start();
        if (_parentPid > 0)
        {
            try
            {
                var parent = Process.GetProcessById(_parentPid);
                parent.EnableRaisingEvents = true;
                parent.Exited += (_, _) => app.Dispatcher.BeginInvoke(() => Stop(app));
            }
            catch { Stop(app); }
        }
    }

    void Stop(Application app)
    {
        _watch.Stop();
        _player?.Dispose();
        _player = null;
        try { _win?.DestroyHandle(); } catch { }
        app.Shutdown();
    }

    /// <summary>Pausa si hay una ventana maximizada/pantalla completa en el monitor, o si se está en batería.</summary>
    void Watch()
    {
        bool pause = _pauseBattery && Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
        if (!pause && _pauseCovered) pause = MonitorCovered();
        if (pause && _playing) { _player?.Pause(); _playing = false; }
        else if (!pause && !_playing) { _player?.Play(); _playing = true; }
    }

    static bool MonitorCovered()
    {
        var mon = Native.PrimaryMonitor();
        bool covered = false;
        Native.EnumWindows((h, lp) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
            var cls = Native.ClassName(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if ((Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0) return true;
            if (!Native.GetWindowRect(h, out var r)) return true;
            int ix = Math.Max(0, Math.Min(r.Right, mon.Right) - Math.Max(r.Left, mon.Left));
            int iy = Math.Max(0, Math.Min(r.Bottom, mon.Bottom) - Math.Max(r.Top, mon.Top));
            long area = (long)ix * iy, monArea = (long)mon.W * mon.H;
            if ((Native.IsZoomed(h) && area > monArea / 2) || area >= monArea * 97 / 100)
            {
                covered = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return covered;
    }

    /// <summary>
    /// Capa del escritorio detrás de los íconos. Funciona en Windows 10/11 clásico (WorkerW de primer nivel)
    /// y en Windows 11 24H2+ (WorkerW dentro de Progman).
    /// </summary>
    static IntPtr DesktopLayer()
    {
        var progman = Native.FindWindow("Progman", null);
        Native.SendMessageTimeoutPtr(progman, 0x052C, (IntPtr)0xD, (IntPtr)0x1, 0, 1000, out _);
        Native.SendMessageTimeoutPtr(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);

        if (Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
        {
            var inner = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (inner != IntPtr.Zero) return inner;
        }

        IntPtr worker = IntPtr.Zero;
        Native.EnumWindows((h, lp) =>
        {
            if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                worker = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
            return worker == IntPtr.Zero;
        }, IntPtr.Zero);
        return worker != IntPtr.Zero ? worker : progman;
    }

    static void Log(string msg)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "errores.log"), $"[{DateTime.Now:s}] video: {msg}\n"); } catch { }
    }
}
