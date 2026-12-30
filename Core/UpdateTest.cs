#if DEBUG
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AzuraShell.Core;

/// <summary>
/// Pruebas del sistema de actualización (solo Debug): firma del manifiesto, contenido, versiones, SHA-256 del
/// instalador y Authenticode. Usan una clave temporal y archivos temporales; no descargan ni instalan nada salvo
/// la consulta «en vivo» (opcional), que solo lee el manifiesto publicado en GitHub.
/// </summary>
internal static class UpdateTest
{
    public static string Run(bool live)
    {
        var sb = new StringBuilder();
        int fails = 0;
        void Check(string name, bool ok) { sb.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; }
        bool Rejected(Action a, string contains = "")
        {
            try { a(); return false; }
            catch (UpdateRejected ex) { return ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase); }
        }
        var dir = Path.Combine(Path.GetTempPath(), "azura_prueba_actualizacion_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var (priv, pub) = UpdateManifest.NewKeyPair();
            var (priv2, _) = UpdateManifest.NewKeyPair();
            var installer = Path.Combine(dir, "AzuraShell-Setup-9.1.0.exe");
            var data = RandomNumberGenerator.GetBytes(300_000);
            File.WriteAllBytes(installer, data);
            UpdateManifest Make(Action<UpdateManifest>? tweak = null)
            {
                var m = new UpdateManifest
                {
                    Schema = UpdateManifest.CurrentSchema, App = UpdateManifest.AppId, Version = "9.1.0", Tag = "v9.1.0",
                    Date = DateTime.UtcNow, Notes = "- Novedad de prueba", FileName = Path.GetFileName(installer),
                    Url = UpdateManifest.DownloadPrefix + "v9.1.0/" + Path.GetFileName(installer),
                    Size = data.Length, Sha256 = UpdateManifest.HashFile(installer),
                };
                tweak?.Invoke(m);
                return m;
            }
            (byte[] Json, byte[] Sig) Signed(UpdateManifest m, string key)
            {
                var j = m.ToBytes();
                return (j, Encoding.ASCII.GetBytes(UpdateManifest.Sign(j, key)));
            }

            // firma
            var (json, sig) = Signed(Make(), priv);
            var ok = UpdateManifest.Verify(json, sig, pub);
            Check("manifiesto firmado: se acepta", ok.Version == "9.1.0" && ok.Notes.Contains("Novedad"));
            var tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(json).Replace("9.1.0", "9.9.9"));
            Check("manifiesto alterado tras firmarlo: se rechaza", Rejected(() => UpdateManifest.Verify(tampered, sig, pub), "firma"));
            var (json2, sig2) = Signed(Make(), priv2);
            Check("firmado con otra clave: se rechaza", Rejected(() => UpdateManifest.Verify(json2, sig2, pub), "firma"));
            Check("firma ilegible: se rechaza", Rejected(() => UpdateManifest.Verify(json, Encoding.ASCII.GetBytes("%%%"), pub), "firma"));
            Check("sin firma: se rechaza", Rejected(() => UpdateManifest.Verify(json, Array.Empty<byte>(), pub)));

            // contenido (bien firmado, pero no aceptable)
            bool BadContent(Action<UpdateManifest> t, string why) { var (j, s) = Signed(Make(t), priv); return Rejected(() => UpdateManifest.Verify(j, s, pub), why); }
            Check("URL fuera del repositorio oficial: se rechaza", BadContent(m => m.Url = "https://example.com/AzuraShell-Setup-9.1.0.exe", "repositorio"));
            Check("URL http (sin cifrar): se rechaza", BadContent(m => m.Url = m.Url.Replace("https://", "http://"), "repositorio"));
            Check("URL de otro repositorio de GitHub: se rechaza", BadContent(m => m.Url = "https://github.com/otro/TeamAzuraShell/releases/download/v9.1.0/x.exe", "repositorio"));
            Check("otra aplicación: se rechaza", BadContent(m => m.App = "OtraApp", "Azura"));
            Check("formato futuro: se rechaza", BadContent(m => m.Schema = 99, "formato"));
            Check("SHA-256 mal formado: se rechaza", BadContent(m => m.Sha256 = "abc", "SHA-256"));
            Check("nombre de archivo con ruta: se rechaza", BadContent(m => m.FileName = "..\\..\\x.exe", "nombre"));
            Check("versión no válida: se rechaza", BadContent(m => m.Version = "nueva", "versión"));

