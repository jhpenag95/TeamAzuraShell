# Azura Shell — Guía, cambios y restauración

Azura Shell es un solo programa (`AzuraShell.exe`) que da a Windows 11 un aspecto inspirado en macOS y otros estilos,
sin reemplazar archivos del sistema, sin desactivar la seguridad y sin herramientas de terceros.
Todo se controla desde su panel (doble clic en el ícono de la bandeja o abriendo el .exe).

## Instalación

- **Instalar**: ejecuta `Instalar Azura Shell 0.1.0.0.exe`. No pide administrador: se instala solo para tu usuario
  en `%LOCALAPPDATA%\Programs\Azura Shell`, crea el acceso en el menú Inicio (y en el escritorio, si lo eliges) y
  aparece en Configuración → Aplicaciones → Aplicaciones instaladas. Si había un Azura abierto (también una copia
  suelta del .exe), lo cierra antes de instalar.
- **Inicio con Windows**: si ya lo tenías activado, al abrir la versión instalada la tarea de inicio pasa a apuntar
  a la nueva ubicación sola. Así no depende de dónde estuviera el .exe suelto.
- **Actualizar**: desde la 0.2.0, **General → Actualizaciones** avisa cuando hay una versión nueva en GitHub y la
  instala solo si pulsas «Descargar e instalar». Antes comprueba la firma digital del manifiesto y el SHA-256 del
  instalador. También puedes descargar el instalador de la página Releases del repositorio y ejecutarlo encima. En los
  dos casos se cierra Azura, se reemplaza el programa y se vuelve a abrir. Tu configuración y tu tema no se tocan
  (están en `%APPDATA%\AzuraShell`). Cómo se publica una versión: `docs/PUBLICAR.md`.
- **Desinstalar**: desde Aplicaciones instaladas. Cierra Azura, deja Windows como estaba antes de Azura (lo mismo que
  «Quitar el tema»), borra la tarea de inicio y los recursos extraídos (fondos, cursores y sonidos del tema). Al final
  pregunta si borrar también tu configuración y los fondos que añadiste; por defecto se conservan.
- **Construir el instalador**: `dotnet publish -c Release -o ..\dist` y luego
  `"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\AzuraShell.iss`. Se crea en `temas\instalador\`.
- El .exe suelto sigue funcionando igual (útil para probar), pero para usarlo a diario conviene el instalador.

## Temas

| Tema | Estilo |
|---|---|
| **Cumbre (estilo Mac)** | Vidrio neutro, tipografía Inter, barra de menú plana, botones semáforo, íconos squircle, carpetas celestes, cursores negros, fondo de montañas, efecto genio, sonidos suaves |
| Azura | Azul oscuro con transparencias y brillos |
| Neo Fluent | Futurismo premium: evolución de Windows 11 en azul noche, azul eléctrico y violeta |
| Isla | Grafito con una isla dinámica arriba (hora, música, batería, uso de IA) |
| **Cyan Nexus** | Sistema de control futurista: obsidiana abisal, pizarra translúcida y acentos cian eléctrico, bordes biselados, Space Grotesk y JetBrains Mono. Siempre oscuro |
| **Neo Mecha** | Anime de acción: un samurái mecánico ante un sol rojo; ámbar industrial como protagonista, íconos ilustrados de metal y cristal, tajos y líneas de velocidad, Rajdhani y JetBrains Mono, consola de combate en Windows Terminal. Siempre oscuro |

### Cómo funcionan los temas (página «Temas»)

1. **Elige un tema** en su tarjeta (vista previa con su fondo real, descripción y componentes) y pulsa **Aplicar tema**.
2. Azura aplica todo el paquete pieza por pieza y muestra el **progreso y el resultado de cada componente**
   (✓ aplicado, ⚠ aviso con el motivo, ✕ error con el motivo).
3. **Personalizar**: dentro del tema hay un interruptor por componente (efectos en ventanas, botones, marco,
   animaciones, transparencias, tipografía, fondo, cursores, íconos de apps, dock, barra superior,
   isla, Inicio, widgets, Explorador estilo Finder, sonidos y pantalla de bloqueo). Apagar uno no toca los demás;
   «Ajustar» lleva a sus opciones finas.
4. **Tus cambios se recuerdan por tema**: si en Cumbre apagas el dock o eliges otros cursores, otro fondo u otro
   color, al volver a Cumbre se respetan. En un tema que no está aplicado, los interruptores guardan la preferencia
   para cuando lo apliques.
5. **Restablecer tema** borra lo personalizado de ese tema y lo deja como viene.

Apagar **Fondo** o **Cursores** devuelve el fondo o los cursores que tenías antes de Azura. Los recursos (fuentes,
sonidos, cursores, fondos) van dentro de Azura y se comparten entre temas: nada se instala dos veces.

Para añadir un tema nuevo (desarrollo): un valor en `UiDesign`, su paleta en `Core/Design.cs` y un perfil en
`Core/ThemeProfiles.cs` (piezas incluidas, cuáles vienen encendidas, color, fondo, cursores, botones, tipografía,
sonidos y widgets por defecto).

### Íconos por tema

Cada tema tiene su propio paquete de íconos, dibujado en vectores (nítido a cualquier tamaño), que cambia solo
al cambiar de tema, color o modo claro/oscuro:

- **Cumbre**: íconos de colores con acabado de **cristal líquido**. Cada función o app conserva su color (Wi-Fi
  azul, sonido rosa, widgets verde, terminal verde…) en el símbolo, con volumen y brillo propio; lo rodea una ficha
  de vidrio esmerilado translúcido con sombra suave, luz ambiental del mismo color debajo, refracción en el canto,
  reflejo arriba, destello y borde de luz. Activo (seleccionado o encendido): el cristal se llena del color y el
  símbolo pasa a blanco. En la barra superior, versiones compactas del mismo símbolo de color con su brillo. En el
  dock, los logos de marca se ven enteros y a color dentro de un cristal teñido con el color dominante del logo.
- **Azura**: gemas de cristal redondas con reflejo y halo del color de énfasis.
- **Neo Fluent**: fichas de cristal oscuro con esquinas de Windows 11, borde fino de luz, luz ambiental azul → violeta y símbolo blanco limpio.
- **Isla**: fichas de grafito muy redondeadas con el símbolo en degradado lavanda.

Estados: normal, cursor encima, activo (seleccionado) y deshabilitado. Se usan en el menú de ajustes, los
componentes de cada tema, efectos y widgets, la isla dinámica, la configuración rápida, las notificaciones y el
Inicio. Los íconos de apps del dock y del Inicio y los de carpetas del Explorador ya tienen versión propia por tema.
Para un tema nuevo se agrega un paquete en `Core/ThemeIcons.cs`.

### Neo Fluent (antes «HUD futurista»)

Rediseño completo del antiguo HUD: una evolución futurista de Windows 11, sin cuadrículas, marcos de visor ni neón.

- **Fondo «Neo Fluent»** (nuevo, original): flor de luz de pétalos translúcidos azul eléctrico y violeta sobre azul
  noche (oscuro) o blanco perla (claro).
- **Superficies**: Mica/Acrylic grafito azul noche, velo blanco leve en tarjetas, borde de 1 px más claro arriba
  (el trazo de Fluent), sombras suaves; esquinas de Windows 11 (10 px superficies, 5–7 px controles).
- **Tipografía**: Segoe UI Variable (ya no Bahnschrift). **Énfasis**: azul eléctrico `#3D7BFF`, con violeta
  `#8B5CF6` solo como luz ambiental (barra superior, indicadores, isla, animaciones).
- **Barra superior**: acrílico grafito con una luz azul → violeta muy tenue desde el centro; cápsulas como los
  controles de Windows 11.
- **Dock**: indicador en píldora de Windows 11 (más largo en la app activa), separadores neutros, íconos de cristal
  oscuro, salto corto al abrir.
- **Ventanas**: botones Fluent con las proporciones de Windows 11 (cerrar en rojo Fluent, maximizar con luz azul →
  violeta); la ventana de ajustes usa también los botones de Windows 11 a la derecha. Borde normal de Windows 11.
- **Animaciones**: la ventana sube y se asienta con un leve zoom, con un halo azul → violeta que se desvanece.
- **Isla, widgets, notificaciones y configuración rápida**: radios y superficies del mismo lenguaje.
- Cursores Aurora (grafito azul noche con un filete interior azul → violeta) en lugar de Neón.
- Si tenías guardado el cian del HUD anterior, pasa solo al azul eléctrico. El nombre interno sigue siendo «Hud»
  para que la configuración guardada siga funcionando.

### Íconos de la barra superior y del dock

Los indicadores de las dos barras (Wi-Fi o cable, volumen, batería, bandeja, búsqueda), los de la configuración
rápida y los de los menús contextuales ya no usan la fuente de íconos de Windows: los dibuja el paquete del tema
activo y cambian solos al cambiar de tema, sin reiniciar:

