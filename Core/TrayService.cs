using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Un ícono de la bandeja del sistema (área de notificación) registrado por un programa.</summary>
public sealed class TrayIcon : INotifyPropertyChanged
{
    public IntPtr HWnd { get; init; }
    public uint UID { get; init; }
    public Guid Guid { get; init; }
    public uint CallbackMessage { get; set; }
    public uint Version { get; set; }
    public bool Hidden { get; set; }

    string _tip = "";
    public string Tip { get => _tip; set { _tip = value; Changed(nameof(Tip)); } }
    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; Changed(nameof(Icon)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out TrayService.PT p);

    /// <summary>Hace llegar al programa el clic, como si se hubiera hecho sobre su ícono en la barra de Windows.</summary>
    public void Click(bool right, bool dbl = false)
    {
        if (CallbackMessage == 0) return;
        GetWindowThreadProcessId(HWnd, out uint pid);
        AllowSetForegroundWindow(pid); // para que su menú o su ventana puedan pasar al frente
        GetCursorPos(out var p);
        if (dbl) { Send(0x0203, p); return; }
        if (right)
        {
            Send(0x0204, p); Send(0x0205, p);
            if (Version >= 4) Send(0x007B /* WM_CONTEXTMENU */, p);
        }
        else
        {
            Send(0x0201, p); Send(0x0202, p);
            if (Version >= 4) Send(0x0400 /* NIN_SELECT */, p);
        }
    }

    void Send(uint mouse, TrayService.PT p)
    {
        IntPtr wp, lp;
        if (Version >= 4)
        {
            wp = (IntPtr)((p.X & 0xFFFF) | ((p.Y & 0xFFFF) << 16));
            lp = (IntPtr)(int)((mouse & 0xFFFF) | ((UID & 0xFFFF) << 16));
        }
        else { wp = (IntPtr)(int)UID; lp = (IntPtr)(int)mouse; }
        PostMessage(HWnd, CallbackMessage, wp, lp);
    }
}

/// <summary>
/// Recibe los íconos de la bandeja del sistema que registran los programas (Shell_NotifyIcon), igual que hacen
/// otras barras de tareas alternativas: Azura crea su propia ventana "Shell_TrayWnd" por encima de la del Explorador,
/// guarda cada ícono y reenvía todo al Explorador, así su bandeja sigue completa (y al cerrar Azura no se pierde nada).
/// </summary>
public sealed class TrayService : IDisposable
{
    public static TrayService? Current { get; private set; }

    /// <summary>Íconos actuales (se modifican en el hilo de la interfaz).</summary>
    public ObservableCollection<TrayIcon> Icons { get; } = new();

    [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public PT pt; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize; public uint style; public WndProcDelegate lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    delegate IntPtr WndProcDelegate(IntPtr h, uint msg, IntPtr wp, IntPtr lp);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClass(string c, IntPtr inst);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CopyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint msg, uint action, IntPtr info);

    const string ClassName = "Shell_TrayWnd";
    const uint WM_COPYDATA = 0x004A, WM_TIMER = 0x0113, WM_CLOSE = 0x0010, WM_DESTROY = 0x0002;

    readonly Dispatcher _ui;
    readonly WndProcDelegate _proc;
    readonly Thread _thread;
    IntPtr _hwnd;
    readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

    TrayService(Dispatcher ui)
    {
        _ui = ui;
        _proc = WndProc;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Azura bandeja" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
    }

    public static void Start(Dispatcher ui)
    {
        if (Current != null) return;
        try
        {
            Current = new TrayService(ui);
            if (Current._hwnd == IntPtr.Zero) { Current.Dispose(); return; }
            var c = Current;
            Task.Delay(4000).ContinueWith(_ => c.Collect());
        }
        catch (Exception ex) { Log.Error("bandeja", ex); Current = null; }
    }

    public static void Stop()
    {
        Current?.Dispose();
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(2000);
        // que los programas vuelvan a registrarse directamente con el Explorador
        LastOwnBroadcast = DateTime.Now;
        PostMessage((IntPtr)0xFFFF, _taskbarCreated, IntPtr.Zero, IntPtr.Zero);
    }

