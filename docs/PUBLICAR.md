# Publicar una versión de Azura Shell

Las versiones se publican en **GitHub Releases** de este mismo repositorio (`jhpenag95/TeamAzuraShell`). El flujo
`.github/workflows/publicar-version.yml` compila, prueba, crea el instalador, calcula el SHA-256, firma el
manifiesto de actualización y publica la Release. **Solo se ejecuta al subir una etiqueta `vX.Y.Z`**: los commits y
pushes normales no publican nada.

## Publicar una versión (cada vez)

1. Añade las novedades arriba en `docs/NOVEDADES.md`, con una sección cuyo título sea el número de versión:

   ```markdown
   ## 0.3.0

   - Lo nuevo, en frases cortas para el usuario.
   ```

   Si falta esa sección, el flujo se detiene sin publicar.
2. Haz commit y push a `main`.
3. Crea la etiqueta y súbela; el número tiene que ser mayor que el de la última versión publicada:

   ```bash
   git tag v0.3.0
   git push origin v0.3.0
   ```

4. En GitHub → **Actions** → «Publicar versión», espera a que termine en verde (unos 10–15 min).
5. Comprueba la Release en GitHub → **Releases**. Debe tener 4 archivos: `AzuraShell-Setup-0.3.0.exe`,
   `azura-update.json`, `azura-update.json.sig` y `SHA256SUMS.txt`.

No hay que tocar el código del sistema de actualización, ni el número de versión del proyecto, ni el instalador: la
versión sale de la etiqueta. Las copias instaladas lo detectan solas (como mucho en 24 h) o al pulsar
**General → Actualizaciones → Buscar actualizaciones**.

Si el flujo falla después de crear la etiqueta, corrige el problema y vuelve a lanzarlo desde Actions → «Publicar
versión» → **Run workflow**, indicando la etiqueta. Si el arreglo necesita código nuevo, borra la etiqueta
(`git push origin :refs/tags/v0.3.0` y `git tag -d v0.3.0`) y vuelve a crearla sobre el commit corregido. Una Release
que ya se publicó no se puede reemplazar con la misma etiqueta: publica una versión nueva.

## Qué hace el flujo

1. Comprueba que la etiqueta sea `vX.Y.Z` y que esa versión no esté publicada ya.
2. Lee las novedades de `docs/NOVEDADES.md`.
3. Descarga `azura-recursos.zip` de la Release `recursos` y comprueba su SHA-256 con `installer/recursos.sha256`.
4. Ejecuta las pruebas (`--prueba-actualizacion`, `--prueba-persistencia`, `--prueba-perfiles`). Si alguna falla,
   no se publica nada.
5. `dotnet publish -c Release -p:Version=X.Y.Z`, y luego el instalador con Inno Setup (`installer/AzuraShell.iss`,
   el mismo de siempre).
6. Microsoft Defender, con las firmas al día, analiza `AzuraShell.exe` y el instalador. Si detecta algo, no se
   publica nada. Si fuera un falso positivo, se envía el archivo a Microsoft en
   https://www.microsoft.com/wdsi/filesubmission antes de volver a publicar.
7. `tools/ReleaseTool` crea `azura-update.json`: versión, etiqueta, fecha, novedades, URL de descarga, nombre,
   tamaño, SHA-256, compilación mínima de Windows, argumentos del instalador y commit. Lo firma con el secreto
   `AZURA_UPDATE_SIGNING_KEY` y vuelve a verificarlo con la clave pública que lleva la app, usando el mismo código.
8. Crea la Release con el instalador, el manifiesto, su firma y `SHA256SUMS.txt`.

## Qué hace la app

- **Buscar** (automático una vez al día, 90 s después de arrancar, o con el botón): descarga
  `releases/latest/download/azura-update.json` y su `.sig`. Sin tokens: las Releases son públicas.
- **Verifica antes de ofrecer nada**:
  - la firma ECDSA P-256 del manifiesto, con la clave pública incluida en la app;
  - que sea de Azura Shell y con un formato compatible;
  - que la URL sea `https://github.com/jhpenag95/TeamAzuraShell/releases/download/…`;
  - que la versión sea mayor que la instalada (nunca baja de versión);
  - la compilación de Windows.
- Si hay una versión nueva, la muestra en General con sus novedades y avisa una vez en la bandeja.
  **No descarga nada hasta que el usuario pulsa «Descargar e instalar».**
