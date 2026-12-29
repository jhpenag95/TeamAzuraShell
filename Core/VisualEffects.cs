using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>Un efecto visual de Windows (los mismos del cuadro "Opciones de rendimiento").</summary>
internal sealed record VisualEffect(string Id, string Glyph, string Title, string Description, bool Heavy, Func<bool> Get, Action<bool> Set);

internal enum FxPreset { MejorApariencia, Equilibrado, Rendimiento, Personalizado }

/// <summary>
/// Lee y cambia los efectos visuales sin el cuadro clásico de Windows. Usa SystemParametersInfo
/// (aplica al instante y se guarda en el perfil) y las claves del Explorador para miniaturas y selección.
/// </summary>
internal static class VisualEffects
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint uiParam, IntPtr pv, uint winIni);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint uiParam, ref int pv, uint winIni);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint uiParam, ref ANIMATIONINFO pv, uint winIni);
    [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }

    const uint SAVE = 0x01 | 0x02; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE

    /// <summary>Efecto que se lee con un GET y se escribe con SET pasando el valor en pvParam.</summary>
    static (Func<bool>, Action<bool>) Spi(uint get, uint set) => (
        () => { int v = 0; SystemParametersInfo(get, 0, ref v, 0); return v != 0; },
        on => SystemParametersInfo(set, 0, (IntPtr)(on ? 1 : 0), SAVE));

    /// <summary>Efecto que se escribe pasando el valor en uiParam.</summary>
    static (Func<bool>, Action<bool>) SpiUi(uint get, uint set) => (
        () => { int v = 0; SystemParametersInfo(get, 0, ref v, 0); return v != 0; },
        on => SystemParametersInfo(set, on ? 1u : 0u, IntPtr.Zero, SAVE));

    const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    static (Func<bool>, Action<bool>) Reg(string name, bool inverted)
    {
        return (
            () =>
            {
                using var k = Registry.CurrentUser.OpenSubKey(Adv);
                int v = k?.GetValue(name) as int? ?? (inverted ? 0 : 1);
                return inverted ? v == 0 : v != 0;
            },
            on =>
            {
                using var k = Registry.CurrentUser.CreateSubKey(Adv);
                k.SetValue(name, (inverted ? !on : on) ? 1 : 0, RegistryValueKind.DWord);
                Native.BroadcastSettingChange("ShellState");
            });
    }

    static VisualEffect Make(string id, string glyph, string title, string desc, bool heavy, (Func<bool> get, Action<bool> set) gs) =>
        new(id, glyph, title, desc, heavy, gs.get, gs.set);

    public static readonly VisualEffect[] All =
    {
        Make("anim", "\uE740", "Animar ventanas al minimizar y maximizar", "Las ventanas se encogen hacia el dock y crecen al abrirse.", false,
            (() => { var a = new ANIMATIONINFO { cbSize = 8 }; SystemParametersInfo(0x0048, 8, ref a, 0); return a.iMinAnimate != 0; },
             on => { var a = new ANIMATIONINFO { cbSize = 8, iMinAnimate = on ? 1 : 0 }; SystemParametersInfo(0x0049, 8, ref a, SAVE); })),
        Make("client", "\uE8B9", "Animaciones dentro de las ventanas", "Transiciones suaves en botones, pestañas y controles.", false, Spi(0x1042, 0x1043)),
        Make("drag", "\uE7C2", "Mostrar el contenido al arrastrar", "La ventana se ve completa mientras la mueves, no solo un marco.", false, SpiUi(0x0026, 0x0025)),
        Make("shadow", "\uE81E", "Sombras bajo las ventanas", "Da profundidad y separa las ventanas del fondo.", false, Spi(0x1024, 0x1025)),
        Make("cursor", "\uE8B0", "Sombra bajo el puntero", "El cursor flota ligeramente sobre la pantalla.", false, Spi(0x101A, 0x101B)),
        Make("menu", "\uE700", "Menús con desvanecimiento", "Menús y listas desplegables aparecen con una transición.", false, Spi(0x1002, 0x1003)),
        Make("tip", "\uE946", "Información sobre herramientas animada", "Los recuadros de ayuda aparecen suavemente.", false, Spi(0x1016, 0x1017)),
        Make("fade", "\uE73A", "Desvanecer la selección de menús", "El elemento elegido se desvanece al cerrar el menú.", false, Spi(0x1014, 0x1015)),
        Make("combo", "\uE70D", "Listas desplegables que se deslizan", "Las listas se abren con un deslizamiento.", false, Spi(0x1004, 0x1005)),
        Make("scroll", "\uE8CB", "Desplazamiento suave en listas", "Las listas se mueven con suavidad en lugar de a saltos.", false, Spi(0x1006, 0x1007)),
        Make("thumbs", "\uE91B", "Miniaturas en lugar de íconos", "El Explorador muestra vistas previas de fotos y videos.", true, Reg("IconsOnly", inverted: true)),
        Make("select", "\uE8B3", "Rectángulo de selección translúcido", "Al seleccionar archivos con el mouse se ve un vidrio azul.", false, Reg("ListviewAlphaSelect", inverted: false)),
        Make("font", "\uE8D2", "Suavizar el texto (ClearType)", "Letras nítidas y sin dientes. Recomendado siempre.", false, SpiUi(0x004A, 0x004B)),
    };

    /// <summary>Qué efectos se encienden en cada perfil (el texto suavizado siempre queda activo).</summary>
    public static bool InPreset(VisualEffect fx, FxPreset p) => p switch
    {
        FxPreset.MejorApariencia => true,
        FxPreset.Equilibrado => fx.Id is not ("tip" or "fade" or "combo" or "cursor"),
        FxPreset.Rendimiento => fx.Id is "font" or "thumbs" or "drag",
        _ => fx.Get(),
    };

    public static void ApplyPreset(FxPreset p)
    {
        foreach (var fx in All)
        {
            bool want = InPreset(fx, p);
            if (fx.Get() != want) fx.Set(want);
        }
        SaveMode();
    }

    public static void ApplyCustom(IReadOnlyDictionary<string, bool> state)
    {
        foreach (var fx in All)
            if (state.TryGetValue(fx.Id, out var on) && fx.Get() != on) fx.Set(on);
        SaveMode();
    }

    /// <summary>Qué perfil coincide con el estado actual.</summary>
    public static FxPreset Current()
    {
        var state = All.ToDictionary(f => f.Id, f => f.Get());
        foreach (var p in new[] { FxPreset.MejorApariencia, FxPreset.Equilibrado, FxPreset.Rendimiento })
            if (All.All(f => state[f.Id] == InPreset(f, p))) return p;
        return FxPreset.Personalizado;
    }

    /// <summary>
    /// Marca la configuración como "personalizada" (3), así Windows no vuelve a imponer
    /// "mejor rendimiento" y respeta lo elegido aquí.
    /// </summary>
    public static void SaveMode()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects");
            k.SetValue("VisualFXSetting", 3, RegistryValueKind.DWord);
        }
        catch { }
    }
}
