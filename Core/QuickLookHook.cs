using System.Runtime.InteropServices;
using System.Text;

namespace AzuraShell.Core;

/// <summary>
/// Vista rápida: la barra espaciadora en la lista de archivos del Explorador abre o cierra la vista previa.
/// Solo actúa si el foco está en la lista (no al renombrar, ni en la búsqueda ni en la barra de direcciones).
/// Corre en su propio hilo; el gancho solo decide y devuelve enseguida, el trabajo va a la interfaz.
/// </summary>
internal sealed class QuickLookHook : IDisposable
{
    delegate IntPtr LowLevelProc(int code, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint msg; public IntPtr wp, lp; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int l, t, r, b; }
    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }

    public enum Cmd { Toggle, Close, Moved }

    readonly Action<Cmd, IntPtr> _on;
    readonly LowLevelProc _proc;
    Thread? _thread;
    uint _tid;
    bool _swallowUp;

    /// <summary>La vista previa está abierta (lo fija la interfaz).</summary>
    public volatile bool Open;
    public volatile bool Enabled = true;

    public QuickLookHook(Action<Cmd, IntPtr> on) { _on = on; _proc = Proc; }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            _tid = GetCurrentThreadId();
            var hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _proc, GetModuleHandle(null), 0);
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "QuickLookHook" };
        _thread.Start();
    }

    static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Ventana del Explorador en primer plano con el foco en su lista de archivos, o cero.</summary>
    static IntPtr ExplorerListFocused()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || ClassOf(fg) != "CabinetWClass") return IntPtr.Zero;
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(GetWindowThreadProcessId(fg, out _), ref info)) return IntPtr.Zero;
        if (info.hwndCaret != IntPtr.Zero) return IntPtr.Zero; // hay un cursor de texto: se está escribiendo
        return info.hwndFocus != IntPtr.Zero && ClassOf(info.hwndFocus) == "DirectUIHWND" ? fg : IntPtr.Zero;
    }

    static bool Modifiers() =>
        (GetAsyncKeyState(0x10) & 0x8000) != 0 || (GetAsyncKeyState(0x11) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x12) & 0x8000) != 0 || (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;

    IntPtr Proc(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && Enabled)
        {
            var k = Marshal.PtrToStructure<KBD>(lp);
            int msg = (int)wp;
            bool down = msg is 0x100 or 0x104, up = msg is 0x101 or 0x105;
            if (k.vk == 0x20) // espacio
            {
                if (up && _swallowUp) { _swallowUp = false; return (IntPtr)1; }
                if (down && !Modifiers())
                {
                    var ex = ExplorerListFocused();
                    if (ex != IntPtr.Zero)
                    {
                        if (!_swallowUp) ThreadPool.QueueUserWorkItem(_ => _on(Cmd.Toggle, ex)); // no repetir al mantenerla
                        _swallowUp = true;
                        return (IntPtr)1;
                    }
                }
            }
            else if (Open && down && k.vk == 0x1B) // Esc
            {
                var ex = ExplorerListFocused();
                if (ex != IntPtr.Zero) { ThreadPool.QueueUserWorkItem(_ => _on(Cmd.Close, ex)); return (IntPtr)1; }
            }
            else if (Open && up && k.vk is >= 0x21 and <= 0x28) // flechas, Inicio/Fin, RePág/AvPág: cambió la selección
            {
                var ex = ExplorerListFocused();
                if (ex != IntPtr.Zero) ThreadPool.QueueUserWorkItem(_ => _on(Cmd.Moved, ex));
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }

    public void Dispose()
    {
        if (_thread == null) return;
        PostThreadMessage(_tid, 0x0012, IntPtr.Zero, IntPtr.Zero);
        _thread = null;
    }
}

/// <summary>Selección actual de una ventana del Explorador (pestaña activa) mediante Shell.Application.</summary>
internal static class ExplorerSelection
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);

    /// <summary>Rutas seleccionadas (o la enfocada). Debe llamarse en un hilo STA (la interfaz).</summary>
    public static List<string> Get(IntPtr hwnd)
    {
        var result = new List<string>();
        object? shell = null;
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return result;
            shell = Activator.CreateInstance(t);
            dynamic windows = ((dynamic)shell!).Windows();
            var title = new StringBuilder(260);
            GetWindowText(hwnd, title, title.Capacity);
            string caption = title.ToString();
            dynamic? best = null; int bestScore = -1;
            int n = windows.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic? w = null;
                try { w = windows.Item(i); } catch { }
                if (w == null) continue;
                long h;
                try { h = (long)w.HWND; } catch { continue; }
                if (h != (long)hwnd) continue;
                // con pestañas, todas comparten la ventana: la activa es la que coincide con el título
                int score = 0;
                try { string ft = w.Document.Folder.Title; if (caption.StartsWith(ft, StringComparison.OrdinalIgnoreCase)) score = 2; } catch { }
                if (score > bestScore) { best = w; bestScore = score; }
            }
            if (best == null) return result;
            dynamic doc = best.Document;
            dynamic items = doc.SelectedItems();
            int c = items.Count;
            for (int i = 0; i < c && i < 200; i++) { string p = items.Item(i).Path; if (!string.IsNullOrEmpty(p)) result.Add(p); }
            if (result.Count == 0)
            {
                try { string p = doc.FocusedItem.Path; if (!string.IsNullOrEmpty(p)) result.Add(p); } catch { }
            }
        }
        catch (Exception ex) { App.Log(ex); }
        finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
        return result;
    }
}