| | Símbolos | Batería (nivel real, verde al cargar, roja ≤ 20 %) | Dock |
|---|---|---|---|
| **Cumbre** | de color, con brillo de cristal | cápsula de cristal con relleno verde brillante | cristal líquido de color, punto neutro, globo rojo, rebote al abrir |
| **Azura** | cristal con halo del énfasis | gema con reflejo | punto con halo, globo de gema, rebote con pulso de brillo |
| **Neo Fluent** | limpios, del color del texto con un leve paso al azul | redondeada de Windows 11, relleno azul → violeta | píldora de Windows 11 (larga en la app activa), globo azul → violeta, salto corto con luz violeta; emblema de flor de luz |
| **Isla** | dos tonos (texto → lavanda) | píldora lavanda | píldora lavanda, globo lavanda, rebote suave; emblema de isla |

### Inicio («Neo Fluent Start»)

El menú Inicio nativo de Windows 11 no permite cambiar su diseño: las herramientas que lo hacen parchean DLL del
sistema o se inyectan en el Explorador, y eso va contra las reglas de seguridad de Azura. Por eso Azura usa su propio
lanzador, que se abre con la tecla Windows o con el botón de Inicio del dock. El Inicio de Windows queda intacto: al
desactivar «Usar el Inicio de Azura» (Ajustes → Inicio) vuelve al instante, sin reiniciar. Es una sola ventana que se
oculta al cerrarla, sin procesos aparte.

- **Encabezado**: saludo con el nombre de la cuenta; accesos a configuración rápida, Explorador, Configuración y
  temas; búsqueda destacada.
- **Favoritas**: cuadrícula de apps fijadas. Se ordenan arrastrando, y con clic derecho se puede fijar, quitar,
  mover, fijar en el dock o ejecutar como administrador.
- **Recomendado**: más usadas, apps recientes y archivos recientes. Los datos salen del propio historial de uso de
  Windows (solo se lee) más lo que se abre desde Azura.
- **Todas las apps**: lista alfabética con letras y una barra de categorías (Productividad, Internet, Multimedia,
  Desarrollo, Sistema, Otras), con la cantidad de apps de cada una.
- **Búsqueda instantánea**: apps, páginas de Configuración y archivos recientes, más «Buscar en mis archivos».
- **Pie**: perfil (configuración de la cuenta, opciones de inicio de sesión, bloquear, cambiar de usuario, cerrar
  sesión) y botones de energía a la vista. Reiniciar y Apagar piden un segundo clic: el botón se pone rojo 3 segundos.
- **Teclado**:
  - flechas entre fichas y listas; Intro abre;
  - Tab cambia de vista o de categoría; RePág y AvPág cambian de página en Cumbre;
  - Esc borra la búsqueda, vuelve atrás o cierra.
- **Animaciones**:
  - en el panel, sube desde el dock junto con el vidrio y el contenido llega un instante después;
  - en Cumbre, el fondo se oscurece y la cuadrícula llega con un zoom suave;
  - las páginas se deslizan, y las fichas reaccionan al pasar y al pulsar.

| Tema | Aspecto del Inicio |
|---|---|
| **Cumbre** | A pantalla completa, como un Launchpad: escritorio desenfocado, búsqueda centrada, categorías en cápsulas, estante de recientes de cristal, cuadrícula paginada de íconos de cristal líquido con puntos de página; clic en el vacío para cerrar |
| **Neo Fluent** | Panel grafito noche con luz azul arriba y violeta abajo, pestañas con subrayado de luz, campo de búsqueda con línea de énfasis de Windows 11 y selección con píldora azul → violeta |
| **Azura** | Panel de cristal azul con halo del color de énfasis, selector de vista en cápsula del énfasis, búsqueda con halo al escribir e íconos de esfera |
| **Isla** | Panel de formas blandas y amplias, luz lavanda suave, selector en cápsula blanca y resaltados sin bordes |

Limitaciones:
- el desenfoque de fondo lo pone Windows sobre todo el rectángulo de la ventana, así que no se puede animar su
  opacidad; por eso el panel se anima moviéndolo;
- las categorías se deducen del nombre de cada app; las que no encajan van a «Otras».

El botón de Inicio del dock también es del tema (Apps en Cumbre, logo de Azura en Azura, ícono del paquete en Neo Fluent e
Isla). Los globos muestran cuántas notificaciones de Windows tiene cada app (se consultan cada 10 s; si Windows no
da permiso a las notificaciones, no aparecen).

Íconos de apps en el dock: **Cumbre** cristal líquido con el color propio de cada app; **Azura** esferas de cristal con
reflejo y halo; **Neo Fluent** fichas de cristal oscuro con el logo a color, como Windows 11; **Isla** fichas de grafito; **Cyan Nexus** placas biseladas de pizarra; **Neo Mecha** cápsulas de armadura ilustradas (metal y cristal, con volumen).
En todos los temas cada app lleva su **logo real a color y grande** (también las de Windows: la carpeta amarilla del
Explorador, el engranaje de Configuración, las tijeras de Recortes…): la placa da el estilo del tema y el logo dice qué
app es. Solo la papelera usa el símbolo del tema (cambia entre vacía y llena).

**Limitación:** los logos de marcas (Brave, Firefox, VS Code…) no se redibujan, por derechos de marca: se usa el
ícono instalado de la app, a color, dentro de la placa del tema. Antes Isla, Cyan Nexus y Neo Mecha lo teñían a dos
tonos y las apps de Windows se redibujaban como símbolos de línea: el dock quedaba uniforme pero costaba reconocer
cada app, así que se cambió. Las carpetas y unidades del Explorador siguen con el diseño propio de cada tema.

### Isla dinámica (todos los temas)

Una píldora arriba al centro, presente en **todos los temas** con la piel de cada uno: vidrio líquido en Cumbre
(casi negro en oscuro, blanco en claro, con reflejo arriba y canto de luz fino), grafito con canto lavanda en Isla,
cristal azul noche en Azura y acrílico azul noche con canto azul → violeta y una luz tenue abajo en Neo Fluent. Se activa al aplicar cualquier tema y se enciende o
apaga **una sola vez para todos** (página Temas → componente «Isla dinámica», o Barra superior).

| Qué muestra | De dónde sale (información real) |
|---|---|
| Música: carátula (clic = abrir la app), título, artista, controles que la app admite, barra con tiempo y duración (arrastrable si la app permite saltar); ecualizador en reposo | Sesión multimedia de Windows (Spotify, navegadores…) |
| Notificaciones de apps (aviso con logo; clic abre la app) | Centro de notificaciones de Windows (al momento: menos de 1 s; sin banner de Windows duplicado) |
| Descargas en curso (tamaño y velocidad) y terminadas (abrir o mostrar en carpeta) | Archivos parciales de los navegadores en la carpeta Descargas |
| Pila animada mientras carga, «Cargando» / «Carga completa» / «Conectado, sin cargar» / «Usando la batería» con tiempo estimado, aviso al conectar o desconectar, batería baja (20 % y 10 %) | Informe de batería y avisos de energía de Windows |
| Volumen al cambiarlo (nivel que sube o baja, silencio, audífonos) y cambio de salida de audio | Avisos de Core Audio (sin lecturas periódicas) |
| Wi-Fi (con su nombre) o cable conectado, sin conexión, Internet perdido o recuperado | Avisos de red y de conectividad de Windows |
| Bluetooth activado o desactivado; dispositivos Bluetooth y USB que se conectan o desconectan, con su nombre | Radio y vigilante de dispositivos de Windows |
| Micrófono y cámara en uso (punto naranja y verde, con la app) | Registro de privacidad de Windows (lectura cada 3 s) |
| Temporizador (1 a 25 min) con anillo de progreso, cronómetro y Pomodoro (4 × 25 min de enfoque con descansos de 5 y 15), con pausa, saltar fase y detener | Propios de la isla |
| Apps abiertas (acceso a la vista de tareas), app que no responde | Ventanas abiertas |
| Alertas: CPU o memoria saturadas, límite de Claude al 80/95 %, reinicio pendiente por actualizaciones | Medidas del sistema cada 5 s, sin WMI |

- **Reposo**: la actividad más importante (temporizador, descarga, app colgada), la música o la hora.
- **Avisos**: se estira unos segundos; si el cursor está encima, espera. Clic = su acción.
- **Desplegada** (cursor encima o clic): música o la hora, «En curso» con progreso y botones, «Recientes» y accesos.
- **Quitar entradas**:
  - cada aviso de «Recientes» tiene una × para quitarlo, y «Borrar» vacía la lista;
  - las descargas en curso también tienen una ×;
  - una descarga que deja de avanzar durante 1 minuto (cancelada o en pausa, con el archivo parcial abandonado) se deja de mostrar sola, y vuelve si se reanuda.
- Con un juego o video a pantalla completa se oculta y no muestra avisos (salvo alertas). No toma el foco
  y lo transparente deja pasar el ratón. Sus lecturas existen solo mientras la isla está encendida.
- **Prioridades**: los avisos esperan en una cola ordenada: alertas → música → cargador y temporizador →
  notificaciones → descargas y dispositivos → red → volumen. Uno más importante interrumpe el visible, que vuelve
  a la cola; nunca se superponen y al terminar la isla vuelve a lo que mostraba. Máximo 4 en espera; el volumen
  y otra información pasajera se descartan si esperan más de 4 s.
- **Avisos que se actualizan**: el volumen mientras se mueve (o el estado del cargador) cambia en su sitio,
  con la barra deslizándose del valor viejo al nuevo, sin parpadeos ni cola.
