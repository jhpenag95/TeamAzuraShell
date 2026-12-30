# Desarrollo de Azura Shell

Notas internas para mantener el proyecto (no acepta aportes de código de terceros).

## Requisitos

- Windows 11 y el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).
- Los recursos de los temas (fondos, videos, cursores y sonidos) no están en el repositorio. El proyecto los toma de
  la carpeta `..\Azura`, junto a la del repositorio. Para compilar sin ellos, descarga `azura-recursos.zip` de la
  Release `Recursos` y descomprímelo junto a la carpeta del repositorio.

## Compilar y probar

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

## Publicar una versión

Añade las novedades en [docs/NOVEDADES.md](NOVEDADES.md), haz commit y sube una etiqueta `vX.Y.Z`. El flujo de
GitHub Actions compila, prueba, crea el instalador, firma el manifiesto de actualización y publica la Release. Los
commits normales no publican nada. El procedimiento completo está en [docs/PUBLICAR.md](PUBLICAR.md).

## Opciones de línea de órdenes

| Opción | Qué hace |
|---|---|
| `--bandeja` | Arranca sin abrir la ventana (lo usa el inicio con Windows) |
| `--pagina <nombre>` | Abre Ajustes en una página (`temas`, `dock`, `general`, `apoyo`…) |
| `--salir` | Cierra la instancia abierta de forma ordenada |
| `--restaurar` | Emergencia: quita transparencias y efectos y devuelve la barra de tareas |
| `--limpiar-iconos` | Devuelve los íconos de carpetas y del Explorador de Windows |

## Estructura

| Carpeta | Contenido |
|---|---|
| `Core/` | Servicios: temas, ajustes, fondos, sonidos, notificaciones, isla, widgets, arranque, actualizaciones |
| `UI/` | Ventanas y controles: dock, barra superior, Inicio, isla, widgets, animaciones, ajustes |
| `Assets/` | Íconos, vistas previas de cursores y fuentes (con sus licencias en `Assets/Fonts`) |
| `installer/` | Script de Inno Setup y SHA-256 de los recursos de compilación |
| `tools/` | Herramienta de publicación (manifiesto firmado) y empaquetado de recursos |
| `.github/` | Flujo de publicación y formularios de sugerencias y problemas |
| `docs/` | [Guía de uso](LEEME.md), [novedades](NOVEDADES.md) y [cómo publicar](PUBLICAR.md) |
