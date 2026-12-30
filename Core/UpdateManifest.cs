using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AzuraShell.Core;

/// <summary>
/// Manifiesto de actualización que acompaña a cada versión publicada en GitHub Releases
/// (<c>azura-update.json</c> + <c>azura-update.json.sig</c>). Lo crea y lo firma el flujo de GitHub Actions
/// (tools/ReleaseTool) y lo comprueba la app antes de ofrecer, descargar o ejecutar nada.
///
/// Seguridad: que un archivo venga de GitHub no basta. El manifiesto va firmado con ECDSA P-256 (SHA-256); la clave
/// privada solo existe como secreto del repositorio (AZURA_UPDATE_SIGNING_KEY) y la app lleva la clave pública. El
/// manifiesto fija la versión, la URL, el tamaño y el SHA-256 exactos del instalador, así que un instalador cambiado
/// o un manifiesto alterado se rechazan. Este archivo no depende de WPF: lo compila también la herramienta de publicación.
/// </summary>
public sealed class UpdateManifest
{
    public const string AppId = "AzuraShell";
    public const int CurrentSchema = 1;
    public const string Repo = "jhpenag95/TeamAzuraShell";
    public const string LatestBase = "https://github.com/" + Repo + "/releases/latest/download/";
    public const string ManifestName = "azura-update.json";
    public const string SignatureName = ManifestName + ".sig";
    /// <summary>Única procedencia aceptada para el instalador (luego GitHub redirige a su almacenamiento).</summary>
    public const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";

    /// <summary>
    /// Clave pública (SubjectPublicKeyInfo, Base64) con la que se verifican los manifiestos. Cambiarla exige publicar
    /// antes una versión firmada con la clave anterior que ya lleve la nueva (ver docs/PUBLICAR.md).
    /// </summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4BReqVAMEYBl/Ah9ZPXKaWxiFKajxogWN93NhWZPwH8cOOntWQQ+GE3nirQuaikX9WG7fMsHNU4jUkqquCetXw==";

    [JsonPropertyName("schema")] public int Schema { get; set; }
    [JsonPropertyName("app")] public string App { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("tag")] public string Tag { get; set; } = "";
    [JsonPropertyName("date")] public DateTime Date { get; set; }
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("minWindowsBuild")] public int MinWindowsBuild { get; set; } = 19041;
    [JsonPropertyName("installerArgs")] public string InstallerArgs { get; set; } = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS";
    [JsonPropertyName("releaseUrl")] public string ReleaseUrl { get; set; } = "";
    [JsonPropertyName("commit")] public string Commit { get; set; } = "";
    [JsonPropertyName("signature")] public string SignatureAlgorithm { get; set; } = "ECDSA-P256-SHA256";

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    [JsonIgnore] public Version ParsedVersion => System.Version.TryParse(Version, out var v) ? Normalize(v) : new System.Version(0, 0);

    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Opts);

    /// <summary>
    /// Comprueba la firma de los bytes exactos del manifiesto y su contenido. Devuelve el manifiesto o lanza
    /// <see cref="UpdateRejected"/> con el motivo (nada se descarga si esto falla).
    /// </summary>
    public static UpdateManifest Verify(byte[] json, byte[] signature, string publicKeyBase64 = PublicKey)
    {
        if (json.Length == 0 || json.Length > 64 * 1024) throw new UpdateRejected("manifiesto vacío o demasiado grande");
        byte[] sig;
        try { sig = Convert.FromBase64String(Encoding.ASCII.GetString(signature).Trim()); }
        catch { throw new UpdateRejected("firma ilegible"); }
        using (var ec = ECDsa.Create())
        {
            try { ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _); }
            catch { throw new UpdateRejected("la clave pública de la app no es válida"); }
            if (!ec.VerifyData(json, sig, HashAlgorithmName.SHA256))
                throw new UpdateRejected("la firma digital del manifiesto no es válida");
        }
        UpdateManifest m;
        try { m = JsonSerializer.Deserialize<UpdateManifest>(json) ?? throw new UpdateRejected("manifiesto vacío"); }
        catch (JsonException) { throw new UpdateRejected("manifiesto dañado"); }
        m.CheckContent();
        return m;
    }

    void CheckContent()
    {
        if (Schema != CurrentSchema) throw new UpdateRejected($"formato de manifiesto no compatible ({Schema})");
        if (App != AppId) throw new UpdateRejected("el manifiesto no es de Azura Shell");
        if (!System.Version.TryParse(Version, out _)) throw new UpdateRejected("versión no válida");
        if (!Url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || !Uri.TryCreate(Url, UriKind.Absolute, out var u) || u.Scheme != "https")
            throw new UpdateRejected("la descarga no procede del repositorio oficial");
        if (Size <= 0 || Size > 2L * 1024 * 1024 * 1024) throw new UpdateRejected("tamaño del instalador no válido");
        if (Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit)) throw new UpdateRejected("SHA-256 no válido");
        if (!FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new UpdateRejected("nombre de instalador no válido");
    }

    /// <summary>¿Es más nueva que la instalada?</summary>
    public bool IsNewerThan(Version installed) => ParsedVersion > Normalize(installed);

    /// <summary>Compara el instalador descargado con el tamaño y el SHA-256 firmados.</summary>
    public void VerifyInstaller(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new UpdateRejected("no se encontró el instalador descargado");
        if (fi.Length != Size) throw new UpdateRejected($"tamaño distinto del publicado ({fi.Length} en lugar de {Size} bytes)");
        if (!string.Equals(HashFile(path), Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateRejected("el SHA-256 del instalador no coincide con el publicado");
    }

    public static string HashFile(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Firma (solo la herramienta de publicación, con la clave privada en PEM).</summary>
    public static string Sign(byte[] json, string privateKeyPem)
    {
        using var ec = ECDsa.Create();
        ec.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(ec.SignData(json, HashAlgorithmName.SHA256));
    }

    /// <summary>Par de claves nuevo: (privada en PEM, pública en Base64).</summary>
    public static (string PrivatePem, string PublicBase64) NewKeyPair()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (ec.ExportPkcs8PrivateKeyPem(), Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
    }
}

/// <summary>Una actualización que no supera alguna comprobación de seguridad.</summary>
public sealed class UpdateRejected : Exception
{
    public UpdateRejected(string reason) : base(reason) { }
}