- **Notificaciones**: tarjeta compacta que entra con un pequeño desplazamiento y rebote del ícono; con el cursor
  encima se amplía para leer el texto completo (hasta 4 líneas).
- **Música**: los controles que la app no admite se ven atenuados (nunca se simulan); en pausa la carátula se
  atenúa y dice «En pausa». La barra avanza sola (se interpola; la app solo avisa al cambiar).
- **Cada función se apaga por separado** (Barra superior → «Isla dinámica: funciones»): centro multimedia,
  animación de carga, volumen, red, dispositivos, notificaciones y descargas. Apagada, su fuente ni se crea.
- **Temas**: cada piel define también el movimiento y el color de las barras (Neo Fluent preciso y con el énfasis
  atenuado, Azura con su énfasis, Cumbre e Isla con rebote suave y barras del color del texto). Un tema nuevo
  solo declara su piel en `Design.IslandLook`; la lógica es la misma.
- **Sin duplicados**: el mismo aviso (tipo, título y texto) en menos de 20 s se descarta, y también la notificación
  de la app de música que solo repite la canción que la isla acaba de anunciar.
- **No se queda abierta**: fijada con clic, se recoge sola tras 8 s sin el cursor encima (o con un clic fuera).
- **Pantalla completa**: además del tamaño de la ventana activa, consulta a Windows si hay un juego Direct3D
  exclusivo o el modo presentación.
- **Permiso de notificaciones**: si Windows no lo da, la isla lo indica en «Recientes» y lo vuelve a comprobar
  cada minuto (antes dejaba de intentarlo hasta reiniciar).
- **Una sola identidad con la barra superior**: cada tema define un único material para la barra (tinte, velo,
  luz y canto) y la isla se deriva de él: arriba tiene el mismo tono que muestra la barra, y hacia abajo el mismo
  color se vuelve más denso para que el contenido se lea sobre cualquier ventana. El canto es la línea de luz de la
  barra y en Neo Fluent la isla repite su luz azul → violeta. Al cambiar de tema o de modo, las dos cambian juntas.
- **Material y bordes**: con las transparencias del sistema activadas, la isla es vidrio de verdad: una ventana
  propia debajo desenfoca lo que hay detrás (capa de composición de Windows) con la misma forma exacta, y encima
  va el tinte translúcido del tema. Sin sombra exterior, sin borde ni esquinas de ventana de Windows 11: el canto de
  luz va por dentro de la forma. El radio de las esquinas es el mismo en reposo, aviso y desplegada (lo fija cada
  tema), y el contenido se recorta con esa curva. Al crecer, el vidrio va un instante por detrás del contenido para
  que nunca asome un marco. Sin transparencias, la superficie es sólida del mismo color.
- **Modo claro y oscuro**: la isla tiene dos variantes de la misma piel (misma forma, radios, canto y
  disposición). En claro: vidrio blanco o perla, textos oscuros, sombra suave y colores de aviso más
  profundos para que se lean. Cambia al instante con el modo, también si se cambia desde la Configuración
  de Windows (Azura lo adopta: con modo fijo lo guarda; en automático vale hasta el siguiente cambio de horario).

### Widgets: tamaños, clima y colocación

| Tamaño | Medida (DIP) | Widgets que lo admiten |
|---|---|---|
| Pequeño | 158 × 158 | todos salvo Información |
| Mediano | 330 × 158 | todos |
| Grande | 330 × 330 | todos salvo Reloj digital y Batería |

- Una sola rejilla para todos: módulo 158, separación 14, margen interior 16, tipografía proporcional al tamaño.
  Al ser medidas independientes de los píxeles, Windows los escala igual en cualquier resolución y escala (100–200 %).
- Cambiar tamaño: clic derecho (Pequeño / Mediano / Grande / **Tamaño original**), Ctrl + rueda, o arrastrar la
  esquina (al soltar toma el tamaño admitido más cercano). En la mitad derecha de la pantalla crece hacia la izquierda.
- **Alinear a la cuadrícula** (opción, activada por defecto): al soltar se alinea con los bordes de la pantalla y con
  los demás widgets (a menos de 24 DIP), o a una cuadrícula de 8.
- Nunca quedan debajo de la barra superior ni del dock: si cambia el área de trabajo o la resolución, vuelven a entrar.
- Tamaño, posición y opciones se guardan en la configuración y se mantienen al reiniciar.
- **Clima** (datos reales de Open-Meteo): temperatura, sensación térmica, estado, humedad, viento, probabilidad de
  lluvia, próximas horas y próximos días (según el tamaño), con íconos dinámicos de día y de noche.
  - Ubicación: la ciudad escrita en Widgets o, si está vacía, la **ubicación de Windows** (con su permiso; coordenadas
    redondeadas a ~1 km). Nombre del lugar automático: BigDataCloud (consulta gratuita sin clave desde el equipo).
  - Se actualiza cada 30 min; si falla reintenta a los 2, 5 y 15 min, y al volver la conexión.
  - Estados: «Cargando», «Falta la ubicación», «Sin conexión», «Clima no disponible» (con botón Reintentar o
    Configurar). Nunca se muestran datos inventados: la última lectura se guarda en caché y se muestra **con su hora**;
    pasadas 3 h aparece en naranja como antigua y pasadas 12 h deja de mostrarse.
  - Condiciones: Open-Meteo es gratuito para uso **no comercial** (menos de 10 000 consultas al día) y sus datos son
    CC BY 4.0, por eso el widget grande y la ayuda citan «Open-Meteo». Para distribuir Azura de forma comercial
    habría que contratar su plan de pago o cambiar de proveedor.

### Cumbre: interfaz al estilo Mac

Con Cumbre aplicado, las piezas de Azura toman la disposición de Mac (sin recursos ni nombres de Apple):

- **Barra de menú** (26 px, transparente): emblema propio, nombre de la app activa en negrita y **sus menús**.
  Si la app tiene menú clásico de Windows (Bloc de notas, Paint, programas Win32) se muestran sus menús reales;
  si no, menús comunes (Archivo, Edición, Visualización, Ir, Ventana, Ayuda) que envían los atajos estándar.
  Con un menú abierto, pasar el cursor sobre otro título lo abre. A la derecha: uso de IA, bandeja, batería, red,
  volumen, búsqueda, Centro de control y fecha y hora.
- **Dock** de vidrio líquido: muy redondeado, poco tinte, canto de luz, puntos pequeños bajo las apps abiertas,
  ícono «Apps» para el Inicio y separador antes de la papelera. El reloj y la bandeja pasan a la barra de menú
  (vuelven al dock si apagas la barra superior).
- **Centro de control**: módulos redondeados con interruptores circulares (Wi-Fi, Bluetooth, modo avión, modo
  oscuro, proyectar), controles gruesos de pantalla y sonido, lo que suena ahora y accesos pequeños.
- **Centro de notificaciones**: columna en el borde derecho que entra deslizándose; tarjetas de vidrio
  **agrupadas por app** (clic en la pila para desplegarla, «Mostrar menos» y borrar el grupo) y el calendario.
- **Menús contextuales** de Azura: esquinas redondeadas, sombra, atajos a la derecha, resalte del color de énfasis.

## Qué modifica Azura y cómo se revierte

| Elemento | Qué cambia | Dónde | Cómo vuelve |
|---|---|---|---|
| Modo, transparencia, color de énfasis | Ajustes de personalización del usuario | HKCU\…\Themes\Personalize, DWM, Accent | Copia en `%APPDATA%\AzuraShell\windows_original.json` |
| Fondo de pantalla | Imagen o video del tema | Control Panel\Desktop | Misma copia |
| Cursores | Esquema "Azura …" | HKCU\Control Panel\Cursors | Misma copia |
| Tema guardado de Windows | Cursores, fondo, color, modo y sonidos del tema actual (para que Windows no vuelva al anterior al iniciar sesión) | `%LOCALAPPDATA%\Microsoft\Windows\Themes\Custom.theme` | `tema_windows_original.theme`; «Quitar el tema» lo deja igual que Windows restaurado |
| Barra de tareas | Se oculta mientras está el dock | Estado de la barra (no se borra nada) | Al cerrar Azura; un proceso guardián la devuelve si Azura se cierra mal |
| Íconos de carpetas | Íconos del tema para carpetas del usuario | desktop.ini propios + registro del usuario | `iconos-respaldo.json`; "Quitar el tema" |
| Sonidos | Esquema "Azura Cumbre" o "Azura Azura" | HKCU\AppEvents | `sonidos_original.json` |
| Pantalla de bloqueo | Fondo del tema (API oficial LockScreen) | Imagen de bloqueo del usuario | `bloqueo_original.json` + copia de la imagen |
| Explorador | Carpeta inicial y "Galería" (opcional) | HKCU\…\Explorer\Advanced (LaunchTo), HKCU\Software\Classes\CLSID | Guardado en la configuración; "Como Windows" |
| Widgets, dock, barra superior, Inicio, isla, vista rápida | Ventanas propias de Azura | — | Desaparecen al apagarlos o cerrar Azura |

### Restaurar Windows por completo