    void Loop(ManualResetEventSlim ready)
    {
        var inst = GetModuleHandle(null);
        var wc = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, hInstance = inst, lpszClassName = ClassName };
        RegisterClassEx(ref wc);
        // WS_EX_TOPMOST | WS_EX_TOOLWINDOW, WS_POPUP, sin tamaño ni visible
        _hwnd = CreateWindowEx(0x08 | 0x80, ClassName, "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        ready.Set();
        if (_hwnd == IntPtr.Zero) return;
        // si Azura corre como administrador, los programas normales igual deben poder registrar sus íconos
        ChangeWindowMessageFilterEx(_hwnd, WM_COPYDATA, 1, IntPtr.Zero);
        ChangeWindowMessageFilterEx(_hwnd, _taskbarCreated, 1, IntPtr.Zero);
        StepBack();
        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
        UnregisterClass(ClassName, inst);
    }

    /// <summary>
    /// Los programas hablan con la primera ventana "Shell_TrayWnd". La de Azura solo se pone delante un momento
    /// para recoger los íconos: el resto del tiempo va detrás, porque el Explorador no aplica las reservas de espacio
    /// de las barras (las de Azura y las de otros programas) si le llegan reenviadas.
    /// </summary>
    void StepForward() => SetWindowPos(_hwnd, (IntPtr)(-1) /* TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    void StepBack()
    {
        SetWindowPos(_hwnd, (IntPtr)(-2) /* NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        SetWindowPos(_hwnd, (IntPtr)1 /* BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    /// <summary>Momento del último aviso "TaskbarCreated" enviado por Azura (las barras de Azura lo ignoran).</summary>
    public static DateTime LastOwnBroadcast { get; private set; }
    bool _collecting;

    /// <summary>
    /// Recoge los íconos actuales: Azura se pone delante, pide a los programas que vuelvan a registrarlos
    /// y al poco vuelve detrás. Los íconos que ya no existen se quitan.
    /// </summary>
    public void Collect()
    {
        if (_hwnd == IntPtr.Zero || _collecting) return;
        _collecting = true;
        var before = Icons.ToList();
        var seen = new HashSet<TrayIcon>();
        _seen = seen;
        StepForward();
        LastOwnBroadcast = DateTime.Now;
        PostMessage((IntPtr)0xFFFF, _taskbarCreated, IntPtr.Zero, IntPtr.Zero);
        Task.Delay(2500).ContinueWith(_ =>
        {
            StepBack();
            _ui.BeginInvoke(() =>
            {
                // lo que nadie volvió a registrar ya no está
                // solo se quitan los de programas que ya se cerraron (uno lento en responder conserva su ícono)
                foreach (var i in before) if (!seen.Contains(i) && i.HWnd != IntPtr.Zero && !IsWindow(i.HWnd)) Icons.Remove(i);
                _seen = null;
                _collecting = false;
            });
        });
    }

    HashSet<TrayIcon>? _seen;

    /// <summary>La barra del Explorador (no la de Azura).</summary>
    public static IntPtr ExplorerTray()
    {
        IntPtr found = IntPtr.Zero;
        int me = Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            if (Native.ClassName(h) != ClassName) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return true;
            found = h; return false;
        }, IntPtr.Zero);
        return found;
    }

    IntPtr WndProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp)
    {
        try
        {
            if (msg == WM_COPYDATA && lp != IntPtr.Zero)
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lp);
                var explorer = ExplorerTray();
                IntPtr result = IntPtr.Zero;
                if (explorer != IntPtr.Zero)
                    SendMessageTimeout(explorer, WM_COPYDATA, wp, lp, 0, 3000, out result);
                if (cds.dwData == (IntPtr)1 && cds.cbData >= 8 + 24)
                {
                    Handle(cds.lpData, cds.cbData);
                    return (IntPtr)1;
                }
                return result; // AppBar y demás: responde el Explorador
            }

            if (msg == WM_CLOSE) { DestroyWindow(h); return IntPtr.Zero; }
            if (msg == WM_DESTROY) { _hwnd = IntPtr.Zero; PostQuitMessage(0); return IntPtr.Zero; }
        }
        catch (Exception ex) { Log.Error("bandeja", ex); }
        return DefWindowProc(h, msg, wp, lp);
    }

    // SHELLTRAYDATA: firma (4), mensaje NIM_* (4), NOTIFYICONDATA de 32 bits
    void Handle(IntPtr data, int size)
    {
        uint nim = (uint)Marshal.ReadInt32(data, 4);
        IntPtr n = data + 8;
        int avail = size - 8;
        int cb = Marshal.ReadInt32(n, 0);
        cb = Math.Min(cb, avail);
        IntPtr hwnd = new(Marshal.ReadInt32(n, 4));
        uint uid = (uint)Marshal.ReadInt32(n, 8);
        uint flags = (uint)Marshal.ReadInt32(n, 12);
        uint callback = (uint)Marshal.ReadInt32(n, 16);
        IntPtr hIcon = new(Marshal.ReadInt32(n, 20));
        bool v1 = cb <= 88; // estructura antigua: descripción de 64 caracteres
        // la descripción se lee solo dentro de lo que el mensaje trae (un mensaje corto no hace leer memoria ajena)
        int tipChars = Math.Min(v1 ? 64 : 128, Math.Max(0, (cb - 24) / 2));
        string tip = tipChars > 0 ? Marshal.PtrToStringUni(n + 24, tipChars).Split('\0')[0] : "";
        uint state = !v1 && cb >= 288 ? (uint)Marshal.ReadInt32(n, 280) : 0;
        uint stateMask = !v1 && cb >= 288 ? (uint)Marshal.ReadInt32(n, 284) : 0;
        uint version = cb >= 804 ? (uint)Marshal.ReadInt32(n, 800) : 0;
        Guid guid = Guid.Empty;
        if ((flags & 0x20) != 0 && cb >= 952)
        {
            var b = new byte[16]; Marshal.Copy(n + 936, b, 0, 16); guid = new Guid(b);
        }

        ImageSource? img = null;
        if ((flags & 0x02) != 0 && hIcon != IntPtr.Zero && nim is 0 or 1)
        {
            var copy = CopyIcon(hIcon);
            if (copy != IntPtr.Zero)
            {
                try
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(copy, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze(); img = bs;
                }
                catch { }
                finally { DestroyIcon(copy); }
            }
        }

        _ui.BeginInvoke(() =>
        {
            var it = Find(hwnd, uid, guid);
            switch (nim)
            {
                case 0: // NIM_ADD
                case 1: // NIM_MODIFY
                    if (it == null)
                    {
                        if (nim == 1 && guid == Guid.Empty && hwnd == IntPtr.Zero) return;
                        it = new TrayIcon { HWnd = hwnd, UID = uid, Guid = guid };
                        Icons.Add(it);
                    }
                    _seen?.Add(it);
                    if ((flags & 0x01) != 0) it.CallbackMessage = callback;
                    if (img != null) it.Icon = img;
                    if ((flags & 0x04) != 0) it.Tip = tip;
                    if ((flags & 0x08) != 0 && (stateMask & 1) != 0) it.Hidden = (state & 1) != 0;
                    break;
                case 2: // NIM_DELETE
                    if (it != null) Icons.Remove(it);
                    break;
                case 4: // NIM_SETVERSION
                    if (it != null) it.Version = version;
                    break;
            }
        });
    }

    TrayIcon? Find(IntPtr hwnd, uint uid, Guid guid)
    {
        foreach (var i in Icons)
        {
            if (guid != Guid.Empty ? i.Guid == guid : i.Guid == Guid.Empty && i.HWnd == hwnd && i.UID == uid) return i;
        }
        // un programa que registró con GUID puede borrar/modificar con hwnd+uID
        foreach (var i in Icons) if (i.HWnd == hwnd && i.UID == uid && hwnd != IntPtr.Zero) return i;
        return null;
    }

    /// <summary>Quita íconos de programas que se cerraron sin borrarlos.</summary>
    public void Prune()
    {
        for (int i = Icons.Count - 1; i >= 0; i--)
            if (Icons[i].HWnd != IntPtr.Zero && !IsWindow(Icons[i].HWnd)) Icons.RemoveAt(i);
    }
}

static class Log
{
    public static void Error(string where, Exception ex)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "errores.log"), $"[{DateTime.Now:s}] {where}: {ex.Message}\n"); } catch { }
    }
}
