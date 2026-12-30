using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace AzuraShell.Core;

/// <summary>
/// Actualizaciones desde GitHub Releases. Solo consulta (manifiesto firmado de la última versión publicada); descargar
/// e instalar ocurre únicamente cuando el usuario lo pide. Sin tokens: las Releases del repositorio son públicas.
/// Comprobaciones antes de ejecutar nada: firma ECDSA del manifiesto, versión superior a la instalada, URL del
/// repositorio oficial, tamaño y SHA-256 del instalador y, si el instalador trae firma Authenticode, que sea válida.
/// La configuración (%APPDATA%\AzuraShell) no se toca: el instalador actualiza solo el programa.
/// </summary>
internal static class Updater
{
    public static Version Installed => UpdateManifest.Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Última versión encontrada y verificada (null = ninguna más nueva).</summary>
    public static UpdateManifest? Available { get; private set; }

    static HttpClient NewClient(TimeSpan timeout)
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"AzuraShell-Updater/{Installed}");
        return h;
    }

    /// <summary>
    /// Consulta la última versión publicada. Devuelve el manifiesto verificado si es más nueva que la instalada, null
    /// si no hay nada nuevo. Lanza <see cref="UpdateRejected"/> si algo no supera la verificación y HttpRequestException
    /// si no hay conexión.
    /// </summary>
    public static async Task<UpdateManifest?> CheckAsync(CancellationToken ct = default)
    {
        using var http = NewClient(TimeSpan.FromSeconds(20));
        byte[] json, sig;
        try
        {
            json = await GetSmall(http, UpdateManifest.LatestBase + UpdateManifest.ManifestName, ct);
            sig = await GetSmall(http, UpdateManifest.LatestBase + UpdateManifest.SignatureName, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Available = null;
            return null; // aún no hay ninguna versión publicada con manifiesto
        }
        var m = UpdateManifest.Verify(json, sig);
        if (Environment.OSVersion.Version.Build < m.MinWindowsBuild)
            throw new UpdateRejected($"esta versión necesita Windows compilación {m.MinWindowsBuild} o posterior");
        Available = m.IsNewerThan(Installed) ? m : null;
        return Available;
    }

    static async Task<byte[]> GetSmall(HttpClient http, string url, CancellationToken ct)
    {
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength is > 64 * 1024) throw new UpdateRejected("manifiesto demasiado grande");
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    static string DownloadDir => Path.Combine(Path.GetTempPath(), "AzuraShell-actualizacion");

    /// <summary>Descarga el instalador y lo verifica. progress recibe 0–1. Devuelve la ruta del instalador verificado.</summary>
    public static async Task<string> DownloadAsync(UpdateManifest m, IProgress<double>? progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(DownloadDir);
        foreach (var old in Directory.GetFiles(DownloadDir)) try { File.Delete(old); } catch { }
        string part = Path.Combine(DownloadDir, m.FileName + ".partial"), dest = Path.Combine(DownloadDir, m.FileName);
        using (var http = NewClient(TimeSpan.FromMinutes(30)))
        using (var r = await http.GetAsync(m.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            r.EnsureSuccessStatusCode();
            if (r.Content.Headers.ContentLength is { } len && len != m.Size)
                throw new UpdateRejected($"tamaño distinto del publicado ({len} en lugar de {m.Size} bytes)");
            await using var src = await r.Content.ReadAsStreamAsync(ct);
            await using var f = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
            var buf = new byte[1 << 16];
            long got = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                got += n;
                if (got > m.Size) throw new UpdateRejected("la descarga es más grande que el instalador publicado");
                await f.WriteAsync(buf.AsMemory(0, n), ct);
                progress?.Report((double)got / m.Size);
            }
        }
        try
        {
            m.VerifyInstaller(part);
            CheckAuthenticode(part);
        }
        catch { try { File.Delete(part); } catch { } throw; }
        File.Move(part, dest, true);
        return dest;
    }

    /// <summary>
    /// Ejecuta el instalador verificado (actualización silenciosa con ventana de progreso). El instalador cierra Azura
    /// con «--salir», reemplaza el programa y la vuelve a abrir en la bandeja con la misma configuración.
    /// </summary>
    public static void Install(string installer, UpdateManifest m)
    {
        m.VerifyInstaller(installer); // otra vez, justo antes de ejecutarlo (nadie lo cambió en la carpeta temporal)
        CheckAuthenticode(installer);
        var log = Path.Combine(DownloadDir, "instalacion.log");
        Process.Start(new ProcessStartInfo(installer, $"{m.InstallerArgs} /LOG=\"{log}\"") { UseShellExecute = false, WorkingDirectory = DownloadDir });
    }

    // ---------------------------------------------------------------- Authenticode
    /// <summary>
    /// Sin firma Authenticode se acepta (la integridad la garantiza el manifiesto firmado); con firma, tiene que ser
    /// válida. Así, el día que los instaladores se firmen con un certificado, una firma rota se rechaza.
    /// </summary>
    public static void CheckAuthenticode(string path)
    {
        int r = VerifyTrust(path);
        if (r == 0 || r == TRUST_E_NOSIGNATURE || r == TRUST_E_SUBJECT_FORM_UNKNOWN) return;
        throw new UpdateRejected($"la firma digital del instalador no es válida (0x{r:X8})");
    }

    /// <summary>¿Tiene firma Authenticode válida? (para mostrarlo; null = sin firma).</summary>
    public static bool? Signed(string path) { int r = VerifyTrust(path); return r == 0 ? true : r is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN ? null : false; }

    const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice;
        public uint fdwRevocationChecks; public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

    static int VerifyTrust(string path)
    {
        var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fi, pFile, false);
            var d = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2 /* sin interfaz */, fdwRevocationChecks = 0,
                dwUnionChoice = 1 /* archivo */, pFile = pFile, dwStateAction = 1 /* verificar */, dwProvFlags = 0x1000 /* caché de URL: sin red */,
            };
            int r = WinVerifyTrust(IntPtr.Zero, WINTRUST_ACTION_GENERIC_VERIFY_V2, ref d);
            d.dwStateAction = 2; // liberar
            WinVerifyTrust(IntPtr.Zero, WINTRUST_ACTION_GENERIC_VERIFY_V2, ref d);
            return r;
        }
        finally { Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile); Marshal.FreeHGlobal(pFile); }
    }
}
