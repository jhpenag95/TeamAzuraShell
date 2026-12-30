# TeamAzuraShell

**Azura Shell** es una aplicación de escritorio en C# (.NET 8, WPF) que da a Windows 11 un aspecto renovado con
temas completos (Azura, Neo Fluent, Isla y Cumbre): dock, barra superior, isla dinámica, widgets de escritorio,
animaciones de ventanas, cursores, fondos y modo claro/oscuro. Es un único ejecutable, de bajo consumo, y cada cambio
que hace en el sistema se puede revertir.

## Requisitos

- Windows 11
- [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0)

## Compilar y ejecutar

```bash
dotnet build -c Debug
dotnet run
```

Ejecutable para distribuir (un solo archivo, sin instalar .NET):

```bash
dotnet publish -c Release -o dist
```

## ♥ Apoya el proyecto

Azura Shell es gratis y lo hace una sola persona, en su tiempo libre. Cada tema, cada ícono y cada detalle del dock
está diseñado y probado una y otra vez para que tu Windows se vea bonito sin volverse lento ni inseguro: sin anuncios
y sin recoger tus datos.

Si Azura le dio una nueva cara a tu escritorio, un pequeño aporte ayuda a dedicarle más horas: temas nuevos,
correcciones y mejoras para todos. Cualquier cantidad cuenta, y si ahora no puedes, compartirlo, darle una ⭐ al
repositorio o dejar una sugerencia también es una gran ayuda.

- **Donar**: [paypal.me/AzuraShell](https://paypal.me/AzuraShell), también desde la app (Ajustes → «Apoya el proyecto»).
- **💡 Sugerencias**: [proponer una idea](https://github.com/jhpenag95/TeamAzuraShell/issues/new?template=sugerencia.yml)
- **🐞 Problemas**: [reportar un problema](https://github.com/jhpenag95/TeamAzuraShell/issues/new?template=error.yml)

## Publicar versiones

Las versiones se publican en GitHub Releases al subir una etiqueta `vX.Y.Z`. El flujo de Actions compila, prueba,
crea el instalador y publica un manifiesto de actualización firmado, que la app comprueba antes de instalar. Todo el
procedimiento está en [docs/PUBLICAR.md](docs/PUBLICAR.md), y las novedades de cada versión en
[docs/NOVEDADES.md](docs/NOVEDADES.md).

## Estructura

| Carpeta | Contenido |
|---|---|
| `Core/` | Servicios: temas, ajustes, fondos, notificaciones, isla, widgets, arranque |
| `UI/` | Ventanas y controles: dock, barra superior, isla, widgets, animaciones, configuración |
| `Assets/` | Íconos, cursores y fuentes (Inter, licencia SIL OFL: `Assets/Fonts/Inter-LICENSE.txt`) |
| `docs/LEEME.md` | Guía de uso completa |

## Seguridad

Azura Shell no desactiva Windows Defender, Windows Update, UAC ni otros mecanismos de seguridad. Guarda copia de la
configuración original y ofrece restaurarla (`AzuraShell.exe --restaurar`).
