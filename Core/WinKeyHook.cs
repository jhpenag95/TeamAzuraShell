using System.Runtime.InteropServices;

namespace AzuraShell.Core;

/// <summary>
/// Detecta un "toque" solo de la tecla Windows (sin combinar con otra) y lo usa para abrir el Inicio de Azura.
/// Las combinaciones (Win+E, Win+D, Win+L…) siguen funcionando igual. Corre en su propio hilo para que el
/// gancho de teclado nunca se retrase aunque la interfaz esté ocupada.
/// </summary>
internal sealed class WinKeyHook : IDisposable
{
    delegate IntPtr LowLevelProc(int code, IntPtr wp, IntPtr lp);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint msg; public IntPtr wp, lp; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_DUMMY = 0xE8; // 0xE8 = tecla sin asignar
    const uint KEYUP = 2;
    /// <summary>Marca de las teclas que simula la propia app (para no reaccionar a ellas).</summary>
    public static readonly IntPtr Magic = (IntPtr)0x415A5552;

    readonly Action _onTap;
    readonly LowLevelProc _proc;
    Thread? _thread;
    uint _tid;
    bool _winDown, _combo;

    /// <summary>Si es falso, la tecla Windows funciona como siempre (abre el Inicio de Windows).</summary>
    public volatile bool Enabled = true;

    public WinKeyHook(Action onTap)
    {
        _onTap = onTap;
        _proc = Proc;
    }



    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(() =>
        {
            _tid = GetCurrentThreadId();
            var hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _proc, GetModuleHandle(null), 0);
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "WinKeyHook" };
        _thread.Start();
    }

    IntPtr Proc(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBD>(lp);
            int msg = (int)wp;
            bool down = msg is 0x100 or 0x104, up = msg is 0x101 or 0x105;
            if (k.extra != Magic)
            {
                if (k.vk is VK_LWIN or VK_RWIN)
                {
                    if (down && !_winDown) { _winDown = true; _combo = false; }
                    else if (up)
                    {
                        bool tap = _winDown && !_combo;
                        _winDown = false;
                        if (tap && Enabled)
                        {
                            // Windows abre su Inicio al soltar Win "solo". Se inserta una tecla neutra para que
                            // lo tome como combinación, y se suelta Win de forma simulada.
                            SendKeys((VK_DUMMY, 0), (VK_DUMMY, KEYUP), (k.vk, KEYUP));
                            ThreadPool.QueueUserWorkItem(_ => _onTap());
                            return (IntPtr)1;
                        }
                    }
                }
                else if (down && _winDown) _combo = true;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }

    static void SendKeys(params (uint vk, uint flags)[] keys)
    {
        var arr = keys.Select(k => new INPUT { type = 1, ki = new KEYBDINPUT { vk = (ushort)k.vk, flags = k.flags, extra = Magic } }).ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (_thread == null) return;
        PostThreadMessage(_tid, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _thread = null;
    }
}
