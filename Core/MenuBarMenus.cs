using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AzuraShell.Core;

/// <summary>Una opción de un menú de la barra superior ("-" = separador).</summary>
internal sealed record MenuEntry(string Text, Action? Run = null, string? Shortcut = null, bool Enabled = true, bool Checked = false, Func<List<MenuEntry>>? Sub = null)
{
    public bool IsSeparator => Text == "-";
    public static MenuEntry Sep => new("-");
}

/// <summary>Un menú de la barra (título + opciones, que se leen al abrirlo).</summary>
internal sealed record MenuBarMenu(string Title, Func<List<MenuEntry>> Items);

/// <summary>
/// Menús de la barra superior estilo Mac para la app activa:
/// - si la app tiene menú clásico de Windows (Win32), se reflejan sus menús reales y se ejecutan sus órdenes (WM_COMMAND);
/// - si no, menús comunes (Archivo, Edición, Visualización, Ventana, Ayuda) que envían los atajos de teclado estándar;
/// - el Explorador suma un menú "Ir" con las carpetas habituales.
/// </summary>
internal static class MenuBarMenus
{
    // ---------------------------------------------------------------- Win32
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MENUITEMINFO
    {
        public int cbSize; public uint fMask, fType, fState, wID; public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData;
        public IntPtr dwTypeData; public uint cch; public IntPtr hbmpItem;
    }
    const uint MIIM_STATE = 0x1, MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_STRING = 0x40, MIIM_FTYPE = 0x100;
    const uint MFT_SEPARATOR = 0x800, MFS_DISABLED = 0x3, MFS_CHECKED = 0x8, MFT_OWNERDRAW = 0x100;

    [DllImport("user32.dll")] static extern IntPtr GetMenu(IntPtr h);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMenuItemInfoW(IntPtr m, uint item, bool byPos, ref MENUITEMINFO mii);
    [DllImport("user32.dll")] static extern bool IsMenu(IntPtr m);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    const uint WM_COMMAND = 0x0111, WM_INITMENUPOPUP = 0x0117, WM_SYSCOMMAND = 0x0112;

    /// <summary>Menús para la ventana activa (nunca null; vacío si no hay ventana).</summary>
    public static List<MenuBarMenu> For(IntPtr h, string? exePath)
    {
        if (h == IntPtr.Zero) return Desktop();
        var win32 = ReadWin32(h);
        if (win32 != null && win32.Count > 0) return win32;
        var file = Path.GetFileName(exePath ?? "").ToLowerInvariant();
        var list = new List<MenuBarMenu> { File(h, file), Edit(h), View(h) };
        if (file == "explorer.exe") list.Add(Go(h));
        list.Add(WindowMenu(h));
        list.Add(Help(h));
        return list;
    }

    static List<MenuBarMenu>? ReadWin32(IntPtr h)
    {
        try
        {
            var menu = GetMenu(h);
            if (menu == IntPtr.Zero || !IsMenu(menu)) return null;
            int n = GetMenuItemCount(menu);
            if (n <= 0 || n > 20) return null;
            var list = new List<MenuBarMenu>();
            for (int i = 0; i < n; i++)
            {
                var (text, _, sub, type, _) = ItemInfo(menu, (uint)i);
                if (sub == IntPtr.Zero || (type & MFT_SEPARATOR) != 0 || string.IsNullOrWhiteSpace(text)) continue;
                int pos = i;
                var hsub = sub;
                list.Add(new MenuBarMenu(Clean(text).Label, () => ReadSub(h, hsub, pos, 0)));
            }
            return list;
        }
        catch { return null; }
    }

