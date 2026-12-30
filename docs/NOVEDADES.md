# Novedades de Azura Shell

Cada versión publicada necesita aquí su sección `## X.Y.Z` (la más reciente arriba). El flujo de publicación copia
esa sección a la Release de GitHub y al manifiesto de actualización, y la app la muestra antes de instalar.

## 0.2.1

- **Seguridad**: Azura ya no abre permisos del equipo para los íconos de carpetas. Si una versión anterior los había
  aplicado a todas las carpetas, al quitarlos ahora también deja el registro con la seguridad que trae Windows.
- Los iconos de la bandeja ya no pueden hacer que Azura se cierre si una app envía un aviso mal formado.
- Publicación más segura: las herramientas que compilan cada versión quedan fijadas a una versión exacta.

## 0.2.0

- **Actualizaciones desde la app**: General → Actualizaciones busca versiones nuevas publicadas en GitHub. Nada se
  descarga ni se instala sin que lo pidas, y antes de instalar se comprueban la firma digital y el SHA-256.
- **El último tema elegido vuelve siempre** al encender o reiniciar el equipo. «Iniciar con Windows» viene activado.
- **Cyan Nexus** es el tema de instalación y se aplica completo desde el primer inicio.
- Los temas ya no cambian los íconos de carpetas ni del Explorador, y desinstalar deja los íconos de Windows.
- **La ocultación automática del dock vuelve a funcionar** en todos los temas, también después de cambiar de tema.
- La barra de tareas de Windows ya no asoma por debajo del dock.
- La barra superior ya no tapa las ventanas que se abren arriba.
- Nueva página **«Apoya el proyecto»**: donaciones con PayPal, sugerencias y reporte de problemas.