1. Panel → **General** → **"Quitar el tema y dejar Windows como estaba"**.
   Devuelve colores, fondo, cursores, barra de tareas, íconos, sonidos, pantalla de bloqueo y ajustes del Explorador.
2. Para volver al tema: **"Volver a aplicar el tema"** (misma página) o elegir un tema en Apariencia.

### Si algo queda mal (emergencia)

- Ejecutar `AzuraShell.exe --restaurar`: quita transparencias de ventanas y devuelve la barra de tareas.
- Punto de restauración del sistema creado antes de empezar: **"Antes de la transformacion estilo macOS (Azura)"**
  (Panel de control → Recuperación → Abrir Restaurar sistema).
- Copias de la configuración original de Windows: carpeta `temas\Respaldos\2026-12-23_antes_macos\`
  (sonidos, cursores, temas, pantalla de bloqueo y fondos en archivos .reg; doble clic para reimportar).

## Seguridad

- No se desactiva Windows Defender, Windows Update, UAC ni ningún mecanismo de seguridad.
- No se reemplazan ni parchean archivos ni DLL del sistema (no se usan SecureUxTheme, UltraUXThemePatcher, Rectify11, etc.).
- Los cambios son del usuario (HKCU). La única acción con permiso de administrador es opcional:
  íconos para todas las carpetas del sistema, y se pide confirmación de UAC.
- La pantalla de bloqueo solo cambia su imagen; la autenticación no se toca.

## Recursos y licencias

- Tipografía **Inter** (Rasmus Andersson, licencia SIL Open Font License 1.1) incluida dentro de Azura; no se instala en Windows.
- Tipografías **Space Grotesk** (Florian Karsten) y **JetBrains Mono** (JetBrains), licencia SIL Open Font License 1.1, incluidas dentro de Azura para Cyan Nexus; no se instalan en Windows. El peso SemiBold 600 de Space Grotesk se obtiene de su fuente variable oficial (la familia no publica ese archivo suelto).
- Tipografía **Rajdhani** (Indian Type Foundry, licencia SIL Open Font License 1.1) incluida dentro de Azura para los encabezados de Neo Mecha; no se instala en Windows.
- Fondos, cursores, íconos y sonidos: **originales de Azura**, generados por código. No se usan recursos de Apple ni de Microsoft.
- Clima: Open-Meteo (gratuito, sin cuenta). Solo se envía el nombre de la ciudad escrita.

## Limitaciones conocidas (y la alternativa usada)

| Pedido | Limitación | Alternativa en Azura |
|---|---|---|
| Fuente SF Pro en todo Windows | Licencia de Apple; cambiar la fuente del sistema rompe programas | Inter dentro de las superficies de Azura |
| Rediseñar el Explorador como el Finder | Exige reemplazar archivos protegidos | Vista rápida con Espacio, íconos del tema, marco y vidrio, opciones del panel lateral |
| Reloj/tipografía de la pantalla de bloqueo | Componentes de inicio de sesión protegidos | Imagen de bloqueo del tema |
| Sonido de inicio de Windows | No es personalizable | Sonido de desbloqueo del tema |
| Widgets dentro del escritorio | Win + D también los oculta | Ventanas en la capa más baja; vuelven al restaurar |
| Clima sin ciudad escrita | Requiere que «Permitir que las apps de escritorio accedan a la ubicación» esté activado en Windows | Si no lo está, el widget lo indica y se puede escribir la ciudad |
| Isla: vidrio | El desenfoque de la capa de composición oculta lo que WPF dibuja en su misma ventana | Dos ventanas: el vidrio debajo y el contenido encima (la isla es «hija» del vidrio y siempre queda encima). Durante uno o dos fotogramas al encogerse puede verse una franja tenue dentro del borde |
| Dock de Cumbre: desenfoque | Usa la capa de composición de Windows (pincel «host backdrop») recortada con esquinas suavizadas; si ese mecanismo no está disponible vuelve al desenfoque anterior | El anterior ignoraba el recorte y oscurecía sus bordes (sombra tenue) |
| Vista rápida en el escritorio | La selección del escritorio no es accesible de forma estable | Funciona en las ventanas del Explorador |
| Menú global de apps (barra superior) | Las apps modernas (UWP, Electron, navegadores) no exponen su menú | Menús reales de las apps Win32 con menú clásico; en las demás, menús comunes con atajos estándar |
| Botones semáforo a la izquierda | Moverlos exige redibujar la barra de título de cada app | Los botones de Azura ocupan el lugar de los de Windows (derecha); las apps que dibujan su barra (Explorador, navegadores, VS Code) mantienen los suyos salvo con «Parchear apps» (experimental) |
| Vidrio líquido real (refracción) en paneles | Windows solo ofrece desenfoque acrílico; los paneles con sombra y animación no pueden usarlo | Dock y barra con desenfoque del sistema; Centro de control, notificaciones y menús con vidrio casi opaco, canto de luz y sombra |
| Isla: progreso de copias de archivos y total de las descargas | El Explorador y los navegadores no lo publican | Descargas con tamaño y velocidad; las copias no se muestran |
| Isla: tiempo y saltar en la música | Solo si la app publica su línea de tiempo y permite cambiar la posición (Spotify y el Reproductor multimedia sí; muchos sitios web no) | Sin línea de tiempo no hay barra; sin permiso para saltar la barra se ve pero no se arrastra |
| Isla: abrir la app desde la carátula | Windows da el id de la app, no su ventana | Se trae al frente la ventana de esa app; si es de la Tienda y está cerrada, se abre |
| Isla: porcentaje de las descargas | Los navegadores no publican el tamaño total | Tamaño descargado y velocidad, aviso al terminar |
| Isla: Wi-Fi «sin Internet» | Depende de la prueba de conectividad de Windows (puede tardar unos segundos) | Se avisa cuando Windows confirma el cambio |
| Isla: notificaciones al instante | Windows solo avisa al momento a apps empaquetadas | Lectura cada 5 s; el aviso de Windows también aparece (se puede silenciar en Configuración › Notificaciones) |
| Centro de control y notificaciones de Windows | No se pueden reemplazar | Paneles propios de Azura con los controles reales (radios, brillo, volumen, notificaciones); los de Windows siguen a un clic |

## Rendimiento

- Un solo proceso (más un guardián mínimo cuando el dock o los botones de ventana están activos).
- Widgets: una actualización por segundo para todos; CPU/RAM con llamadas directas al sistema (sin WMI).
- Animaciones de ventanas: dibujadas en un hilo aparte, máximo cuatro a la vez.
- Isla: volumen, energía, red y dispositivos por avisos del sistema; la barra de la música avanza solo con la isla
  desplegada y sonando; el brillo de carga es un destello cada 4,5 s a 30 fps (≈0,1 % de CPU) y el ecualizador va a 30 fps.

## Identidad visual

El símbolo es una «A» formada por dos facetas, azur y violeta (dos estilos que se combinan), que se unen en un vértice;
en su hueco hay una pequeña ventana: la superficie de Windows que se personaliza. Va sobre un azulejo azul noche con un
canto de luz fino, así que funciona igual sobre fondos claros y oscuros. El .ico trae 10 tamaños (16 a 256 px); de 16 a
32 px usa una versión con trazos más gruesos para que se reconozca. Se usa en el ejecutable, la ventana y la bandeja,
el encabezado de Ajustes y, en el diseño Azura, el emblema de la barra superior y el botón de apps del dock. Los
recursos en alta calidad (PNG hasta 1024 px, símbolo para fondo claro y oscuro, .ico) están en la carpeta Azura\Marca.

## Tema Cyan Nexus

Un sistema de control de nueva generación: preciso, sobrio y profesional, sin estética de videojuego.

- **Paleta**: fondo Obsidiana Abisal `#0A1017`, superficies Pizarra Translúcida `#12222F`, primario Cian Eléctrico
  `#38BDF8` (solo en lo activo e importante), bordes y resaltes Azul Hielo Neón `#7DD3FC`, texto Blanco Telemetría `#E2E8F0`.
- **Tipografía**: encabezados en Space Grotesk SemiBold 600; texto, datos y cifras en JetBrains Mono Regular 400.
  Se apaga con la pieza «Tipografía del tema» (vuelve Segoe UI Variable).
- **Geometría**: esquinas casi rectas (3–6 px), placas con biseles a 45°, líneas de 1 px en azul hielo con más luz arriba.
- **Barra superior**: cristal ahumado de obsidiana, cápsulas de pizarra con borde hielo, la app activa con velo y borde
  cian, emblema propio (el nodo biselado del fondo), íconos de trazo fino y batería técnica en celdas.
- **Dock**: cristal ahumado con más cuerpo (se lee sobre ventanas claras), placas biseladas de pizarra, indicador de app
  abierta como un segmento recto cian (más largo en la app activa), globos rectos con borde cian y un salto corto al abrir.
- **Isla dinámica**: el mismo material que la barra (se ven como una pieza), radio de 8 px, canto azul hielo, barras de
  volumen y progreso en cian, fichas angulares y movimiento preciso, casi sin rebote.