            // versiones
            Check("9.1.0 es más nueva que 0.1.0", ok.IsNewerThan(new Version(0, 1, 0, 0)));
            Check("9.1.0 no es más nueva que 9.1.0.0 (misma)", !ok.IsNewerThan(new Version(9, 1, 0, 0)));
            Check("9.1.0 no es más nueva que 10.0.0 (no se baja de versión)", !ok.IsNewerThan(new Version(10, 0, 0)));
            Check("0.10.0 es más nueva que 0.9.0 (no se compara como texto)", Make(m => m.Version = "0.10.0").IsNewerThan(new Version(0, 9, 0)));
            Check("versión instalada legible", Updater.Installed.Major >= 0 && Updater.Installed.Build >= 0);

            // instalador
            ok.VerifyInstaller(installer);
            Check("instalador íntegro: se acepta", true);
            var bad = Path.Combine(dir, "cambiado.exe");
            var d2 = (byte[])data.Clone(); d2[150_000] ^= 0xFF; File.WriteAllBytes(bad, d2);
            Check("instalador con un byte cambiado: se rechaza", Rejected(() => ok.VerifyInstaller(bad), "SHA-256"));
            File.WriteAllBytes(bad, data.Take(1000).ToArray());
            Check("instalador incompleto: se rechaza", Rejected(() => ok.VerifyInstaller(bad), "tamaño"));
            Check("instalador ausente: se rechaza", Rejected(() => ok.VerifyInstaller(Path.Combine(dir, "no.exe"))));

            // Authenticode
            Check("instalador sin firma Authenticode: se acepta (lo cubre el manifiesto)", !Rejected(() => Updater.CheckAuthenticode(installer)) && Updater.Signed(installer) == null);
            var signedExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
            if (File.Exists(signedExe) && Updater.Signed(signedExe) == true)
            {
                Check("ejecutable con firma Authenticode válida: se acepta", !Rejected(() => Updater.CheckAuthenticode(signedExe)));
                var broken = Path.Combine(dir, "firmado-alterado.exe");
                var b = File.ReadAllBytes(signedExe); b[b.Length / 3] ^= 0x5A; File.WriteAllBytes(broken, b);
                Check("ejecutable firmado y alterado: se rechaza", Rejected(() => Updater.CheckAuthenticode(broken), "firma"));
            }
            else Check("Authenticode con archivo firmado: no hay uno a mano (se omite)", true);

            // clave de la app
            using (var ec = ECDsa.Create())
            {
                ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateManifest.PublicKey), out _);
                Check("clave pública de la app: ECDSA P-256 válida", ec.KeySize == 256);
            }
            Check("manifiesto de prueba no vale con la clave de la app", Rejected(() => UpdateManifest.Verify(json, sig), "firma"));

            if (live)
            {
                try
                {
                    var m = Task.Run(() => Updater.CheckAsync()).GetAwaiter().GetResult(); // fuera del hilo de la interfaz
                    Check($"en vivo (GitHub): consulta sin errores ({(m == null ? "sin versión más nueva" : "disponible " + m.Version)})", true);
                }
                catch (Exception ex) { Check("en vivo (GitHub): " + ex.Message, false); }
            }
        }
        catch (Exception ex) { Check("sin excepciones: " + ex, false); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        sb.AppendLine(fails == 0 ? "TODO OK" : $"{fails} FALLOS");
        return sb.ToString();
    }
}
#endif
