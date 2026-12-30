using System.Text;
using System.Text.RegularExpressions;
using AzuraShell.Core;

// Uso (ver docs/PUBLICAR.md):
//   claves     --privada <archivo.pem>                         par de claves nuevo (imprime la pública)
//   notas      --version X.Y.Z [--de docs/NOVEDADES.md]        novedades de esa versión (falla si no hay)
//   manifiesto --version X.Y.Z --instalador <exe> --salida <dir> [--de ...] [--commit sha] [--release-url url]
//              (clave privada en la variable de entorno AZURA_UPDATE_SIGNING_KEY)
//   verificar  --dir <dir> [--clave-publica base64]             comprueba firma, versión y SHA-256

var a = new Args(args);
try
{
    switch (a.Command)
    {
        case "claves":
        {
            var (priv, pub) = UpdateManifest.NewKeyPair();
            var path = a.Req("--privada");
            if (File.Exists(path)) throw new Exception($"{path} ya existe: no se sobrescribe una clave");
            File.WriteAllText(path, priv);
            Console.WriteLine(pub);
            return 0;
        }
        case "notas":
            Console.WriteLine(Notes(a.Req("--version"), a.Get("--de") ?? "docs/NOVEDADES.md"));
            return 0;
        case "manifiesto":
        {
            string version = a.Req("--version");
            if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$")) throw new Exception($"versión no válida: {version} (se espera X.Y.Z)");
            string installer = a.Req("--instalador"), outDir = a.Req("--salida");
            string key = Environment.GetEnvironmentVariable("AZURA_UPDATE_SIGNING_KEY") ?? "";
            if (string.IsNullOrWhiteSpace(key)) throw new Exception("falta el secreto AZURA_UPDATE_SIGNING_KEY (clave privada en PEM)");
            Directory.CreateDirectory(outDir);
            string fileName = $"AzuraShell-Setup-{version}.exe", dest = Path.Combine(outDir, fileName);
            File.Copy(installer, dest, true);
            var m = new UpdateManifest
            {
                Schema = UpdateManifest.CurrentSchema,
                App = UpdateManifest.AppId,
                Version = version,
                Tag = "v" + version,
                Date = DateTime.UtcNow,
                Notes = Notes(version, a.Get("--de") ?? "docs/NOVEDADES.md"),
                Url = UpdateManifest.DownloadPrefix + "v" + version + "/" + fileName,
                FileName = fileName,
                Size = new FileInfo(dest).Length,
                Sha256 = UpdateManifest.HashFile(dest),
                Commit = a.Get("--commit") ?? "",
                ReleaseUrl = a.Get("--release-url") ?? "",
            };
            var json = m.ToBytes();
            var sig = UpdateManifest.Sign(json, key);
            File.WriteAllBytes(Path.Combine(outDir, UpdateManifest.ManifestName), json);
            File.WriteAllText(Path.Combine(outDir, UpdateManifest.SignatureName), sig, Encoding.ASCII);
            File.WriteAllText(Path.Combine(outDir, "SHA256SUMS.txt"), $"{m.Sha256}  {fileName}\n", Encoding.ASCII);
            File.WriteAllText(Path.Combine(outDir, "notas.md"), BuildReleaseNotes(m), new UTF8Encoding(false));
            Console.WriteLine($"manifiesto {version}: {fileName} {m.Size} bytes, SHA-256 {m.Sha256}");
            return Verify(outDir, a.Get("--clave-publica"));
        }
        case "verificar":
            return Verify(a.Req("--dir"), a.Get("--clave-publica"));
        default:
            Console.Error.WriteLine("orden desconocida: claves | notas | manifiesto | verificar");
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 1;
}

// La verificación usa la misma clave pública y el mismo código que la app: si aquí falla, la app también rechazaría la versión.
static int Verify(string dir, string? publicKey)
{
    var json = File.ReadAllBytes(Path.Combine(dir, UpdateManifest.ManifestName));
    var sig = File.ReadAllBytes(Path.Combine(dir, UpdateManifest.SignatureName));
    var m = publicKey == null ? UpdateManifest.Verify(json, sig) : UpdateManifest.Verify(json, sig, publicKey);
    m.VerifyInstaller(Path.Combine(dir, m.FileName));
    Console.WriteLine($"verificado: firma, contenido y SHA-256 de {m.FileName} ({m.Version})");
    return 0;
}

static string Notes(string version, string file)
{
    var text = File.ReadAllText(file).Replace("\r\n", "\n");
    var mt = Regex.Match(text, @"^##\s*\[?v?" + Regex.Escape(version) + @"\]?[^\n]*\n(?<body>.*?)(?=^##\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
    var body = mt.Success ? mt.Groups["body"].Value.Trim() : "";
    if (body.Length == 0) throw new Exception($"{file} no tiene novedades para la versión {version} (añade una sección «## {version}»)");
    return body;
}

static string BuildReleaseNotes(UpdateManifest m) =>
    $"{m.Notes}\n\n---\n\n" +
    $"**Instalar o actualizar:** descarga `{m.FileName}` y ábrelo. Si ya tienes Azura Shell, se actualiza conservando tus temas y tu configuración; " +
    "la propia app también avisa de esta versión (General → Actualizaciones).\n\n" +
    $"**Verificación:** SHA-256 `{m.Sha256}` ({m.Size:N0} bytes). `azura-update.json` está firmado (ECDSA P-256) " +
    "y Azura Shell comprueba la firma y el SHA-256 antes de instalar.\n\n" +
    "**♥ Apoya el proyecto:** Azura Shell es gratis y lo hace una sola persona. Si te gusta, puedes [donar con PayPal](https://paypal.me/AzuraShell) " +
    "(también desde la app: Ajustes → «Apoya el proyecto»), darle una ⭐ al repositorio o " +
    $"[dejar una sugerencia]({UpdateManifest.DownloadPrefix.Replace("/releases/download/", "/issues/new?template=sugerencia.yml")}).\n";

sealed class Args
{
    readonly string[] _a;
    public Args(string[] a) => _a = a;
    public string Command => _a.Length > 0 ? _a[0] : "";
    public string? Get(string name) { int i = Array.IndexOf(_a, name); return i >= 0 && i + 1 < _a.Length ? _a[i + 1] : null; }
    public string Req(string name) => Get(name) ?? throw new Exception($"falta {name}");
}