- **Widgets, ventanas, menús, Inicio, notificaciones y centro de control**: paneles de cristal ahumado (pizarra →
  obsidiana), bordes hielo, selección con velo cian y una línea cian; la ventana de Ajustes lleva una malla digital
  casi invisible de fondo. Los botones de énfasis usan texto oscuro sobre el cian para que se lean bien.
- **Íconos**: paquete propio de placas biseladas con marcas cian en dos esquinas, malla tenue y símbolo hielo → cian;
  carpetas y unidades en línea fina angular; en el dock y el Inicio, el logo real de cada app a color dentro de la
  placa biselada, para reconocerla de un vistazo.
- **Animaciones de ventanas**: al abrir, un marco biselado de línea fina con marcas cian en las esquinas y un barrido de
  luz que baja por la ventana; al cerrar, se contrae y se apaga; minimizar y restaurar viajan al dock sin rebote.
- **Fondo «Nexus»**: obsidiana con una malla en perspectiva que se pierde en un horizonte de luz hielo, trazos angulares
  finos que convergen en un nodo central y una luz cian contenida (variante «Claro» en pizarra, también oscura).
  Lo genera `Azura\_build\wallpaper_nexus.py`.
- **Cursores**: conjunto «Cyan Nexus» (ver Cursores).
- **Siempre oscuro**: mientras Cyan Nexus está aplicado, Azura y Windows se ven en modo oscuro (el tema no usa fondos
  claros). El modo elegido en «Apariencia» se guarda y vuelve al cambiar a otro tema; la página lo indica.
- **Independiente**: es un perfil más, con su propio color, preferencias por pieza y restablecimiento; aplicarlo, quitarlo
  o pasar a otro tema no cambia nada de Cumbre, Azura, Neo Fluent ni Isla.
- **Limitaciones**: la letra monoespaciada es más ancha, así que algunos nombres largos (apps en el Inicio) se recortan
  antes con «…»; las alertas (batería baja, memoria alta) conservan su color de estado; los globos de ayuda (tooltips)
  usan el estilo de Windows, como en los demás temas.

## Tema Neo Mecha

Un escritorio de **anime de acción**: como la portada de una serie de mechas, con un samurái mecánico ante un sol
ámbar. Su lenguaje es propio y no se parece a Cyan Nexus ni a Neo Fluent: viñetas inclinadas, contornos gruesos de
tinta, sombras duras desplazadas, tajos en diagonal, líneas de velocidad y tramas de puntos de manga.

- **Paleta**: Ámbar Industrial `#FF9A3C` como color principal (lo activo, la selección, los tajos, los LED), Cian Tecnológico
  `#55C7E8` como contrapunto (trazos cortos, el visor, la carga), Negro Obsidiana `#0B1118`, Grafito Mecánico
  `#151F29`, Azul Acero `#263B4B` y Blanco Frío `#DCE7EF` para el texto.
- **Tipografía**: encabezados en Rajdhani (técnica y angular), texto en Segoe UI Variable para la máxima legibilidad y
  datos y cifras en JetBrains Mono. Se apaga con la pieza «Tipografía del tema».
- **Geometría**: esquinas rectas (0–2 px), paralelogramos, cortes diagonales y sombras sin desenfoque.
- **Barra superior**: grafito casi opaco con un corte ámbar bajo el emblema (un casco samurái con cimera ámbar y visor
  en V) y canto ámbar; la app activa es el «titular»: placa ámbar con la entrada en diagonal y un trazo cian.
- **Íconos ilustrados** (`Core/MechaKit.cs`, vectoriales: nítidos en cualquier tamaño y escala de pantalla):
  - **Cápsula de armadura**: bisel de metal grafito pulido, cara de cristal ahumado con brillo superior, esquina
    achaflanada con filo ámbar, luz de borde cian, líneas de panel y un pequeño LED ámbar de estado. A 32 px o menos se
    quitan los detalles finos para que se lea.
  - **Apps de marca** (Chrome, Brave, Firefox, VS Code, Discord…): su logo real a color, con volumen (sombra de contacto,
    luz superior y reflejo cian en el canto inferior). Los logos no se redibujan (derechos de marca).
  - **Apps de Windows**, ilustradas en 3D sin perder su identidad: carpeta amarilla del Explorador, engranaje de metal
    de Configuración, consola «>_», bloc azul con anillas, calculadora, monitor de rendimiento, «Este equipo» y
    papelera de metal (vacía y llena). Store, Fotos, Recortes y Paint usan su logo real en la cápsula.
  - **Estados**: en el dock, al pasar el ratón la cápsula emite luz cian; la app activa lleva el tajo ámbar largo debajo.
    En el centro de control, la barra y los menús: normal, hover (cara más clara y luz de borde más fuerte) y activo
    (resplandor cian, símbolo cian y LED ámbar encendido).
- **Dock**: las apps abiertas llevan un tajo inclinado (ámbar y largo la activa, blanco y corto las demás).
- **Isla dinámica**: módulo recto pegado a la barra, canto ámbar, barras de volumen y progreso en ámbar y una entrada
  con golpe (rebote corto).
- **Ventanas, menús, Inicio, notificaciones y centro de control**: grafito con bordes duros, selección con velo ámbar y
  una barra ámbar al lado, separadores con tajo (ámbar, hueco y trazo cian), líneas de velocidad casi invisibles de fondo;
  en el Inicio, un tajo ámbar en diagonal y las fichas se agrandan un poco al pasar el ratón. Fichas activas ámbar con
  texto blanco.
- **Explorador de archivos**: carpetas de metal grafito con frente de cristal ahumado, canto cian, reflejo y una marca
  ámbar en la pestaña; las carpetas especiales llevan su símbolo en relieve (escritorio, documentos, descargas,
  imágenes, música, videos). Unidades como módulos SSD en 3D con franja de actividad cian (la del sistema, con placa
  y luz ámbar).
- **Terminal** (pieza «Consola del tema»): un perfil «Neo Mecha» en Windows Terminal con una consola de combate
  (titular ámbar, datos del equipo en columnas, indicador ▶ ámbar en el símbolo del sistema), su esquema de colores con
  cursor ámbar y letra Cascadia Mono; PowerShell y Símbolo del sistema también toman el esquema. Se hace con un
  *fragmento* de Windows Terminal (`%LOCALAPPDATA%\Microsoft\Windows Terminal\Fragments\AzuraShell`): no se toca su
  configuración y se quita solo al pasar a otro tema, al apagar la pieza o con «Restaurar Windows». La consola va como
  orden en línea: no usa scripts `.ps1` ni cambia la directiva de ejecución.
- **Widgets**: reloj digital, rendimiento, clima y calendario como paneles rectos de grafito (vienen apagados).
- **Animaciones de ventanas**: al abrir, un tajo ámbar cruza la ventana en diagonal con líneas de velocidad y la viñeta
  entra de golpe con su sombra ámbar; al cerrar, la ventana se parte por la diagonal y las mitades salen despedidas;
  minimizar y restaurar viajan al dock con líneas de velocidad. Solo formas planas: baratas de dibujar.
- **Fondo «Mecha»** (`Azura\_build\wallpaper_mecha.py`, ilustración original generada por código): portada en dos
  viñetas separadas por un corte diagonal. A la izquierda, la ciudad nocturna bajo la lluvia en tonos fríos (donde van
  los íconos); a la derecha, un sol ámbar enorme con trama de puntos, líneas de enfoque de manga, la ciudad en silueta y
  el samurái mecánico en plano inclinado, con sombreado de anime (luz y sombra planas), contorno de tinta, filo blanco
  y cimera en media luna.
- **Cursores**: conjunto «Neo Mecha» (ver Cursores).
- **Siempre oscuro** e **independiente**: el modo elegido se guarda para los demás temas, y aplicarlo, quitarlo o
  pasar a otro tema no cambia nada de los demás.
- **Si ya lo tenías aplicado** (con el cian o el rojo de versiones anteriores): al actualizar, el color pasa solo al ámbar, y el fondo, los cursores y la consola se actualizan al arrancar.
- **Limitaciones**: el fondo es fijo (la lluvia está en la imagen, sin animaciones que gasten recursos); la consola se
  ve en las ventanas nuevas de Windows Terminal y un esquema elegido por ti en un perfil manda sobre el del tema; el
  perfil «Neo Mecha» no puede ponerse como predeterminado desde un fragmento: se elige en la flecha de pestaña nueva.

## Cursores

Colección propia de 17 estados por conjunto (normal, texto, ocupado, segundo plano, precisión, escritura a mano,
no disponible, redimensionar horizontal, vertical y en diagonal, mover, enlace, alternativo, ayuda, ubicación y
persona), dibujada con geometría vectorial y suavizada de forma nativa en 32, 48, 64, 96 y 128 px, así que se ve
nítida al 100 %, 150 %, 200 % y 300 % de escala. Lenguaje común: flecha con cola escalonada, mano con los dedos
separados, I con remates curvos, pluma estilográfica, luz desde arriba a la izquierda (canto claro dentro del borde),
contorno uniforme con un hilo exterior fino para leerse sobre fondos claros y oscuros, y sombra corta sin halo. La
espera es un aro con un arco de luz que gira y se alarga y acorta (14 fotogramas, una vuelta en 0,93 s).

