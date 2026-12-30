# Azura Shell

**Azura Shell** da a Windows 11 un aspecto completamente nuevo, con temas completos: dock, barra superior, isla
dinámica, menú Inicio propio, widgets de escritorio, animaciones de ventanas, cursores, sonidos, fondos y modo
claro u oscuro. Es una aplicación de escritorio en C# (.NET 8, WPF): un solo ejecutable, de bajo consumo, sin
anuncios ni recogida de datos. Todo lo que cambia en Windows se puede revertir.

## Temas

| Tema | Estilo |
|---|---|
| **Cyan Nexus** | Sistema de control futurista (tema de instalación) |
| **Neo Mecha** | Anime de acción y samurái mecánico, con consola propia en Windows Terminal |
| **Neo Fluent** | Futurismo premium |
| **Cumbre** | Escritorio de estilo Mac |
| **Azura** | Cristal azul redondeado |
| **Isla** | Grafito con isla dinámica |

Cada tema trae sus piezas (dock, barra superior, íconos, cursores, fondo, sonidos, pantalla de bloqueo…). Cada pieza se
puede apagar por separado, y Azura recuerda lo que personalizaste de cada tema.

## Instalar y actualizar

- **Instalar**: descarga `AzuraShell-Setup-X.Y.Z.exe` de [Releases](https://github.com/jhpenag95/TeamAzuraShell/releases)
  y ábrelo. No pide administrador: se instala solo para tu usuario. Al instalarlo se aplica Cyan Nexus.
- **Tu tema se conserva**: el último tema que eliges vuelve siempre al encender o reiniciar el equipo
  («Iniciar con Windows» viene activado).
- **Actualizar**: en **Ajustes → General → Actualizaciones**, Azura avisa cuando hay una versión nueva y la instala
  solo si tú lo pides. Antes de instalar comprueba la firma digital y el SHA-256. Tus temas y tu configuración se
  conservan.
- **Desinstalar**: desde *Aplicaciones instaladas* de Windows. Deja Windows como estaba antes de Azura, íconos
  incluidos.

Windows SmartScreen puede avisar de «editor desconocido», porque el instalador aún no lleva certificado de firma de
código. La integridad de cada versión la garantiza su manifiesto firmado (ver [docs/PUBLICAR.md](docs/PUBLICAR.md)).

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

Azura Shell no acepta aportes de código (los Pull Requests se cierran solos). Las sugerencias y los reportes de
problemas sí son bienvenidos: cómo hacerlo, en [CONTRIBUTING.md](CONTRIBUTING.md).

## Seguridad y reversibilidad

- No desactiva Windows Defender, Windows Update, UAC ni otros mecanismos de seguridad.
- No modifica archivos protegidos del sistema ni usa DLL del sistema modificadas.
- No toca la autenticación de Windows: la pantalla de bloqueo solo cambia de imagen.
- Antes del primer cambio guarda una copia de cómo estaba Windows, y **Ajustes → General → Restaurar Windows** lo
  devuelve todo a su estado. Si algo queda mal, `AzuraShell.exe --restaurar` quita los efectos de ventana y devuelve
  la barra de tareas aunque Azura se haya cerrado de golpe.
- Las actualizaciones se verifican antes de instalarse, y la app no lleva tokens ni credenciales.

## Para desarrolladores

### Requisitos

- Windows 11 y el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).
- Los recursos de los temas (fondos, videos, cursores y sonidos) no están en el repositorio. El proyecto los toma de
  la carpeta `..\Azura`, junto a la del repositorio. Para compilar sin ellos, descarga `azura-recursos.zip` de la
  Release `recursos` y descomprímelo junto a la carpeta del repositorio.

### Compilar y probar

```bash
dotnet build -c Debug
dotnet run
```

Pruebas automáticas: escriben el resultado en un archivo y no tocan tu configuración ni Windows.

```bash
AzuraShell.exe --prueba-perfiles resultado.txt       # temas y sus piezas
AzuraShell.exe --prueba-persistencia resultado.txt   # guardado y restauración del tema
AzuraShell.exe --prueba-actualizacion resultado.txt  # firma, versiones y SHA-256 de las actualizaciones
```

Ejecutable para distribuir (un solo archivo, sin instalar .NET) e instalador (Inno Setup 6):

```bash
dotnet publish -c Release -o ../dist
ISCC.exe installer/AzuraShell.iss
```

### Publicar una versión

Añade las novedades en [docs/NOVEDADES.md](docs/NOVEDADES.md), haz commit y sube una etiqueta `vX.Y.Z`. El flujo de
GitHub Actions compila, prueba, crea el instalador, firma el manifiesto de actualización y publica la Release. Los
commits normales no publican nada. El procedimiento completo está en [docs/PUBLICAR.md](docs/PUBLICAR.md).

### Opciones de línea de órdenes

| Opción | Qué hace |
|---|---|
| `--bandeja` | Arranca sin abrir la ventana (lo usa el inicio con Windows) |
| `--pagina <nombre>` | Abre Ajustes en una página (`temas`, `dock`, `general`, `apoyo`…) |
| `--salir` | Cierra la instancia abierta de forma ordenada |
| `--restaurar` | Emergencia: quita transparencias y efectos y devuelve la barra de tareas |
| `--limpiar-iconos` | Devuelve los íconos de carpetas y del Explorador de Windows |

### Estructura

| Carpeta | Contenido |
|---|---|
| `Core/` | Servicios: temas, ajustes, fondos, sonidos, notificaciones, isla, widgets, arranque, actualizaciones |
| `UI/` | Ventanas y controles: dock, barra superior, Inicio, isla, widgets, animaciones, ajustes |
| `Assets/` | Íconos, vistas previas de cursores y fuentes (con sus licencias en `Assets/Fonts`) |
| `installer/` | Script de Inno Setup y SHA-256 de los recursos de compilación |
| `tools/` | Herramienta de publicación (manifiesto firmado) y empaquetado de recursos |
| `.github/` | Flujo de publicación y formularios de sugerencias y problemas |
| `docs/` | [Guía de uso](docs/LEEME.md), [novedades](docs/NOVEDADES.md) y [cómo publicar](docs/PUBLICAR.md) |

## Licencia

© jhpenag95. Todos los derechos reservados. Puedes descargar y usar Azura Shell gratis. El código está a la vista,
pero no se permite copiarlo, modificarlo ni redistribuirlo sin permiso.

## Licencias de terceros

Fuentes con licencia SIL Open Font License: Inter, JetBrains Mono, Rajdhani y Space Grotesk (textos de licencia en
`Assets/Fonts`). Azura Shell no incluye logotipos ni recursos de marcas ajenas.
