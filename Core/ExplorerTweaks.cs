using Microsoft.Win32;

namespace AzuraShell.Core;

/// <summary>
/// Ajustes reversibles del Explorador (solo del usuario, HKCU): carpeta con la que abre y la Galería en el panel
/// lateral. Antes del primer cambio se guarda el valor original, que vuelve al quitar el tema o al elegir
/// "Como Windows". Se aplican en las ventanas del Explorador que se abran después.
/// </summary>
internal static class ExplorerTweaks
{
    const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string Gallery = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
    const string Pinned = "System.IsPinnedToNameSpaceTree";

    public static void Sync(Settings s)
    {
        bool on = s.ThemeActive;
        try
        {
            // carpeta de inicio del Explorador
            if (on && s.ExplorerOpenAt is int v)
            {
                using var k = Registry.CurrentUser.CreateSubKey(Adv);
                if (!s.ExplorerLaunchToSaved)
                {
                    s.ExplorerLaunchToOriginal = k.GetValue("LaunchTo") as int?;
                    s.ExplorerLaunchToSaved = true;
                    s.Save();
                }
                if (k.GetValue("LaunchTo") as int? != v) k.SetValue("LaunchTo", v, RegistryValueKind.DWord);
            }
            else if (s.ExplorerLaunchToSaved)
            {
                using var k = Registry.CurrentUser.CreateSubKey(Adv);
                if (s.ExplorerLaunchToOriginal is int o) k.SetValue("LaunchTo", o, RegistryValueKind.DWord);
                else k.DeleteValue("LaunchTo", false);
                s.ExplorerLaunchToSaved = false;
                s.ExplorerLaunchToOriginal = null;
                s.Save();
            }
            // Galería en el panel lateral (Finder no la tiene)
            bool hide = on && s.ExplorerHideGallery;
            using (var g = Registry.CurrentUser.OpenSubKey(Gallery, true))
            {
                bool hidden = g?.GetValue(Pinned) is int p && p == 0;
                if (hide && !hidden) { using var c = Registry.CurrentUser.CreateSubKey(Gallery); c.SetValue(Pinned, 0, RegistryValueKind.DWord); }
                else if (!hide && hidden && g != null)
                {
                    g.DeleteValue(Pinned, false);
                    if (g.ValueCount == 0 && g.SubKeyCount == 0) { g.Close(); Registry.CurrentUser.DeleteSubKey(Gallery, false); }
                }
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