- **Al descargar**: comprueba el tamaño, el SHA-256 y, si el instalador tiene firma Authenticode, que sea válida.
  Lo comprueba otra vez justo antes de ejecutarlo.
- **Instala** con `/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS`: se ve una ventana de progreso. El
  instalador cierra Azura con `--salir`, reemplaza el programa y la vuelve a abrir en la bandeja.
- **La configuración se conserva**: el instalador nunca toca `%APPDATA%\AzuraShell`, donde están los temas, el
  último tema elegido, el dock y todo lo demás. Es el mismo instalador `.exe`, así que también se puede descargar e
  instalar a mano.
- Lo que pasa queda en `%APPDATA%\AzuraShell\arranque.log` (líneas «actualizaciones: …»), y el registro del
  instalador en `%TEMP%\AzuraShell-actualizacion\instalacion.log`.

## Seguridad

- Venir de GitHub no se da por bueno. Lo que vale es la firma del manifiesto, y el manifiesto fija el SHA-256 exacto
  del instalador. Con una cuenta o una Release comprometida, un instalador cambiado se rechaza si no se firma con la
  clave privada.
- La **clave privada** existe solo en dos sitios:
  - el secreto del repositorio `AZURA_UPDATE_SIGNING_KEY`, que la app nunca ve;
  - la copia de respaldo del responsable, fuera del repositorio.
  **Nunca se sube al repositorio** ni se pega en issues o en registros.
- **Ningún token** va dentro de la app.
- **Firma Authenticode**: los instaladores todavía no se firman con un certificado de firma de código, que es de
  pago. Por eso Windows SmartScreen puede avisar de «editor desconocido» al instalarlo a mano. La app lo acepta sin
  firma porque la integridad la garantiza el manifiesto firmado. El día que se firme, una firma inválida se rechaza
  sin más cambios. Para añadirla, firma el `.exe` (signtool) en el paso «Instalador» del flujo, antes del manifiesto.

## Preparación (una sola vez)

1. **Secreto de firma**: GitHub → Settings → Secrets and variables → Actions → **New repository secret**.
   - Nombre: `AZURA_UPDATE_SIGNING_KEY`
   - Valor: el contenido completo del archivo `azura-actualizaciones-privada.pem`, desde
     `-----BEGIN PRIVATE KEY-----` hasta `-----END PRIVATE KEY-----`.
   Guarda una copia de ese archivo en un lugar seguro (gestor de contraseñas o una memoria aparte).
2. **Recursos**: los fondos, videos, cursores y sonidos (`..\Azura`) no están en el repositorio. Genera el paquete:

   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\empaquetar-recursos.ps1
   ```

   Esto crea `..\..\azura-recursos.zip` y actualiza `installer/recursos.sha256`; haz commit de ese archivo. Después, en
   GitHub → Releases → **Draft a new release**:
   - etiqueta nueva `recursos` (da igual `Recursos`: se busca sin distinguir mayúsculas), título «Recursos de compilación»;
   - adjunta `azura-recursos.zip`;
   - marca **Set as a pre-release**, para que nunca cuente como la última versión;
   - publica.

   Repítelo solo cuando cambien los recursos. Sube el zip nuevo a la misma Release, reemplazando el anterior, y haz
   commit del `recursos.sha256` nuevo.

## Cambiar la clave de firma

Solo si se pierde o se expone la clave privada.

1. Genera un par nuevo:

   ```bash
   dotnet run --project tools/ReleaseTool -c Release -- claves --privada <ruta-fuera-del-repo>.pem
   ```

2. Pon la clave pública que imprime en `UpdateManifest.PublicKey` (`Core/UpdateManifest.cs`).
3. Publica esa versión todavía firmada con la clave **anterior**, para que las copias instaladas la acepten.
4. Después cambia el secreto `AZURA_UPDATE_SIGNING_KEY` por la clave nueva.

Si la clave anterior ya no existe, las copias instaladas no aceptarán actualizaciones automáticas. Habrá que
instalar a mano la versión nueva, descargándola de Releases.

## Versiones anteriores a 0.2.0

La 0.1.0 no tiene el sistema de actualización: hay que instalar la 0.2.0 a mano una vez, encima de la anterior.
Desde ahí, las siguientes se ofrecen desde la app.