    static (string Text, uint Id, IntPtr Sub, uint Type, uint State) ItemInfo(IntPtr menu, uint pos)
    {
        var mii = new MENUITEMINFO { cbSize = Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING };
        if (!GetMenuItemInfoW(menu, pos, true, ref mii)) return ("", 0, IntPtr.Zero, 0, 0);
        string text = "";
        if (mii.cch > 0)
        {
            var buf = Marshal.AllocHGlobal((int)(mii.cch + 1) * 2);
            try
            {
                mii.dwTypeData = buf; mii.cch++;
                mii.fMask = MIIM_STRING;
                if (GetMenuItemInfoW(menu, pos, true, ref mii)) text = Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return (text, mii.wID, mii.hSubMenu, mii.fType, mii.fState);
    }

    static List<MenuEntry> ReadSub(IntPtr h, IntPtr menu, int pos, int depth)
    {
        var list = new List<MenuEntry>();
        if (!IsMenu(menu)) return list;
        // la app actualiza estados y listas (recientes, marcas) al abrir el menú, igual que con su propia barra
        SendMessageTimeout(h, WM_INITMENUPOPUP, menu, (IntPtr)pos, 0x2 /* ABORTIFHUNG */, 300, out _);
        int n = Math.Min(GetMenuItemCount(menu), 60);
        for (int i = 0; i < n; i++)
        {
            var (text, id, sub, type, state) = ItemInfo(menu, (uint)i);
            if ((type & MFT_SEPARATOR) != 0) { if (list.Count > 0 && !list[^1].IsSeparator) list.Add(MenuEntry.Sep); continue; }
            if (string.IsNullOrWhiteSpace(text)) continue; // ítems dibujados por la app (sin texto)
            var (label, shortcut) = Clean(text);
            bool enabled = (state & MFS_DISABLED) == 0, check = (state & MFS_CHECKED) != 0;
            if (sub != IntPtr.Zero)
            {
                if (depth >= 3) continue;
                int p = i;
                var hs = sub;
                list.Add(new MenuEntry(label, null, null, enabled, false, () => ReadSub(h, hs, p, depth + 1)));
            }
            else
            {
                uint cmd = id;
                list.Add(new MenuEntry(label, () => { SetForegroundWindow(h); PostMessage(h, WM_COMMAND, (IntPtr)(cmd & 0xFFFF), IntPtr.Zero); }, shortcut, enabled, check));
            }
        }
        if (list.Count > 0 && list[^1].IsSeparator) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>"&amp;Guardar\tCtrl+G" → ("Guardar", "Ctrl+G").</summary>
    static (string Label, string? Shortcut) Clean(string raw)
    {
        var parts = raw.Split('\t', 2);
        var sb = new StringBuilder();
        var s = parts[0];
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '&') { if (i + 1 < s.Length && s[i + 1] == '&') { sb.Append('&'); i++; } continue; }
            sb.Append(s[i]);
        }
        return (sb.ToString().Trim(), parts.Length > 1 ? parts[1].Trim() : null);
    }

    // ---------------------------------------------------------------- menús comunes (atajos estándar)
    const byte CTRL = 0x11, SHIFT = 0x10, ALT = 0x12;

    /// <summary>Lleva la ventana al frente y envía un atajo de teclado.</summary>
    public static void Keys(IntPtr h, params byte[] combo)
    {
        if (h != IntPtr.Zero) SetForegroundWindow(h);
        Task.Run(async () =>
        {
            await Task.Delay(90); // que el menú termine de cerrarse y la app tenga el foco
            foreach (var k in combo) keybd_event(k, 0, IsExtended(k) ? 1u : 0u, UIntPtr.Zero);
            for (int i = combo.Length - 1; i >= 0; i--) keybd_event(combo[i], 0, (IsExtended(combo[i]) ? 1u : 0u) | 2u /* KEYUP */, UIntPtr.Zero);
        });
    }

    static bool IsExtended(byte vk) => vk is 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x21 or 0x22 or 0x23 or 0x24;

    static MenuEntry K(IntPtr h, string text, string shortcut, params byte[] combo) => new(text, () => Keys(h, combo), shortcut);

    static MenuBarMenu File(IntPtr h, string exe) => new("Archivo", () =>
    {
        var l = new List<MenuEntry> { K(h, "Nueva ventana", "Ctrl+N", CTRL, (byte)'N') };
        if (exe == "explorer.exe") { l.Add(K(h, "Nueva pestaña", "Ctrl+T", CTRL, (byte)'T')); l.Add(K(h, "Nueva carpeta", "Ctrl+Mayús+N", CTRL, SHIFT, (byte)'N')); }
        else { l.Add(K(h, "Nueva pestaña", "Ctrl+T", CTRL, (byte)'T')); l.Add(K(h, "Abrir…", "Ctrl+O", CTRL, (byte)'O')); }
        l.Add(MenuEntry.Sep);
        if (exe != "explorer.exe")
        {
            l.Add(K(h, "Guardar", "Ctrl+S", CTRL, (byte)'S'));
            l.Add(K(h, "Guardar como…", "Ctrl+Mayús+S", CTRL, SHIFT, (byte)'S'));
            l.Add(MenuEntry.Sep);
            l.Add(K(h, "Imprimir…", "Ctrl+P", CTRL, (byte)'P'));
            l.Add(MenuEntry.Sep);
        }
        l.Add(K(h, "Cerrar pestaña", "Ctrl+W", CTRL, (byte)'W'));
        l.Add(new MenuEntry("Cerrar ventana", () => Shell.Close(h), "Alt+F4"));
        return l;
    });

    static MenuBarMenu Edit(IntPtr h) => new("Edición", () => new List<MenuEntry>
    {
        K(h, "Deshacer", "Ctrl+Z", CTRL, (byte)'Z'),
        K(h, "Rehacer", "Ctrl+Y", CTRL, (byte)'Y'),
        MenuEntry.Sep,
        K(h, "Cortar", "Ctrl+X", CTRL, (byte)'X'),
        K(h, "Copiar", "Ctrl+C", CTRL, (byte)'C'),
        K(h, "Pegar", "Ctrl+V", CTRL, (byte)'V'),
        K(h, "Seleccionar todo", "Ctrl+A", CTRL, (byte)'A'),
        MenuEntry.Sep,
        K(h, "Buscar…", "Ctrl+F", CTRL, (byte)'F'),
        MenuEntry.Sep,
        new("Emoji y símbolos", () => Keys(h, 0x5B /* WIN */, 0xBE /* . */), "Win+."),
    });

    static MenuBarMenu View(IntPtr h) => new("Visualización", () => new List<MenuEntry>
    {
        K(h, "Ampliar", "Ctrl++", CTRL, 0xBB),
        K(h, "Reducir", "Ctrl+−", CTRL, 0xBD),
        K(h, "Tamaño real", "Ctrl+0", CTRL, (byte)'0'),
        MenuEntry.Sep,
        K(h, "Actualizar", "F5", 0x74),
        K(h, "Pantalla completa", "F11", 0x7A),
    });

    static MenuBarMenu Go(IntPtr h) => new("Ir", () =>
    {
        MenuEntry Folder(string name, string path) => new(name, () => Shell.Launch(path));
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new List<MenuEntry>
        {
            K(h, "Atrás", "Alt+←", ALT, 0x25),
            K(h, "Adelante", "Alt+→", ALT, 0x27),
            K(h, "Carpeta superior", "Alt+↑", ALT, 0x26),
            MenuEntry.Sep,
            Folder("Escritorio", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            Folder("Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            Folder("Descargas", Path.Combine(user, "Downloads")),
            Folder("Imágenes", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            Folder("Carpeta personal", user),
            Folder("Este equipo", "shell:MyComputerFolder"),
            Folder("Red", "shell:NetworkPlacesFolder"),
            Folder("Papelera", "shell:RecycleBinFolder"),
            MenuEntry.Sep,
            K(h, "Ir a la carpeta…", "Ctrl+L", CTRL, (byte)'L'),
        };
    });

    static MenuBarMenu WindowMenu(IntPtr h) => new("Ventana", () => new List<MenuEntry>
    {
        new("Minimizar", () => { if (UI.WindowAnimations.Current?.Minimize(h) != true) PostMessage(h, WM_SYSCOMMAND, (IntPtr)0xF020, IntPtr.Zero); }, "Win+↓"),
        new(Native.IsZoomed(h) ? "Restaurar tamaño" : "Zoom", () => PostMessage(h, WM_SYSCOMMAND, (IntPtr)(Native.IsZoomed(h) ? 0xF120 : 0xF030), IntPtr.Zero), "Win+↑"),
        MenuEntry.Sep,
        new("Mover a la izquierda", () => Keys(h, 0x5B, 0x25), "Win+←"),
        new("Mover a la derecha", () => Keys(h, 0x5B, 0x27), "Win+→"),
        new("Diseños de ventana", () => Keys(h, 0x5B, (byte)'Z'), "Win+Z"),
        MenuEntry.Sep,
        new("Todas las ventanas", () => Keys(IntPtr.Zero, 0x5B, 0x09), "Win+Tab"),
        new("Mostrar el escritorio", () => Keys(IntPtr.Zero, 0x5B, (byte)'D'), "Win+D"),
    });

    static MenuBarMenu Help(IntPtr h) => new("Ayuda", () => new List<MenuEntry>
    {
        K(h, "Ayuda de la app", "F1", 0x70),
        new("Obtener ayuda de Windows", () => Shell.Launch("ms-contact-support:")),
        new("Atajos de teclado de Windows", () => Shell.Launch("https://support.microsoft.com/es-es/windows/métodos-abreviados-de-teclado-de-windows-dcc61a57-8ff0-cffe-9796-cb9706c75eec")),
    });

    static List<MenuBarMenu> Desktop() => new()
    {
        new("Archivo", () => new List<MenuEntry>
        {
            new("Nueva ventana del Explorador", () => Shell.Launch("explorer.exe"), "Win+E"),
            new("Nueva carpeta en el escritorio", () => { try { var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Nueva carpeta"); var p = d; int i = 2; while (Directory.Exists(p)) p = $"{d} ({i++})"; Directory.CreateDirectory(p); } catch { } }),
        }),
        new("Visualización", () => new List<MenuEntry>
        {
            new("Mostrar el escritorio", () => Keys(IntPtr.Zero, 0x5B, (byte)'D'), "Win+D"),
            new("Todas las ventanas", () => Keys(IntPtr.Zero, 0x5B, 0x09), "Win+Tab"),
        }),
        new("Ir", () =>
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            MenuEntry Folder(string name, string path) => new(name, () => Shell.Launch(path));
            return new List<MenuEntry>
            {
                Folder("Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                Folder("Descargas", Path.Combine(user, "Downloads")),
                Folder("Imágenes", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                Folder("Carpeta personal", user),
                Folder("Este equipo", "shell:MyComputerFolder"),
            };
        }),
        new("Ayuda", () => new List<MenuEntry> { new("Obtener ayuda de Windows", () => Shell.Launch("ms-contact-support:")) }),
    };
}