| Conjunto | Tema | Material |
|---|---|---|
| Cumbre | Cumbre | Flecha negra con borde blanco, mano blanca de contorno negro, acento azul |
| Oscuro / Claro | Azura (según el modo) | Azul noche con borde blanco / porcelana con borde azul noche; acentos azur → violeta del logo |
| Aurora | Neo Fluent | Grafito azul noche, contorno blanco fino y filete interior azul → violeta |
| Cristal | Isla | Vidrio esmerilado blanco translúcido, contorno grafito, acento lavanda |
| Cyan Nexus | Cyan Nexus | Dardo angular de pizarra translúcida, contorno azul hielo fino, filete interior cian y un resplandor mínimo |
| Neo Mecha | Neo Mecha | Tajo ámbar industrial con contorno de tinta grueso y filo blanco; el anillo de espera pasa de ámbar a cian |
| Neón, Grafito, Coral | A elección | Cian luminoso con resplandor / carbón mate con ámbar / coral → durazno con ciruela |

Los archivos se generan con `Azura\_build\cursors.py` (formas en `cursor_premium.py`). Los anteriores están en
`Respaldos\cursores_anteriores`.

## Barra de tareas de Windows con el dock

- Con el dock, la barra de Windows queda en «ocultar automáticamente» y oculta. Windows 11 la volvía a mostrar al
  llevar el cursor al borde inferior. Ahora, además, se le pone una región vacía: aunque Windows intente mostrarla no
  se ve ni recibe clics (pasan a lo que hay debajo). Al apagar el dock, al cerrar Azura o si Azura se cierra de golpe
  (el guardián), la barra recupera su forma y su estado originales.
- Corregido un cierre inesperado: al minimizar una ventana con el dock oculto, Azura podía cerrarse (y el guardián
  devolvía la barra de Windows).

## Primer inicio

- El tema de fábrica es **Cyan Nexus**. Recién instalado, Azura lo aplica completo, igual que al elegirlo en Temas: dock, barra
  superior, íconos de apps, cursores, fondo y demás piezas. Antes quedaba a medias hasta volver a aplicarlo a mano:
  los ajustes de fábrica marcan el tema como activo con sus piezas apagadas, y al aplicarlo esas piezas apagadas se
  tomaban por preferencias del usuario. Ahora se aplica como un tema nuevo.

## Íconos de carpetas y del Explorador: ya no los cambian los temas

- Por decisión de diseño, ningún tema cambia los íconos de las carpetas, de Este equipo, de la Papelera ni del panel
  lateral del Explorador: Windows conserva los suyos. Los íconos de Azura se quedan en el dock y el Inicio.
- Si una versión anterior los dejó puestos, Azura devuelve los de Windows al arrancar, una sola vez, desde el respaldo
  exacto (`iconos-respaldo.json`). Si se usó la opción con administrador («todas las carpetas y unidades»), en
  Apariencia aparece un interruptor para quitarla (Windows pedirá permiso).
- **Limpieza garantizada al desinstalar**: antes, el desinstalador solo devolvía los íconos que constaban en el
  respaldo y solo si los ajustes decían que estaban puestos; si el respaldo faltaba, Windows quedaba con íconos en
  blanco (Inicio, Galería, Escritorio…), porque apuntaban a archivos de Azura ya borrados. Ahora «Restaurar Windows»,
  el desinstalador (`AzuraShell.exe --limpiar-iconos`) y cada arranque quitan del registro del usuario y de los
  `desktop.ini` cualquier ícono que apunte a la carpeta de íconos de Azura: en las carpetas personales vuelve el
  ícono original de Windows y en las demás se quita (con su `desktop.ini`, si solo tenía eso).
- Si alguna vez ves íconos en blanco en el Explorador tras quitar Azura, ejecuta
  `AzuraShell.exe --limpiar-iconos` y cierra y abre el Explorador.

## Espacio de la barra superior

- La barra reserva su franja como lo hace la barra de tareas de Windows: las ventanas maximizadas empiezan debajo.
- **Guardia de la franja**: la reserva solo vale para las ventanas maximizadas. Muchas apps se abren en la última
  posición que guardaron, y si esa posición tenía el borde superior en lo alto de la pantalla, quedaban debajo de la
  barra. Ahora, cuando una ventana se abre, se activa, se restaura o se suelta tras moverla, Azura comprueba si invade
  la franja y la baja justo debajo de la barra; si no cabe, la acorta. Una ventana maximizada que quede sobre la barra
  se ajusta al área libre, y si Windows perdió la reserva se recupera en el momento, en vez de esperar a la revisión
  periódica (~12 s).
- No toca las ventanas a pantalla completa (videos, juegos, F11), ni menús, avisos o ventanas auxiliares. Para no
  pelear con apps que se recolocan solas, ajusta cada ventana como mucho 3 veces por minuto.
- **Limitación**: las apps que se ejecutan como administrador no se pueden mover desde Azura (Windows lo impide si
  Azura no se ejecuta como administrador); a esas solo las protege la reserva de espacio.

## Centro de control (barra superior)

Se abre con el ícono de red o de batería de la barra superior (o con la configuración rápida del dock). Todo lo que muestra es el estado real de Windows, y cada interruptor ejecuta la acción de verdad.

- **Estados**: encendido (color de énfasis), apagado, **en curso** (el ícono pulsa y dice «Activando…», «Desactivando…» o «Conectando…»; mientras tanto no acepta más clics), **error** (el motivo en rojo durante unos segundos, por ejemplo «Está activado el modo avión» o «Contraseña incorrecta») y **no disponible** (atenuado, con el motivo). Cada orden espera a Windows como mucho 12 s.
- **Wi-Fi**: activar o desactivar; el chevrón despliega las redes disponibles (con señal, candado, «Guardada», «Conectada»). Clic en una red guardada o abierta: se conecta. En una protegida nueva: aparece el campo de contraseña (Intro conecta, Esc cancela). La red actual tiene «Desconectar». La lista aparece al instante con las redes que Windows ya conoce, y una búsqueda nueva («Buscando redes…», el botón gira) la actualiza a los pocos segundos; el botón de recargar repite la búsqueda.
- **Bluetooth**: activar o desactivar; el chevrón despliega los dispositivos vinculados con su estado real (conectado o no).
- **Modo avión**: el interruptor del sistema, el mismo del panel de Windows (antes se apagaban las radios una por una).
- **Zona Wi-Fi** (zona con cobertura inalámbrica): se inicia y se detiene de verdad cuando el equipo y la conexión lo permiten; si no, dice por qué.
- **Pantalla y sonido**: deslizadores de brillo (solo en pantallas que lo admiten) y volumen. El chevrón de Sonido despliega las salidas de audio y permite elegir la que se usa.
- **Batería**: porcentaje y carga en el pie; al pulsarlo, la sección con el estado, el tiempo restante y el ahorro de energía.
- **Modo oscuro, Proyectar, Luz nocturna, Accesibilidad**: como antes. El clic derecho en cualquier control abre su configuración de Windows.
- **Sincronizado con Windows**: si cambias algo desde la configuración de Windows, el teclado o otra app mientras el panel está abierto, el panel se actualiza solo (avisos de radios, red, energía y audio; el brillo se relee cada 1,5 s solo mientras el panel está abierto).
- **Cómo funciona**: radios (Windows.Devices.Radios), redes y conexión Wi-Fi (Windows.Devices.WiFi y wlanapi para las redes guardadas), dispositivos Bluetooth (Windows.Devices.Bluetooth), modo avión (gestor de radios de Windows), zona con cobertura (Windows.Networking.NetworkOperators), salidas de audio (Core Audio y la directiva de audio de Windows), batería y ahorro (Windows.System.Power), brillo (WMI). No se simula ningún estado ni dispositivo.
- **Limitaciones** (Windows no deja que las apps lo hagan):
  - conectar o vincular dispositivos Bluetooth: al pulsar un dispositivo se abre la configuración de Bluetooth de Windows;
  - activar el ahorro de energía y la luz nocturna: se muestran y se abren en la configuración;
  - ver las redes Wi-Fi requiere el permiso de ubicación de Windows para apps de escritorio; si falta, el panel lo dice y ofrece abrir ese permiso;
  - redes de empresa (802.1X, certificados): se conectan desde la configuración de Windows.
- **Probado en este equipo**: lectura de radios, modo avión, 33 redes, zona con cobertura, salida de audio, batería y brillo; encendido y apagado real del Bluetooth (desde el panel y desde fuera, con el panel abierto). Sin probar en real, para no dejar el equipo sin conexión: apagar el Wi-Fi, el modo avión, conectar a otra red y la zona con cobertura.

## Ocultación automática del dock

