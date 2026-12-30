# Azura Shell en winget

Manifiestos del paquete `jhpenag95.AzuraShell` en el repositorio de Microsoft
[winget-pkgs](https://github.com/microsoft/winget-pkgs) (versión 0.2.1, enviada en
[microsoft/winget-pkgs#521524](https://github.com/microsoft/winget-pkgs/pull/521524)).

## Publicar una versión nueva en winget

Después de publicar la Release `vX.Y.Z` en GitHub:

1. En los cuatro archivos de `manifiesto`, cambia `PackageVersion`, y en el de instalación también `ReleaseDate`, `DisplayVersion`
   (`X.Y.Z.0`), `InstallerUrl` y `InstallerSha256`. La huella está en `SHA256SUMS.txt` de la Release. Cambia también
   `ReleaseNotesUrl` en los dos archivos de idioma.
2. Comprueba los archivos: `winget validate --manifest packaging\winget\manifiesto`
3. Envíalos con la herramienta oficial de Microsoft,
   [wingetcreate](https://github.com/microsoft/winget-create), desde tu cuenta de GitHub:
   `wingetcreate submit --prtitle "New version: jhpenag95.AzuraShell version X.Y.Z" packaging\winget\manifiesto`

Microsoft valida cada versión automáticamente: la instala, la analiza con antivirus y, si todo está bien, la aprueba.
