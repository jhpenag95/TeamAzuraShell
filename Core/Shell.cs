using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AzuraShell.Core;

/// <summary>Funciones del shell de Windows: íconos en alta resolución, AppUserModelID, accesos directos, ventanas y barra de tareas.</summary>
internal static class Shell
{
    // ================================================================ íconos
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ícono de un archivo, acceso directo o "shell:AppsFolder\AUMID", con transparencia.</summary>
    public static ImageSource? Icon(string parsingName, int size = 96)
    {
        string key = parsingName + "|" + size;
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        ImageSource? result = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var obj) == 0)
            {
                var f = (IShellItemImageFactory)obj;
                if (f.GetImage(new SIZE { cx = size, cy = size }, 0x1 | 0x4 /* BIGGERSIZEOK | ICONONLY */, out var hbm) == 0 && hbm != IntPtr.Zero)
                {
                    result = FromHBitmap(hbm);
                    DeleteObject(hbm);
                }
                Marshal.ReleaseComObject(obj);
            }
        }
        catch { }
        IconCache[key] = result;
        return result;
    }

    /// <summary>Miniatura real del archivo (vista previa de documentos, videos, fotos) o su ícono grande si no tiene.</summary>
    public static BitmapSource? Thumbnail(string path, int size)
    {
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var obj) != 0) return null;
            try
            {
                var f = (IShellItemImageFactory)obj;
                if (f.GetImage(new SIZE { cx = size, cy = size }, 0x1 /* BIGGERSIZEOK */, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
                try { return FromHBitmap(hbm); } finally { DeleteObject(hbm); }
            }
            finally { Marshal.ReleaseComObject(obj); }
        }
        catch { return null; }
    }

    static BitmapSource? FromHBitmap(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32) return null;
        int h = Math.Abs(bm.bmHeight), stride = bm.bmWidthBytes;
        var buf = new byte[stride * h];
        Marshal.Copy(bm.bmBits, buf, 0, buf.Length);
        if (bm.bmHeight > 0) // DIB de abajo hacia arriba: invertir filas
        {
            var flipped = new byte[buf.Length];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(buf, y * stride, flipped, (h - 1 - y) * stride, stride);
            buf = flipped;
        }
        var src = BitmapSource.Create(bm.bmWidth, h, 96, 96, PixelFormats.Pbgra32, null, buf, stride);
        src.Freeze();
        return src;
    }

    // ================================================================ propiedades (AUMID, destino de accesos directos)
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint c);
        void GetAt(uint i, out PROPERTYKEY k);
        void GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
        void SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    static PROPERTYKEY PKEY_AUMID = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
    static PROPERTYKEY PKEY_LinkTarget = new() { fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), pid = 2 };
    static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        try
        {
            store.GetValue(ref key, out var pv);
            string? s = pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p) : null;
            PropVariantClear(ref pv);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch { return null; }
    }

    public static string? WindowAumid(IntPtr hwnd)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return null;
        try { return ReadString(store, PKEY_AUMID); }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>(AUMID, ruta destino) de un acceso directo .lnk.</summary>
    /// <remarks>
    /// Se lee el .lnk directamente (IShellLink): no toca el archivo destino ni carga manejadores de propiedades,
    /// que pueden tardar segundos o bloquearse con discos de red o desconectados.
    /// </remarks>
    public static (string? Aumid, string? Target) LinkInfo(string lnk)
    {
        object? link = null;
        try
        {
            link = new CShellLink();
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0 /* STGM_READ */);
            var sb = new System.Text.StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string? target = sb.Length > 0 ? Environment.ExpandEnvironmentVariables(sb.ToString()) : null;
            string? aumid = link is IPropertyStore ps ? ReadString(ps, PKEY_AUMID) : null;
            return (aumid, target);
        }
        catch { return (null, null); }
        finally { if (link != null) Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class CShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr findData, uint flags);
    }

    // ================================================================ lanzar y activar
    public static void Launch(string target)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(target) ?? "" });
        }
        catch { }
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool altTab);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr h);

    /// <summary>Restaura (si está minimizada) y trae al frente con el foco una ventana real.</summary>
    public static void Activate(IntPtr h)
    {
        if (!Native.IsWindow(h)) return;
        // minimizada: sale de su ícono con la animación del tema y se trae al frente al terminar
        if (Native.IsIconic(h) && UI.WindowAnimations.Current?.Restore(h, () => Focus(h)) == true) return;
        if (Native.IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
        Focus(h);
    }

    /// <summary>
    /// Trae la ventana al frente respetando las reglas de Windows: el clic en el dock es la última entrada del
    /// usuario y pertenece a Azura, así que SetForegroundWindow suele bastar. Si Windows lo niega (bloqueo de primer
    /// plano), se prueba con un toque de Alt y, como último recurso, compartiendo la cola de entrada con la ventana
    /// actual. Si la app tiene un cuadro de diálogo abierto, el foco va a ese cuadro (como la barra de tareas).
    /// </summary>
    static void Focus(IntPtr h)
    {
        if (!Native.IsWindow(h)) return;
        var popup = GetLastActivePopup(h);
        var target = popup != IntPtr.Zero && Native.IsWindowVisible(popup) ? popup : h;
        bool Done() => TaskTracker.RootOwner(Native.GetForegroundWindow()) == TaskTracker.RootOwner(h);
        if (Done()) return;
        if (SetForegroundWindow(target) && Done()) return;
        // toque de Alt: Windows lo cuenta como entrada y levanta el bloqueo
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        keybd_event(0x12, 0, 2, UIntPtr.Zero);
        if (SetForegroundWindow(target) && Done()) return;
        var fgThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { BringWindowToTop(target); SetForegroundWindow(target); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
        if (!Done()) SwitchToThisWindow(target, true);
    }

    /// <summary>Minimiza una ventana real (con la animación del tema si se puede) y comprueba que se minimizó.</summary>
    public static void Minimize(IntPtr h)
    {
        if (!Native.IsWindow(h) || Native.IsIconic(h)) return;
        if (UI.WindowAnimations.Current?.Minimize(h) == true) return; // la animación comprueba el resultado al terminar
        ShowWindow(h, 6 /* SW_MINIMIZE */);
    }

    /// <summary>
    /// La animación pide minimizar con el mismo mensaje que el botón de la ventana, para que la app lo gestione.
    /// Si la app no obedece (está colgada, o corre como administrador y Windows bloquea el mensaje), se minimiza
    /// directamente: nunca queda la animación hecha y la ventana sin minimizar.
    /// </summary>
    public static void EnsureMinimized(IntPtr h)
    {
        if (!Native.IsWindow(h) || Native.IsIconic(h)) return;
        ShowWindow(h, 6 /* SW_MINIMIZE */);
    }
    public static void Close(IntPtr h) => PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Envía una combinación con la tecla Windows (p. ej. 'A' = configuración rápida, 'N' = notificaciones).</summary>
    public static void WinKey(byte? key = null)
    {
        var mark = (UIntPtr)(ulong)WinKeyHook.Magic;
        keybd_event(0x5B, 0, 0, mark);
        if (key is byte k) { keybd_event(k, 0, 0, mark); keybd_event(k, 0, 2, mark); }
        keybd_event(0x5B, 0, 2, mark);
    }

    // ================================================================ barra de tareas de Windows
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public Native.RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

    public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    public const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;

    const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    /// <summary>"Mostrar la barra de tareas en todas las pantallas": 1/0, o -1 si nunca se cambió (Windows la muestra).</summary>
    public static int GetMultiMonitorTaskbar()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AdvancedKey);
        return k?.GetValue("MMTaskbarEnabled") is int v ? v : -1;
    }

    /// <summary>Cambia esa opción (-1 = volver al valor de fábrica) y avisa al Explorador para que se aplique ya.</summary>
    public static void SetMultiMonitorTaskbar(int value)
    {
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AdvancedKey))
        {
            if (value < 0) k.DeleteValue("MMTaskbarEnabled", false);
            else k.SetValue("MMTaskbarEnabled", value, Microsoft.Win32.RegistryValueKind.DWord);
        }
        Native.BroadcastSettingChange("TraySettings");
    }

    public static List<IntPtr> TaskbarWindows() => Taskbars().ToList();
    public static void HideWindow(IntPtr h) => ShowWindow(h, 0 /* SW_HIDE */);

    static IEnumerable<IntPtr> Taskbars()
    {
        var main = TrayService.ExplorerTray();
        if (main != IntPtr.Zero) yield return main;
        var list = new List<IntPtr>();
        Native.EnumWindows((h, lp) => { if (Native.ClassName(h) == "Shell_SecondaryTrayWnd") list.Add(h); return true; }, IntPtr.Zero);
        foreach (var h in list) yield return h;
    }

    public static int GetTaskbarState()
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = TrayService.ExplorerTray() };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
    }

    static void SetTaskbarState(int state)
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = TrayService.ExplorerTray(), lParam = (IntPtr)state };
        SHAppBarMessage(ABM_SETSTATE, ref abd);
    }

    /// <summary>
    /// Oculta la barra de Windows (en auto-ocultar para que no reserve espacio). Windows 11 la vuelve a mostrar
    /// cuando el cursor toca el borde inferior aunque esté oculta; con una región vacía, aunque se muestre no se ve
    /// ni recibe clics. Es reversible: ShowTaskbar (y el guardián, que pasa por ella) le devuelve su forma.
    /// </summary>
    public static void HideTaskbar()
    {
        if ((GetTaskbarState() & ABS_AUTOHIDE) == 0) SetTaskbarState(ABS_AUTOHIDE | ABS_ALWAYSONTOP);
        foreach (var h in Taskbars()) { Invisible(h, true); ShowWindow(h, 0 /* SW_HIDE */); }
    }

    public static void ShowTaskbar(int previousState)
    {
        SetTaskbarState(previousState);
        foreach (var h in Taskbars()) { Invisible(h, false); ShowWindow(h, 5 /* SW_SHOW */); }
    }

    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);

    /// <summary>Región vacía (invisible y sin clics) o la forma normal de la ventana.</summary>
    static void Invisible(IntPtr h, bool on)
    {
        if (h == IntPtr.Zero) return;
        if (!on) { SetWindowRgn(h, IntPtr.Zero, true); return; }
        var rgn = CreateRectRgn(0, 0, 0, 0);
        if (SetWindowRgn(h, rgn, true) == 0) DeleteObject(rgn); // si se aplicó, la región pasa a ser del sistema
    }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }

    /// <summary>
    /// Abre el panel de íconos ocultos de la bandeja sin mostrar la barra de Windows
    /// (Win+B lleva el foco a la bandeja y Enter abre el panel) y lo coloca junto al botón pulsado.
    /// </summary>
    public static void OpenTrayOverflow(bool below)
    {
        GetCursorPos(out var anchor); // solo se lee la posición del puntero
        System.Threading.Tasks.Task.Run(() =>
        {
            var ov = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            if (ov != IntPtr.Zero && IsWindowVisible(ov)) { keybd_event(0x1B, 0, 0, UIntPtr.Zero); keybd_event(0x1B, 0, 2, UIntPtr.Zero); return; } // segundo clic: cerrar
            WinKey((byte)'B');
            System.Threading.Thread.Sleep(150);
            keybd_event(0x0D, 0, 0, UIntPtr.Zero);
            keybd_event(0x0D, 0, 2, UIntPtr.Zero);
            for (int i = 0; i < 40; i++)
            {
                System.Threading.Thread.Sleep(25);
                ov = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
                if (ov == IntPtr.Zero || !IsWindowVisible(ov)) continue;
                if (!GetWindowRect(ov, out var r)) return;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                GetMonitorInfo(MonitorFromPoint(anchor, 2), ref mi);
                var m = mi.rcMonitor;
                int x = Math.Clamp(anchor.X - w / 2, m.Left + 8, m.Right - w - 8);
                int y = below ? anchor.Y + 22 : anchor.Y - h - 34;
                y = Math.Clamp(y, m.Top + 8, m.Bottom - h - 8);
                SetWindowPos(ov, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010 /* NOSIZE|NOZORDER|NOACTIVATE */);
                return;
            }
        });
    }

    /// <summary>Muestra momentáneamente la barra de Windows (para llegar a la bandeja del sistema).</summary>
    public static void PeekTaskbar()
    {
        var tray = TrayService.ExplorerTray();
        Invisible(tray, false);
        ShowWindow(tray, 5);
        Activate(tray);
    }

    public static bool TaskbarIsForeground()
    {
        var fg = Native.GetForegroundWindow();
        var cls = Native.ClassName(fg);
        return cls is "Shell_TrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "Xaml_WindowedPopupClass";
    }

    public static void ReHideTaskbar()
    {
        foreach (var h in Taskbars()) { Invisible(h, true); ShowWindow(h, 0); }
    }
}