- **Cuándo se oculta**: cuando una ventana de otra app ocupa o se acerca a la zona del dock (maximizada, arrastrada encima o redimensionada hasta ahí) y cuando la app activa está en pantalla completa (juegos, videos). Se desliza hacia abajo y, al terminar, sus ventanas se ocultan de verdad: no quedan capas invisibles que atrapen clics.
- **Cuándo aparece**: al llevar el puntero al borde inferior, a la altura del dock, aunque otra app esté al frente. Vuelve a ocultarse cuando el puntero sale del dock y de la zona de la lupa, tras la espera configurada (0 a 2 s; por defecto 0,5 s). No se oculta con un menú del dock abierto. Si ya ninguna ventana lo tapa (minimizas o cierras), reaparece solo tras una pausa corta.
- **Sin parpadeos**: una ventana tiene que alejarse más para que el dock vuelva que lo que tuvo que acercarse para ocultarlo, y la vuelta espera un cuarto de segundo.
- **Al minimizar con el dock oculto**: el dock sube un momento para que la ventana vuele a su ícono.
- **Ajustes → Dock → «Ocultar automáticamente»** (activado por defecto) y «Espera antes de ocultarse». Con la ocultación activa no se reserva espacio: las ventanas maximizadas usan toda la pantalla, como en macOS. Al desactivarla, el dock vuelve a quedar siempre visible y «Reservar espacio» funciona como antes.
- **Cómo funciona por dentro**: eventos nativos de Windows (cambios de foco, mostrar, ocultar, mover, redimensionar, minimizar y escritorios virtuales), sin temporizadores que revisen las ventanas sin parar; las ventanas solo se revisan una vez después de cada ráfaga de cambios. El puntero se vigila con un gancho de ratón de bajo nivel en un hilo propio, solo mientras el dock está oculto o mostrado por el puntero; devuelve cada evento a Windows al instante y no toca los clics. La animación mueve las dos capas del dock juntas, en píxeles enteros, un paso por fotograma: sin perder nitidez ni desalinearse.
- **Corrección (29-12-2026): el dock dejaba de ocultarse en todos los temas.** La ocultación exigía además que
  «Reservar espacio» estuviera apagado. Esa opción viene activada de fábrica y la página Dock la bloquea mientras la
  ocultación está activa, así que con la configuración recién instalada el dock nunca se ocultaba. Por eso «volvía»
  cada vez que la configuración empezaba de cero. Ahora hay una sola regla en `DockController`
  (`HidesForWindows` / `ReservesSpace`): con «Ocultar automáticamente», el dock se oculta y no reserva espacio; sin
  ella, se queda visible y reserva el espacio si esa opción está activa. La usan el dock, la ocultación y la página
  Dock, igual en todos los temas. Los temas no tocan estas opciones: se conservan al cambiar de tema, al reiniciar y
  al actualizar. La vuelta tras minimizar usa un solo temporizador, en lugar de crear uno cada vez.
  Segundo fallo, encontrado en la prueba en vivo: al reiniciar la ocultación (cambiar de tema, cambiar un ajuste del
  dock o cambiar la pantalla) el dock volvía a mostrarse, pero se quedaba anotado que iba a ocultarse. Por eso no se
  ocultaba hasta que el cursor pasara por el borde. Ahora el reinicio deja el estado completo en «visible» y se
  vuelve a evaluar al instante. Prueba en vivo con los 6 temas: 43 de 43 comprobaciones bien.
- **Limitación**: el dock de Azura solo se coloca abajo, en la pantalla principal (no hay opción de ponerlo arriba ni a los lados), así que la ocultación sigue esa posición. En otros monitores no hay dock: allí la detección no aplica. La barra de tareas de Windows sigue oculta por Azura, así que no compite con el dock.

## Minimizar, restaurar y maximizar

- **Clic en un ícono del dock** (se decide con el estado real de las ventanas en ese instante, que se vuelve a leer en cada clic):
  - **cerrada** → se abre; los clics mientras carga no abren otra copia (solo repiten el salto, hasta 8 s);
  - **abierta detrás de otra ventana o sin el foco** → su ventana más reciente pasa al frente con el foco (si tiene un cuadro de diálogo abierto, el foco va a ese cuadro);
  - **minimizada** → se restaura la más reciente, con la animación del tema;
  - **al frente** → se minimiza; un clic en el medio segundo siguiente a que pasara al frente (doble clic) no la esconde;
  - **al frente con varias ventanas** → cada clic pasa a la siguiente (también a las minimizadas) sin repetir; clic derecho → «Minimizar todas» o elegir una por su título;
  - mientras una orden se anima (restaurar o minimizar), otro clic sobre esa app no la duplica.
- **Indicadores**: punto bajo cada app abierta; la app al frente, con el punto pleno (Neo Fluent: píldora larga); con todas sus ventanas minimizadas, punto tenue. Se actualizan con los avisos de Windows (unos 60 ms).
- **Íconos estables bajo el puntero**: al cambiar el foco, minimizar o restaurar, el dock solo actualiza las ventanas y el indicador de cada ícono, sin recrearlos. Antes se reconstruía entero en cada cambio de foco: con la lupa activa, los íconos perdían el aumento y se movían bajo el puntero, y el clic siguiente caía en el ícono vecino o en un hueco. Solo se reconstruye cuando aparece o desaparece un ícono (abrir o cerrar una app), y entonces la lupa se recupera al instante.
- **Ventanas reales**: el dock sigue cada ventana por su identificador. Si una app cambia una ventana por otra (pantalla de carga → ventana principal), el ícono pasa a la nueva; antes podía seguir apuntando a la ya cerrada y el clic no hacía nada.
- **Traer al frente** respeta las reglas de Windows: el clic en el dock es la última entrada del usuario, así que basta pedirlo; si Windows lo niega, se reintenta con un toque de Alt y, por último, compartiendo la entrada con la ventana actual. **Minimizar** se comprueba: si la app no obedece la orden (colgada, o abierta como administrador, cuando Windows bloquea el mensaje), se minimiza directamente.
- **Limitación**: con apps abiertas como administrador, Windows puede bloquear algunas órdenes de un programa sin permisos de administrador (como Azura). No se pudo probar aquí porque abrir una app como administrador pide confirmación de UAC.

- **Minimizar**: la ventana real (no una silueta) viaja a su propio ícono del dock. Es una miniatura viva de DWM: el
  compositor de Windows escala en la GPU la superficie original de la ventana (sin capturas ni pérdida de resolución),
  en el mismo fotograma de pantalla. En Cumbre, efecto genio: la ventana se estrecha antes de bajar y su borde
  inferior se adelanta hacia el ícono; en Azura, Neo Fluent e Isla, se encoge hacia el ícono con la decoración del tema
  encima (aro, luz o píldora). Duración: 280–320 ms, como un sistema moderno.
- **Restaurar desde el dock**: la ventana sale de su ícono y, en el último fotograma, Windows la restaura justo debajo,
  en el mismo sitio y tamaño (también si estaba maximizada).
- **Una sola animación**: cuando la orden la da Azura (dock, botones de ventana, menús), la animación empieza antes y
  la orden a Windows se da en el fotograma justo, con la animación nativa de Windows suspendida solo durante esa orden
  (sin guardarse en el perfil). Cuando la da la app o el teclado: al minimizar se anima solo si Windows no lo hace (sin
  barra de tareas, la ventana desaparecería sin más); al restaurar y al maximizar se deja la animación nativa, que es la
  que va sincronizada con la ventana.
- **Ritmo**: un fotograma por cada composición de DWM (sin temporizadores), tiempo medido en cada fotograma y curvas
  de Bézier (minimizar: arranca en el primer fotograma y frena al entrar en el ícono; restaurar: desaceleración tipo
  Windows 11). Medido en pantalla de 144 Hz: 107–146 fps (Cumbre, Azura, Neo Fluent, Isla); restaurando a pantalla
  completa con decoración, 78–88 fps.
- **Limitación del genio**: un genio curvo de verdad exige deformar la imagen de la ventana, y Windows solo deja
  componer otra ventana como un rectángulo escalado. Partirla en franjas para curvarla dejaba el texto escalonado y
  pixelado, por eso se usa un genio sin curva, con el contenido nítido.
- **Limitación**: si es la propia app la que minimiza, Windows oculta la ventana antes de avisar, y en ese instante
  DWM tarda en responder; la copia viva aparece unos 2–3 fotogramas después.

## Notificaciones: una sola vez, con el diseño del tema

- Con un tema activo y la isla a cargo de las notificaciones, cada notificación se ve **solo en la isla**. Windows
  deja de mostrar su banner (es el mismo ajuste «Mostrar banners de notificación» de cada app en Configuración →
  Sistema → Notificaciones) y la notificación sigue llegando al centro de notificaciones (Win+N), con sus botones.
- Sin tema, sin isla, con las notificaciones de la isla apagadas o sin permiso de acceso a notificaciones, Windows
  muestra sus banners como siempre.
- Se guarda cómo estaba cada app (`%APPDATA%\AzuraShell\banners_originales.json`) y se devuelve tal cual al quitar el
  tema, apagar la isla, salir de Azura, con `AzuraShell.exe --restaurar` o al arrancar si quedó a medias.
- Siguen siendo de Windows (no se copian a la isla): seguridad (Defender), Windows Update, llamadas y alarmas,
  porque sus botones (contestar, posponer, revisar) solo existen allí; y las apps a las que el usuario ya les quitó el
  banner.
- La isla las recibe en menos de un segundo: comprueba cada segundo solo la fecha del archivo de notificaciones de
  Windows y las lee cuando cambia.
- Limitación: la primera notificación de una app que nunca había notificado la muestra Windows (todavía no existían sus
  ajustes); desde la segunda, la isla. Esa primera no se copia a la isla, para que no se vea dos veces.

