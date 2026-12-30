using System.Diagnostics;

namespace AzuraShell.Core;

/// <summary>
/// Enlaces de apoyo al proyecto: donación (PayPal) y sugerencias o errores (GitHub Issues con plantilla). Solo abren
/// el navegador cuando el usuario pulsa un botón; Azura no envía nada por su cuenta.
/// </summary>
internal static class Community
{
    public const string RepoUrl = "https://github.com/" + UpdateManifest.Repo;

    /// <summary>Enlace de donación de PayPal (paypal.me o botón de donación). Vacío: el botón de donar no se muestra.</summary>
    public const string DonateUrl = "https://paypal.me/AzuraShell";

    public static bool CanDonate => DonateUrl.StartsWith("https://", StringComparison.Ordinal);

    static string Version => Updater.Installed.ToString(3);
    static string Windows => $"Windows {Environment.OSVersion.Version.Build}";

    /// <summary>Formulario de sugerencia en GitHub, con la versión ya escrita.</summary>
    public static string SuggestUrl => $"{RepoUrl}/issues/new?template=sugerencia.yml&version={Uri.EscapeDataString(Version)}";

    /// <summary>Formulario de error en GitHub, con la versión, Windows y el tema ya escritos.</summary>
    public static string BugUrl(string theme) =>
        $"{RepoUrl}/issues/new?template=error.yml&version={Uri.EscapeDataString(Version)}&windows={Uri.EscapeDataString(Windows)}&tema={Uri.EscapeDataString(theme)}";

    /// <summary>Abre un enlace https en el navegador predeterminado.</summary>
    public static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log(ex); }
    }
}