## Inicio con Windows

- «Iniciar con Windows» crea una tarea programada de inicio de sesión del propio usuario («Azura Shell - inicio de
  sesión», sin administrador, prioridad normal). Antes se usaba la clave Run, que Windows lanza tarde: medido, 40 s
  después de iniciar sesión. Al desactivar la opción se borra la tarea. Si la tarea no se pudiera crear, se usa Run.
- Arranque por fases: primero el tema (modo, cursores, fondo, énfasis; solo se reescribe lo que cambió), después lo
  principal (dock, barra superior, isla) en cuanto existe la barra del Explorador, y luego lo secundario de a una
  pieza (efectos de ventana, botones, bandeja, widgets…). Medido: lo principal listo en ~1,7 s y todo en ~3,6 s (antes
  ~4,5–5 s, más la espera de Windows).
- El .exe ya no va comprimido: comprimido, en cada arranque descomprimía en memoria todos sus recursos (+0,4 s y
  +250 MB). Ocupa más en disco (284 MB) a cambio.
- Una sola instancia: un segundo arranque automático se cierra sin abrir nada.
- `%APPDATA%\AzuraShell\arranque.log` guarda los últimos 12 arranques (el más reciente arriba): tiempos, de dónde
  se cargó la configuración, qué tema se restauró y qué tuvo que corregir la guardia.

### El último tema se conserva al reiniciar y al apagar

- **Causa del problema que había**: Windows guarda una copia de su tema actual en
  `%LOCALAPPDATA%\Microsoft\Windows\Themes\Custom.theme` y la vuelve a cargar al iniciar sesión. Azura cambiaba
  cursores, fondo, color, modo y sonidos solo en el registro, así que ese archivo se quedaba con el tema de antes
  (medido: 21 valores con los cursores, el fondo y el color de Cumbre, y 19 sonidos de Cumbre, con Neo Mecha aplicado).
  Al reiniciar o apagar, Windows podía devolver esos valores viejos y mezclarlos con el tema de Azura.
- **Ahora**:
  1. Cada cambio de tema se guarda al instante y de forma segura: un archivo temporal que se fuerza al disco y se
     cambia por el actual en un solo paso. El anterior queda como `settings.bak.json`.
  2. Unos segundos después de cada cambio, y otra vez al apagar, reiniciar o cerrar sesión, Azura copia al
     `Custom.theme` los cursores, el fondo, el color, el modo y los sonidos actuales. Solo escribe lo que cambió y
     conserva la codificación del archivo. Antes de la primera escritura guarda el original en
     `%APPDATA%\AzuraShell\tema_windows_original.theme`. Nunca toca un tema del sistema.
  3. Al arrancar con Windows, el tema guardado se aplica antes que nada (en menos de 1 s desde que empieza Azura),
     sin pasar por un tema predeterminado.
  4. **Guardia de inicio de sesión**: durante el primer minuto (a los 2, 8, 20, 45 y 70 s) Azura comprueba que modo,
     cursores, fondo, transparencia y color sigan siendo los del tema guardado y corrige lo que Windows haya cambiado
     al terminar de cargar. Si Windows cambia el modo claro/oscuro en ese tiempo, no se toma como una decisión tuya:
     se mantiene el del tema. Solo lee el registro; si todo está bien, no escribe nada.
  5. Si `settings.json` está vacío o dañado (p. ej. un corte de luz justo al guardar), se usa la copia de respaldo y
     el archivo dañado se guarda aparte (`settings.danado-….json`). Si el tema guardado no existe en esta versión, se
     usa uno predeterminado seguro sin bloquear el arranque. Solo si no hay ninguna copia se empieza con los valores
     por defecto.
- **Limitación**: si apagas cortando la corriente, Windows no avisa a los programas y no hay sincronización al apagar.
  No se pierde nada, porque ya se hizo unos segundos después del último cambio.

### Tema de instalación y último tema elegido (corrección del 29-12-2026)

- **Causa raíz del tema que no volvía al encender el equipo**: el tema elegido sí se guardaba y se leía bien
  (`arranque.log` mostraba «tema Neo Mecha»), pero **nada iniciaba Azura al iniciar sesión**. «Iniciar con Windows»
  venía apagado de fábrica y el instalador no lo activaba. Sin Azura en marcha no hay dock, barra superior, isla ni
  guardia, y Windows mostraba solo lo que tenía en su propio tema. Además, al desinstalar y reinstalar conservando
  la configuración, el tema quedaba en «Windows original» y el inicio automático apagado.
- **Dos conceptos separados** en `settings.json`:
  - **Tema de instalación** (`Settings.InstallDefault`, Cyan Nexus): solo se usa si no hay ninguna preferencia
    guardada, es decir, la primera vez. Aplicarlo no cuenta como elección del usuario.
  - **Último tema elegido** (`LastTheme`): se guarda al instante cada vez que aplicas un tema en la página Temas y
    tiene prioridad absoluta en cada arranque.
- **Orden al arrancar**: 1) se lee la configuración (o su copia de respaldo); 2) si hay un último tema elegido
  válido, se usa ese; 3) si no, el de instalación; 4) si el tema en uso guardado no coincide con el elegido (algo lo
  sobrescribió), se corrige a favor del elegido; 5) se aplican modo, cursores, fondo y énfasis; 6) después dock,
  barra superior e isla; 7) por último lo secundario. Ningún guardado posterior puede cambiar el tema por otro distinto
  del elegido: se corrige y queda anotado en `arranque.log`.
- **«Iniciar con Windows» viene activado** al instalar (tarea de inicio de sesión del usuario, sin administrador).
  Al actualizar desde una versión anterior se activa una vez y el tema aplicado pasa a ser el último elegido. Se puede
  desactivar en Ajustes generales y se respeta.
- **Reinstalar**: al desinstalar se anotan el tema y el inicio con Windows; al volver a instalar (si se conservó
  `%APPDATA%\AzuraShell`) se aplica de nuevo ese tema completo y se recupera el inicio automático.
- **Tema guardado dañado o inexistente**: se usa el último elegido si es válido o, si no, el de instalación, sin
  bloquear el arranque.
- **Registro** (`arranque.log`): «tema guardado encontrado», «tema prioritario», «tema aplicado», avisos de
  corrección, «tema elegido por el usuario y guardado» y cualquier intento de guardar otro tema.
- Si eliges «Restaurar Windows», ningún tema se impone al arrancar hasta que vuelvas a aplicar uno.

## Widget «Reloj ambiental»

Reloj de gran formato que flota directamente sobre el fondo de pantalla: sin tarjeta, borde ni fondo.

- Composición centrada: la hora en cifras altas y esbeltas (Inter Display ExtraLight), con AM/PM pequeño junto a los minutos; debajo, el día de la semana en mayúsculas espaciadas y, al final, la fecha completa.
- Se adapta al fondo: Azura mide la zona del fondo que queda detrás (luminosidad, complejidad y color dominante) y elige tono claro u oscuro, siempre teñido del color del fondo. También ajusta la opacidad y la fuerza de la sombra. Vuelve a medir al moverlo, al cambiar su tamaño o al cambiar el fondo (también en presentación).
- Profundidad ambiental: luz difusa del color del fondo, una sombra suave del mismo tono (nunca negra) y cifras con una transparencia sutil. Sin bisel ni relieve.
- En fotos muy complejas el trazo sube un paso de grosor y la sombra cercana se vuelve más densa, para que se siga leyendo.
- Clic derecho:
  - tamaño pequeño, mediano o grande, o «Personalizado» (50–250 %; también Ctrl + rueda del ratón, o arrastrando la esquina);
  - «Transparencia» (30–100 %);
  - formato de 12 horas;
  - mostrar u ocultar el día y la fecha.
- Se arrastra desde cualquier punto de las cifras.
- En cualquier tamaño conserva sus proporciones. En tamaños pequeños el trazo engrosa y la fecha se acorta.
- Solo se redibuja al cambiar el minuto (sin animaciones).

Limitación: la medición usa la imagen del fondo de pantalla de Windows. Con un fondo de vídeo se adapta al último fondo estático, no a cada fotograma.


## Apoya el proyecto: donaciones y sugerencias

- **Dónde**: Ajustes → **«Apoya el proyecto»** (con un corazón, al final de la barra lateral) y en el menú del ícono de
  la bandeja: «♥ Apoyar Azura Shell» y «Enviar una sugerencia».
- **Donar**: el botón «Donar con PayPal» abre PayPal en el navegador; el usuario elige la cantidad. El enlace es
  `https://paypal.me/AzuraShell` y está en `Core/Community.cs` (`DonateUrl`). Si se vacía, el botón no se muestra.
- **Sugerencias y problemas**: abren GitHub Issues con un formulario en español (`.github/ISSUE_TEMPLATE`). La versión
  de Azura y, en los problemas, la de Windows y el tema en uso ya van escritos. Hace falta una cuenta de GitHub, y lo
  que se escribe es público.
- **Recordatorio**: una sola vez, a los 7 días de uso, un aviso amable en la bandeja que abre esa página. Nunca se
  repite, y nunca abre el navegador ni pide nada por su cuenta.
- También aparecen en el README del repositorio y al final de las notas de cada versión publicada.
